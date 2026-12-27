using System.IO;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;

namespace Planner;

internal sealed record Activity(DateTimeOffset Time, string Message);
internal sealed record SyncPreferences
{
    public string? Provider { get; init; }
    public SyncScope Scope { get; init; } = SyncScope.Records;
    public bool Automatic { get; init; } = true;
    public string? ApprovedTarget { get; init; }
    public int SyncMinutes { get; init; } = 5;
    public DateTimeOffset? LastSync { get; init; }
    public bool AutoBackup { get; init; } = true;
    public int BackupMinutes { get; init; } = 30;
    public int KeepDays { get; init; } = 30;
    public string? Password { get; init; }
    public DateTimeOffset? LastBackup { get; init; }
    public string? BackupFolder { get; init; }
    public string[] PendingCopies { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackupDrive { get; init; } // Legacy Drive-only settings migration.
    public Activity[] History { get; init; } = [];
    public override string ToString() => nameof(SyncPreferences);

    public void Validate()
    {
        if (SyncMinutes <= 0 || BackupMinutes <= 0 || KeepDays <= 0 ||
            History == null || History.Any(entry => entry?.Message == null) ||
            (BackupFolder != null && !Path.IsPathFullyQualified(BackupFolder)) ||
            PendingCopies == null || PendingCopies.Any(name => string.IsNullOrWhiteSpace(name) ||
                name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !name.EndsWith(".daycarry", StringComparison.Ordinal)))
            throw new InvalidDataException("자동 작업 설정이나 전송 대기 목록이 올바르지 않습니다.");
    }
}

// All state transitions run on the window dispatcher. Only one job may
// communicate with a provider or change its account at a time.
internal sealed class SyncService : IDisposable
{
    private const string PreferencesKey = "sync-settings-v1";
    private readonly PlannerStore _store;
    private readonly SecretStore _secrets;
    private readonly SyncEngine _engine;
    private readonly Func<bool> _idle;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource? _operation;
    private DateTimeOffset _nextSync, _nextBackup, _nextCopy;
    private bool _needsReview;
    public readonly BackupArchive Backups;
    public readonly PlannerTrash Trash;
    public readonly NotionProvider Notion;
    public SyncPreferences Settings { get; private set; }
    public ICloudProvider? Active => Notion.Connected && Notion.DisplayName == Settings.Provider ? Notion : null;
    public bool FolderBackups => !string.IsNullOrWhiteSpace(Settings.Password) && Settings.BackupFolder != null;
    public string Status { get; private set; } = "이 PC에 저장";
    public bool Busy { get; private set; }
    public bool Attention { get; private set; }
    public event Action? StateChanged;
    public event Action<PlannerData>? DataReplaced;
    public CancellationToken Token => _operation?.Token ?? _shutdown.Token;
    public void Cancel() => _operation?.Cancel();
    public PlannerData Data => _store.Data;

    public SyncService(PlannerStore store, Func<bool> idle)
    {
        _idle = idle;
        _store = store;
        var directory = store.DirectoryPath;
        _secrets = new(directory);
        Backups = new(directory);
        Trash = new(store, _secrets);
        Notion = new(directory);
        _engine = new(store, _secrets, () => SafetyBackup("동기화 전"));
        try
        {
            Settings = _secrets.Read<SyncPreferences>(PreferencesKey) ?? new();
            Settings.Validate();
        }
        catch (InvalidDataException)
        {
            // No recovery path may silently fall back to unencrypted automatic backups.
            Settings = new() { AutoBackup = false, Automatic = false, Password = Settings?.Password };
            Notify("이전 설정을 열지 못해 자동 작업을 중지했습니다. 계정과 백업 암호를 다시 설정하세요.", true);
        }
        if (Active != null) Status = Approved ? "동기화 대기" : "첫 동기화 확인 필요";
        if (Settings.Provider == "Google Drive" || Settings.BackupDrive != null ||
            !FolderBackups && (Settings.BackupFolder != null || Settings.PendingCopies.Length > 0))
        {
            if (Settings.Provider == "Google Drive")
                Settings = Settings with { Provider = null, ApprovedTarget = null, LastSync = null, Scope = Settings.Scope & SyncScope.Records };
            Settings = Settings with { BackupDrive = null, Scope = Settings.Scope == SyncScope.None ? SyncScope.Records : Settings.Scope };
            const string message = "백업 저장 방식이 변경되었습니다. 백업 및 복원에서 사본을 저장할 폴더를 선택하세요.";
            try { Log(message, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                Notify(message, true);
            }
        }
        _store.BeforeReplace += Trash.Capture;
        _store.Changed += DataChanged;
        _timer.Tick += Tick;
        _timer.Start();
        try { _ = Trash.List(); }
        catch (Exception) { Notify("휴지통을 열 수 없습니다.", true); }
    }

    private bool Approved => Active is { } p && Settings.ApprovedTarget == p.Identity;
    public void Configure(SyncPreferences next)
    {
        next.Validate();
        if (next.SyncMinutes != Settings.SyncMinutes || next.Automatic != Settings.Automatic)
            _nextSync = DateTimeOffset.Now.AddMinutes(next.SyncMinutes);
        if (next.Provider != Settings.Provider || next.Scope != Settings.Scope)
            next = next with { ApprovedTarget = null, LastSync = null };
        if (string.IsNullOrWhiteSpace(next.Password)) next = next with { Password = null, BackupFolder = null };
        if (next.BackupFolder == null || !SameFolder(next.BackupFolder, Settings.BackupFolder) || next.Password != Settings.Password)
            next = next with { PendingCopies = [] };
        _secrets.Write(PreferencesKey, next);
        Settings = next;
    }

    private static bool SameFolder(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public void SelectBackupFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(Settings.Password))
            throw new InvalidOperationException("백업 비밀번호를 먼저 설정하세요.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("선택한 폴더를 열 수 없습니다.");
        if (SameFolder(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(Backups.Folder))))
            throw new InvalidOperationException("이 PC의 기본 백업 폴더와 다른 폴더를 선택하세요.");
        if (SameFolder(full, Settings.BackupFolder)) return;
        Configure(Settings with { BackupFolder = full, LastBackup = null });
        _nextBackup = default;
        Log("백업 사본 폴더 설정 완료");
    }

    public void SelectProvider(string? name)
    {
        var scope = Settings.Scope & SyncScope.Records;
        Configure(Settings with { Provider = name, Scope = scope == SyncScope.None ? SyncScope.Records : scope,
            ApprovedTarget = null, LastSync = null });
        _needsReview = false;
        Notify(name == null ? "이 PC에 저장" : "지금 동기화에서 전송할 내역을 확인하세요.");
    }

    public void Log(string message, bool attention = false)
    {
        var history = Settings.History.Prepend(new Activity(DateTimeOffset.Now, message)).Take(100).ToArray();
        Configure(Settings with { History = history });
        Notify(message, attention);
    }

    private void Notify(string message, bool attention = false)
    {
        Status = message;
        Attention = attention;
        StateChanged?.Invoke();
    }

    private void DataChanged()
    {
        if (Approved && Settings.Automatic && !_needsReview)
        {
            _nextSync = DateTimeOffset.Now.AddSeconds(10);
            Notify("변경 사항 동기화 대기");
        }
    }

    public async Task RunAsync(string label, Func<Task> work, Window? owner = null)
    {
        if (Busy || _shutdown.IsCancellationRequested) return;
        Busy = true;
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var previous = _store.Data;
        var prior = Status;
        var attention = Attention;
        Notify(label + " 중…");
        try
        {
            await work();
            if (Status == label + " 중…") Notify(prior, attention);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { Notify("작업 취소됨 · 다음 동기화 시 다시 비교합니다."); }
        catch (Exception ex)
        {
            var message = ex switch
            {
                InvalidDataException or InvalidOperationException or IOException => ex.Message,
                UnauthorizedAccessException => "저장 폴더 권한을 확인하세요.",
                OperationCanceledException => "작업을 취소했거나 응답 시간이 초과되었습니다.",
                _ => "연결 상태와 저장 공간을 확인한 후 다시 시도하세요."
            };
            if (_shutdown.IsCancellationRequested) return;
            var summary = label + " 실패";
            if (Settings.PendingCopies.Length > 0) summary += " · 이 PC에 저장됨 · 사본 대기 중";
            try { Log(summary, true); }
            catch (Exception) { Notify(summary, true); }
            if (owner is { IsVisible: true })
                MessageBox.Show(owner, message, summary, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Busy = false;
            _operation.Dispose();
            _operation = null;
            if (!_shutdown.IsCancellationRequested)
            {
                if (!ReferenceEquals(previous, _store.Data)) DataReplaced?.Invoke(previous);
                StateChanged?.Invoke();
            }
        }
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (Busy || _shutdown.IsCancellationRequested) return;
        try { await CheckScheduleAsync(); }
        catch (Exception error)
        {
            // Timer callbacks have no awaiting caller. Stop further automatic work
            // after unexpected dispatcher or file-system failures.
            _timer.Stop();
            System.Diagnostics.Trace.TraceError("DayCarry scheduling failed ({0})", error.GetType().Name);
            Notify("자동 작업 중단 · 저장 폴더와 연결 상태를 확인하세요.", true);
        }
    }

    internal async Task CheckScheduleAsync()
    {
        if (!_idle()) return;
        var now = DateTimeOffset.Now;
        if (Settings.AutoBackup && now >= _nextBackup &&
            (Settings.LastBackup == null || now - Settings.LastBackup.Value >= TimeSpan.FromMinutes(Settings.BackupMinutes)) &&
            _store.LastWrite > (Settings.LastBackup?.UtcDateTime ?? DateTime.UnixEpoch))
        {
            _nextBackup = now.AddMinutes(5);
            await RunAsync("자동 백업", () => BackupAsync("자동"));
        }
        else if (FolderBackups && Settings.PendingCopies.Length > 0 && now >= _nextCopy)
            await RunAsync("폴더에 사본 저장", CopyPendingBackupsAsync);
        else if (Approved && Settings.Automatic && !_needsReview && now >= _nextSync)
            await RunAsync("자동 동기화", () => SyncAsync(null));
    }

    public async Task SyncAsync(Func<MergeResult, IReadOnlyDictionary<string, ConflictChoice>?>? review)
    {
        var provider = Active ?? throw new InvalidOperationException("먼저 동기화 서비스를 선택하세요.");
        _nextSync = DateTimeOffset.Now.AddMinutes(Settings.SyncMinutes);
        var result = await _engine.RunAsync(provider, Settings.Scope, review, () => review != null || _idle(), Token);
        if (result == null) return;
        if (result.Conflicts > 0)
        {
            _needsReview = true;
            Log($"충돌 {result.Conflicts}건 · 변경 내역 확인 필요", true);
            return;
        }
        var now = DateTimeOffset.Now;
        _nextSync = now.AddMinutes(Settings.SyncMinutes);
        _needsReview = false;
        Configure(Settings with { ApprovedTarget = provider.Identity, LastSync = now });
        var message = $"{provider.DisplayName} · 보냄 {result.Sent}건 · 받음 {result.Received}건";
        if (review == null && result.Sent + result.Received == 0) Notify("동기화 완료");
        else Log(message);
    }

    private void SafetyBackup(string kind) => Backups.Create(_store.Data, kind, Settings.Password);

    public async Task BackupAsync(string kind)
    {
        var file = Backups.Create(_store.Data, kind, Settings.Password);
        var queue = Settings.PendingCopies;
        if (FolderBackups) queue = [..queue, Path.GetFileName(file.Path)];
        Configure(Settings with { LastBackup = file.CreatedAt, PendingCopies = queue });
        Log($"{kind} 백업 완료 · 이 PC");
        if (FolderBackups) await CopyPendingBackupsAsync();
        Backups.Prune(Settings.KeepDays);
    }

    public async Task CopyPendingBackupsAsync()
    {
        if (!FolderBackups) return;
        _nextCopy = DateTimeOffset.Now.AddMinutes(5);
        var folder = Settings.BackupFolder!;
        var password = Settings.Password!;
        int skipped = 0;
        foreach (var name in Settings.PendingCopies)
        {
            var token = Token;
            token.ThrowIfCancellationRequested();
            try
            {
                await Task.Run(() => Backups.CopyEncrypted(name, folder, password, token), token);
            }
            catch (Exception error) when (error is InvalidDataException ||
                (error is FileNotFoundException && !File.Exists(Path.Combine(Backups.Folder, name))))
            {
                // Discard only the job. Keep any existing files at both destinations.
                Configure(Settings with { PendingCopies = Settings.PendingCopies.Skip(1).ToArray() });
                skipped++;
                Log("백업 사본을 건너뛰었습니다. 원본 파일과 비밀번호, 같은 이름의 파일을 확인하세요.", true);
                continue;
            }
            Configure(Settings with { PendingCopies = Settings.PendingCopies.Skip(1).ToArray() });
            Log("선택한 폴더에 암호화 사본 저장 완료");
        }
        if (skipped > 0) Notify($"폴더 사본 {skipped}건을 건너뛰었습니다. 활동 기록을 확인하세요.", true);
    }

    public void Restore(PlannerData data, SyncScope scope, RestoreMode mode)
    {
        var updated = BackupRestore.Apply(_store.Data, data, scope, mode);
        SafetyBackup("복원 전");
        // Require review of the new local snapshot before it can overwrite a remote record.
        Configure(Settings with { ApprovedTarget = null });
        _store.Update(_ => updated);
        Log(Active == null ? "백업 복원 완료" : "복원 완료 · 동기화 전 변경 내역을 확인하세요.");
    }

    public void Dispose()
    {
        _timer.Stop();
        _store.BeforeReplace -= Trash.Capture;
        _store.Changed -= DataChanged;
        _shutdown.Cancel();
    }
}

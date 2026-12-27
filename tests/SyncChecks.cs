using System.Windows.Media.Imaging;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class SyncChecks
{
    private static void Capture(Case c, Window window, string name)
    {
        var view = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(c.Folder, name + ".png"));
        encoder.Save(file);
    }

    public static void Window(Case c)
    {
        c.Seed(new PlannerData { Ideas = [new Idea(Guid.NewGuid(), "검수", "한글")] });
        var original = File.ReadAllText(c.StorePath);
        c.Open(900, 700);
        Click(c.Main, "OptionsButton");
        Dialog(c.Main, "SyncWindow", () => Invoke(Named<Button>(c.Main, "SyncButton")), w =>
        {
            c.Check(Reachable(Button(w, "Notion 연결"), w) && !Visible<Button>(w).Any(b => AName(b) == "Google Drive 연결")
                && !Button(w, "지금 동기화").IsEnabled, "New profiles are local only, no test or developer account");
            Capture(c, w, "sync");
            Dialog(w, "ConnectionDialog", () => Invoke(Button(w, "Notion 연결")), login =>
                c.Check(Visible<PasswordBox>(login).All(p => p.Password.Length == 0), "No prefilled Notion token"));
            var scopeButton = Visible<Button>(w).Single(b => b.Content is string text && text.Contains("그룹 선택됨"));
            Dialog(w, "ScopeDialog", () => Invoke(scopeButton), scope =>
            {
                c.Check(!Visible<TextBlock>(scope).Any(text => text.Text.Contains("Google", StringComparison.OrdinalIgnoreCase)) &&
                    Visible<TextBlock>(scope).Any(text => text.Text.Contains("테마와 배치는 백업 및 복원")),
                    "Sync scope points to backup for transferring display settings");
            });
            Click(Button(w, "백업 및 복원"));
            Settle(w);
            c.Check(Reachable(Button(w, "지금 백업"), w), "Manual backup action reachable");
            c.Check(Reachable(Button(w, "비밀번호 설정"), w) && !Button(w, "사본 폴더 선택").IsEnabled &&
                Visible<TextBlock>(w).Any(b => b.Text.Contains("비밀번호 설정 후 폴더를 선택")),
                "Folder picker requires encryption");
            Click(Button(w, "지금 백업"));
            Settle(w);
            var backups = new BackupArchive(Path.GetDirectoryName(c.StorePath)!).List();
            Capture(c, w, "backups");
            c.Check(backups.Any(b => b.Kind == "수동"), "Backup created from the management screen");
            Dialog(w, "ScopeDialog", () => Invoke(Visible<Button>(w).First(b => Equals(b.Content, "복원"))), d =>
            {
                c.Check(Visible<CheckBox>(d).Count() == 6 && Button(d,"복원 내용 확인").IsEnabled,
                    "Selective restore screen includes five groups and select all");
                Click(Button(d, "취소"));
            });
            Click(Button(w, "활동 기록"));
            Settle(w);
            c.Check(Visible<TextBlock>(w).Any(b => b.Text.Contains("수동 백업 완료")), "Activity is recorded");
            Click(Button(w, "휴지통"));
            Settle(w);
            c.Check(!Button(w, "휴지통 비우기").IsEnabled, "New trash is empty");
        });
        c.Close();
        c.Check(original == File.ReadAllText(c.StorePath), "Backup and cancelled restore leave original data byte-identical");
    }

    private sealed class MemoryProvider : ICloudProvider
    {
        public string DisplayName => "Fixture";
        public string Account => Identity;
        public string Identity { get; set; } = "account-1";
        public bool Connected => true;
        public Task<bool> ConnectAsync(Window owner, CancellationToken token) => throw new NotSupportedException();
        public void Disconnect() => throw new NotSupportedException();
        public PlannerData Data { get; set; } = new();
        public int Writes;
        public bool Fail;
        public bool Exists = true;
        public Task<RemoteSnapshot> ReadAsync(SyncScope scope, CancellationToken token) => Task.FromResult(new RemoteSnapshot(Data, "r") { Exists = Exists });
        public Task WriteAsync(RemoteSnapshot original, PlannerData merged, SyncScope scope, CancellationToken token)
        {
            if (Fail) throw new IOException("Simulated loss of network");
            Data = merged;
            Writes++;
            return Task.CompletedTask;
        }
    }

    public static void TwoStores(Case c)
    {
        var shared = new MemoryProvider();
        using var a = new PlannerStore(Path.Combine(c.Folder, "A"));
        using var b = new PlannerStore(Path.Combine(c.Folder, "B"));
        SyncReport? Sync(PlannerStore pc, bool manual = false)
        {
            var engine = new SyncEngine(pc, new SecretStore(pc.DirectoryPath),
                () => new BackupArchive(pc.DirectoryPath).Create(pc.Data,"동기화 전"));
            return engine.RunAsync(shared, SyncScope.Ideas, manual ? _ => new Dictionary<string,ConflictChoice>() : null,
                () => true, CancellationToken.None).GetAwaiter().GetResult();
        }
        var id = Guid.NewGuid();
        a.Update(d => d.Put(new Idea(id,"초안","원본")));
        Sync(a,true);
        Sync(b,true);
        c.Check(b.Data.Ideas.Single().Id == id && b.Data.Ideas.Single().Body == "원본", "Second store receives the original identity");
        a.Update(d => d.Put(d.Ideas.Single() with { Title = "A 수정" }));
        b.Update(d => d.Put(d.Ideas.Single() with { Body = "B 수정" }));
        shared.Fail = true;
        bool failed = false;
        try { Sync(b); } catch (IOException) { failed = true; }
        shared.Fail = false;
        Sync(a);
        Sync(b);
        Sync(a);
        c.Check(failed && a.Data.Ideas.Single() == b.Data.Ideas.Single() &&
            a.Data.Ideas.Single() is { Title:"A 수정", Body:"B 수정" }, "Offline edit merges across independent stores after reconnection");
        var writes = shared.Writes;
        Sync(b);
        Sync(a);
        c.Check(shared.Writes == writes, "Repeated synchronization reaches a stable result");
        a.Update(d => d with { Ideas = [] });
        b.Update(d => d.Put(d.Ideas.Single() with { Body = "삭제 전 편집" }));
        Sync(a);
        c.Check(Sync(b)?.Conflicts == 1 && b.Data.Ideas.Single().Body == "삭제 전 편집" && shared.Data.Ideas.Length == 0,
            "Delete versus edit pauses and keeps the unsent change");
        var backups = new BackupArchive(a.DirectoryPath);
        c.Check(backups.List().Any(x => backups.Read(x.Path).Ideas.Any(i => i.Body == "원본")),
            "A pre-sync backup still contains the previous body");
    }

    public static void Engine(Case c)
    {
        using var store = new PlannerStore(Path.Combine(c.Folder, "data"));
        var keys = new SecretStore(store.DirectoryPath);
        var backups = new BackupArchive(store.DirectoryPath);
        var remote = new MemoryProvider();
        var row = new Idea(Guid.NewGuid(), "A", "B");
        var local = new PlannerData { Ideas = [row], Wishes = [new Wish(Guid.NewGuid(), "비공개", "", false)] };
        store.Update(_ => local);
        var engine = new SyncEngine(store, keys, () => backups.Create(store.Data, "동기화 전"));
        SyncReport? Run(Func<MergeResult, IReadOnlyDictionary<string,ConflictChoice>?>? decide = null) =>
            engine.RunAsync(remote, SyncScope.Ideas, decide, () => true, CancellationToken.None).GetAwaiter().GetResult();
        c.Check(Run(_ => null) == null && remote.Writes == 0 && backups.List().Count == 0, "Cancelled review is read-only");
        Run(_ => new Dictionary<string,ConflictChoice>());
        c.Check(remote.Data.Ideas.Single() == row && remote.Data.Wishes.Length == 0 && backups.List().Count == 1,
            "Only selected group uploaded, with prior safety backup");
        remote.Data = remote.Data with { Ideas = [row with { Body = "cloud" }] };
        store.Update(d => d with { Ideas = [row with { Title = "local" }] });
        Run();
        c.Check(store.Data.Ideas.Single() == (row with { Title = "local", Body = "cloud" }) &&
            remote.Data.Ideas.Single() == store.Data.Ideas.Single(), "Different fields merge both ways");
        remote.Data = remote.Data with { Ideas = [row with { Title = "other", Body = "cloud" }] };
        store.Update(d => d with { Ideas = [d.Ideas[0] with { Title = "me" }] });
        var prior = remote.Writes;
        c.Check(Run()?.Conflicts == 1 && remote.Writes == prior && store.Data.Ideas.Single().Title == "me",
            "Concurrent changes pause automatic sync without overwriting");
        Run(r => r.Changes.Where(x => x.Conflict).ToDictionary(x => x.Key, _ => ConflictChoice.Both));
        c.Check(store.Data.Ideas.Length == 2 && remote.Data.Ideas.Length == 2 &&
            store.Data.Ideas.Select(x => x.Id).Distinct().Count() == 2, "Keep both preserves both versions with unique IDs");
        var e = store.Data.Ideas[0];
        store.Update(d => d.Put(e with { Body = "pending" }));
        remote.Fail = true;
        bool failed = false;
        try { Run(); } catch (IOException) { failed = true; }
        remote.Fail = false;
        Run();
        c.Check(failed && remote.Data.Ideas.Any(i => i.Body == "pending"), "Failed writes leave changes available for retry");
        remote.Data = new();
        remote.Exists = false;
        bool missing = false;
        try { Run(); } catch (InvalidOperationException) { missing = true; }
        c.Check(missing && store.Data.Ideas.Length == 2, "Missing remote file cannot delete all local data");
        Run(_ => new Dictionary<string,ConflictChoice>());
        c.Check(remote.Data.Ideas.Length == 2, "Manual approval can repopulate a missing remote file");
        remote.Identity = "account-2";
        bool blocked = false;
        try { Run(); } catch (InvalidOperationException) { blocked = true; }
        c.Check(blocked, "A different account has no approved baseline");

        using var service = new SyncService(store, () => true);
        service.CheckScheduleAsync().GetAwaiter().GetResult();
        service.CheckScheduleAsync().GetAwaiter().GetResult();
        c.Check(backups.List().Count(b => b.Kind == "자동") == 1 && service.Active == null && !service.FolderBackups,
            "Automatic local backup runs once for changed data with no connected account");
        var copy = store.Data;
        store.Update(d => d with { Ideas = [] });
        c.Check(service.Trash.List().Count == 2, "Deleted records enter local trash");
        service.Trash.Restore(e.Id);
        c.Check(store.Data.Ideas.Single().Id == e.Id && service.Trash.List().Count == 1, "Trash restores one record by identity");
        service.Restore(copy, SyncScope.Ideas, RestoreMode.Overwrite);
        c.Check(service.Trash.List().Count == 0 && store.Data.Ideas.Length == 2 && backups.List().Any(x => x.Kind == "복원 전"),
            "Restore safeguards previous state and clears recovered trash entries");
        service.Configure(service.Settings with { Password = "test-" + Guid.NewGuid() });
        service.BackupAsync("수동").GetAwaiter().GetResult();
        c.Check(backups.List().First(x => x.Kind == "수동").Encrypted &&
            !File.ReadAllText(c.StorePath).Contains(service.Settings.Password!), "Password stays outside planner.json");
    }
}

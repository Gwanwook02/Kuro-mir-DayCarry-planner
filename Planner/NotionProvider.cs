using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Planner;

internal sealed class NotionProvider : ICloudProvider
{
    private const string Key = "notion";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = 64 * 1024 * 1024
    };

    private sealed record Login(Guid Bot, Guid Parent, string Label, string? PrivateToken, NotionGrant? Grant)
    {
        public override string ToString() => nameof(Login);
    }

    private readonly SecretStore _store;
    private readonly NotionOAuth _oauth;
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource _stop = new();
    private Login? _login;

    public NotionProvider(string directory) : this(directory, Http) { }

    internal NotionProvider(string directory, HttpClient client)
    {
        _store = new(directory);
        _oauth = new(directory);
        _client = client;
        try
        {
            var saved = _store.Read<Login>(Key);
            if (saved != null && saved.Bot != Guid.Empty && saved.Parent != Guid.Empty &&
                !string.IsNullOrWhiteSpace(saved.Grant?.AccessToken ?? saved.PrivateToken)) _login = saved;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Leave the original file intact until the user successfully reconnects.
        }
    }

    public string DisplayName => "Notion";
    public bool Connected => _login != null;
    public string Identity => _login is { } login ? $"notion/{login.Bot:N}/{login.Parent:N}" : "";
    public string Account => _login is { } login ? $"{login.Label} · 페이지 {login.Parent.ToString("N")[^8..]}" : "";

    public Task<bool> ConnectAsync(Window owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog = new ConnectionDialog(owner, this, token);
        using var registration = token.Register(() => owner.Dispatcher.InvokeAsync(dialog.Close));
        var ok = dialog.ShowDialog() == true;
        token.ThrowIfCancellationRequested();
        return Task.FromResult(ok);
    }

    public void Disconnect()
    {
        _stop.Cancel();
        _login = null;
        _store.Delete(Key);
    }

    internal static Guid PageId(string url)
    {
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.UserInfo.Length == 0 && new[] { "notion.so", "notion.site", "notion.com" }
                .Any(d => uri.Host == d || uri.Host.EndsWith("." + d, StringComparison.OrdinalIgnoreCase)))
        {
            var slug = uri.AbsolutePath.TrimEnd('/').Split('/')[^1];
            foreach (var length in new[] { 32, 36 })
                if (slug.Length >= length && (slug.Length == length || slug[^(length + 1)] == '-') &&
                    Guid.TryParseExact(slug[^length..], length == 32 ? "N" : "D", out var id) && id != Guid.Empty)
                    return id;
        }
        throw new InvalidDataException("Notion 상위 페이지에서 ‘링크 복사’로 가져온 HTTPS 주소를 입력해 주세요.");
    }

    internal async Task ConnectToPageAsync(string url, string? privateToken, string? broker, CancellationToken token)
    {
        var parent = PageId(url);
        if (broker != null && string.IsNullOrWhiteSpace(broker))
            throw new InvalidDataException("공개 로그인용 연결 서버 주소를 입력하거나 내부 연결 토큰을 선택해 주세요.");
        if (broker == null && string.IsNullOrWhiteSpace(privateToken))
            throw new InvalidDataException("내부 연결 토큰을 입력해 주세요.");
        var grant = broker == null ? null : await _oauth.LoginAsync(broker, token);
        var bearer = grant?.AccessToken ?? privateToken!.Trim();
        var api = new NotionApi(_client, (force, _) => force
            ? throw new NotionError("Notion 인증에 실패했습니다. 토큰 또는 로그인을 확인해 주세요.")
            : Task.FromResult(bearer));
        var me = await api.Get("users/me", token);
        if ((string?)me["type"] != "bot" || !Guid.TryParse((string?)me["id"], out var bot) || bot == Guid.Empty)
            throw NotionApi.InvalidResponse();
        if (grant != null && Guid.TryParse((string?)me["bot"]?["workspace_id"], out var workspace) &&
            (!Guid.TryParse(grant.WorkspaceId, out var requested) || requested != workspace))
            throw new InvalidDataException("로그인한 Notion 워크스페이스가 일치하지 않습니다.");
        var label = (string?)me["bot"]?["workspace_name"] ?? grant?.WorkspaceName ?? (string?)me["name"];
        var login = new Login(bot, parent, string.IsNullOrWhiteSpace(label) ? "Notion" : label,
            grant == null ? bearer : null, grant);
        await new NotionDatabase(api, _store, parent, bot).Read(token);
        token.ThrowIfCancellationRequested();
        _store.Write(Key, login);
        _stop.Cancel();
        _stop = new();
        _login = login;
    }

    public Task<RemoteSnapshot> ReadAsync(SyncScope scope, CancellationToken token) =>
        Run((database, ct) => database.Read(ct), token);

    public Task WriteAsync(RemoteSnapshot original, PlannerData merged, SyncScope scope, CancellationToken token) =>
        Run(async (database, ct) => { await database.Write(original, merged, scope, ct); return true; }, token);

    private async Task<T> Run<T>(Func<NotionDatabase, CancellationToken, Task<T>> operation, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            var login = _login ?? throw new NotionError("먼저 Notion을 연결해 주세요.");
            async Task<string> Access(bool force, CancellationToken ct)
            {
                if (login.Grant is not { } grant)
                {
                    if (force) throw new NotionError("Notion 내부 연결 토큰을 확인하고 다시 연결해 주세요.");
                    return login.PrivateToken!;
                }
                if (force || grant.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
                {
                    grant = await _oauth.RefreshAsync(grant, ct);
                    if (_login != login) throw new OperationCanceledException(ct);
                    login = login with { Grant = grant };
                    _store.Write(Key, login);
                    _login = login;
                }
                return grant.AccessToken;
            }

            var database = new NotionDatabase(new NotionApi(_client, Access), _store, login.Parent, login.Bot);
            return await operation(database, linked.Token);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidCastException or ArgumentOutOfRangeException)
        {
            throw NotionApi.InvalidResponse();
        }
        finally { _gate.Release(); }
    }

    private sealed class ConnectionDialog : PlannerDialog
    {
        public ConnectionDialog(Window owner, NotionProvider provider, CancellationToken token)
            : base(owner, "Notion 연결", 480, 510)
        {
            var saved = provider._login;
            var parent = Ui.Input("상위 페이지 주소", saved == null ? "" : $"https://www.notion.so/{saved.Parent:N}");
            var method = new ComboBox { ItemsSource = new[] { "내부 연결 토큰", "브라우저에서 로그인 (OAuth)" },
                SelectedIndex = saved?.Grant == null ? 0 : 1 };
            var password = new PasswordBox { Padding = new Thickness(9, 6, 9, 6), MinHeight = 32,
                Foreground = Ui.Brush("Ink"), Background = Ui.Brush("Input"), BorderBrush = Ui.Brush("Rule") };
            var broker = Ui.Input("연결 서버 주소", saved?.Grant?.BrokerUrl ??
                Environment.GetEnvironmentVariable("DAYCARRY_NOTION_BROKER") ?? "");
            var secretField = Ui.Field("내부 연결 토큰", password);
            var brokerField = Ui.Field("연결 서버 주소 (HTTPS)", broker);
            var help = Ui.Text("", "MutedText");
            help.TextWrapping = TextWrapping.Wrap;
            help.Margin = new Thickness(0, 0, 0, 12);
            void ShowMethod()
            {
                var oauth = method.SelectedIndex == 1;
                secretField.Visibility = oauth ? Visibility.Collapsed : Visibility.Visible;
                brokerField.Visibility = oauth ? Visibility.Visible : Visibility.Collapsed;
                help.Text = oauth
                    ? "신뢰하는 연결 서버 주소를 입력하세요. 브라우저에서 아래 상위 페이지에 대한 접근을 허용해 주세요. 서버가 없으면 내부 연결 토큰을 사용할 수 있습니다."
                    : "Notion 개발자 포털에서 내부 연결을 만들고 콘텐츠 읽기·삽입·수정을 허용하세요. 상위 페이지의 ••• 메뉴에서 연결을 추가한 뒤 토큰과 페이지 링크를 입력하세요.";
            }
            method.SelectionChanged += (_, _) => ShowMethod();
            ShowMethod();

            var fields = new StackPanel();
            fields.Children.Add(Ui.Field("연결 방법", method));
            fields.Children.Add(help);
            fields.Children.Add(Ui.Field("상위 페이지 주소", parent));
            fields.Children.Add(secretField);
            fields.Children.Add(brokerField);
            var notice = Ui.Text("연결할 때는 읽기만 합니다. 첫 동기화를 확인하면 이 페이지 아래에 DayCarry · 기록이 만들어집니다.", "MutedText");
            notice.TextWrapping = TextWrapping.Wrap;
            fields.Children.Add(notice);
            var status = Ui.Text("");
            status.TextWrapping = TextWrapping.Wrap;
            status.Margin = new Thickness(0, 12, 0, 0);
            var submit = new Button { Content = "연결", Style = Ui.Style("AccentButton"), IsDefault = true };
            var controls = new DockPanel();
            var buttons = Ui.Actions(Ui.Button("취소", Close), submit);
            DockPanel.SetDock(buttons, Dock.Bottom);
            controls.Children.Add(buttons);
            DockPanel.SetDock(status, Dock.Bottom);
            controls.Children.Add(status);
            controls.Children.Add(Ui.Scroll(fields));
            SetContent(controls);
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var ct = cancel.Token;
            Closed += (_, _) => { cancel.Cancel(); cancel.Dispose(); password.Clear(); };
            submit.Click += async (_, _) =>
            {
                fields.IsEnabled = submit.IsEnabled = false;
                bool oauth = method.SelectedIndex == 1;
                status.Text = oauth ? "브라우저에서 연결을 승인해 주세요." : "페이지 접근 권한을 확인하고 있습니다.";
                try
                {
                    await provider.ConnectToPageAsync(parent.Text, oauth ? null : password.Password, oauth ? broker.Text : null, ct);
                    if (!ct.IsCancellationRequested) DialogResult = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception e)
                {
                    status.Text = e is InvalidDataException or NotionError or TimeoutException or InvalidOperationException
                        ? e.Message : "연결 정보를 확인하거나 저장할 수 없습니다. 페이지와 권한을 확인해 주세요.";
                }
                finally { fields.IsEnabled = submit.IsEnabled = true; }
            };
        }
    }
}

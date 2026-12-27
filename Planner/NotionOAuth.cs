using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Planner;

internal sealed record NotionGrant(string BrokerUrl, string AccessToken, string RefreshToken,
    DateTimeOffset ExpiresAt, string WorkspaceId, string WorkspaceName)
{
    public override string ToString() => nameof(NotionGrant);
}

internal sealed class NotionOAuth(string directory)
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64 * 1024
    };

    private sealed record LoginStart(string ClientId, string State)
    {
        public override string ToString() => nameof(LoginStart);
    }
    private sealed record Tokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt,
        string WorkspaceId, string? WorkspaceName)
    {
        public override string ToString() => nameof(Tokens);
    }

    public async Task<NotionGrant> LoginAsync(string brokerUrl, CancellationToken token)
    {
        _ = directory; // 연결 정보의 저장과 암호화는 NotionProvider가 담당한다.
        var broker = BrokerOrigin(brokerUrl);
        using var login = CancellationTokenSource.CreateLinkedTokenSource(token);
        login.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            var verifier = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var challenge = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var start = await PostAsync<LoginStart>(broker + "/oauth/start", new { challenge }, login.Token);
            if (start is null || string.IsNullOrWhiteSpace(start.ClientId) || start.ClientId.Length > 256 ||
                start.State is not { Length: 64 } || !start.State.All(char.IsAsciiHexDigit))
                throw InvalidReply();

            // 서버가 반환한 URL을 실행하지 않고 승인 주소와 콜백을 직접 구성한다.
            var url = "https://api.notion.com/v1/oauth/authorize?owner=user&response_type=code"
                + "&client_id=" + Uri.EscapeDataString(start.ClientId)
                + "&redirect_uri=" + Uri.EscapeDataString(broker + "/oauth/callback")
                + "&state=" + start.State;
            login.Token.ThrowIfCancellationRequested();
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException("기본 브라우저를 열 수 없습니다. 브라우저 설정을 확인해 주세요.");
            }

            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), login.Token);
                var reply = await PostAsync<Tokens>(broker + "/oauth/poll",
                    new { start.State, verifier }, login.Token);
                if (reply is not null) return Grant(broker, reply);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Notion 연결 시간이 초과되었습니다. 다시 연결해 주세요.");
        }
    }

    public async Task<NotionGrant> RefreshAsync(NotionGrant grant, CancellationToken token)
    {
        var broker = BrokerOrigin(grant.BrokerUrl);
        if (string.IsNullOrWhiteSpace(grant.RefreshToken))
            throw new InvalidOperationException("Notion 연결을 갱신할 수 없습니다. 다시 연결해 주세요.");

        var reply = await PostAsync<Tokens>(broker + "/oauth/refresh", new { grant.RefreshToken }, token);
        if (reply is null || !string.Equals(reply.WorkspaceId, grant.WorkspaceId, StringComparison.OrdinalIgnoreCase))
            throw InvalidReply();
        return Grant(broker, reply, grant.WorkspaceName);
    }

    private static NotionGrant Grant(string broker, Tokens reply, string previousName = "")
    {
        if (string.IsNullOrWhiteSpace(reply.AccessToken) || string.IsNullOrWhiteSpace(reply.WorkspaceId)
            || reply.ExpiresAt == default)
            throw InvalidReply();
        return new(broker, reply.AccessToken, reply.RefreshToken ?? "", reply.ExpiresAt, reply.WorkspaceId,
            string.IsNullOrWhiteSpace(reply.WorkspaceName) ? previousName : reply.WorkspaceName);
    }

    private static string BrokerOrigin(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString()
            || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || !(uri.Scheme == "https" || uri.Scheme == "http" && uri.Host is "localhost" or "127.0.0.1" or "[::1]"))
            throw new InvalidOperationException("Notion 연결 서버의 HTTPS 주소를 입력해 주세요. 경로와 쿼리는 제외해 주세요.");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static async Task<T?> PostAsync<T>(string url, object body, CancellationToken token) where T : class
    {
        try
        {
            using var response = await Http.PostAsJsonAsync(url, body, token);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => await response.Content.ReadFromJsonAsync<T>(token) ?? throw InvalidReply(),
                HttpStatusCode.Accepted => null,
                HttpStatusCode.Forbidden => throw new InvalidOperationException("Notion 연결 승인이 취소되었습니다."),
                HttpStatusCode.Unauthorized or HttpStatusCode.Gone =>
                    throw new InvalidOperationException("Notion 연결이 만료되었습니다. 다시 연결해 주세요."),
                HttpStatusCode.TooManyRequests =>
                    throw new InvalidOperationException("Notion 연결 요청이 많습니다. 잠시 후 다시 시도해 주세요."),
                _ => throw new InvalidOperationException("Notion 연결에 실패했습니다. 연결 서버 설정을 확인해 주세요.")
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Notion 연결 서버의 응답이 지연되고 있습니다. 잠시 후 다시 시도해 주세요.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("Notion 연결 서버에 접속할 수 없습니다. 주소와 네트워크를 확인해 주세요.");
        }
        catch (JsonException)
        {
            throw InvalidReply();
        }
    }

    private static InvalidOperationException InvalidReply() => new("Notion 연결 서버의 응답이 올바르지 않습니다.");
}

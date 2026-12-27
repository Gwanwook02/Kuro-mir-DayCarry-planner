using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.RateLimiting;

var clientId = Environment.GetEnvironmentVariable("NOTION_CLIENT_ID")?.Trim();
var clientSecret = Environment.GetEnvironmentVariable("NOTION_CLIENT_SECRET")?.Trim();
if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
{
    Console.Error.WriteLine("서버 환경 변수 NOTION_CLIENT_ID 및 NOTION_CLIENT_SECRET을 설정하세요.");
    return 2;
}
if (!Uri.TryCreate(Environment.GetEnvironmentVariable("NOTION_BROKER_URL")?.Trim(), UriKind.Absolute, out var origin)
    || !origin.IsWellFormedOriginalString() || origin.UserInfo.Length != 0 || origin.AbsolutePath != "/"
    || origin.Query.Length != 0 || origin.Fragment.Length != 0
    || !(origin.Scheme == "https" || origin.Scheme == "http" && origin.Host is "localhost" or "127.0.0.1" or "[::1]"))
{
    Console.Error.WriteLine("NOTION_BROKER_URL에 경로 없는 HTTPS 주소를 지정하세요.");
    return 2;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
// ASP.NET Core의 기본 요청 로그에는 콜백 쿼리 문자열이 들어갈 수 있다.
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 16 * 1024);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("poll", limit =>
    {
        limit.PermitLimit = 512;
        limit.Window = TimeSpan.FromSeconds(1);
    });
    options.AddFixedWindowLimiter("exchange", limit =>
    {
        limit.PermitLimit = 60;
        limit.Window = TimeSpan.FromMinutes(1);
    });
});

using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
{
    Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 64 * 1024
};
var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", credentials);
http.DefaultRequestHeaders.Add("Notion-Version", "2026-03-11");
var publicHost = HostString.FromUriComponent(origin.Authority);
var notion = new NotionTokens(http, new Uri(origin, "/oauth/callback").AbsoluteUri);
var logins = new PendingLogins(TimeProvider.System);
using var cleanup = new Timer(_ => logins.RemoveExpired(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

var app = builder.Build();
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.CacheControl = "no-store";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Content-Security-Policy"] = "default-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    var request = context.Request;
    var local = context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
    var secure = request.IsHttps || (local && request.Headers["X-Forwarded-Proto"] == "https");
    if (request.Host != publicHost || (origin.Scheme == "https" ? !secure : !local))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    await next(context);
});
app.UseRateLimiter();

app.MapPost("/oauth/start", (StartRequest input) =>
{
    if (!PendingLogins.IsKey(input.Challenge)) return Results.BadRequest();
    var state = logins.Start(input.Challenge);
    return state is null ? Results.StatusCode(429) : Results.Json(new { clientId, state });
}).RequireRateLimiting("exchange");

app.MapGet("/oauth/callback", (HttpRequest request) =>
{
    var query = request.Query;
    var state = query["state"].ToString();
    var denied = query.ContainsKey("error");
    var code = query["code"].ToString();
    if (query["state"].Count != 1 || !PendingLogins.IsKey(state)
        || (denied && (query.ContainsKey("code") || query["error"].Count != 1 || string.IsNullOrWhiteSpace(query["error"])))
        || (!denied && (query["code"].Count != 1 || string.IsNullOrWhiteSpace(code)))
        || !logins.Callback(state, denied ? null : code, out var confirmation))
        return Expired();
    if (denied) return Results.Text("Notion 연결을 취소했습니다. 창을 닫아 주세요.");

    // 전달받은 승인 링크만으로 다른 기기에 권한이 넘어가지 않도록 브라우저에서 한 번 더 확인한다.
    return Results.Content($"""
        <!doctype html>
        <html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>일정관리 · Notion 연결</title>
        <h1>이 컴퓨터의 일정관리 앱에서 직접 연결을 시작하셨나요?</h1>
        <p>승인하면 연결을 요청한 앱에서 선택한 Notion 페이지를 사용할 수 있습니다.</p>
        <p>다른 사람이 보낸 링크를 열었다면 취소하세요.</p>
        <form method="post" action="/oauth/confirm">
          <input type="hidden" name="state" value="{state}">
          <input type="hidden" name="confirmation" value="{confirmation}">
          <button name="decision" value="cancel">취소</button>
          <button name="decision" value="allow">직접 요청했습니다. 연결합니다</button>
        </form></html>
        """, "text/html; charset=utf-8");
});

app.MapPost("/oauth/confirm", async (HttpRequest request) =>
{
    if (!string.Equals(request.ContentType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest();
    var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
    if (form["state"].Count != 1 || form["confirmation"].Count != 1 ||
        form["decision"].Count != 1 || form["decision"].ToString() is not ("allow" or "cancel"))
        return Results.BadRequest();
    var allow = form["decision"] == "allow";
    if (!logins.Confirm(form["state"].ToString(), form["confirmation"].ToString(), allow))
        return Expired();
    return Results.Text(allow ? "승인했습니다. 창을 닫고 일정관리 앱에서 연결 결과를 확인하세요."
        : "Notion 연결을 취소했습니다. 창을 닫아 주세요.");
});

app.MapPost("/oauth/poll", async (PollRequest input, CancellationToken token) =>
{
    if (!PendingLogins.IsKey(input.State) || !PendingLogins.IsKey(input.Verifier)) return Results.BadRequest();
    var status = logins.Claim(input.State, input.Verifier, out var code);
    if (code is null) return Results.StatusCode(status);
    return await notion.ExchangeAsync(code, token);
}).RequireRateLimiting("poll");

app.MapPost("/oauth/refresh", (RefreshRequest input, CancellationToken token) =>
{
    if (string.IsNullOrWhiteSpace(input.RefreshToken)) return Task.FromResult(Results.BadRequest());
    return notion.RefreshAsync(input.RefreshToken, token);
}).RequireRateLimiting("exchange");

try { app.Run(); }
catch (Exception error)
{
    Console.Error.WriteLine($"연결 서버 실행 실패 ({error.GetType().Name}). HTTPS 인증서와 서버 포트를 확인하세요.");
    return 1;
}
return 0;

static IResult Expired() => Results.Text("유효하지 않거나 만료된 요청입니다. 일정관리 앱에서 다시 연결해 주세요.", statusCode: 410);

internal sealed record StartRequest(string Challenge)
{
    public override string ToString() => nameof(StartRequest);
}
internal sealed record PollRequest(string State, string Verifier)
{
    public override string ToString() => nameof(PollRequest);
}
internal sealed record RefreshRequest(string RefreshToken)
{
    public override string ToString() => nameof(RefreshRequest);
}

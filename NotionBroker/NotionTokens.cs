using System.Net;
using System.Text.Json;

internal sealed class NotionTokens(HttpClient http, string redirectUri)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private sealed class TokenResponse
    {
        public string? AccessToken { get; init; }
        public string? RefreshToken { get; init; }
        public long? ExpiresIn { get; init; }
        public string? WorkspaceId { get; init; }
        public string? WorkspaceName { get; init; }
    }

    public Task<IResult> ExchangeAsync(string code, CancellationToken token) =>
        RequestAsync(new { grant_type = "authorization_code", code, redirect_uri = redirectUri }, token);

    public Task<IResult> RefreshAsync(string refreshToken, CancellationToken token) =>
        RequestAsync(new { grant_type = "refresh_token", refresh_token = refreshToken }, token);

    private async Task<IResult> RequestAsync(object body, CancellationToken token)
    {
        var failed = Results.StatusCode(StatusCodes.Status502BadGateway);
        try
        {
            using var response = await http.PostAsJsonAsync("https://api.notion.com/v1/oauth/token", body, token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            if (response.StatusCode == HttpStatusCode.BadRequest) return Results.Unauthorized();
            if (response.StatusCode != HttpStatusCode.OK) return failed;

            var result = await response.Content.ReadFromJsonAsync<TokenResponse>(Json, token);
            if (string.IsNullOrWhiteSpace(result?.AccessToken) || string.IsNullOrWhiteSpace(result.WorkspaceId))
                return failed;

            // Notion의 일반 OAuth 응답에는 만료 시간이 없을 수 있다.
            var expiresAt = DateTimeOffset.MaxValue;
            if (result.ExpiresIn is long seconds)
            {
                var now = DateTimeOffset.UtcNow;
                if (seconds <= 0 || seconds >= (DateTimeOffset.MaxValue - now).TotalSeconds) return failed;
                expiresAt = now.AddSeconds(seconds);
            }

            // 사용자 정보, 원본 응답 및 인증 오류 본문은 전달하지 않는다.
            return Results.Json(new
            {
                result.AccessToken, result.RefreshToken, expiresAt, result.WorkspaceId, result.WorkspaceName
            });
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
        {
            return failed;
        }
    }
}

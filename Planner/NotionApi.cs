using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planner;

internal sealed class NotionApi(HttpClient client, Func<bool, CancellationToken, Task<string>> accessToken)
{
    private static readonly JsonSerializerOptions Wire = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private long _nextQuery;

    public static byte[] Encode(object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, Wire);
        if (bytes.Length > 480_000)
            throw new InvalidDataException("한 행의 내용이 Notion 요청 한도를 넘습니다. 긴 글을 여러 기록으로 나눠 주세요.");
        return bytes;
    }

    public Task<JsonNode> Get(string path, CancellationToken token) =>
        Send(HttpMethod.Get, path, null, true, token);

    public Task<JsonNode> Create(string path, object body, CancellationToken token) =>
        Send(HttpMethod.Post, path, Encode(body), false, token);

    public Task<JsonNode> Update(Guid id, object body, CancellationToken token) =>
        Send(HttpMethod.Patch, $"pages/{id:D}", Encode(body), false, token);

    public async Task<List<JsonNode>> List(string path, bool query, CancellationToken token)
    {
        var items = new List<JsonNode>();
        var cursors = new HashSet<string>();
        string? cursor = null;
        while (true)
        {
            JsonNode response;
            if (query)
            {
                var body = new JsonObject { ["page_size"] = 100 };
                if (cursor != null) body["start_cursor"] = cursor;
                response = await Send(HttpMethod.Post, path, Encode(body), true, token);
            }
            else
            {
                var suffix = cursor == null ? "" : "&start_cursor=" + Uri.EscapeDataString(cursor);
                response = await Get(path + "?page_size=100" + suffix, token);
            }

            if (response["request_status"]?["type"]?.GetValue<string>() == "incomplete" ||
                response["request_status"]?["incomplete_reason"] != null)
                throw new InvalidDataException("Notion 조회 한도를 넘어 일부 행을 읽지 못했습니다. 동기화를 중단합니다.");
            if (response["results"] is not JsonArray results) throw InvalidResponse();
            foreach (var item in results) items.Add(item ?? throw InvalidResponse());
            if (!(response["has_more"]?.GetValue<bool>() ?? throw InvalidResponse()))
                return items;
            cursor = response["next_cursor"]?.GetValue<string>();
            if (results.Count == 0 || string.IsNullOrEmpty(cursor) || !cursors.Add(cursor)) throw InvalidResponse();
        }
    }

    private async Task<JsonNode> Send(HttpMethod method, string path, byte[]? payload, bool read, CancellationToken token)
    {
        bool refreshed = false, force = false;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var bearer = await accessToken(force, token);
            force = false;
            if (string.IsNullOrWhiteSpace(bearer) || bearer.Any(c => c <= ' ' || c >= 127))
                throw Failure(401);
            using var request = new HttpRequestMessage(method, "https://api.notion.com/v1/" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("Notion-Version", "2026-03-11");
            if (payload != null)
            {
                request.Content = new ByteArrayContent(payload);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }

            if (read && method == HttpMethod.Post)
            {
                var wait = _nextQuery - Environment.TickCount64;
                if (wait > 0) await Task.Delay((int)wait, token);
                _nextQuery = Environment.TickCount64 + 350;
            }
            try
            {
                using var response = await client.SendAsync(request, token);
                if (response.IsSuccessStatusCode)
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync(token);
                    return JsonNode.Parse(bytes) ?? throw InvalidResponse();
                }

                int code = (int)response.StatusCode;
                if (code == 401 && !refreshed)
                {
                    force = refreshed = true;
                    continue;
                }
                // A timeout or 5xx may follow a committed create. Re-read on the next sync.
                if (attempt >= 3 || !(code is 429 or 529 || read && code is 408 or 500 or 502 or 503 or 504))
                    throw Failure(code);
                var delay = response.Headers.RetryAfter?.Delta ?? Backoff(attempt);
                if (delay > TimeSpan.FromMinutes(2)) throw Failure(code);
                await Task.Delay(delay, token);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException && e is not NotionError)
            {
                token.ThrowIfCancellationRequested();
                if (!read || attempt >= 3) throw Failure(0);
                await Task.Delay(Backoff(attempt), token);
            }
            catch (JsonException) { throw InvalidResponse(); }
        }
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromMilliseconds((700 << attempt) + Random.Shared.Next(250));

    public static InvalidDataException InvalidResponse() => new("Notion 응답이 불완전합니다. 연결과 DayCarry 열 구성을 확인해 주세요.");

    private static NotionError Failure(int code) => new(code switch
    {
        400 or 413 => "Notion에서 요청을 거절했습니다. 열의 형식과 글 길이를 확인해 주세요.",
        401 => "Notion 인증이 만료되었거나 토큰이 올바르지 않습니다. 다시 연결해 주세요.",
        403 => "Notion 콘텐츠 읽기·삽입·수정 권한과 워크스페이스 한도를 확인해 주세요.",
        404 => "Notion 페이지를 찾을 수 없습니다. 상위 페이지 주소, 연결 권한과 휴지통을 확인해 주세요.",
        409 => "Notion에서 동시 변경이 감지되었습니다. 다시 동기화해 주세요.",
        429 or 529 => "Notion 요청이 많습니다. 잠시 후 다시 동기화해 주세요.",
        _ => "Notion 요청 결과를 확인하지 못했습니다. 네트워크를 확인하고 다시 동기화해 주세요."
    });
}

internal sealed class NotionError(string message) : IOException(message);

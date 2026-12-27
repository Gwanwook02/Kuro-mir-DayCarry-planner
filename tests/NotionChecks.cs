using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using Planner;

namespace PlannerQa;

internal static class NotionChecks
{
    public static void Run(Case c) => Task.Run(() => Exercise(c)).GetAwaiter().GetResult();

    private static async Task Exercise(Case c)
    {
        var dir = Path.Combine(c.Folder, "notion-" + Guid.NewGuid().ToString("N"));
        var fake = new NotionHandler();
        using var http = new HttpClient(fake);
        var provider = new NotionProvider(dir, http);
        var ct = CancellationToken.None;
        var url = $"https://www.notion.so/team/page-{fake.Parent:N}?pvs=4";
        await provider.ConnectToPageAsync(url, Guid.NewGuid().ToString("N"), null, ct);
        var first = await provider.ReadAsync(SyncScope.All, ct);
        fake.InterruptRead = true;
        var recovered = await provider.ReadAsync(SyncScope.All, ct);
        c.Check(recovered.Revision == first.Revision && provider.Connected, "Notion read recovers after a lost connection");
        c.Check(provider.Connected && fake.Writes == 0 && first.Data.Ideas.Length == 0,
            "Connect and initial read never write to Notion");
        var day = new DateOnly(2026, 2, 3);
        var task = new Subtask(Guid.NewGuid(), "확인", false);
        var item = new ScheduleItem(Guid.NewGuid(), "첫 일정", day, day.AddDays(2), day, DateTimeOffset.UtcNow,
            true, null, [task]) { TitleColor = "#336699", SubtasksExpanded = true };
        var file = new WritingFile(Guid.NewGuid(), "폴더", true, true);
        var idea = new Idea(Guid.NewGuid(), "생각", "글");
        var body = new string('가', 1999) + "📝\n" + new string('나', 2500);
        var data = new PlannerData
        {
            Schedule = [item], Ideas = [idea], Files = [file],
            Journal = [new JournalEntry(Guid.NewGuid(), day, "기록", body, "작업", ["태그", "기술"]) { FileId = file.Id }],
            Wishes = [new Wish(Guid.NewGuid(), "목표", "내용", true, idea.Id)],
            Orders = new() { ["priority"] = [item.Id] }, DayColors = new() { [day] = "#112233" },
            RecentColor = "#336699", Theme = new ThemeSettings()
        };
        const SyncScope all = SyncScope.All;
        await provider.WriteAsync(first, data, all, ct);
        var saved = await new NotionProvider(dir, http).ReadAsync(SyncScope.Ideas, ct);
        string Json(PlannerData d) => JsonSerializer.Serialize(d, CloudJson.Options);
        c.Check(Json(saved.Data) == Json(data with { Theme = null }), "All records, IDs, colors, long Korean text and order round-trip without settings");
        var count = fake.Writes;
        await provider.WriteAsync(saved, data, all, ct);
        c.Check(fake.Writes == count, "Repeat write is a no-op");

        var props = fake.Rows.Single(p => p["properties"]!["종류"]!["rich_text"]![0]!["text"]!["content"]!.GetValue<string>() == "일정")["properties"]!;
        props["제목"]!["title"]![0]!["text"]!["content"] = "수정";
        props["완료"]!["checkbox"] = true;
        props["세부 작업"]!["rich_text"]![0]!["text"]!["content"] = "[x] 수정된 작업\n[ ] 추가";
        async Task<bool> Refused(Func<Task> action)
        {
            try { await action(); return false; }
            catch (Exception e) when (e is InvalidDataException or IOException) { return true; }
        }
        c.Check(await Refused(() => provider.WriteAsync(saved, data, all, ct)) && fake.Writes == count,
            "Concurrent edits invalidate the revision even with unchanged edit times");
        var edited = await provider.ReadAsync(SyncScope.Schedule, ct);
        var changed = edited.Data.Schedule.Single();
        c.Check(changed.Title == "수정" && changed.CompletedOn != null && changed.Subtasks.Length == 2 &&
            changed.Subtasks[0] == (task with { Title = "수정된 작업", IsDone = true }), "Notion edits preserve step identity");
        await provider.WriteAsync(edited, new PlannerData(), SyncScope.Ideas, ct);
        var partial = await provider.ReadAsync(all, ct);
        c.Check(partial.Data.Ideas.Length == 0 && partial.Data.Schedule.Single().Title == "수정" &&
            partial.Data.Journal.Single().Body == body && partial.Data.Wishes.Single().SourceIdeaId == idea.Id,
            "Soft delete preserves excluded records and references");

        fake.LoseCreateReply = true;
        var extra = partial.Data with { Ideas = [new Idea(Guid.NewGuid(), "추가", "본문")] };
        c.Check(await Refused(() => provider.WriteAsync(partial, extra, SyncScope.Ideas, ct)) &&
            fake.Rows.Count == 7, "An ambiguous POST is never replayed");
        var retry = await provider.ReadAsync(all, ct);
        await provider.WriteAsync(retry, extra, SyncScope.Ideas, ct);
        c.Check(fake.Rows.Count == 7 && retry.Data.Ideas.Single().Id == extra.Ideas[0].Id, "Retry discovers committed create");
        fake.Incomplete = true;
        c.Check(await Refused(() => provider.ReadAsync(all, ct)), "Reject truncated query");
        fake.Incomplete = false;
        fake.Rows.RemoveAt(0);
        c.Check(await Refused(() => provider.ReadAsync(all, ct)), "Missing managed page cannot imply deletion");
        provider.Disconnect();
        c.Check(!new NotionProvider(dir, http).Connected, "Disconnect clears account");
        new SecretStore(dir).Write("notion", "invalid login payload");
        c.Check(!new NotionProvider(dir, http).Connected, "Corrupt login does not prevent startup");
    }

    private sealed class NotionHandler : HttpMessageHandler
    {
        public readonly Guid Parent = Guid.NewGuid();
        private readonly Guid _source = Guid.NewGuid(), _database = Guid.NewGuid();
        private JsonNode? _schema, _description;
        public readonly List<JsonNode> Rows = [];
        public int Writes;
        public bool Incomplete, LoseCreateReply;

        public bool InterruptRead;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (InterruptRead) { InterruptRead = false; throw new HttpRequestException("Fixture offline"); }
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath["/v1/".Length..];
            var input = request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(token));
            HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
            if (path == "users/me") return Reply(new { type = "bot", id = Guid.NewGuid(), name = "Offline" });
            if (path == $"pages/{Parent}") return Reply(new { id = Parent });
            if (path == $"blocks/{Parent}/children")
                return Reply(new { has_more = false, results = _schema == null ? Array.Empty<object>() :
                    [new { id = _database, type = "child_database", child_database = new { title = "DayCarry · 기록" } }] });
            if (path == "databases" || path == $"databases/{_database}")
            {
                if (path == "databases")
                {
                    Writes++;
                    _schema = JsonSerializer.SerializeToNode(input!["initial_data_source"]!["properties"]!.AsObject()
                        .ToDictionary(p => p.Key, p => new { type = p.Value!.AsObject().Single().Key }));
                    _description = input["description"];
                }
                return Reply(new { id = _database, parent = new { page_id = Parent }, description = _description,
                    data_sources = new[] { new { id = _source } } });
            }
            if (path == $"data_sources/{_source}")
                return Reply(new { id = _source, parent = new { database_id = _database }, properties = _schema });
            if (path == $"data_sources/{_source}/query")
            {
                var more = Rows.Count > 3 && input!["start_cursor"] == null;
                return Reply(new { results = more ? Rows.Take(3) : Rows.Skip(input!["start_cursor"] == null ? 0 : 3),
                    has_more = more, next_cursor = more ? "next" : null,
                    request_status = new { type = Incomplete ? "incomplete" : "complete" } });
            }
            if (path == "pages")
            {
                Writes++;
                var props = input!["properties"]!.AsObject();
                foreach (var key in new[] { "날짜", "마감일", "완료일" })
                    if (!props.ContainsKey(key)) props[key] = new JsonObject { ["date"] = null };
                var stamp = DateTimeOffset.UtcNow;
                var row = JsonSerializer.SerializeToNode(new { id = Guid.NewGuid(), @object = "page",
                    created_time = stamp, last_edited_time = stamp, parent = input["parent"], properties = props })!;
                Rows.Add(row);
                if (LoseCreateReply) { LoseCreateReply = false; return new(HttpStatusCode.ServiceUnavailable); }
                return Reply(row);
            }
            var current = Rows.Single(row => path == "pages/" + (string?)row["id"]);
            if (request.Method == HttpMethod.Patch)
            {
                Writes++;
                foreach (var (key, value) in input!["properties"]!.AsObject())
                    current["properties"]![key] = value!.DeepClone();
            }
            return Reply(current);
        }
    }
}

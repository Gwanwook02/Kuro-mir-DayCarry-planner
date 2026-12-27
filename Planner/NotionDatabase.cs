using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Planner.NotionApi;

namespace Planner;

internal sealed class NotionDatabase(NotionApi api, SecretStore secrets, Guid parent, Guid bot)
{
    private const string Name = "DayCarry · 기록";
    private string Marker => $"DayCarry/1/{parent:N}";
    private string IndexKey => "notion-pages/" + parent.ToString("N");

    private sealed record Target(Guid Database, Guid Source);
    private sealed record KnownPage(Guid Page, string Kind);
    private sealed record PageIndex(Target Target, Dictionary<Guid, KnownPage> Pages);
    private sealed record State(Target? Target, Dictionary<Guid, NotionPage> Pages, RemoteSnapshot Snapshot);

    private static readonly Dictionary<string, string> Columns = new()
    {
        ["제목"] = "title", ["종류"] = "rich_text", ["날짜"] = "date", ["마감일"] = "date",
        ["완료"] = "checkbox", ["완료일"] = "date", ["우선"] = "checkbox", ["세부 작업"] = "rich_text",
        ["본문"] = "rich_text", ["프로젝트"] = "rich_text", ["태그"] = "rich_text",
        ["앱에 추가"] = "checkbox", ["삭제"] = "checkbox", ["DayCarry JSON"] = "rich_text"
    };

    private static string Query(Guid source) => $"data_sources/{source:D}/query?" +
        string.Join("&", Columns.Keys.Select(k => "filter_properties=" + Uri.EscapeDataString(k)));

    private static InvalidDataException Missing() =>
        new("기존 DayCarry 데이터베이스 또는 행이 보이지 않습니다. 휴지통에서 복원하고 위치와 공유 권한을 확인해 주세요.");

    private static InvalidDataException Conflict() =>
        new("확인 중 Notion 기록이 변경되었습니다. 다른 기기의 편집을 마친 후 다시 동기화해 주세요.");

    private static Guid Id(JsonNode? node)
    {
        if (Guid.TryParse((string?)node, out var id) && id != Guid.Empty) return id;
        throw InvalidResponse();
    }

    private static void CheckActive(JsonNode node)
    {
        if (node["in_trash"]?.GetValue<bool>() == true || node["archived"]?.GetValue<bool>() == true ||
            node["is_archived"]?.GetValue<bool>() == true) throw Missing();
    }

    private async Task<Target?> Find(CancellationToken token)
    {
        var page = await api.Get($"pages/{parent:D}", token);
        CheckActive(page);
        if (Id(page["id"]) != parent) throw Missing();
        var blocks = await api.List($"blocks/{parent:D}/children", false, token);
        var matches = blocks.Where(b => (string?)b["type"] == "child_database" &&
            (string?)b["child_database"]?["title"] == Name).ToList();
        if (matches.Count == 0) return null;
        if (matches.Count > 1) throw new InvalidDataException("같은 이름의 DayCarry 데이터베이스가 여러 개입니다. 중복을 확인해 주세요.");
        var id = Id(matches[0]["id"]);
        var db = await api.Get($"databases/{id:D}", token);
        CheckActive(db);
        if (Id(db["id"]) != id || Id(db["parent"]?["page_id"]) != parent ||
            Plain(db["description"]) != Marker || db["data_sources"] is not JsonArray { Count: 1 } sources)
            throw new InvalidDataException("DayCarry 전용 데이터베이스인지 확인할 수 없습니다. 설명, 위치와 데이터 소스를 확인해 주세요.");
        var source = Id(sources[0]?["id"]);
        var schema = await api.Get($"data_sources/{source:D}", token);
        CheckActive(schema);
        if (Id(schema["id"]) != source || Id(schema["parent"]?["database_id"]) != id ||
            Columns.Any(c => (string?)schema["properties"]?[c.Key]?["type"] != c.Value))
            throw new InvalidDataException("DayCarry 열 이름이나 유형이 달라졌습니다. 원래 열 구성을 복원해 주세요.");
        return new(id, source);
    }

    private async Task<Target> Create(CancellationToken token)
    {
        var db = await api.Create("databases", new
        {
            parent = new { type = "page_id", page_id = parent },
            title = Rich(Name), description = Rich(Marker),
            initial_data_source = new
            {
                properties = Columns.ToDictionary(c => c.Key, c => new Dictionary<string, object> { [c.Value] = new { } })
            }
        }, token);
        var target = new Target(Id(db["id"]), Id(db["data_sources"]?[0]?["id"]));
        secrets.Write(IndexKey, new PageIndex(target, []));
        if (await Find(token) != target) throw Conflict();
        return target;
    }

    public async Task<RemoteSnapshot> Read(CancellationToken token) => (await Load(token)).Snapshot;

    private async Task<State> Load(CancellationToken token)
    {
        var previous = secrets.Read<PageIndex>(IndexKey);
        var target = await Find(token);
        if (previous != null && previous.Target != target) throw Missing();

        var pages = new Dictionary<Guid, NotionPage>();
        if (target != null)
        {
            foreach (var node in await api.List(Query(target.Source), true, token))
            {
                var row = Parse(node, target);
                if (row != null && !pages.TryAdd(row.Meta.Id, row))
                    throw new InvalidDataException("DayCarry ID가 중복되었습니다. Notion에서 복제된 행이 있는지 확인해 주세요.");
            }
        }
        // Keep this non-secret index across disconnects. Losing access must never look like a deletion.
        var known = pages.ToDictionary(p => p.Key, p => new KnownPage(p.Value.PageId, p.Value.Meta.Kind));
        if (previous != null && previous.Pages.Any(p => known.GetValueOrDefault(p.Key) != p.Value)) throw Missing();
        var data = NotionMeta.Import(pages.Values);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            bot, parent, target, rows = pages.Values.OrderBy(p => p.PageId).Select(p => new { p.PageId, p.Edited, p.Fields })
        });
        if (target != null && (previous == null || previous.Pages.Count != known.Count))
            secrets.Write(IndexKey, new PageIndex(target, known));
        return new(target, pages, new(data, Convert.ToHexString(SHA256.HashData(bytes))));
    }

    public async Task Write(RemoteSnapshot original, PlannerData merged, SyncScope scope, CancellationToken token)
    {
        scope &= SyncScope.Records;
        if (scope == SyncScope.None) return;
        CloudJson.Validate(merged with { Theme = null, Layout = null });
        var state = await Load(token);
        if (state.Snapshot.Revision != original.Revision) throw Conflict();

        var changes = new List<(Guid Id, NotionFields Fields, Dictionary<string, object> Patch)>();
        var wanted = new HashSet<Guid>();
        void Plan(Guid id, NotionFields fields)
        {
            var previous = state.Pages.GetValueOrDefault(id)?.Fields;
            if (previous != null && previous.Kind != fields.Kind) throw Conflict();
            if (previous != null) fields = KeepOtherColumns(fields, previous);
            var patch = Properties(fields, previous);
            if (patch.Count == 0) return;
            // Preflight every payload before the first remote write.
            Encode(new { parent = new { type = "data_source_id", data_source_id = Guid.Empty }, properties = patch });
            changes.Add((id, fields, patch));
        }
        // A stopped sync must not leave a child pointing at a file that has yet to be created.
        var selected = NotionMeta.Export(merged, scope).ToArray();
        var parents = selected.ToDictionary(p => p.Meta.Id, p => p.Meta.ParentId);
        foreach (var (meta, fields) in selected.OrderBy(p => Depth(p.Meta, parents)))
        {
            if (!wanted.Add(meta.Id)) throw Conflict();
            Plan(meta.Id, fields);
        }
        var oldParents = state.Pages.ToDictionary(p => p.Key, p => p.Value.Meta.ParentId);
        foreach (var (id, old) in state.Pages.OrderByDescending(p => Depth(p.Value.Meta, oldParents)))
            if (scope.HasFlag(old.Meta.Group) && !wanted.Contains(id) && !old.Fields.Deleted)
                Plan(id, old.Fields with { Deleted = true });

        if (changes.Count == 0) return;
        var target = state.Target ?? await Create(token);
        var expected = state.Pages.ToDictionary(p => p.Key, p => (p.Value.PageId, p.Value.Fields));
        foreach (var (id, fields, patch) in changes)
        {
            token.ThrowIfCancellationRequested();
            Guid page;
            if (state.Pages.TryGetValue(id, out var old))
            {
                page = old.PageId;
                var current = Parse(await api.Get($"pages/{page:D}", token), target);
                if (current == null || current.PageId != page || current.Edited != old.Edited || current.Fields != old.Fields)
                    throw Conflict();
                var updated = await api.Update(page, new { properties = patch }, token);
                if (Id(updated["id"]) != page) throw Conflict();
            }
            else
            {
                var created = await api.Create("pages", new
                {
                    parent = new { type = "data_source_id", data_source_id = target.Source }, properties = patch
                }, token);
                page = Id(created["id"]);
            }
            expected[id] = (page, fields);
        }
        // Notion does not provide an atomic compare-and-swap across pages.
        var after = await Load(token);
        if (after.Target != target || after.Pages.Count != expected.Count ||
            after.Pages.Any(p => expected.GetValueOrDefault(p.Key) != (p.Value.PageId, p.Value.Fields))) throw Conflict();
    }

    private static int Depth(NotionMeta meta, Dictionary<Guid, Guid?> parents)
    {
        int depth = 0;
        var next = meta.ParentId;
        while (next is Guid id)
        {
            if (++depth > 512) throw NotionApi.InvalidResponse();
            next = parents.GetValueOrDefault(id);
        }
        return depth;
    }

    private static NotionFields KeepOtherColumns(NotionFields row, NotionFields old)
    {
        // A column used by a different kind of record can contain the user's own notes.
        var common = old with { Title = row.Title, Json = row.Json, Deleted = row.Deleted, Import = row.Import };
        return row.Kind switch
        {
            "일정" => common with { Day = row.Day, Due = row.Due, Priority = row.Priority, Steps = row.Steps,
                Completed = row.Completed, Done = row.Done },
            "하고 싶은 일" => common with { Steps = row.Steps, Done = row.Done, Body = row.Body },
            "개발 일지" => common with { Day = row.Day, Body = row.Body, Project = row.Project, Tags = row.Tags },
            "아이디어" => common with { Body = row.Body },
            _ => common
        };
    }

    private static NotionPage? Parse(JsonNode page, Target target)
    {
        CheckActive(page);
        if ((string?)page["object"] != "page" || Id(page["parent"]?["data_source_id"]) != target.Source)
            throw Missing();
        var props = page["properties"] ?? throw InvalidResponse();
        JsonNode? Value(string name)
        {
            var field = props[name] as JsonObject;
            var type = Columns[name];
            if (field == null || !field.ContainsKey(type)) throw InvalidResponse();
            return field[type];
        }
        string Text(string name) => Plain(Value(name));
        bool Check(string name) => Value(name)?.GetValue<bool>() ?? throw InvalidResponse();
        DateOnly? Date(string name)
        {
            var value = Value(name);
            if (value == null) return null;
            if (value["end"] != null || !DateOnly.TryParseExact((string?)value["start"], "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw new InvalidDataException("Notion 날짜에는 시간과 기간을 제외하고 하루만 입력해 주세요.");
            return day;
        }
        var json = Text("DayCarry JSON");
        var import = Check("앱에 추가");
        if (!import && json.Length == 0) return null;
        var row = new NotionFields(Text("제목"), Text("종류"), json, Text("본문"), Text("프로젝트"),
            Text("태그"), Text("세부 작업"), Date("날짜"), Date("마감일"), Date("완료일"),
            Check("완료"), Check("우선"), Check("삭제"), import);
        var id = Id(page["id"]);
        var meta = NotionMeta.Read(row, id, page["created_time"]?.GetValue<DateTimeOffset>() ?? throw InvalidResponse());
        return meta == null ? null : new(id, page["last_edited_time"]?.GetValue<DateTimeOffset>() ?? throw InvalidResponse(), row, meta);
    }

    private static string Plain(JsonNode? node)
    {
        if (node is not JsonArray spans) throw InvalidResponse();
        var text = new System.Text.StringBuilder();
        foreach (var part in spans)
        {
            if ((string?)part?["type"] is not (null or "text"))
                throw new InvalidDataException("DayCarry 열에는 멘션이나 수식 대신 일반 텍스트를 사용해 주세요.");
            text.Append((string?)part?["plain_text"] ?? (string?)part?["text"]?["content"] ?? throw InvalidResponse());
        }
        return text.ToString();
    }

    private static List<object> Rich(string text)
    {
        var parts = new List<object>();
        for (int index = 0; index < text.Length;)
        {
            if (parts.Count == 100)
                throw new InvalidDataException("Notion 한 칸의 글 길이를 넘었습니다. 글을 여러 기록으로 나눠 주세요.");
            var end = Math.Min(index + 2000, text.Length);
            if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
            parts.Add(new { type = "text", text = new { content = text[index..end] } });
            index = end;
        }
        return parts;
    }

    private static Dictionary<string, object> Properties(NotionFields row, NotionFields? old)
    {
        var result = new Dictionary<string, object>();
        void Text(string key, string value, string? prior)
        {
            if (value != prior) result[key] = new Dictionary<string, object> { [Columns[key]] = Rich(value) };
        }
        void Check(string key, bool value, bool? prior)
        {
            if (value != prior) result[key] = new { checkbox = value };
        }
        void Date(string key, DateOnly? value, DateOnly? prior)
        {
            if (value != prior) result[key] = new { date = value == null ? null :
                new { start = value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) } };
        }
        Text("제목", row.Title, old?.Title);
        Text("종류", row.Kind, old?.Kind);
        Text("DayCarry JSON", row.Json, old?.Json);
        Text("본문", row.Body, old?.Body);
        Text("프로젝트", row.Project, old?.Project);
        Text("태그", row.Tags, old?.Tags);
        Text("세부 작업", row.Steps, old?.Steps);
        Date("날짜", row.Day, old?.Day);
        Date("마감일", row.Due, old?.Due);
        Date("완료일", row.Completed, old?.Completed);
        Check("완료", row.Done, old?.Done);
        Check("우선", row.Priority, old?.Priority);
        Check("삭제", row.Deleted, old?.Deleted);
        Check("앱에 추가", row.Import, old?.Import);
        return result;
    }
}

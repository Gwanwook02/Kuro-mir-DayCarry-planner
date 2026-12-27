using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Planner;

// Only these columns belong to DayCarry. Page content and user-added columns stay untouched.
internal sealed record NotionFields(string Title, string Kind, string Json, string Body = "",
    string Project = "", string Tags = "", string Steps = "", DateOnly? Day = null, DateOnly? Due = null,
    DateOnly? Completed = null, bool Done = false, bool Priority = false, bool Deleted = false, bool Import = false);

internal sealed record NotionPage(Guid PageId, DateTimeOffset Edited, NotionFields Fields, NotionMeta Meta);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record NotionMeta(int Version, Guid Id, string Kind, int Position,
    Guid? ParentId = null, Guid? SourceIdeaId = null, DateOnly? CreatedOn = null,
    DateTimeOffset? CreatedAt = null, DateOnly? CompletedOn = null, DateTimeOffset? CompletedAt = null,
    bool Expanded = false, string? TitleColor = null, Subtask[]? Subtasks = null,
    Dictionary<string, Guid[]>? Orders = null, Dictionary<DateOnly, string>? DayColors = null, string? RecentColor = null)
{
    public SyncScope Group => GroupOf(Kind);

    private static SyncScope GroupOf(string kind) => kind switch
    {
        "일정" or "일정 정렬" => SyncScope.Schedule,
        "하고 싶은 일" or "하고 싶은 일 정렬" => SyncScope.Wishes,
        "개발 일지" or "일지 파일" or "개발 일지 정렬" => SyncScope.Journal,
        "아이디어" or "아이디어 파일" or "아이디어 정렬" => SyncScope.Ideas,
        _ => throw new InvalidDataException("DayCarry 종류를 확인해 주세요. 연결된 행의 종류는 바꿀 수 없습니다.")
    };

    private static string Json(NotionMeta meta) => JsonSerializer.Serialize(meta, CloudJson.Options);

    private static Guid StableId(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));

    public static NotionMeta? Read(NotionFields row, Guid pageId, DateTimeOffset created)
    {
        if (row.Json.Length == 0)
        {
            if (!row.Import) return null;
            if (row.Kind is not ("일정" or "하고 싶은 일" or "개발 일지" or "아이디어"))
                throw new InvalidDataException("앱에 추가할 행의 종류를 일정, 하고 싶은 일, 개발 일지, 아이디어 중에서 입력해 주세요.");
            return new(1, pageId, row.Kind, int.MaxValue,
                CreatedOn: DateOnly.FromDateTime(created.LocalDateTime), CreatedAt: created.ToLocalTime());
        }
        var meta = JsonSerializer.Deserialize<NotionMeta>(row.Json, CloudJson.Options);
        if (meta is not { Version: 1 } || meta.Id == Guid.Empty || meta.Kind != row.Kind ||
            meta.Position < 0 || meta.Kind.EndsWith(" 정렬", StringComparison.Ordinal) != (meta.Orders != null) ||
            meta.Subtasks?.Any(s => s == null || string.IsNullOrWhiteSpace(s.Title) || s.Id == Guid.Empty) == true)
            throw new InvalidDataException("DayCarry JSON 또는 종류가 손상되었습니다. 원래 값을 복원해 주세요.");
        _ = meta.Group;
        return meta;
    }

    public static IEnumerable<(NotionMeta Meta, NotionFields Fields)> Export(PlannerData data, SyncScope scope)
    {
        if (scope.HasFlag(SyncScope.Schedule))
        {
            int index = 0;
            foreach (var s in data.Schedule)
            {
                var m = new NotionMeta(1, s.Id, "일정", index++, CreatedOn: s.CreatedOn, CreatedAt: s.CreatedAt,
                    CompletedOn: s.CompletedOn, CompletedAt: s.CompletedAt, Expanded: s.SubtasksExpanded,
                    TitleColor: s.TitleColor, Subtasks: s.Subtasks);
                yield return (m, new(s.Title, m.Kind, Json(m), Steps: Checklist(s.Subtasks), Day: s.ScheduledOn,
                    Due: s.DueOn, Completed: s.CompletedOn, Done: s.CompletedOn != null, Priority: s.IsPriority));
            }
        }
        if (scope.HasFlag(SyncScope.Wishes))
        {
            int index = 0;
            foreach (var w in data.Wishes)
            {
                var m = new NotionMeta(1, w.Id, "하고 싶은 일", index++, SourceIdeaId: w.SourceIdeaId,
                    Expanded: w.SubtasksExpanded, Subtasks: w.Subtasks);
                yield return (m, new(w.Title, m.Kind, Json(m), w.Body, Steps: Checklist(w.Subtasks), Done: w.IsDone));
            }
        }
        if (scope.HasFlag(SyncScope.Journal))
        {
            int index = 0;
            foreach (var j in data.Journal)
            {
                var m = new NotionMeta(1, j.Id, "개발 일지", index++, j.FileId, CreatedOn: j.CreatedOn, CreatedAt: j.CreatedAt);
                var tags = string.Join(", ", j.Tags);
                if (!ParseTags(tags).SequenceEqual(j.Tags))
                    throw new InvalidDataException("태그 안의 쉼표, 세미콜론 또는 앞뒤 공백을 정리해 주세요.");
                yield return (m, new(j.Title, m.Kind, Json(m), j.Body, j.Project, tags, Day: j.Date));
            }
        }
        if (scope.HasFlag(SyncScope.Ideas))
        {
            int index = 0;
            foreach (var i in data.Ideas)
            {
                var m = new NotionMeta(1, i.Id, "아이디어", index++, i.FileId, CreatedOn: i.CreatedOn, CreatedAt: i.CreatedAt);
                yield return (m, new(i.Title, m.Kind, Json(m), i.Body));
            }
        }
        int fileIndex = 0;
        foreach (var file in data.Files)
        {
            var kind = file.Journal ? "일지 파일" : "아이디어 파일";
            var m = new NotionMeta(1, file.Id, kind, fileIndex++, file.ParentId, Expanded: file.Open);
            if (scope.HasFlag(m.Group)) yield return (m, new(file.Name, kind, Json(m)));
        }

        foreach (var name in new[] { "일정", "하고 싶은 일", "개발 일지", "아이디어" })
        {
            var group = GroupOf(name);
            if (!scope.HasFlag(group)) continue;
            var orders = data.Orders.Where(p => CloudJson.OrderScope(p.Key) == group)
                .OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary();
            var colors = group == SyncScope.Schedule && data.DayColors.Count > 0 ? data.DayColors : null;
            var recent = group == SyncScope.Schedule ? data.RecentColor : null;
            if (orders.Count == 0 && colors == null && recent == null) continue;
            var kind = name + " 정렬";
            var m = new NotionMeta(1, StableId("DayCarry/" + kind), kind, 0, Orders: orders,
                DayColors: colors, RecentColor: recent);
            yield return (m, new("DayCarry · " + kind, kind, Json(m)));
        }
    }

    public static PlannerData Import(IEnumerable<NotionPage> pages)
    {
        var schedules = new List<ScheduleItem>();
        var wishes = new List<Wish>();
        var journal = new List<JournalEntry>();
        var ideas = new List<Idea>();
        var files = new List<WritingFile>();
        var orders = new Dictionary<string, Guid[]>();
        NotionMeta? calendar = null;
        foreach (var page in pages.Where(p => !p.Fields.Deleted).OrderBy(p => p.Meta.Position).ThenBy(p => p.PageId))
        {
            var (_, edited, row, m) = page;
            switch (row.Kind)
            {
                case "일정":
                    DateOnly? completed = row.Done ? row.Completed ?? DateOnly.FromDateTime(edited.LocalDateTime) : null;
                    var stamp = completed == m.CompletedOn ? m.CompletedAt : completed == null ? null : edited.ToLocalTime();
                    schedules.Add(new ScheduleItem(m.Id, row.Title, row.Day, row.Due,
                        m.CreatedOn ?? throw NotionApi.InvalidResponse(), m.CreatedAt ?? throw NotionApi.InvalidResponse(),
                        row.Priority, completed, m.ParseSteps(row.Steps))
                    { CompletedAt = stamp, SubtasksExpanded = m.Expanded, TitleColor = m.TitleColor });
                    break;
                case "하고 싶은 일":
                    wishes.Add(new Wish(m.Id, row.Title, row.Body, row.Done, m.SourceIdeaId)
                    { Subtasks = m.ParseSteps(row.Steps), SubtasksExpanded = m.Expanded });
                    break;
                case "개발 일지":
                    journal.Add(new JournalEntry(m.Id, row.Day ?? throw new InvalidDataException("개발 일지의 날짜를 입력해 주세요."),
                        row.Title, row.Body, row.Project, ParseTags(row.Tags), m.CreatedAt)
                    { FileId = m.ParentId, CreatedOn = m.CreatedOn });
                    break;
                case "아이디어":
                    ideas.Add(new Idea(m.Id, row.Title, row.Body, m.CreatedAt) { FileId = m.ParentId, CreatedOn = m.CreatedOn });
                    break;
                case "일지 파일":
                case "아이디어 파일":
                    files.Add(new WritingFile(m.Id, row.Title, row.Kind == "일지 파일", m.Expanded) { ParentId = m.ParentId });
                    break;
                default:
                    if (m.Orders == null || m.Id != StableId("DayCarry/" + m.Kind)) throw NotionApi.InvalidResponse();
                    if (m.Group == SyncScope.Schedule) calendar = m;
                    foreach (var (key, ids) in m.Orders)
                        if (CloudJson.OrderScope(key) != m.Group || !orders.TryAdd(key, ids)) throw NotionApi.InvalidResponse();
                    break;
            }
        }
        var data = new PlannerData { Schedule = [.. schedules], Wishes = [.. wishes], Journal = [.. journal],
            Ideas = [.. ideas], Files = [.. files], Orders = orders,
            DayColors = calendar?.DayColors ?? [], RecentColor = calendar?.RecentColor };
        CloudJson.Validate(data);
        return data;
    }

    private static string[] ParseTags(string value) =>
        value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string Checklist(IEnumerable<Subtask> tasks)
    {
        if (tasks.Any(t => t.Title.Contains('\n') || t.Title.Contains('\r')))
            throw new InvalidDataException("Notion 세부 작업은 한 줄에 하나씩 입력해 주세요.");
        return string.Join("\n", tasks.Select(t => (t.IsDone ? "[x] " : "[ ] ") + t.Title));
    }

    private Subtask[] ParseSteps(string value)
    {
        var old = Subtasks ?? [];
        if (value == Checklist(old)) return old;
        var lines = value.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var result = new Subtask[lines.Length];
        var byTitle = old.GroupBy(t => t.Title).ToDictionary(g => g.Key, g => new Queue<Guid>(g.Select(t => t.Id)));
        var used = new HashSet<Guid>();
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length < 5 || line[..4] is not ("[ ] " or "[x] " or "[X] "))
                throw new InvalidDataException("세부 작업은 한 줄에 하나씩 [ ] 제목 또는 [x] 제목으로 입력해 주세요.");
            var title = line[4..];
            var id = byTitle.TryGetValue(title, out var ids) && ids.TryDequeue(out var match) ? match : Guid.Empty;
            if (id != Guid.Empty) used.Add(id);
            result[i] = new(id, title, line[1] != ' ');
        }
        // Match moves first, then renames. New lines need stable IDs even before a confirmed write.
        for (int i = 0; i < result.Length; i++)
        {
            if (result[i].Id != Guid.Empty) continue;
            var id = i < old.Length && used.Add(old[i].Id) ? old[i].Id : Guid.Empty;
            for (int n = 0; id == Guid.Empty; n++)
            {
                var candidate = StableId($"{Id:N}/{i}/{n}/{result[i].Title}");
                if (used.Add(candidate)) id = candidate;
            }
            result[i] = result[i] with { Id = id };
        }
        return result;
    }
}

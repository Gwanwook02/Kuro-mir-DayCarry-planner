using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;

namespace Planner;

internal static class CloudJson
{
    public static readonly JsonSerializerOptions Options = new() { IgnoreReadOnlyProperties = true };

    // Check decoded property names within each object. Dictionary keys in Orders
    // and DayColors can legitimately exceed the top-level field count.
    public static HashSet<string> CheckFields(ReadOnlySpan<byte> json)
    {
        const int maxDepth = 16;
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = maxDepth });
        var levels = new HashSet<string>[maxDepth];
        int tokens = 0;
        while (reader.Read())
        {
            if (++tokens > 2_000_000) throw new InvalidDataException("기록에 항목이 너무 많습니다.");
            if (reader.TokenType == JsonTokenType.StartObject)
                (levels[reader.CurrentDepth] ??= new(StringComparer.Ordinal)).Clear();
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            var fields = levels[reader.CurrentDepth - 1];
            if ((reader.CurrentDepth == 1 && (fields.Count >= 64 || reader.ValueSpan.Length > 256))
                || !fields.Add(reader.GetString()!))
                throw new InvalidDataException("기록 항목이 중복되거나 너무 많습니다.");
        }
        return levels[0] ?? throw new InvalidDataException("기록 형식이 올바르지 않습니다.");
    }

    public static void Validate(PlannerData data, bool localFile = false)
    {
        if (data is null || data.Version != 1)
            throw new InvalidDataException("지원하지 않는 기록 파일입니다.");
        if (data.Schedule is null || data.Wishes is null || data.Journal is null || data.Ideas is null ||
            data.Files is null || data.Orders is null || data.DayColors is null)
            throw new InvalidDataException("기록 목록이 손상되었습니다.");

        var entries = new Dictionary<Guid, SyncScope>();
        void CheckEntry([NotNull] IEntry? entry, string? title, SyncScope group)
        {
            if (entry is null || entry.Id == Guid.Empty)
                throw new InvalidDataException("기록의 식별자가 비어 있거나 중복되었습니다.");
            var previous = entries.GetValueOrDefault(entry.Id);
            // Older local files can reuse an ID across tabs. Cloud merges require globally unique IDs.
            if (previous != SyncScope.None && (!localFile || (previous & group) != 0 || entry is WritingFile))
                throw new InvalidDataException("기록의 식별자가 중복되었습니다.");
            entries[entry.Id] = previous | group;
            if (string.IsNullOrWhiteSpace(title))
                throw new InvalidDataException("제목이나 파일 이름이 비어 있습니다.");
        }

        var files = new Dictionary<Guid, WritingFile>();
        foreach (var file in data.Files)
        {
            CheckEntry(file, file?.Name, file?.Journal == true ? SyncScope.Journal : SyncScope.Ideas);
            files.Add(file.Id, file);
        }

        void CheckParent(Guid? id, bool journal)
        {
            if (id is Guid parent && (!files.TryGetValue(parent, out var file) || file.Journal != journal))
                throw new InvalidDataException("상위 파일이 없거나 다른 탭에 있습니다.");
        }

        // Check each parent chain once, without recursing into untrusted input.
        var depths = new Dictionary<Guid, int>();
        var path = new HashSet<Guid>();
        foreach (var file in data.Files)
        {
            if (depths.ContainsKey(file.Id)) continue;
            path.Clear();
            var current = file;
            int depth = 0;
            while (true)
            {
                if (!path.Add(current.Id))
                    throw new InvalidDataException("파일이 서로를 상위 파일로 가리킵니다.");
                CheckParent(current.ParentId, current.Journal);
                if (current.ParentId is not Guid parent || depths.TryGetValue(parent, out depth)) break;
                current = files[parent];
            }
            // The writing view recursively expands open folders.
            if (depth + path.Count > 512)
                throw new InvalidDataException("파일 단계가 너무 깊습니다.");
            current = file;
            for (int i = path.Count; i > 0; i--)
            {
                depths[current.Id] = depth + i;
                if (current.ParentId is Guid parent) current = files[parent];
            }
        }

        foreach (var item in data.Schedule)
        {
            CheckEntry(item, item?.Title, SyncScope.Schedule);
            if (item.ScheduledOn is null && !item.IsPriority)
                throw new InvalidDataException("날짜와 우선 할 일 표시가 모두 없는 일정입니다.");
            CheckSubtasks(item.Subtasks);
            if (item.TitleColor is not null) CheckColor(item.TitleColor);
        }
        foreach (var wish in data.Wishes)
        {
            CheckEntry(wish, wish?.Title, SyncScope.Wishes);
            // A promoted idea can be deleted or excluded from this sync.
            if (wish.Body is null || wish.SourceIdeaId == Guid.Empty)
                throw new InvalidDataException("하고 싶은 일의 내용이나 원본 정보가 손상되었습니다.");
            CheckSubtasks(wish.Subtasks);
        }
        foreach (var entry in data.Journal)
        {
            CheckEntry(entry, entry?.Title, SyncScope.Journal);
            if (entry.Body is null || entry.Project is null || entry.Tags is null || entry.Tags.Any(tag => tag is null))
                throw new InvalidDataException("개발 일지의 내용이나 분류가 손상되었습니다.");
            CheckParent(entry.FileId, true);
        }
        foreach (var idea in data.Ideas)
        {
            CheckEntry(idea, idea?.Title, SyncScope.Ideas);
            if (idea.Body is null) throw new InvalidDataException("아이디어 내용이 손상되었습니다.");
            CheckParent(idea.FileId, false);
        }

        foreach (var (key, order) in data.Orders)
        {
            if (string.IsNullOrWhiteSpace(key) || order is null)
                throw new InvalidDataException("정렬 목록이 손상되었습니다.");
            var group = OrderScope(key);
            var seen = new HashSet<Guid>();
            foreach (var id in order)
            {
                // PlannerData.Reorder keeps hidden rows. Deleting an article can leave its ID here.
                if (id == Guid.Empty || !seen.Add(id) ||
                    group != SyncScope.None && entries.TryGetValue(id, out var owner) && (owner & group) == 0)
                    throw new InvalidDataException("정렬 목록에 잘못되거나 중복된 식별자가 있습니다.");
            }
        }

        foreach (var color in data.DayColors.Values) CheckColor(color);
        if (data.RecentColor is not null) CheckColor(data.RecentColor);
        if (data.Theme is { } theme && (string.IsNullOrWhiteSpace(theme.ColorMode) ||
            string.IsNullOrWhiteSpace(theme.FontTheme) || string.IsNullOrWhiteSpace(theme.UiTheme)))
            throw new InvalidDataException("테마 설정이 손상되었습니다.");
        if (data.Layout is { } layout)
        {
            CheckPane(layout.Window, false);
            foreach (var pane in layout.Panes) CheckPane(pane, true);
        }
    }

    internal static SyncScope OrderScope(string key) => key switch
    {
        "priority" or "priority-done" => SyncScope.Schedule,
        "wishes" or "wishes-done" => SyncScope.Wishes,
        _ when key.StartsWith("day-", StringComparison.Ordinal) => SyncScope.Schedule,
        _ when key.StartsWith("journal/", StringComparison.Ordinal) ||
            key.StartsWith("tree/journal/", StringComparison.Ordinal) => SyncScope.Journal,
        _ when key.StartsWith("ideas/", StringComparison.Ordinal) ||
            key.StartsWith("tree/ideas/", StringComparison.Ordinal) => SyncScope.Ideas,
        _ => SyncScope.None
    };

    private static void CheckSubtasks(Subtask[] tasks)
    {
        if (tasks is null) throw new InvalidDataException("세부 작업 목록이 없습니다.");
        var ids = new HashSet<Guid>();
        foreach (var task in tasks)
            if (task is null || task.Id == Guid.Empty || !ids.Add(task.Id) || string.IsNullOrWhiteSpace(task.Title))
                throw new InvalidDataException("세부 작업의 식별자나 내용이 손상되었습니다.");
    }

    private static void CheckColor(string color)
    {
        if (color is null || color.Length != 7 || color[0] != '#' || !color.Skip(1).All(char.IsAsciiHexDigit))
            throw new InvalidDataException("색상은 #RRGGBB 형식이어야 합니다.");
    }

    private static void CheckPane(Pane pane, bool relative)
    {
        const double tolerance = 0.000001;
        if (!double.IsFinite(pane.X) || !double.IsFinite(pane.Y) ||
            !double.IsFinite(pane.Right) || !double.IsFinite(pane.Bottom) ||
            pane.Width < 0 || pane.Height < 0 ||
            relative && (pane.X < -tolerance || pane.Y < -tolerance ||
                pane.Right > 1 + tolerance || pane.Bottom > 1 + tolerance))
            throw new InvalidDataException("화면 배치의 위치나 크기가 잘못되었습니다.");
    }
}

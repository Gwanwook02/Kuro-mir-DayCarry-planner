using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Planner;

internal interface IEntry
{
    Guid Id { get; }
}

internal sealed record Subtask(Guid Id, string Title, bool IsDone);
internal interface IWritingNode : IEntry
{
    Guid? ParentId { get; }
    string Label { get; }
}

internal sealed record WritingFile(Guid Id, string Name, bool Journal, bool Open) : IWritingNode
{
    public Guid? ParentId { get; init; }
    string IWritingNode.Label => Name;
}

internal sealed record ScheduleItem(Guid Id, string Title, DateOnly? ScheduledOn, DateOnly? DueOn,
    DateOnly CreatedOn, DateTimeOffset CreatedAt, bool IsPriority, DateOnly? CompletedOn, Subtask[] Subtasks) : IEntry
{
    public DateOnly PriorityDate => ScheduledOn ?? CreatedOn;
    public DateOnly SortDate => DueOn ?? ScheduledOn ?? CreatedOn;
    public bool SubtasksExpanded { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public string? TitleColor { get; init; }
}

internal sealed record Wish(Guid Id, string Title, string Body, bool IsDone, Guid? SourceIdeaId = null) : IEntry
{
    public Subtask[] Subtasks { get; init; } = [];
    public bool SubtasksExpanded { get; init; }
}

internal abstract record WritingEntry(Guid Id, string Title, string Body,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CreatedAt) : IWritingNode
{
    private readonly DateOnly? _storedDay;
    public Guid? FileId { get; init; }
    Guid? IWritingNode.ParentId => FileId;
    string IWritingNode.Label => Title;

    protected WritingEntry(Guid id, string title, string body, DateTimeOffset? createdAt, DateOnly recordDate)
        : this(id, title, body, createdAt) => _storedDay = recordDate == default ? null : recordDate;

    // On a v1 journal the constructor captures the original Date. A persisted day (including
    // an explicit unknown) survives later changes to Date, even when there is no timestamp.
    public DateOnly? CreatedOn
    {
        get => CreatedAt is { } stamp && stamp != default ? DateOnly.FromDateTime(stamp.DateTime) : _storedDay;
        init => _storedDay = value;
    }
}

internal sealed record Idea(Guid Id, string Title, string Body, DateTimeOffset? CreatedAt = null)
    : WritingEntry(Id, Title, Body, CreatedAt);
internal sealed record JournalEntry(Guid Id, DateOnly Date, string Title, string Body, string Project,
    string[] Tags, DateTimeOffset? CreatedAt = null) : WritingEntry(Id, Title, Body, CreatedAt, Date);

internal sealed record PlannerData
{
    public ThemeSettings? Theme { get; init; }
    [JsonRequired]
    public int Version { get; init; } = 1;
    public ScheduleItem[] Schedule { get; init; } = [];
    public Wish[] Wishes { get; init; } = [];
    public JournalEntry[] Journal { get; init; } = [];
    public Idea[] Ideas { get; init; } = [];
    public SavedLayout? Layout { get; init; }
    public Dictionary<DateOnly,string> DayColors { get; init; } = [];
    public string? RecentColor { get; init; }
    public WritingFile[] Files { get; init; } = [];
    public Dictionary<string,Guid[]> Orders { get; init; } = [];

    public IEnumerable<T> Ordered<T>(string key, IEnumerable<T> rows) where T : IEntry
    {
        if (!Orders.TryGetValue(key,out var order)) return rows;
        var ranks = order.Select((id,index)=>(id,index)).ToDictionary(pair=>pair.id,pair=>pair.index);
        return rows.OrderBy(row=>ranks.GetValueOrDefault(row.Id,int.MaxValue));
    }

    public PlannerData Reorder(string key, Guid[] visible)
    {
        var queue = new Queue<Guid>(visible);
        var members = visible.ToHashSet();
        var merged = new List<Guid>();
        foreach (var id in Orders.GetValueOrDefault(key) ?? [])
            merged.Add(members.Contains(id) ? queue.Dequeue() : id);
        merged.AddRange(queue);
        return this with { Orders = new(Orders) { [key] = merged.ToArray() } };
    }

    public static string DayKey(DateOnly day) => $"day-{day:yyyy-MM-dd}";
    public static string PriorityKey(bool done) => done ? "priority-done" : "priority";
    public static string WishKey(bool done) => done ? "wishes-done" : "wishes";
    public IEnumerable<Wish> OrderedWishes(bool done) =>
        Ordered(WishKey(done), Wishes.Where(item => item.IsDone == done).Reverse());

    public static string WritingKey(bool journal, Guid? fileId) =>
        (journal ? "journal/" : "ideas/") + (fileId?.ToString() ?? "root");

    public PlannerData SetFileOpen(Guid? fileId, bool open) =>
        fileId is null ? this : this with
        {
            Files = Files.Select(file => file.Id == fileId ? file with { Open = open } : file).ToArray()
        };

    public PlannerData Put(ScheduleItem item)
    {
        var previous = Array.Find(Schedule, existing => existing.Id == item.Id);
        DateTimeOffset? completedAt = null;
        if (item.CompletedOn.HasValue)
            completedAt = previous?.CompletedOn is null ? DateTimeOffset.Now : previous.CompletedAt;
        return this with { Schedule = Upsert(Schedule, item with { CompletedAt = completedAt }) };
    }
    public PlannerData Put(Wish item) => this with { Wishes = Upsert(Wishes, item) };
    public PlannerData Put(Idea item) => this with { Ideas = PutWriting(Ideas, item) };
    public PlannerData Put(JournalEntry item) => this with { Journal = PutWriting(Journal, item) };

    private static T[] PutWriting<T>(T[] items, T item) where T : WritingEntry
    {
        var original = Array.Find(items, entry => entry.Id == item.Id);
        var saved = original is null
            ? item with { CreatedAt = item.CreatedAt ?? DateTimeOffset.Now }
            : item with { CreatedAt = original.CreatedAt, CreatedOn = original.CreatedOn };
        return Upsert(items, saved);
    }

    public IEnumerable<ScheduleItem> Priority(DateOnly day, bool completed = false) => Schedule
        .Where(item => item.IsPriority && (completed
            ? item.CompletedOn is { } done && (done <= day || item.ScheduledOn == day)
            : item.CompletedOn is null && item.PriorityDate <= day))
        .OrderBy(item => item.SortDate).ThenBy(item => item.CreatedAt).ThenBy(item => item.Id);

    public static readonly TimeSpan CompletionDisplayTime = TimeSpan.FromHours(12);

    public IEnumerable<ScheduleItem> AgendaPriority(DateOnly day, DateTimeOffset now) => Schedule
        .Where(item => item.IsPriority && item.PriorityDate <= day &&
            (item.CompletedOn is null || item.CompletedAt is { } stamp && now - stamp < CompletionDisplayTime))
        .OrderBy(item => item.SortDate).ThenBy(item => item.CreatedAt).ThenBy(item => item.Id);

    private static T[] Upsert<T>(T[] items, T item) where T : IEntry =>
        items.Any(existing => existing.Id == item.Id)
            ? items.Select(existing => existing.Id == item.Id ? item : existing).ToArray()
            : [.. items, item];
}

internal sealed class PlannerStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, IgnoreReadOnlyProperties = true, AllowDuplicateProperties = false
    };
    private readonly FileStream _lock;
    private readonly string _path;

    public PlannerData Data { get; private set; }
    public string DirectoryPath => Path.GetDirectoryName(_path)!;
    public DateTime LastWrite => File.GetLastWriteTimeUtc(_path);
    public event Action<PlannerData, PlannerData>? BeforeReplace;
    public event Action? Changed;

    public PlannerStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "planner.json");
        try
        {
            _lock = new FileStream(Path.Combine(directory, "planner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            throw new PlannerAlreadyOpenException(error);
        }

        try
        {
            Data = Load();
        }
        catch
        {
            _lock.Dispose();
            throw;
        }
    }

    private PlannerData Load()
    {
        if (!File.Exists(_path)) return new PlannerData();
        using var file = File.OpenRead(_path);
        var data = JsonSerializer.Deserialize<PlannerData>(file, JsonOptions)
            ?? throw new InvalidDataException("기록 파일이 비어 있습니다.");
        CloudJson.Validate(data, localFile: true);
        return data;
    }

    public void Update(Func<PlannerData, PlannerData> change)
    {
        var updated = change(Data);
        BeforeReplace?.Invoke(Data, updated);
        PrivateFiles.Write(_path, file => JsonSerializer.Serialize(file, updated, JsonOptions), overwrite: true);
        Data = updated;
        Changed?.Invoke();
    }

    public void Dispose() => _lock.Dispose();
}

internal sealed class PlannerAlreadyOpenException(IOException inner) : IOException("일정관리가 이미 열려 있습니다.", inner);

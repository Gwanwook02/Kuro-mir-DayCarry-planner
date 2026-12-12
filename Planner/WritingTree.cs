namespace Planner;

// A snapshot of one writing tab. Old files have no parent, and old orders contain only articles.
internal sealed class WritingTree
{
    private readonly PlannerData _data;
    private readonly bool _journal;
    private readonly Dictionary<Guid, WritingFile> _files;
    private readonly ILookup<Guid?, WritingFile> _folders;
    private readonly ILookup<Guid?, WritingEntry> _articles;

    public WritingTree(PlannerData data, bool journal)
    {
        _data = data;
        _journal = journal;
        _files = data.Files.Where(f => f.Journal == journal).ToDictionary(f => f.Id);
        _folders = _files.Values.ToLookup(f => f.ParentId);
        IEnumerable<WritingEntry> records = journal
            ? data.Journal.OrderByDescending(r => r.Date).ThenByDescending(r => r.CreatedAt)
            : data.Ideas.Reverse();
        _articles = records.ToLookup(r => r.FileId);
    }

    private string OrderKey(Guid? parent) => "tree/" + PlannerData.WritingKey(_journal, parent);

    public IEnumerable<IWritingNode> Children(Guid? parent)
    {
        var articles = _data.Ordered(PlannerData.WritingKey(_journal, parent), _articles[parent]);
        return _data.Ordered(OrderKey(parent), _folders[parent].Cast<IWritingNode>().Concat(articles));
    }

    private IEnumerable<WritingFile> Ancestors(Guid? id)
    {
        var seen = new HashSet<Guid>();
        while (id is Guid key && seen.Add(key) && _files.TryGetValue(key, out var file))
        {
            yield return file;
            id = file.ParentId;
        }
    }

    public string Path(Guid? parent) => parent is null ? "최상위" :
        string.Join(" › ", Ancestors(parent).Reverse().Select(f => f.Name));

    public bool CanPlace(IWritingNode node, Guid? parent) =>
        parent is null || (_files.ContainsKey(parent.Value) &&
        (node is not WritingFile || !Ancestors(parent).Any(f => f.Id == node.Id)));

    public IEnumerable<WritingFile> Destinations(IWritingNode? source = null) =>
        _files.Values.Where(f => source is null || CanPlace(source, f.Id));

    public PlannerData OpenPath(Guid? parent, PlannerData data)
    {
        var closed = Ancestors(parent).Where(f => !f.Open).Select(f => f.Id).ToHashSet();
        return closed.Count == 0 ? data : data with
        {
            Files = data.Files.Select(f => closed.Contains(f.Id) ? f with { Open = true } : f).ToArray()
        };
    }

    public PlannerData Move(IWritingNode node, Guid? parent, Guid? anchor = null, bool after = false)
    {
        if (!CanPlace(node, parent) || anchor == node.Id) return _data;
        var ids = Children(parent).Select(n => n.Id).Where(id => id != node.Id).ToList();
        int index = anchor is Guid target ? ids.IndexOf(target) : ids.Count;
        if (index < 0) return _data;
        ids.Insert(anchor.HasValue && after ? index + 1 : index, node.Id);
        var orders = new Dictionary<string,Guid[]>(_data.Orders) { [OrderKey(parent)] = ids.ToArray() };
        if (node.ParentId != parent && orders.TryGetValue(OrderKey(node.ParentId), out var previous))
            orders[OrderKey(node.ParentId)] = previous.Where(id => id != node.Id).ToArray();
        var data = _data with { Orders = orders };
        data = node switch
        {
            WritingFile file => data with { Files = data.Files.Select(f => f.Id == file.Id ? f with { ParentId = parent } : f).ToArray() },
            JournalEntry entry => data with { Journal = data.Journal.Select(r => r.Id == entry.Id ? r with { FileId = parent } : r).ToArray() },
            Idea idea => data with { Ideas = data.Ideas.Select(r => r.Id == idea.Id ? r with { FileId = parent } : r).ToArray() },
            _ => throw new InvalidOperationException()
        };
        return OpenPath(parent, data);
    }
}

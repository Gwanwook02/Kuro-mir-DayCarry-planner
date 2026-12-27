using System.Globalization;

namespace Planner;

internal enum ConflictChoice { Local, Remote, Both }

internal sealed record SyncChange(string Key, string Title, string Group, string LocalText, string RemoteText,
    bool Conflict, bool CanCopy, bool Upload, bool Download, bool Deleted = false);

internal sealed record MergeResult(PlannerData Local, PlannerData Remote, PlannerData Baseline,
    IReadOnlyList<SyncChange> Changes);

internal static class SyncMerge
{
    public static MergeResult Compare(PlannerData baseline, PlannerData local, PlannerData remote, SyncScope scope,
        IReadOnlyDictionary<string, ConflictChoice>? choices = null)
    {
        CloudJson.Validate(baseline);
        CloudJson.Validate(local);
        CloudJson.Validate(remote);
        var review = new Review(choices);
        var data = new Versions<PlannerData>(local, remote, baseline);

        if (scope.HasFlag(SyncScope.Schedule))
        {
            var items = review.Rows("schedule", "일정", data.Select(d => d.Schedule), MergeSchedule);
            data = data.With(items, (d, v) => d with { Schedule = v });
            var colors = review.Map(data.Select(d => d.DayColors), _ => true,
                day => "color/" + Iso(day), day => Iso(day) + " 배경색", _ => "일정");
            data = data.With(colors, (d, v) => d with { DayColors = v });
            var recent = review.Pick("color/recent", "최근 사용 색", "일정", data.Select(d => d.RecentColor));
            data = data.With(recent, (d, v) => d with { RecentColor = v });
        }
        if (scope.HasFlag(SyncScope.Wishes))
        {
            var wishes = review.Rows("wishes", "하고 싶은 일", data.Select(d => d.Wishes), MergeWish);
            data = data.With(wishes, (d, v) => d with { Wishes = v });
        }
        if (scope.HasFlag(SyncScope.Journal))
            data = review.Writing(data, true, "journal", "개발 일지", d => d.Journal,
                (d, v) => d with { Journal = v }, MergeJournal);
        if (scope.HasFlag(SyncScope.Ideas))
            data = review.Writing(data, false, "ideas", "아이디어", d => d.Ideas,
                (d, v) => d with { Ideas = v }, MergeIdea);
        if (scope.HasFlag(SyncScope.Settings))
        {
            var theme = review.Pick("settings/theme", "테마", "설정", data.Select(d => d.Theme), MergeTheme);
            data = data.With(theme, (d, v) => d with { Theme = v });
            var layout = review.Pick("settings/layout", "화면 배치", "설정", data.Select(d => d.Layout), MergeLayout);
            data = data.With(layout, (d, v) => d with { Layout = v });
        }

        var orders = review.Map(data.Select(d => d.Orders), key => (CloudJson.OrderScope(key) & scope) != 0,
            key => "order/" + key, OrderTitle, key => CloudJson.OrderScope(key) switch
            {
                SyncScope.Schedule => "일정",
                SyncScope.Wishes => "하고 싶은 일",
                SyncScope.Journal => "개발 일지",
                _ => "아이디어"
            });
        data = data.With(orders, (d, v) => d with { Orders = v });
        CloudJson.Validate(data.Local);
        CloudJson.Validate(data.Remote);
        CloudJson.Validate(data.Baseline);
        return new(data.Local, data.Remote, data.Baseline, review.Changes);
    }

    // An unresolved value stays on its original side, including the previous common ancestor.
    private readonly record struct Versions<T>(T Local, T Remote, T Baseline)
    {
        public Versions<U> Select<U>(Func<T, U> get) => new(get(Local), get(Remote), get(Baseline));

        public Versions<T> With<U>(Versions<U> values, Func<T, U, T> set) =>
            new(set(Local, values.Local), set(Remote, values.Remote), set(Baseline, values.Baseline));
    }

    private delegate T Combine<T>(Fields fields, T before, T local, T remote);

    private sealed class Review(IReadOnlyDictionary<string, ConflictChoice>? choices)
    {
        public List<SyncChange> Changes { get; } = [];

        public Versions<T?> Pick<T>(string key, string title, string group, Versions<T?> values,
            Combine<T>? combine = null, Action<T>? copy = null) where T : class
        {
            var (local, remote, before) = values;
            if (Same(local, remote)) return new(local, local, local);

            bool canCopy = copy is not null && local is not null && remote is not null;
            bool both = false;
            T? result;
            if (Same(before, remote)) result = local;
            else if (Same(before, local)) result = remote;
            else
            {
                // Includes edit vs. delete and different first-sync records sharing an ID.
                var fields = new Fields();
                bool canMerge = combine is not null && before is not null && local is not null && remote is not null;
                result = canMerge ? combine!(fields, before!, local!, remote!) : null;
                if (!canMerge || fields.Conflict)
                {
                    if (choices is null || !choices.TryGetValue(key, out var choice) ||
                        choice is not (ConflictChoice.Local or ConflictChoice.Remote) &&
                        !(choice == ConflictChoice.Both && canCopy))
                    {
                        Changes.Add(new(key, title, group, Describe(local), Describe(remote), true, canCopy, false, false));
                        return values;
                    }
                    both = choice == ConflictChoice.Both;
                    result = choice == ConflictChoice.Remote ? remote : local;
                    if (both) copy!(remote!);
                }
            }

            Changes.Add(new(key, title, group, Describe(local), Describe(remote), false, canCopy,
                both || !Same(result, remote), both || !Same(result, local), result is null));
            return new(result, result, result);
        }

        public Versions<T[]> Rows<T>(string prefix, string group, Versions<T[]> rows, Combine<T> combine)
            where T : class, IEntry
        {
            var (local, remote, before) = rows.Select(items => items.ToDictionary(item => item.Id));
            var output = new Versions<List<T>>([], [], []);
            var copies = new List<T>();
            foreach (var id in local.Keys.Union(remote.Keys))
            {
                var values = new Versions<T?>(local.GetValueOrDefault(id), remote.GetValueOrDefault(id),
                    before.GetValueOrDefault(id));
                var item = values.Local ?? values.Remote!;
                var result = Pick(prefix + "/" + id, Title(item), group, values, combine,
                    item is WritingFile ? null : value => copies.Add(Copy(value)));
                if (result.Local is not null) output.Local.Add(result.Local);
                if (result.Remote is not null) output.Remote.Add(result.Remote);
                if (result.Baseline is not null) output.Baseline.Add(result.Baseline);
            }
            return output.Select(list => list.Concat(copies).ToArray());
        }

        public Versions<Dictionary<K, T>> Map<K, T>(Versions<Dictionary<K, T>> maps, Func<K, bool> selected,
            Func<K, string> key, Func<K, string> title, Func<K, string> group) where K : notnull where T : class
        {
            var output = maps.Select(map => new Dictionary<K, T>(map));
            foreach (var id in maps.Local.Keys.Union(maps.Remote.Keys).Union(maps.Baseline.Keys).Where(selected))
            {
                var result = Pick(key(id), title(id), group(id), maps.Select(map => map.GetValueOrDefault(id)));
                Set(output.Local, id, result.Local);
                Set(output.Remote, id, result.Remote);
                Set(output.Baseline, id, result.Baseline);
            }
            return output;

            static void Set(Dictionary<K, T> map, K id, T? value)
            {
                if (value is null) map.Remove(id);
                else map[id] = value;
            }
        }

        public Versions<PlannerData> Writing<T>(Versions<PlannerData> data, bool journal, string prefix, string group,
            Func<PlannerData, T[]> read, Func<PlannerData, T[], PlannerData> write, Combine<T> combine)
            where T : WritingEntry
        {
            var start = Changes.Count;
            var original = data.Select(d => d.Files.Where(f => f.Journal == journal).ToArray());
            var files = Rows(prefix + "/file", group + " 파일", original, MergeFile);
            var articles = Rows(prefix, group, data.Select(read), combine);
            var merged = data.With(files, (d, v) => ReplaceFiles(d, journal, v)).With(articles, write);

            // Two valid trees can produce a cycle or an orphan when combined. Keep each
            // original tree intact during review. A structure choice never deletes articles.
            var key = prefix + "/structure";
            bool resolved = choices is not null && choices.TryGetValue(key, out var choice)
                && choice is ConflictChoice.Local or ConflictChoice.Remote;
            if (Changes.Skip(start).Any(change => change.Conflict))
            {
                // Ask during the same review even if only a mix of choices would break the tree.
                if (!SafeTree(files.Local, articles.Local, files.Remote, articles.Remote))
                {
                    const string note = "의 파일 위치를 우선합니다. 상위 파일이 없으면 최상위로 옮깁니다.";
                    Changes.Add(new(key, "파일 위치 충돌", group, "이 기기" + note, "클라우드" + note,
                        !resolved, false, false, false));
                    return data;
                }
                return SafeTree(files.Baseline, articles.Baseline) ? merged : data;
            }
            if (SafeTree(files.Local, articles.Local))
            {
                if (resolved) Changes.Add(new(key, "파일 위치 충돌", group, "위치 유지", "위치 유지",
                    false, false, false, false));
                return merged;
            }

            var left = RepairTree(files.Local, articles.Local, original.Local);
            var right = RepairTree(files.Remote, articles.Remote, original.Remote);
            Changes.Add(new(key, "파일 위치 충돌", group, left.Description, right.Description, !resolved,
                false, resolved, resolved));
            if (!resolved) return data;
            var tree = choices![key] == ConflictChoice.Local ? left : right;
            return data.Select(d => write(ReplaceFiles(d, journal, tree.Files), tree.Articles));
        }
    }

    private static PlannerData ReplaceFiles(PlannerData data, bool journal, WritingFile[] files)
    {
        // Preserve interleaved rows from the other tab, even when only one tab is selected.
        var result = new List<WritingFile>();
        int index = 0;
        foreach (var file in data.Files)
        {
            if (file.Journal != journal) result.Add(file);
            else if (index < files.Length) result.Add(files[index++]);
        }
        result.AddRange(files.Skip(index));
        return data with { Files = result.ToArray() };
    }

    // Every possible parent must survive all pending choices. A topological pass
    // over the possible links also catches cycles spanning two independent moves.
    private static bool SafeTree(WritingFile[] files, WritingEntry[] articles,
        WritingFile[]? alternative = null, WritingEntry[]? otherArticles = null)
    {
        var parents = files.Select(f => f.Id).ToHashSet();
        if (alternative is not null) parents.IntersectWith(alternative.Select(f => f.Id));
        if (articles.Concat(otherArticles ?? []).Any(a => a.FileId is Guid id && !parents.Contains(id)))
            return false;
        var links = files.Concat(alternative ?? []).Where(f => f.ParentId.HasValue).ToArray();
        if (links.Any(f => !parents.Contains(f.ParentId!.Value))) return false;
        var children = links.ToLookup(f => f.ParentId!.Value, f => f.Id);
        var counts = links.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.Count());
        var roots = new Queue<Guid>(parents.Where(id => !counts.ContainsKey(id)));
        int remaining = links.Length;
        while (roots.TryDequeue(out var root))
            foreach (var id in children[root])
            {
                remaining--;
                if (--counts[id] == 0) roots.Enqueue(id);
            }
        return remaining == 0;
    }

    private static (WritingFile[] Files, T[] Articles, string Description) RepairTree<T>(
        WritingFile[] files, T[] articles, WritingFile[] preferred) where T : WritingEntry
    {
        var source = preferred.ToDictionary(f => f.Id);
        var result = files.ToDictionary(f => f.Id);
        var notes = new List<string>();
        // Restore only missing ancestors still present on the chosen side.
        var parents = new Queue<Guid?>(files.Select(f => f.ParentId).Concat(articles.Select(a => a.FileId)));
        while (parents.TryDequeue(out var parent))
        {
            if (parent is not Guid id || result.ContainsKey(id) || !source.TryGetValue(id, out var folder)) continue;
            result.Add(id, folder);
            notes.Add(folder.Name + " 파일 복원");
            parents.Enqueue(folder.ParentId);
        }

        Guid? Location(Guid? parent, string title)
        {
            if (parent is not Guid id || result.ContainsKey(id)) return parent;
            notes.Add(title + " → 최상위");
            return null;
        }
        var kept = articles.Select(a => a with { FileId = Location(a.FileId, a.Title) }).ToArray();
        foreach (var folder in result.Values.ToArray())
            result[folder.Id] = folder with { ParentId = Location(folder.ParentId, folder.Name) };

        // In a loop at least one parent differs from the chosen (acyclic) tree.
        // Replace only those links, then walk again in case the new chain intersects another loop.
        var done = new HashSet<Guid>();
        var path = new HashSet<Guid>();
        foreach (var id in result.Keys.ToArray())
        {
            path.Clear();
            Guid? current = id;
            while (current is Guid next && !done.Contains(next))
            {
                if (path.Add(next)) { current = result[next].ParentId; continue; }
                Guid member = next;
                do
                {
                    var folder = result[member];
                    var parent = source.GetValueOrDefault(member)?.ParentId;
                    if (parent is Guid p && !result.ContainsKey(p)) parent = null;
                    if (parent != folder.ParentId)
                    {
                        result[member] = folder with { ParentId = parent };
                        notes.Add(folder.Name + " → " + (parent is Guid target ? result[target].Name : "최상위"));
                    }
                    member = folder.ParentId!.Value;
                } while (member != next);
                path.Clear();
                current = id;
            }
            done.UnionWith(path);
        }
        return (result.Values.ToArray(), kept, string.Join("\n", notes));
    }

    // Record equality alone compares the arrays by reference after a JSON round trip.
    private static bool Same<T>(T left, T right)
    {
        if (ReferenceEquals(left, right)) return true;
        return (left, right) switch
        {
            (ScheduleItem a, ScheduleItem b) => a.Subtasks.SequenceEqual(b.Subtasks) && a with { Subtasks = b.Subtasks } == b,
            (Wish a, Wish b) => a.Subtasks.SequenceEqual(b.Subtasks) && a with { Subtasks = b.Subtasks } == b,
            (Idea a, Idea b) => SameWriting(a, b),
            (JournalEntry a, JournalEntry b) => SameWriting(a, b) && a.Date == b.Date &&
                a.Project == b.Project && a.Tags.SequenceEqual(b.Tags),
            (Guid[] a, Guid[] b) => a.SequenceEqual(b),
            (string[] a, string[] b) => a.SequenceEqual(b),
            (Subtask[] a, Subtask[] b) => a.SequenceEqual(b),
            _ => EqualityComparer<T>.Default.Equals(left, right)
        };
    }

    // WritingEntry can derive CreatedOn from a timestamp or use the legacy stored day.
    // Its private backing field can change on round trip without changing the record.
    private static bool SameWriting(WritingEntry a, WritingEntry b) => a.Id == b.Id &&
        a.Title == b.Title && a.Body == b.Body && a.FileId == b.FileId &&
        a.CreatedAt == b.CreatedAt && a.CreatedOn == b.CreatedOn;

    private sealed class Fields
    {
        public bool Conflict { get; set; }

        public T Get<T>(T before, T local, T remote)
        {
            if (Same(local, remote) || Same(before, remote)) return local;
            if (Same(before, local)) return remote;
            Conflict = true;
            return local;
        }

        public Subtask[] Tasks(Subtask[] before, Subtask[] local, Subtask[] remote)
        {
            if (Same(local, remote) || Same(before, remote)) return local;
            if (Same(before, local)) return remote;
            var prior = before.ToDictionary(t => t.Id);
            var left = local.ToDictionary(t => t.Id);
            var right = remote.ToDictionary(t => t.Id);
            var merged = new Dictionary<Guid, Subtask>();
            foreach (var id in left.Keys.Union(right.Keys))
            {
                var b = prior.GetValueOrDefault(id);
                var l = left.GetValueOrDefault(id);
                var r = right.GetValueOrDefault(id);
                var task = b is not null && l is not null && r is not null
                    ? new Subtask(id, Get(b.Title, l.Title, r.Title), Get(b.IsDone, l.IsDone, r.IsDone))
                    : Get(b, l, r);
                if (task is not null) merged.Add(id, task);
            }

            // Reordering existing steps is independent of appending or deleting steps.
            Guid[] Remaining(IEnumerable<Guid> ids) => ids.Where(id => merged.ContainsKey(id) && prior.ContainsKey(id)).ToArray();
            var order = Get(Remaining(prior.Keys), Remaining(left.Keys), Remaining(right.Keys));
            return order.Concat(merged.Keys.Where(id => !prior.ContainsKey(id))).Select(id => merged[id]).ToArray();
        }
    }

    private static ScheduleItem MergeSchedule(Fields f, ScheduleItem b, ScheduleItem l, ScheduleItem r)
    {
        var completed = f.Get((b.CompletedOn, b.CompletedAt), (l.CompletedOn, l.CompletedAt), (r.CompletedOn, r.CompletedAt));
        var item = l with
        {
            Title = f.Get(b.Title, l.Title, r.Title),
            ScheduledOn = f.Get(b.ScheduledOn, l.ScheduledOn, r.ScheduledOn),
            DueOn = f.Get(b.DueOn, l.DueOn, r.DueOn),
            CreatedOn = f.Get(b.CreatedOn, l.CreatedOn, r.CreatedOn),
            CreatedAt = f.Get(b.CreatedAt, l.CreatedAt, r.CreatedAt),
            IsPriority = f.Get(b.IsPriority, l.IsPriority, r.IsPriority),
            CompletedOn = completed.CompletedOn, CompletedAt = completed.CompletedAt,
            Subtasks = f.Tasks(b.Subtasks, l.Subtasks, r.Subtasks),
            SubtasksExpanded = f.Get(b.SubtasksExpanded, l.SubtasksExpanded, r.SubtasksExpanded),
            TitleColor = f.Get(b.TitleColor, l.TitleColor, r.TitleColor)
        };
        if (item.ScheduledOn is null && !item.IsPriority) f.Conflict = true;
        return item;
    }

    private static Wish MergeWish(Fields f, Wish b, Wish l, Wish r) => l with
    {
        Title = f.Get(b.Title, l.Title, r.Title),
        Body = f.Get(b.Body, l.Body, r.Body),
        IsDone = f.Get(b.IsDone, l.IsDone, r.IsDone),
        SourceIdeaId = f.Get(b.SourceIdeaId, l.SourceIdeaId, r.SourceIdeaId),
        Subtasks = f.Tasks(b.Subtasks, l.Subtasks, r.Subtasks),
        SubtasksExpanded = f.Get(b.SubtasksExpanded, l.SubtasksExpanded, r.SubtasksExpanded)
    };

    private static WritingFile MergeFile(Fields f, WritingFile b, WritingFile l, WritingFile r) => l with
    {
        Name = f.Get(b.Name, l.Name, r.Name),
        Open = f.Get(b.Open, l.Open, r.Open),
        ParentId = f.Get(b.ParentId, l.ParentId, r.ParentId)
    };

    private static Idea MergeIdea(Fields f, Idea b, Idea l, Idea r) => l with
    {
        Title = f.Get(b.Title, l.Title, r.Title),
        Body = f.Get(b.Body, l.Body, r.Body),
        CreatedAt = f.Get(b.CreatedAt, l.CreatedAt, r.CreatedAt),
        CreatedOn = f.Get(b.CreatedOn, l.CreatedOn, r.CreatedOn),
        FileId = f.Get(b.FileId, l.FileId, r.FileId)
    };

    private static JournalEntry MergeJournal(Fields f, JournalEntry b, JournalEntry l, JournalEntry r) => l with
    {
        Title = f.Get(b.Title, l.Title, r.Title),
        Body = f.Get(b.Body, l.Body, r.Body),
        CreatedAt = f.Get(b.CreatedAt, l.CreatedAt, r.CreatedAt),
        CreatedOn = f.Get(b.CreatedOn, l.CreatedOn, r.CreatedOn),
        FileId = f.Get(b.FileId, l.FileId, r.FileId),
        Date = f.Get(b.Date, l.Date, r.Date),
        Project = f.Get(b.Project, l.Project, r.Project),
        Tags = f.Get(b.Tags, l.Tags, r.Tags)
    };

    private static ThemeSettings MergeTheme(Fields f, ThemeSettings b, ThemeSettings l, ThemeSettings r) =>
        new(f.Get(b.ColorMode, l.ColorMode, r.ColorMode), f.Get(b.FontTheme, l.FontTheme, r.FontTheme),
            f.Get(b.UiTheme, l.UiTheme, r.UiTheme));

    private static SavedLayout MergeLayout(Fields f, SavedLayout b, SavedLayout l, SavedLayout r)
    {
        // The three panels share edges, so changes to the split must travel together.
        var panes = f.Get((b.Calendar, b.Priority, b.Wishes), (l.Calendar, l.Priority, l.Wishes),
            (r.Calendar, r.Priority, r.Wishes));
        return new(f.Get(b.Window, l.Window, r.Window), panes.Calendar, panes.Priority, panes.Wishes)
        {
            BackgroundTransparency = f.Get(b.BackgroundTransparency, l.BackgroundTransparency, r.BackgroundTransparency)
        };
    }

    private static T Copy<T>(T value) where T : class, IEntry
    {
        static Subtask[] Steps(Subtask[] tasks) => tasks.Select(t => t with { Id = Guid.NewGuid() }).ToArray();
        IEntry copy = value switch
        {
            ScheduleItem s => s with { Id = Guid.NewGuid(), Subtasks = Steps(s.Subtasks) },
            Wish w => w with { Id = Guid.NewGuid(), Subtasks = Steps(w.Subtasks) },
            JournalEntry j => j with { Id = Guid.NewGuid(), Tags = [.. j.Tags] },
            Idea i => i with { Id = Guid.NewGuid() },
            _ => throw new InvalidOperationException("복사할 수 없는 항목입니다.")
        };
        return (T)copy;
    }

    private static string Title(IEntry entry) => entry switch
    {
        ScheduleItem item => item.Title,
        Wish wish => wish.Title,
        IWritingNode node => node.Label,
        _ => "기록"
    };

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Day(DateOnly? day) => day is DateOnly date ? Iso(date) : "없음";
    private static string ShortId(Guid id) => id.ToString("N")[..8];
    private static string Location(Guid? id) => id is Guid parent ? "파일 " + ShortId(parent) : "최상위";
    private static string OrderTitle(string key) => key switch
    {
        "priority" => "우선 할 일 순서",
        "priority-done" => "완료한 우선 할 일 순서",
        "wishes" => "하고 싶은 일 순서",
        "wishes-done" => "완료한 일 순서",
        _ when key.StartsWith("day-", StringComparison.Ordinal) => key[4..] + " 일정 순서",
        _ => (key.EndsWith("/root", StringComparison.Ordinal) ? "최상위" : "파일 " + key.Split('/')[^1]) +
            (key.StartsWith("tree/", StringComparison.Ordinal) ? " 파일과 글 순서" : " 글 순서")
    };

    private static string Steps(Subtask[] tasks, bool expanded) =>
        (expanded ? "세부 작업 펼침" : "세부 작업 접힘") +
        string.Concat(tasks.Select(t => "\n" + (t.IsDone ? "☑ " : "☐ ") + t.Title));

    private static string Bounds(Pane p) => $"{p.X:g6}, {p.Y:g6} · {p.Width:g6} × {p.Height:g6}";

    private static string Describe(object? value) => value switch
    {
        null => "항목 없음 (삭제 또는 미등록)",
        ScheduleItem s => $"{s.Title} · {s.TitleColor ?? "기본색"}\n일정 {Day(s.ScheduledOn)} · 마감 {Day(s.DueOn)}" +
            $"\n{(s.IsPriority ? "우선 할 일" : "일반 일정")} · 완료 {Day(s.CompletedOn)} {s.CompletedAt:HH:mm:ss}\n" +
            Steps(s.Subtasks, s.SubtasksExpanded),
        Wish w => $"{w.Title} · {(w.IsDone ? "완료" : "미완료")}\n{w.Body}\n" + Steps(w.Subtasks, w.SubtasksExpanded),
        JournalEntry j => $"{j.Title} · {Iso(j.Date)} · {Location(j.FileId)}\n{j.Project} · {string.Join(", ", j.Tags)}\n{j.Body}",
        Idea i => $"{i.Title} · {Location(i.FileId)}\n{i.Body}",
        WritingFile f => $"{f.Name} · {(f.Open ? "펼침" : "접힘")}\n상위 위치 · {Location(f.ParentId)}",
        Guid[] order => order.Length == 0 ? "기본 순서" : string.Join(" → ", order.Select(ShortId)),
        ThemeSettings t => $"색상 {t.ColorMode} · 글꼴 {t.FontTheme} · 화면 {t.UiTheme}",
        SavedLayout l => $"창 {Bounds(l.Window)} · 배경 투명도 {l.BackgroundTransparency}%\n달력 {Bounds(l.Calendar)}\n우선 할 일 {Bounds(l.Priority)}\n하고 싶은 일 {Bounds(l.Wishes)}",
        _ => value.ToString() ?? ""
    };
}

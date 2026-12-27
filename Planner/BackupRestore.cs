namespace Planner;

internal enum RestoreMode { Merge, Overwrite, Copy }

internal static class BackupRestore
{
    public static PlannerData Apply(PlannerData current, PlannerData source, SyncScope scope, RestoreMode mode)
    {
        CloudJson.Validate(current);
        CloudJson.Validate(source);
        if ((scope & ~SyncScope.All) != 0) throw new ArgumentOutOfRangeException(nameof(scope));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (scope == SyncScope.None) return current;

        bool Selected(SyncScope group) => (scope & group) != 0;
        bool overwrite = mode == RestoreMode.Overwrite;
        var imported = new Dictionary<Guid, Guid>();

        T[] Restore<T>(T[] local, T[] incoming, Func<T, SyncScope> group, Func<T, T> copy) where T : IEntry
        {
            var kept = local.Where(row => !overwrite || !Selected(group(row))).ToList();
            var existing = mode == RestoreMode.Merge ? kept.Select(row => row.Id).ToHashSet() : null;
            var additions = incoming.Where(row => Selected(group(row)) &&
                existing?.Contains(row.Id) != true).ToArray();
            if (additions.Length == 0 && kept.Count == local.Length) return local;

            // Assign every folder ID before resolving parents, even for child-first input.
            foreach (var row in additions)
                imported.Add(row.Id, mode == RestoreMode.Copy ? Guid.NewGuid() : row.Id);
            foreach (var row in additions)
                kept.Add(mode == RestoreMode.Copy ? copy(row) : row);
            return kept.ToArray();
        }

        Guid? FolderId(Guid? original) => original is Guid id ? imported[id] : null;
        static Subtask[] CopySteps(Subtask[] steps) =>
            steps.Select(step => step with { Id = Guid.NewGuid() }).ToArray();

        var files = Restore(current.Files, source.Files, f => f.Journal ? SyncScope.Journal : SyncScope.Ideas,
            f => f with { Id = imported[f.Id], ParentId = FolderId(f.ParentId) });
        var ideas = Restore(current.Ideas, source.Ideas, _ => SyncScope.Ideas,
            i => i with { Id = imported[i.Id], FileId = FolderId(i.FileId) });
        var ideaIds = ideas.Select(i => i.Id).ToHashSet();

        Guid? IdeaId(Guid? original)
        {
            if (original is not Guid id) return null;
            var target = imported.GetValueOrDefault(id, id);
            return ideaIds.Contains(target) ? target : null;
        }

        var result = current with
        {
            Files = files,
            Ideas = ideas,
            Journal = Restore(current.Journal, source.Journal, _ => SyncScope.Journal,
                j => j with { Id = imported[j.Id], FileId = FolderId(j.FileId), Tags = [.. j.Tags] }),
            Schedule = Restore(current.Schedule, source.Schedule, _ => SyncScope.Schedule,
                s => s with { Id = imported[s.Id], Subtasks = CopySteps(s.Subtasks) }),
            Wishes = Restore(current.Wishes, source.Wishes, _ => SyncScope.Wishes,
                w => w with { Id = imported[w.Id], Subtasks = CopySteps(w.Subtasks), SourceIdeaId = IdeaId(w.SourceIdeaId) })
        };

        if (Selected(SyncScope.Schedule))
        {
            var colors = new Dictionary<DateOnly, string>(overwrite ? source.DayColors : current.DayColors);
            if (!overwrite)
                foreach (var pair in source.DayColors) colors.TryAdd(pair.Key, pair.Value);
            result = result with
            {
                DayColors = colors,
                RecentColor = overwrite ? source.RecentColor : current.RecentColor ?? source.RecentColor
            };
        }

        // The Settings checkbox applies both saved values, including defaults, in every mode.
        if (Selected(SyncScope.Settings))
            result = result with { Theme = source.Theme, Layout = source.Layout };

        if (Selected(SyncScope.Records))
            result = result with { Orders = RestoreOrders(current, source, scope, mode, imported) };
        CloudJson.Validate(result);
        return result;
    }

    private static Dictionary<string, Guid[]> RestoreOrders(PlannerData current, PlannerData source,
        SyncScope scope, RestoreMode mode, Dictionary<Guid, Guid> imported)
    {
        bool Selected(string key) => (CloudJson.OrderScope(key) & scope) != 0;
        var orders = new Dictionary<string, Guid[]>(current.Orders);
        if (mode == RestoreMode.Overwrite)
            foreach (var key in current.Orders.Keys.Where(Selected)) orders.Remove(key);

        foreach (var (key, ids) in source.Orders)
        {
            if (!Selected(key)) continue;
            if (mode == RestoreMode.Overwrite)
            {
                orders[key] = [.. ids];
                continue;
            }

            var target = key;
            if (mode == RestoreMode.Copy && key.Contains('/'))
            {
                // Both journal/<folder> and tree/journal/<folder> (and ideas) are in use.
                int start = key.LastIndexOf('/') + 1;
                var parent = key[start..];
                if (parent != "root")
                {
                    if (!Guid.TryParse(parent, out var oldId) || !imported.TryGetValue(oldId, out var newId)) continue;
                    target = key[..start] + newId;
                }
            }

            // Deleted/hidden rows may still appear in an order. Only append new rows.
            var additions = ids.Where(imported.ContainsKey).Select(id => imported[id]).ToArray();
            if (additions.Length > 0)
                orders[target] = (orders.GetValueOrDefault(target) ?? []).Union(additions).ToArray();
        }
        return orders;
    }
}

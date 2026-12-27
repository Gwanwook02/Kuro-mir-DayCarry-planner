using System.IO;

namespace Planner;

internal sealed record DeletedRecord(Guid Id, string Group, string Title, DateTimeOffset At, PlannerData Record);

// Store a recovery copy before replacing planner.json. If replacement fails,
// the original id still exists and the redundant copy is never offered.
internal sealed class PlannerTrash(PlannerStore store, SecretStore secrets)
{
    private const string Key = "trash-v1";
    private static IEnumerable<IEntry> Rows(PlannerData d) =>
        d.Schedule.Cast<IEntry>().Concat(d.Wishes).Concat(d.Journal).Concat(d.Ideas);

    public IReadOnlyList<DeletedRecord> List()
    {
        var saved = secrets.Read<DeletedRecord[]>(Key) ?? [];
        if (saved.Length == 0) return [];
        var live = Rows(store.Data).Select(r => r.Id).ToHashSet();
        var keep = saved.Where(r => r.At > DateTimeOffset.Now.AddDays(-30) && !live.Contains(r.Id)).ToArray();
        if (keep.Length < saved.Length) Save(keep);
        return keep;
    }

    private void Save(DeletedRecord[] records)
    {
        if (records.Length == 0) secrets.Delete(Key);
        else secrets.Write(Key, records);
    }

    public void Capture(PlannerData oldData, PlannerData current)
    {
        if (oldData.Schedule == current.Schedule && oldData.Wishes == current.Wishes &&
            oldData.Journal == current.Journal && oldData.Ideas == current.Ideas) return;
        var live = Rows(current).Select(e => e.Id).ToHashSet();
        var now = DateTimeOffset.Now;
        var deleted = Rows(oldData).Where(e => !live.Contains(e.Id)).Select(e => e switch
        {
            JournalEntry j => new DeletedRecord(j.Id, "개발 일지", j.Title, now, new() { Journal = [j] }),
            Idea i => new DeletedRecord(i.Id, "아이디어", i.Title, now, new() { Ideas = [i] }),
            ScheduleItem s => new DeletedRecord(s.Id, "일정", s.Title, now, new() { Schedule = [s] }),
            Wish w => new DeletedRecord(w.Id, "하고 싶은 일", w.Title, now, new() { Wishes = [w] }),
            _ => throw new InvalidDataException()
        }).ToArray();
        if (deleted.Length == 0) return;
        try { Save([..deleted, ..List()]); }
        catch (Exception ex) { throw new IOException("휴지통에 안전하게 보관할 수 없어 삭제하지 않았습니다.", ex); }
    }

    public void Purge(Guid? id) => Save(List().Where(r => id.HasValue && r.Id != id).ToArray());

    public void Restore(Guid id)
    {
        var row = List().First(r => r.Id == id).Record;
        store.Update(d =>
        {
            Guid? Parent(Guid? parent, bool journal) =>
                d.Files.Any(f => f.Journal == journal && f.Id == parent) ? parent : null;
            var restored = d with
            {
                Schedule = [..d.Schedule, ..row.Schedule],
                Wishes = [..d.Wishes, ..row.Wishes],
                Journal = [..d.Journal, ..row.Journal.Select(j => j with { FileId = Parent(j.FileId, true) })],
                Ideas = [..d.Ideas, ..row.Ideas.Select(i => i with { FileId = Parent(i.FileId, false) })]
            };
            CloudJson.Validate(restored);
            return restored;
        });
        Purge(id);
    }
}

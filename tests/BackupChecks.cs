using System.Text;
using System.Text.Json;

namespace PlannerQa;

internal static class BackupChecks
{
    public static void Run(Case c)
    {
        var archive = new BackupArchive(c.Folder);
        var data = Sample();
        var password = "백업 " + Guid.NewGuid();
        var plain = archive.Create(data, "수동");
        var encrypted = archive.Create(data, "복원 전", password);
        c.Check(Path.GetDirectoryName(plain.Path) == Path.Combine(c.Folder, "Backups") &&
            Path.GetExtension(plain.Path) == ".daycarry" && !archive.IsEncrypted(plain.Path) &&
            archive.IsEncrypted(encrypted.Path), "Backup folder, extension and encryption flags");
        var listed = archive.List();
        c.Check(listed.Count == 2 && listed.Contains(plain) && listed.Contains(encrypted) &&
            listed[0].CreatedAt >= listed[1].CreatedAt, "List backup metadata in descending time order");
        c.Check(Json(archive.Read(plain.Path)) == Json(data), "Plain backup round trip");
        var portable = Path.Combine(c.Folder, "portable.daycarry");
        File.Copy(encrypted.Path, portable);
        var restored = new BackupArchive(Path.Combine(c.Folder, "other")).Read(portable, password);
        c.Check(Json(restored) == Json(data), "Encrypted backup readable from a different directory");
        Reject(c, () => archive.Read(portable), "Missing password");
        Reject(c, () => archive.Read(portable, password + "!"), "Wrong password");

        var legacy = Path.Combine(c.Folder, "legacy.json");
        var id = Guid.NewGuid();
        File.WriteAllText(legacy, JsonSerializer.Serialize(new
        {
            Version = 1, Ideas = new[] { new { Id = id, Title = "이전 기록", Body = "" } }
        }), Encoding.UTF8);
        c.Check(!archive.IsEncrypted(legacy) && archive.Read(legacy).Ideas.Single().Id == id,
            "Legacy UTF-8 planner.json with BOM and missing optional fields");
        File.WriteAllText(legacy, """{"Version":1,"Other":[]}""");
        Reject(c, () => archive.Read(legacy), "Unrelated JSON cannot overwrite a planner");
        File.WriteAllText(legacy, """{"Version":1,"Ideas":null}""");
        Reject(c, () => archive.Read(legacy), "Invalid planner data");
        using (var stream = File.OpenWrite(legacy)) stream.SetLength(34 * 1024 * 1024);
        Reject(c, () => archive.Read(legacy), "Oversized input");

        var damage = Path.Combine(archive.Folder, "broken.daycarry");
        foreach (var backup in new[] { plain, encrypted })
        {
            var bytes = File.ReadAllBytes(backup.Path);
            bytes[^1] ^= 1;
            File.WriteAllBytes(damage, bytes);
            Reject(c, () => archive.Read(damage, password), "Damaged " + backup.Kind);
        }
        File.WriteAllText(damage, "DAYCARRY1");
        c.Check(archive.List().Count == 2, "Unreadable header does not hide other backups");

        var old = archive.Create(data, "자동");
        var fresh = archive.Create(data, "자동");
        var sync = archive.Create(data, "동기화 전");
        foreach (var backup in new[] { old, plain, encrypted, sync })
            File.SetLastWriteTimeUtc(backup.Path, DateTime.UtcNow.AddDays(-40));
        archive.Prune(30);
        c.Check(!File.Exists(old.Path) && new[] { fresh, plain, encrypted, sync }.All(b => File.Exists(b.Path)) &&
            File.Exists(damage), "Prune only expired automatic backups");

        Restore(c, restored);
    }

    private static void Restore(Case c, PlannerData data)
    {
        var before = Json(data);
        var copy = BackupRestore.Apply(data, data, SyncScope.Records, RestoreMode.Copy);
        var idea = copy.Ideas.Last();
        var child = copy.Files.Single(f => f.Id == idea.FileId);
        var parent = copy.Files.Single(f => f.Id == child.ParentId);
        var journal = copy.Journal.Last();
        var wish = copy.Wishes.Last();
        var task = copy.Schedule.Last();
        c.Check(copy.Files.Length == 6 && !data.Files.Any(f => f.Id == parent.Id || f.Id == child.Id ||
            f.Id == journal.FileId) && copy.Files.Any(f => f.Journal && f.Id == journal.FileId),
            "Copy remaps nested and journal folders even when the child appears first");
        c.Check(idea.Id != data.Ideas[0].Id && wish.SourceIdeaId == idea.Id &&
            journal.Id != data.Journal[0].Id && journal.CreatedOn == data.Journal[0].CreatedOn,
            "Copy preserves writing dates and links a copied wish to its copied idea");
        c.Check(task.Id != data.Schedule[0].Id && wish.Id != data.Wishes[0].Id &&
            task.Subtasks[0].Id != data.Schedule[0].Subtasks[0].Id &&
            wish.Subtasks[0].Id != data.Wishes[0].Subtasks[0].Id, "Copy remaps both sets of subtasks");
        c.Check(copy.Orders["tree/ideas/root"].Last() == parent.Id &&
            copy.Orders["tree/ideas/" + parent.Id].Single() == child.Id &&
            copy.Orders["ideas/" + child.Id].Single() == idea.Id &&
            copy.Orders["tree/journal/" + journal.FileId].Single() == journal.Id &&
            copy.Orders["priority"].Last() == task.Id && copy.Orders["wishes"].Last() == wish.Id,
            "Remap both writing order formats and append copied schedule and wish order");
        var one = BackupRestore.Apply(data, data, SyncScope.Wishes, RestoreMode.Copy);
        c.Check(one.Ideas.Length == 1 && one.Wishes.Last().SourceIdeaId == data.Ideas[0].Id,
            "Copying wishes alone can link to a retained idea");

        var local = data with
        {
            Ideas = [data.Ideas[0] with { Title = "기존" }],
            Theme = new ThemeSettings("paper"), Layout = SavedLayout.Split(default, .65, .45),
            DayColors = [], RecentColor = "#123456"
        };
        var merge = BackupRestore.Apply(local, copy, SyncScope.All, RestoreMode.Merge);
        c.Check(merge.Ideas.Length == 2 && merge.Ideas[0].Title == "기존" && merge.Ideas[1].Id == idea.Id &&
            merge.Files.Length == 6 && merge.Orders["tree/ideas/root"].Length == 2 &&
            merge.Theme == copy.Theme && merge.Layout == copy.Layout && merge.DayColors.Count == 1,
            "Merge retains existing IDs, adds missing data and applies selected settings");
        var replace = BackupRestore.Apply(local, new PlannerData(), SyncScope.Ideas, RestoreMode.Overwrite);
        c.Check(replace.Ideas.Length == 0 && replace.Files.Single().Journal && replace.Journal.Length == 1 &&
            replace.Orders.Keys.All(k => !k.Contains("ideas/")) && replace.Wishes.SequenceEqual(local.Wishes) &&
            replace.Theme == local.Theme, "Selective overwrite removes only selected folders, orders and records");
        foreach (var mode in Enum.GetValues<RestoreMode>())
        {
            var settings = BackupRestore.Apply(local, data, SyncScope.Settings, mode);
            c.Check(settings.Theme == data.Theme && settings.Layout == data.Layout &&
                settings.RecentColor == local.RecentColor && settings.DayColors.Count == 0 &&
                settings.Ideas[0].Title == "기존", $"{mode} applies selected theme and layout only");
            var defaults = BackupRestore.Apply(local, new PlannerData(), SyncScope.Settings, mode);
            c.Check(defaults.Theme is null && defaults.Layout is null, $"{mode} restores default settings");
            var records = BackupRestore.Apply(local, data, SyncScope.Records, mode);
            c.Check(records.Theme == local.Theme && records.Layout == local.Layout,
                $"{mode} preserves theme and layout when Settings is unchecked");
        }
        var schedule = BackupRestore.Apply(local, data, SyncScope.Schedule, RestoreMode.Overwrite);
        c.Check(schedule.RecentColor == data.RecentColor && schedule.DayColors.Count == 1 &&
            schedule.Theme == local.Theme, "Calendar colors follow the schedule scope");
        Reject(c, () => BackupRestore.Apply(local, data with { Files = [] }, SyncScope.Ideas, RestoreMode.Copy),
            "Missing parent detected before remapping");
        c.Check(Json(data) == before, "Restore does not mutate the original snapshot");
    }

    private static PlannerData Sample()
    {
        var day = new DateOnly(2026, 1, 1);
        var parent = new WritingFile(Guid.NewGuid(), "상위", false, true);
        var child = new WritingFile(Guid.NewGuid(), "하위", false, false) { ParentId = parent.Id };
        var folder = new WritingFile(Guid.NewGuid(), "일지", true, true);
        var idea = new Idea(Guid.NewGuid(), "생각", "본문") { FileId = child.Id };
        var journal = new JournalEntry(Guid.NewGuid(), day, "개발", "", "", ["태그"])
            { FileId = folder.Id, CreatedOn = day.AddDays(-1) };
        var wish = new Wish(Guid.NewGuid(), "희망", "", false, idea.Id) { Subtasks = [new(Guid.NewGuid(), "첫 단계", false)] };
        var task = new ScheduleItem(Guid.NewGuid(), "일정", day, null, day, DateTimeOffset.Now, true, null,
            [new(Guid.NewGuid(), "세부", true)]);
        return new PlannerData
        {
            Schedule = [task], Wishes = [wish], Journal = [journal], Ideas = [idea], Files = [child, parent, folder],
            Theme = new ThemeSettings(), Layout = SavedLayout.Default,
            DayColors = new() { [day] = "#123456" }, RecentColor = "#654321",
            Orders = new()
            {
                ["tree/ideas/root"] = [parent.Id], ["tree/ideas/" + parent.Id] = [child.Id],
                ["ideas/" + child.Id] = [idea.Id], ["tree/journal/" + folder.Id] = [journal.Id],
                ["priority"] = [task.Id], ["wishes"] = [wish.Id]
            }
        };
    }

    private static string Json(PlannerData data) => JsonSerializer.Serialize(data, CloudJson.Options);

    private static void Reject(Case c, Action action, string assertion)
    {
        try { action(); c.Check(false, assertion); }
        catch (InvalidDataException) { c.Check(true, assertion); }
    }
}

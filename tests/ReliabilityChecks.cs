using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media.Imaging;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class ReliabilityChecks
{
    public static void Recovery(Case c)
    {
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(c.StorePath)!).FullName;
        foreach (var (name, json) in new (string, string)[]
        {
            ("truncated", """{"Version":1,"Ideas":["""),
            ("unrelated", """{"test":1}"""),
            ("missing version", """{"Schedule":[]}"""),
            ("future version", """{"Version":2,"Ideas":[]}"""),
            ("null list", """{"Version":1,"Journal":null}"""),
            ("missing row", """{"Version":1,"Wishes":[null]}"""),
            ("duplicate list", """{"Version":1,"Ideas":[{}],"Ideas":[]}"""),
            ("duplicate order", """{"Version":1,"Orders":{"ideas/root":["b6c4dbb0-4311-43fa-8a79-72f4c2c52b3d","b6c4dbb0-4311-43fa-8a79-72f4c2c52b3d"]}}""")
        })
        {
            File.WriteAllText(c.StorePath, json);
            bool blocked = false;
            try { using var invalid = new PlannerStore(dir); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException) { blocked = true; }
            c.Check(blocked && File.ReadAllText(c.StorePath) == json, "Reject damaged local input without rewriting it: " + name);
        }
        File.WriteAllText(c.StorePath, """{"Version":1,"Wishes":[]}""");
        var row = new Idea(Guid.NewGuid(), "작업", "저장 전");
        using (var store = new PlannerStore(dir))
        {
            store.Update(d => d.Put(row));
            var blocked = false;
            try { using var second = new PlannerStore(dir); }
            catch (PlannerAlreadyOpenException) { blocked = true; }
            c.Check(blocked, "Concurrent open cannot replace an active store");
            using var service = new SyncService(store, () => false);
            var before = File.ReadAllBytes(c.StorePath);
            bool failed = false;
            using (File.Open(c.StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { store.Update(d => d with { Ideas = [] }); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
            }
            c.Check(failed && store.Data.Ideas.Length == 1 && before.SequenceEqual(File.ReadAllBytes(c.StorePath))
                && service.Trash.List().Count == 0 && !Directory.EnumerateFiles(dir, "*.tmp").Any(),
                "Blocked replacement retains disk, memory and trash state");
            store.Update(d => d.Put(row with { Body = "저장 후" }));
        }
        using var reopened = new PlannerStore(dir);
        c.Check(reopened.Data.Ideas.Single().Body == "저장 후", "Write retry survives reopening");
        var secrets = new SecretStore(dir);
        const string key = "sync-settings-v1";
        foreach (var broken in new SyncPreferences[]
        {
            new() { PendingCopies = null! }, new() { History = null! }, new() { KeepDays = -1 },
            new() { BackupMinutes = 0 }, new() { SyncMinutes = -1 }, new() { History = [null!] }
        })
        {
            secrets.Write(key, broken);
            bool paused = false;
            try
            {
                using var active = new SyncService(reopened, () => true);
                paused = active.Attention && !active.Settings.AutoBackup && !active.Settings.Automatic;
            }
            catch (NullReferenceException) { }
            c.Check(paused, "Invalid settings pause scheduled work and allow recovery",
                broken.PendingCopies == null ? "missing queue" : broken.History == null ? "missing history" :
                broken.History.Length > 0 ? "missing activity" : $"keep={broken.KeepDays} backup={broken.BackupMinutes} sync={broken.SyncMinutes}");
        }
        secrets.Write(key, new SyncPreferences { AutoBackup = false });
        using var normal = new SyncService(reopened, () => true);
        normal.CheckScheduleAsync().GetAwaiter().GetResult();
        c.Check(!normal.Attention && normal.Backups.List().Count == 0, "Disabled automatic backup stays off after restart");
    }

    public static void Load(Case c)
    {
        var dir = Path.GetDirectoryName(c.StorePath)!;
        var rows = Enumerable.Range(0, 10000).Select(i => new Idea(Guid.NewGuid(), $"글 {i}", new string('가',100))).ToArray();
        var watch = Stopwatch.StartNew();
        using (var store = new PlannerStore(dir)) store.Update(d => d with { Ideas = rows });
        using var reopened = new PlannerStore(dir);
        var saved = watch.ElapsedMilliseconds;
        c.Check(reopened.Data.Ideas.SequenceEqual(rows), "10,000 Korean records survive reopening");
        var archive = new BackupArchive(dir);
        var password = Guid.NewGuid().ToString("N");
        var backup = archive.Create(reopened.Data,"수동",password);
        c.Check(archive.Read(backup.Path,password).Ideas.SequenceEqual(rows), "10,000 encrypted records round trip");
        c.Note($"LOAD bytes={new FileInfo(c.StorePath).Length} save+read={saved}ms encrypt+restore={watch.ElapsedMilliseconds-saved}ms");
        var cycle = Path.Combine(c.Folder, "cycles");
        for (int i=0; i<100; i++)
        {
            using var next = new PlannerStore(cycle);
            next.Update(d => d.Put(rows[i]));
        }
        using var final = new PlannerStore(cycle);
        c.Check(final.Data.Ideas.Select(r=>r.Id).SequenceEqual(rows.Take(100).Select(r=>r.Id)) &&
            !Directory.EnumerateFiles(cycle,"*.tmp").Any(), "100 close and reopen cycles keep order and leave no temporary files");
    }

    public static void Scaling(Case c)
    {
        c.Open(1024,710);
        foreach (var (width,height,scale) in new[]{(1366,768,1.0),(1920,1080,1.25),(1920,1080,1.5),(1920,1080,2.0)})
        {
            var w=c.Main;
            w.Width=width/scale;
            w.Height=height/scale;
            Settle(w);
            var v=(FrameworkElement)w.Content;
            var bmp=new RenderTargetBitmap((int)(v.ActualWidth*scale),(int)(v.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            bmp.Render(v);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream=File.Create(Path.Combine(c.Folder,$"main-{scale*100:0}.png"));
            png.Save(stream);
            c.Check(Reachable(Named(w,"OptionsButton"),w) && Reachable(Named(w,"PriorityOpen"),w)
                && LayoutChecks.Panes(w).All(r=>r.Width>0 && r.Height>0),
                $"Calendar and actions at simulated {width}x{height} {scale*100:0}%");
        }
    }
}

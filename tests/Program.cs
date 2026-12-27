global using System.IO;
global using System.Windows;
global using System.Windows.Automation;
global using System.Windows.Controls;
global using System.Windows.Input;
global using System.Windows.Media;
global using Planner;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PlannerQa;

internal static class Program
{
    private static readonly Dictionary<string, Action<Case>> Scenarios = new()
    {
        ["security"] = SecurityChecks.Run,
        ["recovery"] = ReliabilityChecks.Recovery, ["load"] = ReliabilityChecks.Load,
        ["scaling"] = ReliabilityChecks.Scaling,
        ["two-stores"] = SyncChecks.TwoStores,
        ["cloud-ui"] = SyncChecks.Window, ["sync-engine"] = SyncChecks.Engine,
        ["backup"] = BackupChecks.Run, ["notion"] = NotionChecks.Run,
        ["folder-backup"] = FolderBackupChecks.Run,
        ["T12"] = ThemeChecks.Axes, ["T13"] = ThemeChecks.Cancel, ["T14"] = ThemeChecks.Restart,
        ["T15"] = ThemeChecks.Pair, ["T16"] = ThemeChecks.Dialogs,
        ["writing-delete"] = ChangeChecks.Deletion, ["wish-steps"] = ChangeChecks.Wishes,
        ["priority-thread"] = ThreadChecks.Priority, ["priority-expiry"] = ThreadChecks.Expiry,
        ["palette-orders"] = PaletteOrderChecks.Agenda, ["file-trees"] = PaletteOrderChecks.Trees,
        ["journal-moves"] = c => WritingMoveChecks.Moves(c, true), ["idea-moves"] = c => WritingMoveChecks.Moves(c, false),
        ["screenshot"] = CalendarChecks.Screenshot, ["toolbar"] = ShellChecks.Toolbar, ["month"] = ShellChecks.Month,
        ["responsive"] = ShellChecks.Responsive, ["old-default"] = LayoutChecks.OldDefault,
        ["desktop"] = LayoutChecks.Desktop,
        ["stacking"] = StackingChecks.Run,
        ["layout-cancel"] = LayoutChecks.Cancel, ["layout-save"] = LayoutChecks.SaveAndReopen,
        ["layout-close"] = LayoutChecks.CloseDraft,
        ["journal"] = RecordChecks.Journal, ["ideas"] = RecordChecks.Ideas,
        ["legacy-idea"] = RecordChecks.LegacyIdea, ["journal-filters"] = RecordChecks.Filters,
        ["overnight-journal"] = c => ClockChecks.Overnight(c, true), ["overnight-idea"] = c => ClockChecks.Overnight(c, false),
        ["calendar-dialogs"] = CalendarChecks.Dialogs, ["calendar-overflow"] = CalendarChecks.Overflow
    };

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var run = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Parent!.Parent!.Parent!;
        if (!File.Exists(Path.Combine(run.FullName, "source-hashes.json"))) return 64;
        if (args is ["--published-smoke"]) return PrivateDesktop.SmokeTest(run);
        if (args is ["--isolated-suite", .. var requested])
        {
            if (requested.Any(name => !Scenarios.ContainsKey(name))) return 64;
            return Suite(run.FullName, requested.Length > 0 ? requested : Scenarios.Keys.ToArray());
        }
        if (args is not ["--case", var name, var desktop] || !Scenarios.TryGetValue(name, out var check)) return 64;
        var folder = Path.Combine(run.FullName, name);
        Directory.CreateDirectory(folder);
        using var log = new StreamWriter(Path.Combine(folder, "assertions.txt"), append: false, new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            PrivateDesktop.VerifyChild(desktop);
            // Use the same compiled theme as App.xaml. The production startup routine opens the account store.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(new Uri("/MySchedule;component/Charcoal.xaml", UriKind.Relative));
            using var test = new Case(folder, log);
            test.Note($"{name} | {Thread.CurrentThread.GetApartmentState()} | {desktop} | {DateTimeOffset.Now:O}");
            check(test);
            return test.Failures == 0 ? 0 : 1;
        }
        catch (Exception error) { log.WriteLine("ERROR " + error); return 1; }
    }

    private static int Suite(string root, string[] cases)
    {
        using var log = new StreamWriter(Path.Combine(root, "results.txt"), append: false, new UTF8Encoding(false)) { AutoFlush = true };
        void Report(string line) { log.WriteLine(line); Console.WriteLine(line); }
        try
        {
            using var desktop = new PrivateDesktop();
            int passed = 0, failed = 0, exceptions = 0, goodCases = 0;
            foreach (var name in cases)
            {
                Report($"[{name}]");
                var exit = desktop.Run(name);
                var path = Path.Combine(root, name, "assertions.txt");
                if (File.Exists(path))
                {
                    foreach (var line in File.ReadAllLines(path))
                    {
                        Report(line);
                        if (line.StartsWith("PASS ")) passed++;
                        if (line.StartsWith("FAIL ")) failed++;
                        if (line.StartsWith("ERROR ")) exceptions++;
                    }
                }
                if (exit == 0) goodCases++;
                else if (exit == 124) Report("TIMEOUT worker exceeded 40 seconds");
                else Report($"Worker exit {exit}");
            }
            Report($"{goodCases}/{cases.Length} scenarios passed | {passed} assertions passed | {failed} failed | {exceptions} errors");
            return goodCases == cases.Length ? 0 : 1;
        }
        catch (Exception error) { Report("ERROR " + error); return 1; }
    }
}

internal sealed class Case(string folder, TextWriter log) : IDisposable
{
    public string Folder => folder;
    public string StorePath => Path.Combine(folder, "data", "planner.json");
    private IDisposable? store;
    public MainWindow Main { get; private set; } = null!;
    public int Failures { get; private set; }
    public void Note(string text) => log.WriteLine("INFO " + text);
    public void Check(bool pass, string assertion, string detail = "")
    {
        log.WriteLine((pass ? "PASS " : "FAIL ") + assertion + (detail.Length == 0 ? "" : " | " + detail));
        if (!pass) Failures++;
    }
    public void Seed(object fixture)
    {
        if (store != null || File.Exists(StorePath)) throw new InvalidOperationException("Seed requires a fresh fixture.");
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, JsonSerializer.Serialize(fixture));
    }
    public JsonObject Data => JsonNode.Parse(File.ReadAllText(StorePath))!.AsObject();
    public JsonObject[] Rows(string collection) => Data[collection]!.AsArray().Select(row => row!.AsObject()).ToArray();
    public JsonObject Row(string collection, string title) => Rows(collection).Single(row => (string?)row["Title"] == title);

    public void Open(double? width = null, double? height = null)
    {
        if (store != null) throw new InvalidOperationException("A window is already open.");
        // Reflection is confined to composing the internal store and its window. All actions use the public control tree.
        var storeType = typeof(MainWindow).Assembly.GetType("Planner.PlannerStore", throwOnError: true)!;
        store = (IDisposable)Activator.CreateInstance(storeType, Path.GetDirectoryName(StorePath)!)!;
        Main = (MainWindow)Activator.CreateInstance(typeof(MainWindow), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, [store], null)!;
        if (width.HasValue) Main.Width = width.Value;
        if (height.HasValue) Main.Height = height.Value;
        Main.ShowInTaskbar = false;
        Main.Show();
        UiDriver.Settle(Main);
    }
    public void Close()
    {
        if (store is null) return;
        if (Main?.IsVisible == true) Main.Close();
        UiDriver.Drain();
        store.Dispose();
        store = null;
    }
    public void Dispose() => Close();
}

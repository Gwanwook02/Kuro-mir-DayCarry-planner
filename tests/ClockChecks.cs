using System.Globalization;
using System.Reflection;
using System.Windows.Threading;
using static PlannerQa.RecordChecks;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class ClockChecks
{
    // This clock is passed through the shipping editor constructor. It changes neither the OS clock nor Planner code.
    private sealed class Clock(DateTimeOffset local) : TimeProvider
    {
        public DateTimeOffset Local { get; set; } = local;
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("PlannerQA-KST", TimeSpan.FromHours(9), "KST", "KST");
        public override DateTimeOffset GetUtcNow() => Local.ToUniversalTime();
    }
    public static void Overnight(Case c, bool journal)
    {
        var opened = Today.AddDays(-8);
        var saved = opened.AddDays(1);
        var prior = new DateTimeOffset(opened.ToDateTime(new TimeOnly(23, 59, 55)), TimeSpan.FromHours(9));
        var clock = new Clock(prior);
        var saveStamp = new DateTimeOffset(saved.ToDateTime(new TimeOnly(0, 5)), TimeSpan.FromHours(9));
        string title = journal ? "자정을 넘긴 일지" : "자정을 넘긴 아이디어";
        const string body = "어제 시작한 초안을 오늘 처음 저장한다.";
        var recordDate = opened.AddDays(-11);
        c.Open(1024, 710);
        // The normal New/Edit buttons are covered separately. Only this case composes the real editor with its optional clock.
        var type = typeof(MainWindow).Assembly.GetType("Planner.WritingEditor", throwOnError: true)!;
        var ctor = type.GetConstructors().Single(k => k.GetParameters().Last().ParameterType == typeof(TimeProvider));
        var saveType = ctor.GetParameters()[3].ParameterType;
        var saveMethod = typeof(MainWindow).GetMethod("Save", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var save = saveMethod.CreateDelegate(saveType, c.Main);
        var editor = (Window)ctor.Invoke([c.Main, journal, null, save, clock]);
        Dialog(c.Main, "WritingEditor", () => editor.ShowDialog(), e =>
        {
            var label = Id<TextBlock>(e, "WritingEditorCreatedOn");
            c.Check(ShowsDate(label, opened), "Draft initially displays the previous local date");
            Field(e, "Title", title); Field(e, "Body", body);
            if (journal) Field(e, "RecordDate", Iso(recordDate));
            clock.Local = saveStamp;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            var limit = System.Diagnostics.Stopwatch.StartNew();
            timer.Tick += (_, _) => { if (ShowsDate(label, saved) || limit.Elapsed.TotalSeconds >= 3) frame.Continue = false; };
            timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
            c.Check(ShowsDate(label, saved) && !File.Exists(c.StorePath), "An unsaved draft crosses local midnight and updates its label before any data write");
            Commit(e);
        });
        string collection = journal ? "Journal" : "Ideas";
        var original = c.Row(collection, title);
        var stamp = DateTimeOffset.Parse((string)original["CreatedAt"]!, CultureInfo.InvariantCulture);
        c.Check(stamp.EqualsExact(saveStamp) && (string?)original["CreatedOn"] == Iso(saved) && saved != DateOnly.FromDateTime(stamp.UtcDateTime) &&
            (!journal || (string?)original["Date"] == Iso(recordDate)), "First save uses the new local date and exact offset while UTC is still on the prior day", stamp.ToString("O"));
        c.Close(); c.Open(1024, 710); Tab(c, journal);
        Read(c, title, body, saved, "Reopened historical first save");
        const string laterBody = "다음 주에 실제 편집창에서 내용을 보완했다.";
        Edit(c, false, e =>
        {
            c.Check(ShowsDate(Id<TextBlock>(e, "WritingEditorCreatedOn"), saved) && saved < Today, "A later real-clock Edit dialog still displays the original creation day");
            Field(e, "Body", laterBody);
            if (journal) Field(e, "RecordDate", Iso(Today.AddDays(9)));
            Commit(e);
        });
        c.Close(); c.Open(1024, 710); Tab(c, journal);
        var updated = c.Row(collection, title);
        c.Check((string?)updated["Id"] == (string?)original["Id"] && (string?)updated["CreatedAt"] == (string?)original["CreatedAt"] && c.Rows(collection).Length == 1,
            "A later save and second reload preserve the original ID, timestamp and offset");
        Read(c, title, laterBody, saved, "Second reload after later real-clock edit");
    }
}

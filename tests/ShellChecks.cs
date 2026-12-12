using System.Windows.Shapes;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class ShellChecks
{
    private static readonly string[] Tabs = ["ScheduleTab", "JournalTab", "IdeasTab"];
    private static readonly string[] Bar = [.. Tabs, "MonthTitle", "PreviousMonthButton", "NextMonthButton", "OptionsButton"];

    public static void Toolbar(Case c)
    {
        c.Open(1024, 710);
        var w = c.Main;
        c.Check(Selected(w, 0) && Named(w, "AgendaCanvas").IsVisible && !Named(w, "Workspace").IsVisible, "Starts on Schedule");
        var controls = new[] { "ScheduleTab", "JournalTab", "IdeasTab", "PreviousMonthButton", "NextMonthButton", "OptionsButton" };
        var labels = new[] { "일정", "개발 일지", "아이디어", "이전 달", "다음 달", "옵션" };
        var icons = new HashSet<string>();
        for (int i = 0; i < controls.Length; i++)
        {
            var button = Named<Button>(w, controls[i]);
            var paths = Visible<System.Windows.Shapes.Path>(button).Where(p => p.Data is { } g && !g.Bounds.IsEmpty && (p.Stroke != null || p.Fill != null)).ToArray();
            c.Check(paths.Length > 0 && !Visible<TextBlock>(button).Any(t => t.Text.Contains(labels[i])) &&
                AName(button) == labels[i] && Equals(button.ToolTip, labels[i]), controls[i] + " renders an icon with a named tooltip");
            if (paths.Length > 0) icons.Add(paths[0].Data.ToString());
        }
        c.Check(icons.Count == controls.Length, "All six toolbar icons have distinct visible geometry");
        foreach (int i in new[] { 1, 2, 0 })
        {
            Click(w, Tabs[i]);
            var workspace = Named(w, "Workspace");
            c.Check(Selected(w, i) && Named(w, "AgendaCanvas").IsVisible == (i == 0) && workspace.IsVisible == (i != 0) &&
                (i == 0 || Visible<ListBox>(workspace).Any(l => AName(l) == labels[i] + " 목록")), "Tab opens the corresponding view: " + labels[i]);
        }
        KeyPress(Named(w, Tabs[0]), Key.Left);
        c.Check(Selected(w, 2) && Named(w, Tabs[2]).IsKeyboardFocused, "Left from Schedule selects and focuses Ideas");
        KeyPress(Named(w, Tabs[2]), Key.Right);
        c.Check(Selected(w, 0) && Named(w, Tabs[0]).IsKeyboardFocused, "Right from Ideas returns focus and selection to Schedule");
        var options = Named<Button>(w, "OptionsButton");
        c.Check(!Named(w, "MenuSurface").IsVisible, "Menu is closed initially");
        KeyPress(options, Key.Space);
        c.Check(Reachable(Named(w, "SettingsButton"), w) && !Named(w, "LayoutButton").IsVisible, "Space opens menu with Settings reachable");
        KeyPress(Named(w, "SettingsButton"), Key.Escape);
        c.Check(!Named(w, "MenuSurface").IsVisible && options.IsKeyboardFocused, "Escape dismisses menu and returns keyboard focus");
        Click(options);
        Click(w, "SettingsButton");
        var edit = Named<Button>(w, "LayoutButton");
        c.Check(Equals(edit.Content, "배치 편집") && Reachable(edit, w) && Named(w, "SettingsPage").IsVisible && !Named(w, "OptionsPage").IsVisible,
            "설정 opens the page containing 배치 편집");
        KeyPress(edit, Key.Escape);
        c.Check(!Named(w, "MenuSurface").IsVisible && options.IsKeyboardFocused, "Escape dismisses Settings and returns focus");
        c.Check(!File.Exists(c.StorePath), "Tab and menu navigation creates no planner.json");
        Click(options);
        var exit = Named<Button>(w, "ExitButton");
        c.Check(AName(exit) == "프로그램 종료" && Reachable(exit, w) &&
            Visible<System.Windows.Shapes.Path>(exit).Any(p => p.Stroke != null && !p.Data.Bounds.IsEmpty),
            "Options exposes the program exit button and power icon");
        var closed = false;
        w.Closed += (_, _) => closed = true;
        Click(exit);
        c.Check(closed && !w.IsVisible, "Program exit closes the main window");
    }

    private static bool Selected(MainWindow w, int active) => Tabs.Select((n, i) =>
        (AutomationProperties.GetItemStatus(Named(w, n)) == "선택됨") == (i == active)).All(x => x);

    public static void Month(Case c)
    {
        c.Open(1024, 710);
        var w = c.Main;
        var title = Named<TextBlock>(w, "MonthTitle");
        var date = new DateOnly(Today.Year, Today.Month, 1);
        bool Displays(DateOnly month) => title.Text.Trim() == $"{month.Year}년 {month.Month}월" &&
            CalendarChecks.Cell(w, month.AddDays(14)) is { IsVisible: true };
        c.Check(Displays(date), "Startup month and visible date grid agree with local today");
        var titleHit = w.InputHitTest(Center(title, w)) as DependencyObject;
        c.Check(!title.Focusable && !title.IsHitTestVisible && !Visible<Button>(w).Any(b => Descends(titleHit, b)), "Month title is plain text outside button hit areas");
        MouseAt(w, Center(title, w));
        c.Check(Displays(date) && Selected(w, 0) && !Named(w, "MenuSurface").IsVisible && w.OwnedWindows.Count == 0, "Clicking the month title leaves the display intact");
        void Move(int step)
        {
            Click(w, step < 0 ? "PreviousMonthButton" : "NextMonthButton");
            date = date.AddMonths(step);
            c.Check(Displays(date), "Month caption and the 15th agree after navigation", Iso(date));
        }
        if (date.Month == 1) Move(-1);
        while (date.Month < 12) Move(1);
        var december = date;
        Move(1);
        c.Check(date.Month == 1 && date.Year == december.Year + 1, "Next crosses December to January");
        Move(-1);
        c.Check(date == december, "Previous crosses January back to the same December");
        if (date.Year == Today.Year && date.Month == Today.Month) Move(1);
        Click(w, "OptionsButton");
        c.Check(Reachable(Named(w, "TodayButton"), w), "Today is accessible from the menu when viewing a different month");
        Click(w, "TodayButton");
        c.Check(Displays(new DateOnly(Today.Year, Today.Month, 1)) && !Named(w, "MenuSurface").IsVisible &&
            AName(Named(w, "PriorityDate")) == DayLabel(Today), "Today restores current month, priority date and dismisses menu");
    }

    public static void Responsive(Case c)
    {
        c.Open(1024, 710);
        var w = c.Main;
        var canvas = Named<Canvas>(w, "AgendaCanvas");
        foreach (var width in new[] { 320, 600, 601, 1024 })
        {
            w.Width += width - canvas.ActualWidth;
            Settle(w);
            var areas = Bar.Select(n => Bounds(Named(w, n), w)).ToArray();
            var barOrdered = areas.Zip(areas.Skip(1)).All(p => p.First.Right <= p.Second.Left + 1);
            var barRow = areas.Max(r => r.Top) < areas.Min(r => r.Bottom);
            var usable = Bar.Where(name => name != "MonthTitle").All(n => Reachable(Named(w, n), w));
            c.Check(Math.Abs(canvas.ActualWidth - width) <= 1 && barOrdered && barRow && usable && areas.All(r => Within(new Rect(w.RenderSize), r)),
                width + " DIP toolbar fits in one row, ordered, with all button centers reachable", $"canvas {canvas.ActualWidth:0.##}");
            var panes = LayoutChecks.Panes(w);
            bool reflow = width <= 600
                ? panes[0].Width >= canvas.ActualWidth - 1 && panes[1].Top >= panes[0].Bottom - 1 && panes[2].Left >= panes[1].Right - 1 && Math.Abs(panes[1].Top - panes[2].Top) < 1.5
                : panes[1].Left >= panes[0].Right - 1 && panes[2].Top >= panes[1].Bottom - 1 && Math.Abs(panes[1].Left - panes[2].Left) < 1.5;
            c.Check(reflow && panes.All(r => Within(new Rect(canvas.RenderSize), r)), width + " DIP calendar and both lists are visible in their expected positions");
            var weekdays = Named<Panel>(w, "Weekdays").Children.OfType<TextBlock>().ToArray();
            c.Check(weekdays.Select(t => t.Text).SequenceEqual(new[] { "일", "월", "화", "수", "목", "금", "토" }) &&
                weekdays.All(t => t.IsVisible && Within(panes[0], Bounds(t, canvas))), width + " DIP displays all seven weekday labels");
            LayoutChecks.Begin(w);
            c.Check(Reachable(Named(w, "CancelLayoutButton"), w) && Reachable(Named(w, "SaveLayoutButton"), w) &&
                Within(new Rect(w.RenderSize), Bounds(Named(w, "MenuSurface"), w)) && Named(w, "CalendarWidthSlider").IsVisible == (width > 600) &&
                Named(w, "PriorityHeightSlider").IsVisible == (width > 600) && Named(w, "CompactLayoutHint").IsVisible == (width <= 600),
                width + " DIP layout page fits and offers the appropriate controls");
            Click(w, "CancelLayoutButton");
        }
    }
}

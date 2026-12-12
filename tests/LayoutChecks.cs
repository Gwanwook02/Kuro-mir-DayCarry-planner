using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class LayoutChecks
{
    // Non-default margins, unequal right-pane offsets, fractional gaps, and old values outside both slider ranges.
    private static readonly Rect[] Custom = [new(.03, .025, .54, .93), new(.64, .035, .33, .41), new(.62, .51, .345, .45)];
    private static readonly Rect[] Old = [new(0, 0, .70, 1), new(.711, 0, .289, .625), new(.711, .645, .289, .355)];
    private static readonly Rect[] Flush = [new(0, 0, .72, 1), new(.72, 0, .28, .56), new(.72, .56, .28, .44)];
    private static readonly string[] PaneNames = ["CalendarPane", "PriorityPane", "WishesPane"];
    private static void Seed(Case c, Rect[] shape)
    {
        object Pane(Rect r) => new { r.X, r.Y, r.Width, r.Height };
        c.Seed(new { Version = 1, Layout = new { Window = Pane(new Rect(20, 30, 1024, 710)), Calendar = Pane(shape[0]), Priority = Pane(shape[1]), Wishes = Pane(shape[2]) } });
    }
    public static Rect[] Panes(MainWindow w) => PaneNames.Select(n => Bounds(Named(w, n), Named<Canvas>(w, "AgendaCanvas"))).ToArray();
    private static Rect[] Scaled(MainWindow w, Rect[] shape)
    {
        var canvas = Named<Canvas>(w, "AgendaCanvas");
        return shape.Select(r => new Rect(r.X * canvas.ActualWidth, r.Y * canvas.ActualHeight, r.Width * canvas.ActualWidth, r.Height * canvas.ActualHeight)).ToArray();
    }
    private static bool Same(Rect[] a, Rect[] b) => a.Zip(b).All(p => Math.Abs(p.First.Left - p.Second.Left) <= 1.2 && Math.Abs(p.First.Top - p.Second.Top) <= 1.2 &&
        Math.Abs(p.First.Right - p.Second.Right) <= 1.2 && Math.Abs(p.First.Bottom - p.Second.Bottom) <= 1.2);
    public static void Begin(MainWindow w) { Click(w, "OptionsButton"); Click(w, "SettingsButton"); Click(w, "LayoutButton"); }
    private static void Sliders(MainWindow w, double width, double height)
    {
        foreach (var pair in new[] { ("CalendarWidthSlider", width), ("PriorityHeightSlider", height) })
        {
            var slider = Named<Slider>(w, pair.Item1);
            if (!Reachable(slider, w)) throw new InvalidOperationException("Slider not reachable: " + pair.Item1);
            Pattern<IRangeValueProvider>(slider, PatternInterface.RangeValue).SetValue(pair.Item2);
            Settle(w);
        }
    }
    private static void HasGaps(Case c, MainWindow w, string label)
    {
        var p = Panes(w);
        var canvas = Named<Canvas>(w, "AgendaCanvas");
        var start = Scaled(w, Custom);
        var originalHorizontalGap = start[1].Left - start[0].Right;
        var horizontalScale = (canvas.ActualWidth - p[0].Right) / (canvas.ActualWidth - start[0].Right);
        var originalVerticalGap = start[2].Top - start[1].Bottom;
        var verticalScale = (canvas.ActualHeight - p[1].Bottom) / (canvas.ActualHeight - start[1].Bottom);
        c.Check(Math.Abs(p[0].Width / canvas.ActualWidth - .67) < .003 && Math.Abs(p[1].Height / canvas.ActualHeight - .58) < .003 &&
            Math.Abs(p[0].Left - start[0].Left) <= 1.2 && Math.Abs(p[1].Top - start[1].Top) <= 1.2 &&
            Math.Abs((p[1].Left - p[0].Right) - originalHorizontalGap * horizontalScale) <= 2.5 &&
            Math.Abs((p[2].Top - p[1].Bottom) - originalVerticalGap * verticalScale) <= 2.5 && p[1].Left > p[2].Left + 2,
            label, $"calendar {p[0]} priority {p[1]} wishes {p[2]}");
    }
    public static void OldDefault(Case c)
    {
        Seed(c, Old);
        var bytes = File.ReadAllBytes(c.StorePath);
        c.Open();
        c.Check(Same(Panes(c.Main), Scaled(c.Main, Flush)), "Old default panes display using the new 72% / 56% flush split");
        c.Check(Math.Abs(c.Main.Width - 1024) < 1 && Math.Abs(c.Main.Height - 710) < 1 && Math.Abs(c.Main.Left - 20) < 1 && Math.Abs(c.Main.Top - 30) < 1,
            "Migration preserves saved window size and position");
        c.Close();
        c.Check(File.ReadAllBytes(c.StorePath).SequenceEqual(bytes), "Viewing the old default does not rewrite the existing file");
    }
    public static void Cancel(Case c)
    {
        Seed(c, Custom);
        var bytes = File.ReadAllBytes(c.StorePath);
        c.Open();
        var w = c.Main;
        var original = Panes(w);
        c.Check(Same(original, Scaled(w, Custom)), "Old custom panes open at their saved positions, with gaps");
        Begin(w);
        c.Check(Same(Panes(w), original) && Named<Slider>(w, "CalendarWidthSlider").Value == 54 && Named<Slider>(w, "PriorityHeightSlider").Value == 41,
            "Entering layout preserves custom geometry and exposes the original out-of-range percentages");
        Sliders(w, 67, 58);
        HasGaps(c, w, "Both sliders remap the legacy margins and gaps proportionally");
        c.Check(Named<TextBlock>(w, "CalendarWidthValue").Text.Contains("67") && Named<TextBlock>(w, "PriorityHeightValue").Text.Contains("58"), "Slider percentage readouts match the preview");
        var draft = Panes(w);
        MouseAt(w, new Point(15, w.ActualHeight - 22));
        c.Check(!Named(w, "MenuSurface").IsVisible && Named(w, "WindowGrip").IsVisible && Same(Panes(w), draft), "Outside click hides the overlay and keeps the unsaved preview");
        Click(w, "OptionsButton");
        c.Check(Named(w, "LayoutPage").IsVisible && Named<Slider>(w, "CalendarWidthSlider").Value == 67 && !Named(w, "OptionsPage").IsVisible, "Menu reopens the same layout draft");
        Click(w, "CancelLayoutButton");
        c.Check(Same(Panes(w), original) && !Named(w, "WindowGrip").IsVisible && !Named(w, "MenuSurface").IsVisible && File.ReadAllBytes(c.StorePath).SequenceEqual(bytes),
            "Cancel restores all three original rectangles and leaves the stored bytes untouched");
        Begin(w);
        Sliders(w, 65, 52);
        KeyPress(Named(w, "PriorityHeightSlider"), Key.Escape);
        c.Check(Same(Panes(w), original) && !Named(w, "MenuSurface").IsVisible && Named(w, "OptionsButton").IsKeyboardFocused, "Escape cancels a slider edit and restores focus");
    }
    public static void SaveAndReopen(Case c)
    {
        Seed(c, Custom);
        c.Open();
        Begin(c.Main);
        Sliders(c.Main, 67, 58);
        var before = Panes(c.Main);
        Click(c.Main, "SaveLayoutButton");
        c.Check(!Named(c.Main, "WindowGrip").IsVisible && !Named(c.Main, "MenuSurface").IsVisible && Same(Panes(c.Main), before), "Save locks the displayed draft in place");
        c.Close();
        c.Open();
        c.Check(Same(Panes(c.Main), before), "Fresh store and window restore every saved rectangle");
        HasGaps(c, c.Main, "Saved custom spacing survives reopen");
        Begin(c.Main);
        c.Check(Named<Slider>(c.Main, "CalendarWidthSlider").Value == 67 && Named<Slider>(c.Main, "PriorityHeightSlider").Value == 58, "Reopened sliders match the saved proportions");
        Click(c.Main, "CancelLayoutButton");
    }
    public static void CloseDraft(Case c)
    {
        Seed(c, Custom);
        var bytes = File.ReadAllBytes(c.StorePath);
        c.Open();
        Begin(c.Main);
        Sliders(c.Main, 67, 58);
        HasGaps(c, c.Main, "Distinct draft exists before closing");
        SystemCommands.CloseWindow(c.Main);
        Drain();
        c.Check(!c.Main.IsVisible, "Window close command closes a draft");
        c.Close();
        c.Check(File.ReadAllBytes(c.StorePath).SequenceEqual(bytes), "Closing with unapplied changes preserves the exact file");
        c.Open();
        c.Check(Same(Panes(c.Main), Scaled(c.Main, Custom)) && !Named(c.Main, "WindowGrip").IsVisible, "Reopen after closing a draft restores the saved custom geometry");
    }
}

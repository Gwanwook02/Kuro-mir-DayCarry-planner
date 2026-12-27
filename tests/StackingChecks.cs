using System.Runtime.InteropServices;
using System.Windows.Interop;
using static PlannerQa.UiDriver;

namespace PlannerQa;

internal static class StackingChecks
{
    public static void Run(Case c)
    {
        var other = new Window { Width = 360, Height = 260, ShowInTaskbar = false, Title = "QA overlap" };
        other.Show();
        try
        {
            c.Open();
            var w = c.Main;
            var planner = new WindowInteropHelper(w).Handle;
            var cover = new WindowInteropHelper(other).Handle;
            bool Behind()
            {
                Drain();
                for (var h = GetWindow(planner, 3); h != 0; h = GetWindow(h, 3))
                    if (h == cover) return true;
                return false;
            }
            c.Check(!w.ShowActivated && Behind(), "Startup keeps the planner behind an existing window");
            w.Activate();
            Click(w, "JournalTab");
            c.Check(Named(w, "Workspace").IsVisible && Behind(), "Activating and changing tabs does not lift the planner");
            SetWindowPos(planner, 0, 0, 0, 0, 0, 0x13);
            c.Check(Behind(), "A native raise is redirected to the bottom");
            SetWindowPos(planner, 0, 0, 0, 0, 0, 0x413);
            c.Check(Behind(), "A native raise bypassing WINDOWPOSCHANGING is repaired");
            Click(w, "OptionsButton");
            Click(w, "PositionButton");
            c.Check(!Behind() && !w.Topmost, "Move mode lifts the planner as a normal window");
            SetWindowPos(cover, 0, 0, 0, 0, 0, 0x13);
            c.Check(Behind(), "Another window can still cover the planner while moving");
            SetWindowPos(planner, 0, 0, 0, 0, 0, 0x13);
            c.Check(!Behind(), "Planner can be raised again during positioning");
            KeyPress(Named<Button>(w, "CancelPositionButton"), Key.Escape);
            c.Check(Behind() && !File.Exists(c.StorePath), "Escape repins and does not write");
            Click(w, "OptionsButton");
            Click(w, "PositionButton");
            Click(w, "SavePositionButton");
            c.Check(Behind(), "Saving position repins");
            LayoutChecks.Begin(w);
            c.Check(!Behind(), "Layout editing also allows movement above ordinary windows");
            Click(w, "CancelLayoutButton");
            c.Check(Behind(), "Cancelling layout repins");
            LayoutChecks.Begin(w);
            Click(w, "SaveLayoutButton");
            c.Check(Behind(), "Saving layout repins");

            // The isolated desktop has no Explorer. Exercise the actual OS window region
            // with synthetic monitor coordinates, overlapping and partially clipped icons.
            var layer = w.Desktop ?? throw new InvalidOperationException("Missing desktop layer");
            other.Hide();
            Settle(w);
            var screen = w.PointToScreen(new Point(w.ActualWidth / 2, w.ActualHeight / 2));
            var point = new NativePoint((int)screen.X, (int)screen.Y);
            int initialStyle = GetWindowLong(planner, -20);
            c.Check(WindowFromPoint(point) == planner, "An empty calendar cell accepts input before desktop drag");
            layer.SetDesktopDrag(true);
            c.Check(WindowFromPoint(point) != planner && GetWindowLong(planner, -20) == (initialStyle | 0x20),
                "Desktop drag passes through empty cells even where no icon previously existed");
            layer.SetDesktopDrag(false);
            c.Check(WindowFromPoint(point) == planner && initialStyle == GetWindowLong(planner, -20),
                "Drop or cancellation restores interaction and the original extended styles");
            // Feed real, out-of-context WinEvents on the private desktop.
            // Substitute only the button state, so the user's pointer never moves.
            bool held = true;
            using (var watcher = new DesktopIcons(() => held))
            {
                watcher.Observe(cover, cover);
                watcher.DraggingChanged += layer.SetDesktopDrag;
                void WaitForHit(bool expected)
                {
                    long until = Environment.TickCount64 + 1200;
                    do
                    {
                        Thread.Sleep(12);
                        Drain();
                    } while ((WindowFromPoint(point) == planner) != expected && Environment.TickCount64 < until);
                }
                NotifyWinEvent(0x8, cover, -4, 0);
                WaitForHit(false);
                c.Check(WindowFromPoint(point) != planner, "Native list capture opens the full drop area");
                NotifyWinEvent(0x9, cover, -4, 0);
                Drain();
                c.Check(WindowFromPoint(point) != planner, "Transfer of capture to OLE leaves the drop area open");
                held = false;
                WaitForHit(true);
                c.Check(WindowFromPoint(point) == planner, "Release recovers even without a drag-end event");
            }
            other.Show();
            var window = new Int32Rect(-720, 80, 700, 500);
            layer.ApplyIcons(window, [new(-740, 76, 76, 69), new(-700, 90, 76, 54),
                new(-25, 575, 76, 69), new(4, 80, 76, 54)], 0);
            var region = CreateRectRgn(0, 0, 0, 0);
            try
            {
                c.Check(GetWindowRgn(planner, region) == 3 && !PtInRegion(region, 2, 2) &&
                    !PtInRegion(region, 26, 33) && !PtInRegion(region, 699, 499) &&
                    PtInRegion(region, 150, 50), "Icon pixels are excluded and gaps remain interactive");
                layer.ApplyIcons(window, [new(-420, 130, 76, 69)], 0);
                c.Check(GetWindowRgn(planner, region) == 3 && PtInRegion(region, 26, 33) &&
                    !PtInRegion(region, 314, 60), "Moving an icon restores its old hit area");
                Click(w, "OptionsButton");
                Click(w, "PositionButton");
                c.Check(GetWindowRgn(planner, region) == 0 && !Behind(), "Placement restores the complete window region");
                layer.SetDesktopDrag(true);
                c.Check((GetWindowLong(planner, -20) & 0x20) == 0, "Planner positioning never passes through to Explorer");
                Click(w, "CancelPositionButton");
                c.Check(Behind(), "Position cancel restores the bottom level");
            }
            finally { DeleteObject(region); }
        }
        finally { other.Close(); }
    }

    [DllImport("user32.dll")] private static extern nint GetWindow(nint h, int cmd);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern void NotifyWinEvent(uint kind, nint hwnd, int obj, int child);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint h, nint region);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint h);
}

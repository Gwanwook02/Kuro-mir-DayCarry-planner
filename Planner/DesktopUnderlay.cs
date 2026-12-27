using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Planner;

// On raised Windows desktops the icon view is itself a layered window.
// Paint the missing parts of the planner beneath that view. The interactive
// window remains independent of Explorer, even if the shell is restarted.
internal sealed class DesktopUnderlay(MainWindow owner)
{
    private HwndSource? _source;
    private nint _view;

    public bool Matches(nint view) => _view == view && (_source == null || !_source.IsDisposed);

    public void Show(nint view, Int32Rect bounds, List<Int32Rect> holes)
    {
        if (!Matches(view)) Clear();
        _view = view;
        const int exStyle = -20, layered = 0x80000;
        if (view == 0 || (GetWindowLong(view, exStyle) & layered) == 0) return;
        var parent = GetParent(view);
        var origin = new NativePoint { X = bounds.X, Y = bounds.Y };
        if (parent == 0 || !ScreenToClient(parent, ref origin)) { Clear(); return; }
        try
        {
            _source ??= new HwndSource(new HwndSourceParameters("DayCarry.Desktop", bounds.Width, bounds.Height)
            {
                ParentWindow = parent,
                WindowStyle = 0x40000000 | 0x04000000, // CHILD | CLIPSIBLINGS
                ExtendedWindowStyle = 0x08000000 | 0x20 | 4, // NOACTIVATE | TRANSPARENT | NOPARENTNOTIFY
                UsesPerPixelTransparency = true
            });
            if (!SetWindowPos(_source.Handle, view, origin.X, origin.Y, bounds.Width, bounds.Height,
                0x10 | 0x40 /* NOACTIVATE | SHOWWINDOW */)) { Clear(); return; }

            var toDip = _source.CompositionTarget.TransformFromDevice;
            var mask = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var h in holes)
                mask.Children.Add(new RectangleGeometry(Rect.Transform(new Rect(h.X, h.Y, h.Width, h.Height), toDip)));
            mask.Freeze();
            _source.RootVisual = new Border
            {
                Clip = mask, Background = owner.Background, IsHitTestVisible = false,
                Child = new Border
                {
                    Background = new VisualBrush(owner.ShellGrid)
                    {
                        AutoLayoutContent = false, Stretch = Stretch.Fill,
                        ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(owner.RenderSize)
                    }
                }
            };
        }
        // If the desktop changes during attachment, always leave the icons usable.
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException or COMException)
        {
            Clear();
        }
    }

    public void Clear()
    {
        _source?.Dispose();
        _source = null;
        _view = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref NativePoint p);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace Planner;

// Keep keyboard focus and Z order independent. NOACTIVATE on the entire window
// would also prevent typing in the journal and idea editors.
internal sealed class DesktopLayer : IDisposable
{
    private const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10, NoOwnerZOrder = 0x200;
    private static readonly nint Bottom = 1;
    private readonly MainWindow _window;
    private readonly nint _handle;
    private readonly DesktopIcons _icons = new();
    private readonly DesktopUnderlay _underlay;
    private bool _pinned = true, _disposed, _clipped, _lowerPending;
    private bool _passThrough;
    private Int32Rect _lastBounds;
    private Int32Rect[] _lastHoles = [];

    public DesktopLayer(MainWindow window, nint handle)
    {
        _window = window;
        _handle = handle;
        _underlay = new(window);
        _icons.Changed += Refresh;
        _icons.DraggingChanged += SetDesktopDrag;
        window.LocationChanged += WindowChanged;
        window.SizeChanged += WindowChanged;
        window.StateChanged += WindowChanged;
    }

    public void Pin()
    {
        if (_disposed) return;
        _pinned = true;
        Lower();
        Refresh();
        _icons.Start();
    }

    public void Unpin()
    {
        _pinned = false;
        SetDesktopDrag(false);
        Clear();
        // HWND_TOP, never HWND_TOPMOST. Other applications can still be raised.
        SetWindowPos(_handle, 0, 0, 0, 0, 0, NoSize | NoMove | NoOwnerZOrder);
        _window.Activate();
    }

    // Leave the whole of this layered window out of Windows' drop-target
    // search during a desktop drag, including WPF controls with AllowDrop.
    // Explorer owns the move, snap-to-grid and cancellation semantics.
    internal void SetDesktopDrag(bool dragging)
    {
        const int extendedStyle = -20, transparent = 0x20;
        if (_disposed || dragging == _passThrough || (dragging && !_pinned)) return;
        int style = GetWindowLong(_handle, extendedStyle);
        if (dragging && (style & transparent) != 0) return;
        int updated = dragging ? style | transparent : style & ~transparent;
        SetWindowLong(_handle, extendedStyle, updated);
        _passThrough = (GetWindowLong(_handle, extendedStyle) & transparent) != 0;
    }

    private void Lower()
    {
        // Some window managers report a concrete neighbour in WINDOWPOSCHANGED
        // even if the requested insertion point was HWND_BOTTOM.
        _lowerPending = true;
        try
        {
            if (_pinned && !_disposed && _window.WindowState != WindowState.Minimized)
                SetWindowPos(_handle, Bottom, 0, 0, 0, 0, NoSize | NoMove | NoActivate | NoOwnerZOrder);
        }
        finally { _lowerPending = false; }
    }

    public void WindowMessage(int message, nint position)
    {
        const int changing = 0x46, changed = 0x47;
        if (!_pinned || _disposed || message is not (changing or changed) || position == 0) return;
        // WINDOWPOS starts with two HWNDs, four ints, then the SWP flags.
        int flags = Marshal.ReadInt32(position, 2 * IntPtr.Size + 4 * sizeof(int));
        if ((flags & NoZOrder) != 0 || Marshal.ReadIntPtr(position, IntPtr.Size) == Bottom) return;
        if (message == changing)
            Marshal.WriteIntPtr(position, IntPtr.Size, Bottom);
        else if (!_lowerPending)
        {
            // A shell request can use SWP_NOSENDCHANGING. Repair that case
            // after Windows finishes its current window-management operation.
            _lowerPending = true;
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, Lower);
        }
    }

    private void WindowChanged(object? sender, EventArgs e)
    {
        if (_pinned && _window.IsLoaded) Refresh();
    }

    private void Refresh()
    {
        if (!_pinned || _disposed) return;
        if (_window.WindowState == WindowState.Minimized || !GetWindowRect(_handle, out var r))
        {
            Clear();
            return;
        }
        ApplyIcons(new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), _icons.Bounds, _icons.View);
    }

    // The native region covers only the gaps between desktop icons. Both drawing
    // and mouse targeting use the same physical pixels, including on scaled screens.
    internal void ApplyIcons(Int32Rect window, Int32Rect[] icons, nint view)
    {
        if (!_pinned || _disposed) return;
        var holes = new List<Int32Rect>();
        foreach (var icon in icons)
        {
            int left = Math.Max(0, icon.X - window.X), top = Math.Max(0, icon.Y - window.Y);
            int right = Math.Min(window.Width, icon.X - window.X + icon.Width);
            int bottom = Math.Min(window.Height, icon.Y - window.Y + icon.Height);
            if (left < right && top < bottom) holes.Add(new(left, top, right - left, bottom - top));
        }
        if (holes.Count == 0) { Clear(); return; }
        if (window == _lastBounds && holes.SequenceEqual(_lastHoles) && _underlay.Matches(view)) return;

        nint region = CreateRectRgn(0, 0, window.Width, window.Height);
        if (region == 0) return;
        try
        {
            foreach (var hole in holes)
            {
                nint icon = CreateRectRgn(hole.X, hole.Y, hole.X + hole.Width, hole.Y + hole.Height);
                if (icon == 0) return;
                try { if (CombineRgn(region, region, icon, 4 /* RGN_DIFF */) == 0) return; }
                finally { DeleteObject(icon); }
            }
            if (SetWindowRgn(_handle, region, true) == 0) return;
            region = 0; // Ownership passed to Windows.
            _clipped = true;
            _lastBounds = window;
            _lastHoles = holes.ToArray();
            _underlay.Show(view, window, holes);
        }
        finally { if (region != 0) DeleteObject(region); }
    }

    private void Clear()
    {
        _underlay.Clear();
        if (!_clipped) return;
        _lastHoles = [];
        if (!_disposed) SetWindowRgn(_handle, 0, true);
        _clipped = false;
    }

    public void Dispose()
    {
        _disposed = true;
        _window.LocationChanged -= WindowChanged;
        _window.SizeChanged -= WindowChanged;
        _window.StateChanged -= WindowChanged;
        _icons.Dispose();
        Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint dest, nint a, nint b, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}

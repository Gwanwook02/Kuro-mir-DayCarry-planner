using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Accessibility;

namespace Planner;

// Observe only Explorer's desktop list. No filenames, thumbnails or file contents.
internal sealed class DesktopIcons : IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _release = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(24) };
    private readonly WinEvent _changed;
    private readonly Func<bool> _mouseHeld;
    private nint _list, _hook, _captureHook;
    private bool _disposed, _reading, _retry, _dragging;
    private int _generation;
    private long _restoreAfter;
    public nint View { get; private set; }
    public Int32Rect[] Bounds { get; private set; } = [];
    public event Action? Changed;
    public event Action<bool>? DraggingChanged;

    public DesktopIcons(Func<bool>? mouseHeld = null)
    {
        _mouseHeld = mouseHeld ?? MouseHeld;
        _timer.Tick += (_, _) => Start();
        _release.Tick += (_, _) => CheckRelease();
        _changed = (_, kind, hwnd, _, _, _, _) =>
        {
            if (_disposed) return;
            // ListView can hand capture to Explorer's OLE drag window. An end
            // of capture alone is not a drop while the mouse is still held.
            if (kind is 0x8 or 0xE) BeginGesture();
            else if (kind is 0x9 or 0xF) CheckRelease();
            else if (hwnd == _list || hwnd == View)
            {
                if (kind is >= 0x8005 and <= 0x8009) BeginGesture();
                Schedule(60);
            }
        };
    }

    // Query only the two mouse buttons during a shell gesture. Explorer can
    // complete a drop without sending EVENT_SYSTEM_DRAGDROPEND.
    private static bool MouseHeld() => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0;

    private void BeginGesture()
    {
        if (_dragging || !_mouseHeld()) return;
        _dragging = true;
        _restoreAfter = 0;
        _generation++;
        _release.Start();
        DraggingChanged?.Invoke(true);
    }

    private void CheckRelease()
    {
        if (!_dragging || _disposed) return;
        if (_mouseHeld()) { _restoreAfter = 0; return; }
        // Mouse-up can precede Explorer's final drop-target lookup. Let it
        // finish and refresh the new icon bounds before taking input again.
        if (_restoreAfter == 0)
        {
            _restoreAfter = Environment.TickCount64 + 60;
            _generation++;
            Start();
            return;
        }
        if (Environment.TickCount64 < _restoreAfter) return;
        _release.Stop();
        _dragging = false;
        DraggingChanged?.Invoke(false);
        Schedule(60);
    }

    private void Schedule(int milliseconds)
    {
        if (_disposed) return;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _timer.Start();
    }

    internal void Observe(nint view, nint list)
    {
        if (_disposed || (_list == list && View == view)) return;
        Unsubscribe();
        View = view;
        _list = list;
        if (list == 0) return;
        uint thread = GetWindowThreadProcessId(list, out var pid);
        if (thread == 0 || pid == 0) return;
        // Out-of-context accessibility events, scoped to the desktop UI thread.
        _hook = SetWinEventHook(0x8000, 0x800B, 0, _changed, pid, thread, 0);
        _captureHook = SetWinEventHook(0x8, 0xF, 0, _changed, pid, thread, 0);
    }

    public async void Start()
    {
        if (_disposed) return;
        if (_reading) { _retry = true; return; }
        _timer.Stop();
        nint view = FindView();
        nint list = view == 0 ? 0 : FindWindowEx(view, 0, "SysListView32", null);
        if (list != 0 && !InShellProcess(list)) list = 0;
        Observe(view, list);
        _reading = true;
        int generation = _generation;
        try
        {
            var bounds = list == 0 || !IsWindowVisible(list) ? [] : await Task.Run(() => Read(list));
            if (!_disposed && generation == _generation && bounds != null)
            {
                Bounds = bounds;
                Changed?.Invoke();
            }
        }
        finally
        {
            _reading = false;
            // Also rediscover a replaced desktop after an Explorer restart.
            Schedule(_retry ? 80 : _hook == 0 ? 2000 : 10000);
            _retry = false;
        }
    }

    private static nint FindView()
    {
        var shell = GetShellWindow();
        if (shell == 0) return 0;
        var view = FindWindowEx(shell, 0, "SHELLDLL_DefView", null);
        // Older desktops sometimes put the icon view on a sibling WorkerW.
        nint worker = 0;
        while (view == 0 && (worker = FindWindowEx(0, worker, "WorkerW", null)) != 0)
            view = FindWindowEx(worker, 0, "SHELLDLL_DefView", null);
        return view != 0 && InShellProcess(view) ? view : 0;
    }

    private static bool InShellProcess(nint handle)
    {
        GetWindowThreadProcessId(GetShellWindow(), out uint shell);
        GetWindowThreadProcessId(handle, out uint pid);
        return shell != 0 && pid == shell;
    }

    private static Int32Rect[]? Read(nint list)
    {
        const int client = -4, listItem = 0x22;
        var iid = typeof(IAccessible).GUID;
        try
        {
            if (AccessibleObjectFromWindow(list, client, ref iid, out var items) != 0 || items == null)
                return null;
            try
            {
                int count = items.accChildCount;
                var result = new List<Int32Rect>();
                for (int i = 1; i <= count; i++)
                {
                    try
                    {
                        if (items.get_accRole(i) is not listItem) continue;
                        items.accLocation(out int x, out int y, out int w, out int h, i);
                        if (w > 0 && h > 0) result.Add(new(x, y, w, h));
                    }
                    // Explorer can include a non-item child or remove an item mid-query.
                    catch (Exception e) when (e is ArgumentException or COMException) { }
                }
                return result.ToArray();
            }
            finally { Marshal.ReleaseComObject(items); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException
            or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private void Unsubscribe()
    {
        if (_hook != 0) UnhookWinEvent(_hook);
        if (_captureHook != 0) UnhookWinEvent(_captureHook);
        _hook = _captureHook = 0;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _release.Stop();
        Unsubscribe();
    }

    private delegate void WinEvent(nint hook, uint kind, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEvent handler, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(nint hwnd, int id, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible items);
}

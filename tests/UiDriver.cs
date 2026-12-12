using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PlannerQa;

internal static class UiDriver
{
    public static readonly CultureInfo Ko = CultureInfo.GetCultureInfo("ko-KR");
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string DayLabel(DateOnly date) => date.ToString("yyyy년 M월 d일 (ddd)", Ko);

    public static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"Missing {typeof(T).Name} #{name} in {root.GetType().Name}");
    public static FrameworkElement Named(FrameworkElement root, string name) => Named<FrameworkElement>(root, name);
    public static string AName(DependencyObject element) => AutomationProperties.GetName(element);
    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var result in All<T>(child)) yield return result;
        }
    }
    public static IEnumerable<T> Visible<T>(DependencyObject root) where T : FrameworkElement => All<T>(root).Where(x => x.IsVisible);
    public static T Id<T>(FrameworkElement root, string id) where T : FrameworkElement =>
        Visible<T>(root).SingleOrDefault(e => AutomationProperties.GetAutomationId(e) == id) ??
        throw new InvalidOperationException($"Missing visible {typeof(T).Name} automation id {id} in {root.GetType().Name}");
    public static Button Button(FrameworkElement root, string label) => Visible<Button>(root).Single(x => AName(x) == label || Equals(x.Content, label));
    public static TextBox Input(FrameworkElement root, string label) => Visible<TextBox>(root).Single(x => AName(x) == label);
    public static T Pattern<T>(UIElement element, PatternInterface pattern) where T : class
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(element);
        return peer?.GetPattern(pattern) as T ?? throw new InvalidOperationException($"Missing {pattern} on {AName(element)}");
    }
    public static void Enter(FrameworkElement root, string label, string text) => Pattern<IValueProvider>(Input(root, label), PatternInterface.Value).SetValue(text);
    public static void Invoke(Button button)
    {
        if (!button.IsLoaded || !button.IsVisible || !button.IsEnabled) throw new InvalidOperationException($"Unavailable button {button.Name} {AName(button)} {button.Content}: loaded={button.IsLoaded}, visible={button.IsVisible}, enabled={button.IsEnabled}");
        Pattern<IInvokeProvider>(button, PatternInterface.Invoke).Invoke();
    }
    public static void Click(Button button) { Invoke(button); Drain(); }
    public static void Click(FrameworkElement root, string name) => Click(Named<Button>(root, name));
    public static void Choose(ListBox list, string label)
    {
        var item = list.Items.Cast<ListBoxItem>().Single(x => AName(x) == label);
        list.ScrollIntoView(item);
        list.SelectedItem = item;
        Settle(list);
    }
    public static string[] Names(ListBox list) => list.Items.Cast<ListBoxItem>().Select(AName).ToArray();
    public static void Drain()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    public static void Settle(UIElement root) { root.UpdateLayout(); Drain(); root.UpdateLayout(); }
    public static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));
    public static bool Within(Rect outer, Rect inner, double tolerance = 1.2) => inner.Width > 0 && inner.Height > 0 &&
        inner.Left >= outer.Left - tolerance && inner.Top >= outer.Top - tolerance && inner.Right <= outer.Right + tolerance && inner.Bottom <= outer.Bottom + tolerance;
    public static bool Descends(DependencyObject? element, DependencyObject ancestor)
    {
        while (element != null)
        {
            if (element == ancestor) return true;
            element = element is FrameworkContentElement text ? text.Parent : VisualTreeHelper.GetParent(element);
        }
        return false;
    }
    public static Point Center(FrameworkElement element, Window owner) => element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), owner);
    public static bool Reachable(FrameworkElement element, Window owner) => element.IsVisible && element.IsEnabled &&
        Descends(owner.InputHitTest(Center(element, owner)) as DependencyObject, element);

    public static void KeyPress(FrameworkElement target, Key key)
    {
        if (!target.Focus() || !target.IsKeyboardFocusWithin) throw new InvalidOperationException($"Could not focus {target.Name} for {key}");
        var hwnd = ((HwndSource)PresentationSource.FromVisual(target)).Handle;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        long scan = MapVirtualKeyW(vk, 0) << 16;
        if (key is Key.Left or Key.Right or Key.Up or Key.Down) scan |= 1 << 24;
        Post(hwnd, 0x100, (IntPtr)vk, (IntPtr)(1 | scan));
        Post(hwnd, 0x101, (IntPtr)vk, (IntPtr)(1L | scan | (3L << 30)));
        Drain();
    }

    // WPF's mouse device consults the interactive desktop even when WM_MOUSE* is addressed to a hidden desktop.
    // Resolve the real rendered hit target, then route the preview/bubble pair with WPF's click count.
    public static void MouseAt(Window owner, Point position, int clicks = 1)
    {
        var hit = owner.InputHitTest(position) ?? throw new InvalidOperationException("No hit at " + position);
        void Raise(MouseButtonEventArgs e)
        {
            if (hit is UIElement element) element.RaiseEvent(e);
            else if (hit is ContentElement text) text.RaiseEvent(e);
            else throw new InvalidOperationException("Unsupported hit target " + hit.GetType().Name);
        }
        void Route(RoutedEvent preview, RoutedEvent bubble, int count)
        {
            var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = preview, Source = hit };
            typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(e, count);
            Raise(e);
            if (e.Handled) return;
            e.RoutedEvent = bubble;
            Raise(e);
        }
        for (int i = 1; i <= clicks; i++)
        {
            Route(Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent, i);
            Route(Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent, i);
        }
        Drain();
    }
    private static void Post(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
    {
        if (!PostMessageW(hwnd, msg, wParam, lParam)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static void Dialog(Window owner, string type, Action open, Action<Window> inspect)
    {
        Settle(owner);
        Exception? failure = null;
        bool visited = false;
        // The UIA invoke or input enters ShowDialog's nested dispatcher frame.
        var operation = owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            var owned = owner.OwnedWindows.Cast<Window>().Where(w => w.IsVisible).ToArray();
            try
            {
                var dialog = owned.SingleOrDefault(w => w.GetType().Name == type) ??
                    throw new InvalidOperationException($"Expected {type}, saw [{string.Join(", ", owned.Select(w => w.GetType().Name))}]");
                visited = true;
                Settle(dialog);
                inspect(dialog);
            }
            catch (Exception error) { failure = error; }
            finally { foreach (var w in owned.Reverse()) if (w.IsVisible) w.Close(); }
        }));
        try { open(); Drain(); }
        finally { if (operation.Status == DispatcherOperationStatus.Pending) operation.Abort(); }
        if (operation.Status != DispatcherOperationStatus.Completed || !visited || failure != null)
            throw new InvalidOperationException($"Interaction with {type} failed", failure);
        // A nested ShowDialog frame can consume the first sentinel before the owner's post-dialog
        // RefreshList/Render has returned. Give that owner its own layout and dispatcher turn now.
        if (owner.IsVisible) Settle(owner);
    }
    [DllImport("user32", SetLastError = true, ExactSpelling = true)] private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32", ExactSpelling = true)] private static extern uint MapVirtualKeyW(uint code, uint type);
}

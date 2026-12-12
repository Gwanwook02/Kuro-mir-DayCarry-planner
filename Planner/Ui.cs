using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Planner;

internal static class Ui
{
    private static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    public static string ShortDate(DateOnly date) => date.ToString("M월 d일", Korean);
    public static string DateLabel(DateOnly date) => date.ToString("yyyy년 M월 d일 (ddd)", Korean);
    public static string DateInput(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    public static bool TryDate(string text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateOnly.TryParseExact(text.Trim(), ["yyyy-M-d", "yyyy.M.d", "yyyy/M/d"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed)) return false;
        date = parsed;
        return true;
    }

    public static TextBlock Text(string text, string? style = null, double? fontSize = null)
    {
        var block = new TextBlock { Text = text };
        if (style is not null) block.Style = Style(style);
        if (fontSize is { } size) block.FontSize = size;
        return block;
    }

    public static Button Button(object text, Action click, string? style = null)
    {
        var button = new Button { Content = text };
        if (style is not null) button.Style = Style(style);
        button.Click += (_, _) => click();
        return button;
    }

    public static CheckBox CompletionCheck(string name, bool completed, Func<bool, bool> save)
    {
        var check = new CheckBox { IsChecked = completed };
        AutomationProperties.SetName(check, name);
        void Change(object sender, RoutedEventArgs e)
        {
            var requested = check.IsChecked == true;
            if (requested == completed) return;
            if (save(requested)) completed = requested;
            else check.IsChecked = completed;
        }
        check.Checked += Change;
        check.Unchecked += Change;
        return check;
    }

    public static TextBox Input(string name, string text = "", bool multiline = false)
    {
        var input = new TextBox { Text = text };
        AutomationProperties.SetName(input, name);
        if (multiline)
        {
            input.AcceptsReturn = true;
            input.TextWrapping = TextWrapping.Wrap;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        return input;
    }

    public static StackPanel Field(string title, Control input)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var label = Text(title, "MutedText", 12);
        label.Margin = new Thickness(0, 0, 0, 4);
        group.Children.Add(label);
        group.Children.Add(input);
        AutomationProperties.SetLabeledBy(input, label);
        return group;
    }

    public static Border Row(UIElement child) => new()
    {
        Child = child, BorderBrush = Brush("Rule"), BorderThickness = new Thickness(0, 0, 0, 1),
        Padding = new Thickness(1, 7, 1, 7)
    };

    public static DockPanel Header(UIElement title, UIElement action)
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(action, Dock.Right);
        header.Children.Add(action);
        header.Children.Add(title);
        return header;
    }

    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    public static StackPanel Actions(params Button[] actions)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0) };
        foreach (var button in actions)
        {
            button.Margin = new Thickness(7, 0, 0, 0);
            row.Children.Add(button);
        }
        return row;
    }

    public static bool StartedOnButton(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = ParentOf(element))
            if (element is ButtonBase) return true;
        return false;
    }

    public static bool IsWithin(object source, DependencyObject ancestor)
    {
        for (var element = source as DependencyObject; element is not null; element = ParentOf(element))
            if (element == ancestor) return true;
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) => element switch
    {
        Visual or Visual3D => VisualTreeHelper.GetParent(element),
        FrameworkContentElement content => content.Parent,
        _ => null
    };

    public static string ScheduleDetail(ScheduleItem item)
    {
        var parts = new List<string>();
        if (item.ScheduledOn is { } scheduled) parts.Add($"일정 {ShortDate(scheduled)}");
        if (item.DueOn is { } due) parts.Add($"마감 {ShortDate(due)}");
        if (item.CompletedOn is { } completed) parts.Add($"완료 {ShortDate(completed)}");
        return string.Join(" · ", parts);
    }
}

internal class PlannerDialog : Window
{
    protected PlannerDialog(Window owner, string title, double width, double height, bool resizable = true)
    {
        Owner = owner;
        Title = title;
        Width = Math.Min(width, SystemParameters.WorkArea.Width);
        Height = Math.Min(height, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(340, Width);
        MinHeight = Math.Min(260, Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        Background = Ui.Brush("Surface");
        Foreground = Ui.Brush("Ink");
        UseLayoutRounding = true;
        SourceInitialized += (_, _) =>
        {
            var dark = ThemeManager.Dark ? 1 : 0;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    protected void SetContent(UIElement content) => Content = new Border { Padding = new Thickness(16), Child = content };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

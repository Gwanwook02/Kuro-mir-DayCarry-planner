using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Planner;

public partial class MainWindow
{
    private ThemeSettings? _beforeThemeEdit;
    private readonly SolidColorBrush _surface = new();
    private readonly SolidColorBrush _weekendFill = new();
    private readonly SolidColorBrush _todayFill = new();
    private readonly SolidColorBrush _paneFill = new();
    private sealed record ThemeChoice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private void InitializeThemes()
    {
        var catalog = ThemeManager.Catalog;
        void Fill(System.Windows.Controls.Primitives.Selector box, IEnumerable<ThemeChoice> choices)
        {
            box.DisplayMemberPath = nameof(ThemeChoice.Name);
            box.SelectedValuePath = nameof(ThemeChoice.Id);
            box.ItemsSource = choices.ToArray();
        }
        Fill(ColorChoice, catalog.ColorModes.Select(c => new ThemeChoice(c.Key, c.Key == "slate" ? "슬레이트" : c.Value.DisplayName)));
        Fill(FontChoice, catalog.FontThemes.Select(f => new ThemeChoice(f.Id, f.Code + "  " + f.DisplayName)));
        Fill(UiChoice, catalog.UiThemes.Select(u => new ThemeChoice(u.Id, u.Code + "  " + u.DisplayName)));
        CalendarPane.SizeChanged += (_,e) => { var radius = ThemeManager.Ui.PaneCornerRadius; CalendarPane.Clip = radius > 0 ? new RectangleGeometry(new Rect(e.NewSize), radius, radius) : null; };
        SourceInitialized += (_, _) => ApplyBackdrop();
        ApplyThemeLayout();
    }

    private void BeginTransparency(object sender, RoutedEventArgs e)
    {
        TransparencySlider.Value = _layout.BackgroundTransparency;
        ShowOptionsPage(TransparencyPage, TransparencySlider);
    }

    private void PreviewTransparency(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        ApplyTransparency((int)Math.Round(e.NewValue));

    private void ApplyTransparency(int percent)
    {
        TransparencyValue.Text = $"{percent}%";
        SavedTransparency.Text = $"{_layout.BackgroundTransparency}%";
        // Paint the surface once. Only tinted areas need a second layer.
        _surface.Opacity = 1 - percent / 100d;
        _weekendFill.Opacity = percent == 0 ? 1 : .3;
        _todayFill.Opacity = percent == 0 ? 1 : .6;
        _paneFill.Opacity = percent == 0 ? 1 : ThemeManager.Ui.Id == "instrument" ? .25 : 0;
    }

    private void SaveTransparency(object sender, RoutedEventArgs e)
    {
        var saved = _layout with { BackgroundTransparency = (int)Math.Round(TransparencySlider.Value) };
        if (saved != _layout && !Save(data => data with { Layout = saved }, this)) return;
        _layout = saved;
        CloseOptions(true);
    }

    private void BeginTheme(object sender, RoutedEventArgs e)
    {
        var current = ThemeManager.Current;
        ColorChoice.SelectedValue = current.ColorMode;
        FontChoice.SelectedValue = current.FontTheme;
        UiChoice.SelectedValue = current.UiTheme;
        _beforeThemeEdit = current;
        ShowOptionsPage(ThemePage, CancelThemeButton);
        ColorChoice.Focus();
    }

    private void PreviewTheme(object sender, SelectionChangedEventArgs e)
    {
        if (_beforeThemeEdit is null || ColorChoice.SelectedValue is not string color ||
            FontChoice.SelectedValue is not string font || UiChoice.SelectedValue is not string ui) return;
        ApplyThemeVisuals(new(color, font, ui));
    }

    private void RollbackTheme()
    {
        if (_beforeThemeEdit is not { } old) return;
        _beforeThemeEdit = null;
        if (old != ThemeManager.Current) ApplyThemeVisuals(old);
    }

    private void SaveTheme(object sender, RoutedEventArgs e)
    {
        if (!Save(d => d with { Theme = ThemeManager.Current }, this)) return;
        _beforeThemeEdit = null;
        CloseOptions(true);
    }

    private void ApplyThemeVisuals(ThemeSettings settings)
    {
        ThemeManager.Apply(settings);
        ApplyThemeLayout();
        RefreshAgenda();
    }

    private void ApplyThemeLayout()
    {
        var spec = ThemeManager.Ui;
        _surface.Color = ((SolidColorBrush)Ui.Brush("AgendaSurface")).Color;
        _weekendFill.Color = ((SolidColorBrush)Ui.Brush("AgendaWeekend")).Color;
        _todayFill.Color = ((SolidColorBrush)Ui.Brush("AgendaCurrent")).Color;
        _paneFill.Color = ((SolidColorBrush)Ui.Brush(spec.Id == "instrument" ? "WellBackground" : "AgendaSurface")).Color;
        Background = _surface;
        ApplyTransparency(_layout.BackgroundTransparency);
        bool rail = spec.LayoutMode == "left-rail";
        var host = rail ? (Panel)RailHost : TopBar;
        if (Tabs.Parent != host)
        {
            ((Panel)Tabs.Parent).Children.Remove(Tabs);
            host.Children.Insert(0, Tabs);
        }
        Tabs.Orientation = rail ? Orientation.Vertical : Orientation.Horizontal;
        SizeThemeTabs(ActualWidth > 0 ? ActualWidth : Width);
        RailColumn.Width = new GridLength(spec.LeftRailWidth);
        ChromeRow.Height = new GridLength(spec.ChromeHeight);
        AgendaCanvas.Margin = new Thickness(spec.OuterPadding);
        foreach (var label in Weekdays.Children.OfType<TextBlock>())
        {
            label.HorizontalAlignment = spec.Id == "swiss" ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            if (label.Text == "토") label.Foreground = Ui.Brush("AgendaSaturday");
        }
        CalendarFrame.CornerRadius = new CornerRadius(spec.PaneCornerRadius);
        CalendarFrame.Background = _paneFill;
        CalendarFrame.BorderBrush = Ui.Brush("Rule");
        CalendarFrame.BorderThickness = new Thickness(spec.PaneGap > 0 ? spec.BorderThickness : 0);
        CalendarPane.Clip = spec.PaneCornerRadius > 0 ? new RectangleGeometry(new Rect(CalendarPane.RenderSize), spec.PaneCornerRadius, spec.PaneCornerRadius) : null;
        foreach (var border in new[] { PriorityDivider, WishesDivider })
        {
            border.CornerRadius = new CornerRadius(spec.PaneCornerRadius);
            border.BorderThickness = spec.PaneGap > 0 ? new Thickness(spec.BorderThickness) :
                new Thickness(spec.MajorDividerThickness, border == WishesDivider ? spec.MajorDividerThickness : 0, 0, 0);
            border.Background = _paneFill;
            border.Effect = spec.Shadow is "hard-offset-4px-0blur" or "soft-window" or "dwm-mica-layered" ?
                new DropShadowEffect { Color = ((SolidColorBrush)Ui.Brush("HardShadow")).Color,
                    BlurRadius = spec.Id == "neotactile" ? 0 : 8, ShadowDepth = 4, Opacity = .6 } : null;
        }
        ArrangePanes();
        ApplyBackdrop();
    }

    private void SizeThemeTabs(double width)
    {
        bool rail = Tabs.Orientation == Orientation.Vertical;
        Tabs.Margin = new Thickness(!rail && width > 600 ? 11 : 0, 0, 0, 0);
        foreach (Button tab in Tabs.Children)
        {
            tab.Height = rail ? 48 : double.NaN;
            tab.Width = width > 600 && ThemeManager.Ui.Id is ("compact" or "editorial") ? 75 : 38;
        }
    }

    private void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = ThemeManager.Dark ? 1 : 0, backdrop = ThemeManager.Ui.Id == "fluent" ? 2 : 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
        DwmSetWindowAttribute(hwnd, 38, ref backdrop, 4);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
}

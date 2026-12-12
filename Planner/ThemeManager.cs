using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace Planner;

internal sealed record ThemeSettings(string ColorMode = "charcoal", string FontTheme = "system-clean", string UiTheme = "hairline");
internal sealed record ColorSpec(string DisplayName, bool IsDark, Dictionary<string,string> Brushes);
internal sealed record FontSpec(string Id, string Code, string DisplayName, string WpfUiFontFamily, string WpfProseFontFamily,
    double BaseFontSize, double ProseLineHeight, bool ApplyProseToHeadings);
internal sealed record UiSpec(string Id, string Code, string DisplayName, string LayoutMode, double ChromeHeight,
    double LeftRailWidth, double OuterPadding, double PaneGap, double PaneCornerRadius, double CellCornerRadius,
    double CellGap, double BorderThickness, double MajorDividerThickness, double CheckboxRadius, string Shadow,
    string EventStyle, string TodayMarker, string SubtaskConnector, string TabIndicator);
internal sealed record ThemeCatalog(Dictionary<string,ColorSpec> ColorModes, FontSpec[] FontThemes, UiSpec[] UiThemes);

internal static class ThemeManager
{
    private sealed class Swatch : DependencyObject
    {
        public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Color), typeof(Swatch));
        public Color Color { get => (Color)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }
        public readonly SolidColorBrush Brush = new();
        public Swatch() => BindingOperations.SetBinding(Brush, SolidColorBrush.ColorProperty, new Binding(nameof(Color)) { Source = this });
    }

    private static readonly Dictionary<string,Swatch> Swatches = [];
    public static ThemeCatalog Catalog { get; } = Load();
    public static ThemeSettings Current { get; private set; } = new();
    public static UiSpec Ui { get; private set; } = Catalog.UiThemes[0];
    public static bool Dark => Catalog.ColorModes[Current.ColorMode].IsDark;
    private static readonly ResourceDictionary Common = new() { Source = new Uri("/MySchedule;component/ThemeCommon.xaml", UriKind.Relative) };

    private static ThemeCatalog Load()
    {
        using var stream = typeof(ThemeManager).Assembly.GetManifestResourceStream("Planner.ThemeTokens")!;
        return JsonSerializer.Deserialize<ThemeCatalog>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    private static FontFamily Family(string value) => new(new Uri("pack://application:,,,/MySchedule;component/"),
        value.Replace("pack://application:,,,/Fonts/", "./Fonts/"));

    public static void Apply(ThemeSettings? requested)
    {
        requested ??= new();
        var mode = requested.ColorMode is not null && Catalog.ColorModes.ContainsKey(requested.ColorMode) ? requested.ColorMode : "charcoal";
        var font = Catalog.FontThemes.FirstOrDefault(f => f.Id == requested.FontTheme) ?? Catalog.FontThemes[0];
        Ui = Catalog.UiThemes.FirstOrDefault(u => u.Id == requested.UiTheme) ?? Catalog.UiThemes[0];
        Current = new(mode, font.Id, Ui.Id);
        var colors = new ResourceDictionary { ["IsDarkTheme"] = Dark };
        var palette = new Dictionary<string,string>(Catalog.ColorModes[mode].Brushes);
        // Paper's amber is retained on strokes. Small text and filled actions need higher contrast.
        palette["ActionInk"] = palette["ActionFill"] = mode == "paper" ? "#92540B" : palette["Accent"];
        foreach (var (key, hex) in palette)
        {
            if (!Swatches.TryGetValue(key, out var swatch)) Swatches.Add(key, swatch = new Swatch());
            swatch.Color = (Color)ColorConverter.ConvertFromString(hex);
            colors[key] = swatch.Brush;
        }
        var uiFont = Family(font.WpfUiFontFamily);
        var prose = Family(font.WpfProseFontFamily);
        var fonts = new ResourceDictionary { ["AppFontFamily"] = uiFont, ["ProseFontFamily"] = prose,
            ["HeadingFontFamily"] = font.ApplyProseToHeadings ? prose : uiFont, ["AppBaseFontSize"] = font.BaseFontSize,
            ["ProseLineHeight"] = font.BaseFontSize * font.ProseLineHeight };
        var shape = new ResourceDictionary { ["CheckRadius"] = new CornerRadius(Ui.CheckboxRadius) };
        bool rail = Ui.Id == "leftrail";
        shape["KeycapBorder"] = new Thickness(Ui.Id is "neotactile" or "editorial" or "instrument" ? 1 : 0);
        shape["KeycapShadow"] = Ui.Id is "neotactile" or "instrument" ? new System.Windows.Media.Effects.DropShadowEffect
        { ShadowDepth = Ui.Id == "neotactile" ? 3 : 1, BlurRadius = 0, Color = Swatches["HardShadow"].Color } : null;
        shape["TabRadius"] = new CornerRadius(Ui.Id is "bento" or "tonal" ? 10 : Ui.PaneCornerRadius);
        shape["TabLabelVisibility"] = Ui.Id is "compact" or "editorial" ? Visibility.Visible : Visibility.Collapsed;
        shape["SelectedTabFill"] = Ui.Id is "hairline" or "leftrail" ? Brushes.Transparent : colors[Ui.Id == "swiss" ? "Ink" : "Marked"];
        shape["SelectedTabInk"] = colors[Ui.Id == "swiss" ? "Surface" : "ActionInk"];
        shape["IndicatorHeight"] = rail ? double.NaN : 2d;
        shape["IndicatorWidth"] = rail ? 3d : Ui.Id == "fluent" ? 16d : double.NaN;
        shape["IndicatorAlign"] = rail ? HorizontalAlignment.Left : Ui.Id == "fluent" ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        shape["IndicatorVertical"] = rail ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        shape["IndicatorMargin"] = rail ? new Thickness(0,5,0,5) : new Thickness(7,0,7,0);
        Application.Current.Resources = new ResourceDictionary { MergedDictionaries = { colors, fonts, Common, shape } };
    }

    public static void Prose(FrameworkElement element)
    {
        element.SetResourceReference(TextElement.FontFamilyProperty, "ProseFontFamily");
        element.SetResourceReference(TextBlock.LineHeightProperty, "ProseLineHeight");
    }
}

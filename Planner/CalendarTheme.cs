using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Planner;

public partial class MainWindow
{
    private static Border EventSurface(TextBlock title, Brush mark)
    {
        var theme = ThemeManager.Ui.Id;
        var shell = new Border { BorderBrush = mark, Child = title, Padding = new Thickness(5,0,0,0),
            BorderThickness = new Thickness(theme switch { "swiss" or "compact" => 4, "leftrail" => 3, _ => 2 },0,0,0) };
        switch (theme)
        {
            case "neotactile":
                shell.BorderThickness = new Thickness(4,1,1,1);
                shell.Background = Ui.Brush("Surface");
                break;
            case "leftrail":
                shell.Background = Ui.Brush("AccentSoft");
                break;
            case "bento": case "tonal": case "instrument": case "editorial": case "fluent":
                shell.Child = null;
                var row = new DockPanel();
                var dot = new Border { Width = theme == "fluent" ? 3 : 5, Height = theme == "fluent" ? 12 : 5,
                    Background = mark, CornerRadius = new CornerRadius(theme == "editorial" ? 0 : 3),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,4,0) };
                row.Children.Add(dot);
                row.Children.Add(title);
                shell.BorderThickness = new Thickness(0);
                shell.CornerRadius = new CornerRadius(theme == "bento" ? 12 : 4);
                shell.Background = theme switch { "instrument" => Ui.Brush("WellBackground"),
                    "fluent" or "bento" => Ui.Brush("AccentSoft"), _ => Brushes.Transparent };
                if (theme == "editorial")
                {
                    var grid = new Grid { ClipToBounds = true };
                    grid.Children.Add(row);
                    grid.Children.Add(new Line { X2 = 500, Stroke = mark, StrokeDashArray = [2,2], VerticalAlignment = VerticalAlignment.Bottom });
                    shell.Child = grid;
                }
                else shell.Child = row;
                break;
        }
        return shell;
    }

    private static void DecorateToday(Border chip, TextBlock number)
    {
        var id = ThemeManager.Ui.Id;
        chip.CornerRadius = new CornerRadius(id switch { "bento" or "editorial" => 15, "swiss" or "tonal" => 0, "fluent" => 6, _ => 3 });
        chip.BorderBrush = Ui.Brush("Accent");
        if (id is "editorial" or "instrument" or "tonal" or "swiss")
        {
            chip.Background = Ui.Brush(id == "instrument" ? "WellBackground" : "AgendaCurrent");
            number.Foreground = Ui.Brush("ActionInk");
            chip.BorderThickness = id switch { "tonal" => new Thickness(0,0,0,2), "swiss" => new Thickness(0,3,0,0), _ => new Thickness(1) };
        }
        if (id == "neotactile") chip.Effect = new DropShadowEffect { BlurRadius = 0, ShadowDepth = 2 };
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Planner;

internal static class SubtaskThread
{
    public static void AddToggle(DockPanel header, string title, bool expanded, Action toggle)
    {
        var icon = new Polyline
        {
            Points = expanded ? [new(1, 6), new(6, 1), new(11, 6)] : [new(1, 1), new(6, 6), new(11, 1)],
            Stroke = Ui.Brush("Ink"), StrokeThickness = 1.2
        };
        var button = Ui.Button(icon, toggle);
        button.Width = button.Height = 26;
        button.MinHeight = button.MinWidth = 0;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(6, 0, 0, 0);
        button.BorderBrush = Ui.Brush("AgendaQuiet");
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        var label = $"{title} 세부 작업 {(expanded ? "접기" : "펼치기")}";
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
        DockPanel.SetDock(button, Dock.Right);
        header.Children.Add(button);
    }

    public static void AddSteps(StackPanel panel, Subtask[] steps, Func<Subtask[], bool> save)
    {
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            var row = new DockPanel { Margin = new Thickness(9, 0, 0, 0) };
            row.Children.Add(BuildConnector(hasNext: i + 1 < steps.Length));
            var text = Ui.Text(step.Title, step.IsDone ? "MutedText" : null, 13);
            text.TextWrapping = TextWrapping.Wrap;
            if (step.IsDone) text.TextDecorations = TextDecorations.Strikethrough;
            var check = Ui.CompletionCheck(step.Title, step.IsDone, done =>
                save(steps.Select(s => s.Id == step.Id ? s with { IsDone = done } : s).ToArray()));
            check.Content = text;
            check.Margin = new Thickness(0, 3, 0, 3);
            row.Children.Add(check);
            panel.Children.Add(row);
        }
    }

    private static Grid BuildConnector(bool hasNext)
    {
        var connector = ThemeManager.Ui.SubtaskConnector;
        var branch = new Grid
        {
            Width = connector == "tight-solid-elbow" ? 10 : 14,
            Margin = new Thickness(0, 0, 5, 0)
        };
        branch.RowDefinitions.Add(new RowDefinition());
        branch.RowDefinitions.Add(new RowDefinition());
        var line = Ui.Brush("AgendaQuiet");
        if (connector == "dotted-elbow")
        {
            branch.Children.Add(new Path
            {
                Data = Geometry.Parse("M0,0 V8 H14"), Stretch = Stretch.Fill,
                Stroke = line, StrokeDashArray = [2, 2]
            });
        }
        else
        {
            var elbow = new Border { BorderBrush = line };
            elbow.BorderThickness = connector switch
            {
                "bold-1.5px-orthogonal" => new Thickness(1.5, 0, 0, 1.5),
                "vertical-guide-only" => new Thickness(1, 0, 0, 0),
                _ => new Thickness(1, 0, 0, 1)
            };
            if (connector == "curved-elbow") elbow.CornerRadius = new CornerRadius(0, 0, 0, 5);
            branch.Children.Add(elbow);
        }
        if (hasNext)
        {
            var stem = new Border { BorderBrush = line, BorderThickness = new Thickness(1, 0, 0, 0) };
            Grid.SetRow(stem, 1);
            branch.Children.Add(stem);
        }
        return branch;
    }
}

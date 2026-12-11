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

    public static void AddSteps(StackPanel panel, Subtask[] steps, Action<Guid, bool>? toggle = null)
    {
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            var row = new DockPanel { Margin = new Thickness(9, 0, 0, 0) };
            var branch = new Grid { Width = 14, Margin = new Thickness(0, 0, 5, 0) };
            branch.RowDefinitions.Add(new RowDefinition());
            branch.RowDefinitions.Add(new RowDefinition());
            var line = Ui.Brush("AgendaQuiet");
            var elbow = new Border { BorderBrush = line, BorderThickness = new Thickness(1, 0, 0, 1) };
            branch.Children.Add(elbow);
            if (i + 1 < steps.Length)
            {
                var stem = new Border { BorderBrush = line, BorderThickness = new Thickness(1, 0, 0, 0) };
                Grid.SetRow(stem, 1);
                branch.Children.Add(stem);
            }
            row.Children.Add(branch);
            var text = Ui.Text(step.Title, step.IsDone ? "MutedText" : null, 13);
            text.TextWrapping = TextWrapping.Wrap;
            if (step.IsDone) text.TextDecorations = TextDecorations.Strikethrough;
            FrameworkElement content = text;
            if (toggle is not null)
            {
                var check = new CheckBox { Content = text, IsChecked = step.IsDone };
                AutomationProperties.SetName(check, step.Title);
                check.Checked += (_, _) => toggle(step.Id, true);
                check.Unchecked += (_, _) => toggle(step.Id, false);
                content = check;
            }
            content.Margin = new Thickness(0, 3, 0, 3);
            row.Children.Add(content);
            panel.Children.Add(row);
        }
    }
}

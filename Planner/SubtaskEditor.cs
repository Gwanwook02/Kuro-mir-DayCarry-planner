using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Planner;

internal sealed class SubtaskEditor : StackPanel
{
    private readonly StackPanel _subtaskList = new();
    private readonly List<(Guid Id, TextBox Text, CheckBox Done)> _subtasks = [];

    public SubtaskEditor(Subtask[] items)
    {
        Children.Add(Ui.Header(Ui.Text("세부 작업", "PaneTitle"),
            Ui.Button("세부 작업 추가", () => AddSubtask(new Subtask(Guid.NewGuid(), "", false), focus: true))));
        Children.Add(_subtaskList);
        foreach (var subtask in items) AddSubtask(subtask, focus: false);
    }

    public Subtask[] Read() =>
        _subtasks.Where(field => !string.IsNullOrWhiteSpace(field.Text.Text))
            .Select(field => new Subtask(field.Id, field.Text.Text.Trim(), field.Done.IsChecked == true)).ToArray();

    private void AddSubtask(Subtask item, bool focus)
    {
        var text = Ui.Input("세부 작업 내용", item.Title);
        var done = new CheckBox { IsChecked = item.IsDone, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(done, "세부 작업 완료");
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var remove = Ui.Button("삭제", () =>
        {
            _subtasks.RemoveAll(field => field.Id == item.Id);
            _subtaskList.Children.Remove(row);
        }, "QuietButton");
        remove.Margin = new Thickness(5, 0, 0, 0);
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);
        row.Children.Add(done);
        row.Children.Add(text);
        _subtaskList.Children.Add(row);
        _subtasks.Add((item.Id, text, done));
        if (focus)
        {
            row.BringIntoView();
            text.Focus();
        }
    }
}

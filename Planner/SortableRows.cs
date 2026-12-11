using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Planner;

internal sealed class SortableRows(string group, Guid[] visible, Action<Guid[]> save)
{
    private readonly string _format = "MySchedule.Sort." + group;

    public static SortableRows For<T>(string key, IEnumerable<T> items, MainWindow main, Window owner, Action refresh)
        where T : IEntry =>
        new(key, items.Select(item => item.Id).ToArray(), ids =>
        {
            if (main.Save(data => data.Reorder(key, ids), owner)) refresh();
        });

    public FrameworkElement Row(Guid id, UIElement content)
    {
        var row = new DockPanel { Background = Brushes.Transparent, AllowDrop = true };
        var grip = Ui.Text("⠿", "MutedText", 16);
        grip.Padding = new Thickness(4,2,6,2);
        grip.Cursor = Cursors.SizeNS;
        grip.Focusable = true;
        grip.ToolTip = "끌어서 순서 변경 · Alt+↑/↓";
        AutomationProperties.SetName(grip,"순서 변경");
        Point? start = null;
        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(row);
            if (e.OriginalSource == grip)
            {
                grip.Focus();
                grip.CaptureMouse();
                e.Handled = true;
            }
        };
        row.PreviewMouseLeftButtonUp += (_, _) =>
        {
            start = null;
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
        };
        row.PreviewMouseMove += (_,e) =>
        {
            if (start is not { } p || e.LeftButton!=MouseButtonState.Pressed) return;
            var delta=e.GetPosition(row)-p;
            if (Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance) return;
            start=null;
            Mouse.Capture(null);
            DragDrop.DoDragDrop(row,new DataObject(_format,id.ToString()),DragDropEffects.Move);
        };
        bool CanMove(DragEventArgs e, out Guid moving) =>
            Guid.TryParse(e.Data.GetData(_format, false) as string, out moving) &&
            moving != id && visible.Contains(moving);
        row.PreviewDragOver += (sender,e) =>
        {
            e.Effects=CanMove(e,out _) ? DragDropEffects.Move : DragDropEffects.None;
            row.Opacity=e.Effects==DragDropEffects.Move ? .7 : 1;
            e.Handled=true;
        };
        row.DragLeave += (_,_)=>row.Opacity=1;
        row.PreviewDrop += (_,e) =>
        {
            row.Opacity=1;
            if (!CanMove(e,out var moving)) return;
            var target = Array.IndexOf(visible, id);
            if (e.GetPosition(row).Y >= row.ActualHeight / 2) target++;
            if (Array.IndexOf(visible, moving) < target) target--;
            e.Handled = true;
            MoveTo(moving, target);
        };
        grip.KeyDown += (_,e) =>
        {
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if (Keyboard.Modifiers!=ModifierKeys.Alt || key is not (Key.Up or Key.Down)) return;
            e.Handled=true;
            var target = Array.IndexOf(visible, id) + (key == Key.Up ? -1 : 1);
            if (target >= 0 && target < visible.Length) MoveTo(id, target);
        };
        row.Children.Add(grip); row.Children.Add(content);
        return row;
    }

    private void MoveTo(Guid id, int index)
    {
        var ids = visible.ToList();
        ids.Remove(id);
        ids.Insert(index, id);
        save(ids.ToArray());
    }
}

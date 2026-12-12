using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Planner;

internal sealed partial class TextWorkspace
{
    private sealed class WritingRow : ListBoxItem
    {
        public int Depth { get; set; }
        public int Index { get; set; }
        public IWritingNode Node => (IWritingNode)Tag;
        public Button Handle { get; set; } = null!;
    }

    private sealed record DropSite(Guid? Parent, Guid? Anchor, bool After, Rect Indicator, bool Inside = false);
    private readonly Dictionary<Guid, WritingRow> _treeRows = [];
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Border _indicator = new() { Visibility = Visibility.Collapsed, BorderBrush = Ui.Brush("Accent") };
    private string DragFormat => _journal ? "MySchedule.Writing.Journal" : "MySchedule.Writing.Ideas";
    private long _lastScroll;
    private ScrollViewer? _treeScroll;
    private ItemsPresenter? _treeItems;

    private void EnableTreeMoves(Grid records)
    {
        records.Children.Add(_overlay);
        _overlay.Children.Add(_indicator);
        _list.AllowDrop = true;
        _list.PreviewDragOver += (_, e) => HandleTreeDrag(e, false);
        _list.PreviewDrop += (_, e) => HandleTreeDrag(e, true);
        _list.DragLeave += (_, _) => _indicator.Visibility = Visibility.Collapsed;
    }

    private void ConfigureTreeRow(WritingRow row, IWritingNode node, int depth)
    {
        row.Tag = node;
        row.Depth = depth;
        row.Index = _list.Items.Count;
        var content = (UIElement)row.Content;
        var panel = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(Math.Min(depth, 6) * 16, 0, 0, 0) };
        var handle = ReadingAction(node.Label + " 이동", "WritingMove", () => PickLocation(node));
        handle.Content = "⠿";
        handle.Foreground = Ui.Brush("Muted");
        handle.Cursor = Cursors.Hand;
        handle.ToolTip = "끌어서 이동 · 눌러서 위치 선택 · Alt+↑/↓";
        handle.Padding = new Thickness(4, 2, 7, 2);
        row.Handle = handle;
        row.Content = panel;
        panel.Children.Add(handle);
        panel.Children.Add(content);
        Point? start = null;
        row.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(row);
        row.PreviewMouseLeftButtonUp += (_, _) => start = null;
        row.PreviewMouseMove += (_, e) =>
        {
            if (start is not Point origin || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(row) - origin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            Mouse.Capture(null);
            e.Handled = true;
            try { DragDrop.DoDragDrop(row, new DataObject(DragFormat, node.Id.ToString()), DragDropEffects.Move); }
            finally { _indicator.Visibility = Visibility.Collapsed; }
        };
        row.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Up or Key.Down)) return;
            e.Handled = true;
            var siblings = _tree.Children(node.ParentId).Where(n => _treeRows.ContainsKey(n.Id)).ToList();
            int target = siblings.FindIndex(n => n.Id == node.Id) + (key == Key.Down ? 1 : -1);
            if (target >= 0 && target < siblings.Count) MoveNode(node, node.ParentId, siblings[target].Id, key == Key.Down);
        };
    }

    private void PickLocation(IWritingNode node)
    {
        var dialog = new WritingMoveDialog(_main, _tree, node);
        if (dialog.ShowDialog() == true) MoveNode(node, dialog.Destination);
    }

    private void MoveNode(IWritingNode node, Guid? parent, Guid? anchor = null, bool after = false)
    {
        if (!_main.Save(data => new WritingTree(data, _journal).Move(node, parent, anchor, after), _main)) return;
        _activeFile = node is WritingFile ? node.Id : parent;
        RefreshList();
        if (_treeRows.TryGetValue(node.Id, out var row))
        {
            _list.ScrollIntoView(row);
            row.Handle.Focus();
        }
        SetStatus(node.Label + " 이동 완료 · " + _tree.Path(parent));
    }

    private void HandleTreeDrag(DragEventArgs e, bool drop)
    {
        _indicator.Visibility = Visibility.Collapsed;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!Guid.TryParse(e.Data.GetData(DragFormat, false) as string, out var id) ||
            !_treeRows.TryGetValue(id, out var source)) return;
        var point = e.GetPosition(_list);
        var scroll = _treeScroll ??= FindVisual<ScrollViewer>(_list);
        if (scroll is null || point.X >= _list.ActualWidth - (scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible
                ? SystemParameters.VerticalScrollBarWidth : 0)) return;
        if (!drop && Environment.TickCount64 - _lastScroll > 140)
        {
            if (point.Y < 12) scroll.LineUp();
            else if (point.Y > _list.ActualHeight - 12) scroll.LineDown();
            _lastScroll = Environment.TickCount64;
        }
        var site = LocateDrop(point);
        if (site is null || site.Anchor == id || !_tree.CanPlace(source.Node, site.Parent)) return;
        e.Effects = DragDropEffects.Move;
        if (drop) { MoveNode(source.Node, site.Parent, site.Anchor, site.After); return; }
        var bounds = site.Indicator;
        Canvas.SetLeft(_indicator, bounds.Left);
        Canvas.SetTop(_indicator, bounds.Top);
        _indicator.Width = bounds.Width;
        _indicator.Height = bounds.Height;
        _indicator.BorderThickness = new Thickness(site.Inside ? 2 : 0);
        _indicator.Background = site.Inside ? null : Ui.Brush("Accent");
        _indicator.CornerRadius = new CornerRadius(site.Inside ? 4 : 1);
        _indicator.Visibility = Visibility.Visible;
    }

    private static T? FindVisual<T>(DependencyObject visual) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
        {
            var child = VisualTreeHelper.GetChild(visual, i);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private Rect RowBounds(WritingRow row)
    {
        var content = (FrameworkElement)row.Content;
        var origin = row.TranslatePoint(new Point(), _list);
        double left = content.TranslatePoint(new Point(), _list).X;
        return new Rect(left, origin.Y, Math.Max(0, origin.X + row.ActualWidth - left), row.ActualHeight);
    }

    private DropSite? LocateDrop(Point point)
    {
        var presenter = _treeItems ??= FindVisual<ItemsPresenter>(_list);
        if (presenter is null || VisualTreeHelper.GetChildrenCount(presenter) == 0 ||
            VisualTreeHelper.GetChild(presenter, 0) is not Panel host) return null;
        // Row margins and the indentation gutter are valid drop targets too.
        var row = host.Children.OfType<WritingRow>().FirstOrDefault(r => RowBounds(r).Bottom > point.Y);
        if (row is null)
        {
            if (_list.Items.Count == 0 || _list.Items[^1] is not WritingRow last ||
                !last.IsLoaded || VisualTreeHelper.GetParent(last) is null) return null;
            var bottom = RowBounds(last).Bottom;
            if (point.Y < bottom) return null;
            return new DropSite(null, null, true, new Rect(10, Math.Min(bottom, _list.ActualHeight-2),
                Math.Max(0, last.ActualWidth-10), 2));
        }
        var bounds = RowBounds(row);
        double fraction = (point.Y - bounds.Top) / Math.Max(1, bounds.Height);
        if (row.Node is WritingFile && fraction is > .25 and < .75 && point.X >= bounds.Left)
            return new DropSite(row.Node.Id, null, false, bounds, true);
        bool after = fraction >= .5;
        var hovered = row;
        var originalBounds = bounds;
        while (point.X < bounds.Left && row.Node.ParentId is Guid parent)
        {
            row = _treeRows[parent];
            // A virtualized ancestor can be above the viewport. Its indent still defines the drop depth.
            double left = originalBounds.Left - 16 * (Math.Min(hovered.Depth, 6) - Math.Min(row.Depth, 6));
            bounds = new Rect(left, bounds.Top, Math.Max(0, originalBounds.Right - left), bounds.Height);
        }
        int index = row.Index;
        int following = index + 1;
        if (after && following < _list.Items.Count && _list.Items[following] is WritingRow child && child.Depth > row.Depth)
        {
            if (row == hovered &&
                child.IsLoaded && VisualTreeHelper.GetParent(child) is not null && point.X >= RowBounds(child).Left)
                return Edge(child, false);
            while (++following < _list.Items.Count && ((WritingRow)_list.Items[following]).Depth > row.Depth) { }
        }
        if (after && following > index + 1)
        {
            var tail = (WritingRow)_list.Items[following-1];
            var y = tail.IsLoaded && VisualTreeHelper.GetParent(tail) is not null ? RowBounds(tail).Bottom : _list.ActualHeight;
            return new DropSite(row.Node.ParentId, row.Node.Id, true, Line(bounds, y));
        }
        if (row.IsLoaded && VisualTreeHelper.GetParent(row) is not null) return Edge(row, after);
        return new DropSite(row.Node.ParentId, row.Node.Id, after, Line(bounds, 0));
    }

    private DropSite Edge(WritingRow row, bool after)
    {
        var bounds = RowBounds(row);
        return new DropSite(row.Node.ParentId, row.Node.Id, after, Line(bounds, after ? bounds.Bottom : bounds.Top));
    }

    private Rect Line(Rect bounds, double y) =>
        new(bounds.Left, Math.Clamp(y-1, 0, Math.Max(0, _list.ActualHeight-2)), bounds.Width, 2);
}

internal sealed class WritingMoveDialog : PlannerDialog
{
    private readonly ComboBox _choices = new();
    public Guid? Destination => (_choices.SelectedItem as ComboBoxItem)?.Tag as Guid?;

    public WritingMoveDialog(Window owner, WritingTree tree, IWritingNode node)
        : base(owner, node is WritingFile ? "파일 이동" : "글 이동", 390, 235, false)
    {
        _choices.Items.Add(new ComboBoxItem { Content = "최상위" });
        _choices.SelectedIndex = 0;
        foreach (var file in tree.Destinations(node))
        {
            var option = new ComboBoxItem { Content = tree.Path(file.Id), Tag = file.Id };
            _choices.Items.Add(option);
            if (file.Id == node.ParentId) _choices.SelectedItem = option;
        }
        var move = Ui.Button("이동", () => DialogResult = true, "AccentButton");
        move.IsDefault = true;
        move.IsEnabled = false;
        _choices.SelectionChanged += (_, _) => move.IsEnabled = Destination != node.ParentId;
        var panel = new StackPanel();
        panel.Children.Add(Ui.Text(node.Label));
        panel.Children.Add(TextWorkspace.Field("이동할 위치", _choices, "WritingMoveLocation"));
        panel.Children.Add(Ui.Actions(Ui.Button("취소", Close), move));
        SetContent(panel);
        Loaded += (_, _) => _choices.Focus();
    }
}

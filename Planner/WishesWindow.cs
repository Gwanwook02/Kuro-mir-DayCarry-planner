using System.Windows;
using System.Windows.Controls;

namespace Planner;

internal sealed class WishesWindow : PlannerDialog
{
    private readonly MainWindow _main;
    private readonly PlannerStore _store;
    private readonly StackPanel _items = new();
    private readonly ScrollViewer _scroll;
    private readonly Button _activeTab;
    private readonly Button _doneTab;
    private bool _done;

    public WishesWindow(MainWindow main, PlannerStore store) : base(main, "하고 싶은 일", 570, 575)
    {
        _main = main;
        _store = store;
        _scroll = Ui.Scroll(_items);
        _activeTab = Ui.Button("진행 중", () => SetTab(false));
        _doneTab = Ui.Button("완료", () => SetTab(true));
        _activeTab.Margin = new Thickness(0, 0, 5, 0);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        tabs.Children.Add(_activeTab);
        tabs.Children.Add(_doneTab);
        var header = Ui.Header(tabs, Ui.Button("추가", () => Edit(null), "AccentButton"));
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_scroll);
        SetContent(root);
        SetTab(false);
    }

    private void SetTab(bool done)
    {
        _done = done;
        _activeTab.Style = Ui.Style(done ? "QuietButton" : "AccentButton");
        _doneTab.Style = Ui.Style(done ? "AccentButton" : "QuietButton");
        Render();
        _scroll.ScrollToTop();
    }

    private void Render()
    {
        _items.Children.Clear();
        var key = PlannerData.WishKey(_done);
        var wishes = _store.Data.Wishes.Where(item => item.IsDone == _done).Reverse();
        var items = _store.Data.Ordered(key, wishes).ToArray();
        var sort = SortableRows.For(key, items, _main, this, Render);
        foreach (var item in items)
        {
            var title = Ui.Text(item.Title, "PaneTitle");
            title.TextWrapping = TextWrapping.Wrap;
            var body = Ui.Text(item.Body, "MutedText");
            body.TextWrapping = TextWrapping.Wrap;
            body.Margin = new Thickness(0, 5, 0, 0);
            var state = Ui.Button(_done ? "진행 중으로" : "완료", () =>
            {
                if (_main.Save(data => data.Put(item with { IsDone = !_done }), this)) Render();
            });
            var block = new StackPanel { Margin = new Thickness(0, 2, 0, 3) };
            var header = new DockPanel();
            if (item.Subtasks.Length > 0)
                SubtaskThread.AddToggle(header, item.Title, item.SubtasksExpanded, () =>
                {
                    if (_main.Save(data => data.Put(item with { SubtasksExpanded = !item.SubtasksExpanded }), this)) Render();
                });
            header.Children.Add(title);
            block.Children.Add(header);
            if (item.Body.Length > 0) block.Children.Add(body);
            if (item.SubtasksExpanded)
                SubtaskThread.AddSteps(block, item.Subtasks, (id, done) =>
                {
                    var steps = item.Subtasks.Select(s => s.Id == id ? s with { IsDone = done } : s).ToArray();
                    _main.Save(data => data.Put(item with { Subtasks = steps }), this);
                    Render();
                });
            block.Children.Add(Ui.Actions(Ui.Button("수정", () => Edit(item), "QuietButton"), state));
            _items.Children.Add(Ui.Row(sort.Row(item.Id,block)));
        }
        if (_items.Children.Count == 0)
            _items.Children.Add(Ui.Text(_done ? "완료된 항목이 없습니다." : "진행 중인 항목이 없습니다.", "MutedText"));
    }

    private void Edit(Wish? item)
    {
        var editor = new WishEditor(this, _main, item);
        if (editor.ShowDialog() == true) Render();
    }
}

internal sealed class WishEditor : PlannerDialog
{
    public WishEditor(Window owner, MainWindow main, Wish? item) : base(owner, item is null ? "하고 싶은 일 추가" : "하고 싶은 일 수정", 490, 420)
    {
        var title = Ui.Input("제목", item?.Title ?? "");
        var body = Ui.Input("내용", item?.Body ?? "", multiline: true);
        body.Height = 90;
        var subtasks = new SubtaskEditor(item?.Subtasks ?? []);
        var fields = new StackPanel();
        fields.Children.Add(Ui.Field("제목", title));
        fields.Children.Add(Ui.Field("내용", body));
        fields.Children.Add(subtasks);
        var error = Ui.Text("", "MutedText");
        error.Foreground = Ui.Brush("Accent");
        var save = Ui.Button("저장", () =>
        {
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                error.Text = "제목을 입력하세요.";
                title.Focus();
                return;
            }
            var saved = (item ?? new Wish(Guid.NewGuid(), "", "", false)) with
            { Title = title.Text.Trim(), Body = body.Text.Trim(), Subtasks = subtasks.Read() };
            if (main.Save(data => data.Put(saved), this)) DialogResult = true;
        }, "AccentButton");
        save.IsDefault = true;
        var footer = new StackPanel();
        footer.Children.Add(error);
        footer.Children.Add(Ui.Actions(Ui.Button("취소", Close), save));
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(fields));
        SetContent(root);
        Loaded += (_, _) => title.Focus();
    }
}

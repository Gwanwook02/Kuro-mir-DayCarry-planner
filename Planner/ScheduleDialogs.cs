using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Planner;

internal sealed class DayWindow : PlannerDialog
{
    private readonly MainWindow _main;
    private readonly PlannerStore _store;
    private readonly DateOnly _day;
    private readonly ColorPalette _background;
    private readonly StackPanel _items = new();

    public DayWindow(MainWindow main, PlannerStore store, DateOnly day) : base(main, "날짜별 일정", 510, 475)
    {
        _main = main;
        _store = store;
        _day = day;
        var header = Ui.Header(Ui.Text(Ui.DateLabel(day), "PaneTitle"), Ui.Button("일정 추가", () => Edit(null), "AccentButton"));
        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        _background = new ColorPalette(this,"날짜 배경색",store.Data.DayColors.GetValueOrDefault(day),()=>store.Data.RecentColor);
        DockPanel.SetDock(_background,Dock.Top);
        body.Children.Add(_background);
        var close = Ui.Actions(Ui.Button("닫기",()=>
        {
            if (_background.Changed && _background.Selected is { } color &&
                !_main.Save(data=>data with { DayColors = new(data.DayColors){[day]=color}, RecentColor=color },this)) return;
            Close();
        }));
        DockPanel.SetDock(close,Dock.Bottom);
        body.Children.Add(close);
        body.Children.Add(Ui.Scroll(_items));
        SetContent(body);
        Render();
    }

    private void Render()
    {
        _items.Children.Clear();
        _background.Refresh();
        var key = PlannerData.DayKey(_day);
        var scheduled = _store.Data.Schedule.Where(item => item.ScheduledOn == _day).OrderBy(item => item.CreatedAt);
        var items = _store.Data.Ordered(key, scheduled).ToArray();
        var sort = SortableRows.For(key, items, _main, this, Render);
        foreach (var item in items)
        {
            var row = Ui.Button(item.CompletedOn is null ? item.Title : $"✓ {item.Title}", () => Edit(item), "QuietButton");
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            row.ToolTip = Ui.ScheduleDetail(item);
            if (ColorPalette.Ink(item.TitleColor) is { } ink) row.Foreground=ink;
            _items.Children.Add(Ui.Row(sort.Row(item.Id,row)));
        }
        if (_items.Children.Count == 0) _items.Children.Add(Ui.Text("등록된 일정이 없습니다.", "MutedText"));
    }

    private void Edit(ScheduleItem? item)
    {
        if (new ScheduleEditor(this, _store, item, _day, item?.IsPriority ?? false, fromCalendar: true, _main.Save).ShowDialog() == true)
            Render();
    }
}

internal sealed class ScheduleEditor : PlannerDialog
{
    private readonly ScheduleItem? _item;
    private readonly TextBox _title;
    private readonly TextBox _schedule;
    private readonly TextBox _due;
    private readonly CheckBox _priority;
    private readonly CheckBox? _completed;
    private readonly SubtaskEditor _subtasks;
    private readonly ColorPalette _titleColor;
    private readonly Func<Func<PlannerData, PlannerData>, Window, bool> _save;
    private readonly TextBlock _error = Ui.Text("", "MutedText");
    private bool _closed;

    public ScheduleEditor(Window owner, PlannerStore store, ScheduleItem? item, DateOnly? defaultDate,
        bool defaultPriority, bool fromCalendar, Func<Func<PlannerData, PlannerData>, Window, bool> save)
        : base(owner, item is null ? fromCalendar ? "일정 추가" : "우선 할 일 추가" : "일정 · 할 일 수정", 520, 546)
    {
        _item = item is null ? null : store.Data.Schedule.First(existing => existing.Id == item.Id);
        _save = save;
        _title = Ui.Input("제목", _item?.Title ?? "");
        _schedule = Ui.Input("일정 날짜", Ui.DateInput(_item is null ? defaultDate : _item.ScheduledOn));
        _due = Ui.Input("마감일", Ui.DateInput(_item?.DueOn));
        _priority = new CheckBox { Content = "우선 할 일에 표시", IsChecked = _item?.IsPriority ?? defaultPriority,
            Margin = new Thickness(0, 4, 0, 10) };
        var fields = new StackPanel();
        fields.Children.Add(Ui.Field("제목", _title));
        _titleColor=new ColorPalette(this,"일정 제목색",item?.TitleColor,()=>store.Data.RecentColor);
        fields.Children.Add(_titleColor);
        var dates = new Grid();
        dates.ColumnDefinitions.Add(new ColumnDefinition());
        dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        dates.ColumnDefinitions.Add(new ColumnDefinition());
        var scheduleField = Ui.Field("일정 날짜 · YYYY-MM-DD", _schedule);
        var dueField = Ui.Field("마감일 · YYYY-MM-DD", _due);
        Grid.SetColumn(dueField, 2);
        dates.Children.Add(scheduleField);
        dates.Children.Add(dueField);
        fields.Children.Add(dates);
        fields.Children.Add(_priority);

        if (_item is not null)
        {
            var caption = _item.CompletedOn is { } date ? $"완료 · {Ui.DateLabel(date)}" : "완료";
            _completed = new CheckBox { Content = caption, IsChecked = _item.CompletedOn is not null,
                Margin = new Thickness(0, 0, 0, 12) };
            fields.Children.Add(_completed);
        }

        _subtasks = new SubtaskEditor(_item?.Subtasks ?? []);
        fields.Children.Add(_subtasks);

        _error.Foreground = Ui.Brush("Accent");
        _error.TextWrapping = TextWrapping.Wrap;
        _error.Margin = new Thickness(0, 8, 0, 0);
        var saveButton = Ui.Button("저장", Save, "AccentButton");
        saveButton.IsDefault = true;
        var footer = new StackPanel();
        footer.Children.Add(_error);
        footer.Children.Add(Ui.Actions(Ui.Button("취소", Close), saveButton));
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(fields));
        SetContent(root);
        Loaded += (_, _) => _title.Focus();

        if (item is null && fromCalendar)
        {
            Closed += (_, _) => _closed = true;
            Deactivated += (_, _) => CheckForeground();
            SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(this)).AddHook(ActivationMessage);
        }
    }

    private void Save()
    {
        var title = _title.Text.Trim();
        if (title.Length == 0)
        {
            Fail("제목을 입력하세요.", _title);
            return;
        }
        if (!Ui.TryDate(_schedule.Text, out var scheduled))
        {
            Fail("일정 날짜를 YYYY-MM-DD 형식으로 입력하세요.", _schedule);
            return;
        }
        if (!Ui.TryDate(_due.Text, out var due))
        {
            Fail("마감일을 YYYY-MM-DD 형식으로 입력하세요.", _due);
            return;
        }
        var priority = _priority.IsChecked == true;
        if (scheduled is null && !priority)
        {
            Fail("일정 날짜를 입력하거나 우선 할 일에 표시를 선택하세요.", _schedule);
            return;
        }

        var item = new ScheduleItem(_item?.Id ?? Guid.NewGuid(), title, scheduled, due, _item?.CreatedOn ?? Ui.Today,
            _item?.CreatedAt ?? DateTimeOffset.Now, priority, _completed?.IsChecked == true ? _item?.CompletedOn ?? Ui.Today : null,
            _subtasks.Read()) { SubtasksExpanded = _item?.SubtasksExpanded ?? false, TitleColor=_titleColor.Selected };
        if (_save(data => data.Put(item) with { RecentColor=_titleColor.Changed?_titleColor.Selected:data.RecentColor }, this)) DialogResult = true;
    }

    private void Fail(string message, TextBox control)
    {
        _error.Text = message;
        control.Focus();
    }

    private IntPtr ActivationMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x001C && wParam == IntPtr.Zero) CheckForeground();
        return IntPtr.Zero;
    }

    private void CheckForeground() => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
    {
        if (_closed || IsActive) return;
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return;
        GetWindowThreadProcessId(window, out var process);
        if (process != 0 && process != (uint)Environment.ProcessId) Close();
    }));

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}

internal sealed class PriorityWindow : PlannerDialog
{
    private readonly MainWindow _main;
    private readonly PlannerStore _store;
    private readonly DateOnly _day;
    private readonly StackPanel _items = new();
    private readonly ScrollViewer _scroll;
    private readonly Button _openTab;
    private readonly Button _doneTab;
    private bool _done;

    public PriorityWindow(MainWindow main, PlannerStore store, DateOnly day) : base(main, "우선 할 일", 566, 590)
    {
        _main = main;
        _store = store;
        _day = day;
        _scroll = Ui.Scroll(_items);
        var header = Ui.Header(Ui.Text(Ui.DateLabel(day), "PaneTitle"), Ui.Button("추가", () => Edit(null), "AccentButton"));
        _openTab = Ui.Button("미완료", () => SetTab(false));
        _doneTab = Ui.Button("완료", () => SetTab(true));
        _openTab.Margin = new Thickness(0, 0, 5, 0);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        tabs.Children.Add(_openTab);
        tabs.Children.Add(_doneTab);
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(tabs);
        root.Children.Add(_scroll);
        SetContent(root);
        SetTab(false);
    }

    private void SetTab(bool done)
    {
        _done = done;
        _openTab.Style = Ui.Style(done ? "QuietButton" : "AccentButton");
        _doneTab.Style = Ui.Style(done ? "AccentButton" : "QuietButton");
        Render();
        _scroll.ScrollToTop();
    }

    private void Edit(ScheduleItem? item)
    {
        if (new ScheduleEditor(this, _store, item, null, defaultPriority: true, fromCalendar: false, _main.Save).ShowDialog() == true)
            Render();
    }

    private void Render()
    {
        _items.Children.Clear();
        var key = PlannerData.PriorityKey(_done);
        var items = _store.Data.Ordered(key, _store.Data.Priority(_day, _done)).ToArray();
        var sort = SortableRows.For(key, items, _main, this, Render);
        foreach (var item in items)
        {
            var block = new StackPanel();
            var title = Ui.Text(item.Title);
            title.TextWrapping = TextWrapping.Wrap;
            title.FontWeight = FontWeights.SemiBold;
            var edit = Ui.Button(title, () => Edit(item), "QuietButton");
            edit.HorizontalContentAlignment = HorizontalAlignment.Left;
            edit.Padding = new Thickness(3, 3, 0, 3);
            var check = new CheckBox { IsChecked = item.CompletedOn is not null, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, $"{item.Title} 완료");
            void ToggleDone(object sender, RoutedEventArgs e) =>
                Update(item with { CompletedOn = check.IsChecked == true ? Ui.Today : null });
            check.Checked += ToggleDone;
            check.Unchecked += ToggleDone;
            var row = new DockPanel();
            if (item.Subtasks.Length > 0)
                SubtaskThread.AddToggle(row, item.Title, item.SubtasksExpanded,
                    () => Update(item with { SubtasksExpanded = !item.SubtasksExpanded }));
            row.Children.Add(check);
            row.Children.Add(edit);
            block.Children.Add(row);

            var detail = Ui.ScheduleDetail(item);
            if (detail.Length > 0)
            {
                var note = Ui.Text(detail, "MutedText", 11);
                note.Margin = new Thickness(25, 0, 0, 5);
                note.TextWrapping = TextWrapping.Wrap;
                block.Children.Add(note);
            }
            if (item.SubtasksExpanded)
                SubtaskThread.AddSteps(block, item.Subtasks, (id, done) =>
                {
                    var tasks = item.Subtasks.Select(s => s.Id == id ? s with { IsDone = done } : s).ToArray();
                    Update(item with { Subtasks = tasks });
                });
            _items.Children.Add(Ui.Row(sort.Row(item.Id,block)));
        }
        if (_items.Children.Count == 0)
            _items.Children.Add(Ui.Text(_done ? "완료된 할 일이 없습니다." : "미완료 할 일이 없습니다.", "MutedText"));
    }

    private void Update(ScheduleItem item)
    {
        _main.Save(data => data.Put(item), this);
        Render();
    }
}

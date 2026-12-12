using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Planner;

public partial class MainWindow
{
    private static readonly DateOnly LastMonth = new(DateOnly.MaxValue.Year, 12, 1);
    private readonly Dictionary<DateOnly, DayCell> _cells = [];
    private DispatcherTimer? _hold;

    private sealed class DayCell : Border
    {
        public Border Highlight { get; } = new() { IsHitTestVisible = false, BorderBrush = Ui.Brush("Accent") };

        public DayCell(UIElement content)
        {
            Focusable = true;
            ClipToBounds = true;
            var layers = new Grid();
            layers.Children.Add(content);
            layers.Children.Add(Highlight);
            Child = layers;
        }

        public void AddGuide()
        {
            var line = new System.Windows.Shapes.Line { X1 = 0, X2 = 0, Y1 = 0, Y2 = 1000,
                Stroke = Ui.Brush("RuleStrong"), StrokeDashArray = [2, 2], IsHitTestVisible = false };
            ((Grid)Child).Children.Add(line);
        }

        // Each week and column gets an equal share, even when the previous size showed more titles.
        protected override Size MeasureOverride(Size constraint)
        {
            base.MeasureOverride(constraint);
            return default;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }

    private void RefreshAgenda()
    {
        RenderCalendar();
        RenderSidebars();
    }

    private void RenderCalendar()
    {
        StopHold();
        _cells.Clear();
        Days.Children.Clear();
        Days.RowDefinitions.Clear();
        if (Days.ColumnDefinitions.Count == 0)
        {
            for (var i = 0; i < 7; i++) Days.ColumnDefinitions.Add(new ColumnDefinition());
            Days.Background = Ui.Brush("AgendaRail");
            AgendaCanvas.SizeChanged += (_, e) => { if (e.WidthChanged) UpdatePriorityDateLabel(); };
        }
        MonthTitle.Text = $"{_month.Year}년 {_month.Month}월";
        PreviousMonthButton.IsEnabled = _month > DateOnly.MinValue;
        NextMonthButton.IsEnabled = _month < LastMonth;
        var offset = (int)_month.DayOfWeek;
        var dayCount = DateTime.DaysInMonth(_month.Year, _month.Month);
        var weeks = (offset + dayCount + 6) / 7;
        for (var i = 0; i < weeks; i++) Days.RowDefinitions.Add(new RowDefinition());
        var schedules = _store.Data.Schedule.Where(item => item.ScheduledOn.HasValue)
            .OrderBy(item => item.CreatedAt).ToLookup(item => item.ScheduledOn!.Value);
        for (var i = 0; i < weeks * 7; i++)
        {
            var number = _month.DayNumber - offset + i;
            var day = number >= 0 && number <= DateOnly.MaxValue.DayNumber ? DateOnly.FromDayNumber(number) : (DateOnly?)null;
            var column = i % 7;
            var row = i / 7;
            var cell = day is { } date ? BuildDay(date, _store.Data.Ordered(PlannerData.DayKey(date), schedules[date]).ToArray()) : new Border();
            cell.Background = Ui.Brush(day == _today ? "AgendaCurrent" : column is 0 or 6 ? "AgendaWeekend" : "AgendaSurface");
            if (day is { } key && ColorPalette.Ink(_store.Data.DayColors.GetValueOrDefault(key)) is { } color)
                cell.Background = color;
            var theme = ThemeManager.Ui;
            cell.CornerRadius = new CornerRadius(theme.CellCornerRadius);
            cell.Margin = theme.CellGap > 0 ? new Thickness(theme.CellGap / 2) :
                new Thickness(column == 0 ? 0 : theme.BorderThickness, 0, 0, 0);
            cell.BorderThickness = theme.CellGap > 0 ? new Thickness(theme.BorderThickness) : new Thickness(0, theme.BorderThickness, 0, 0);
            if (theme.Id == "editorial" && cell is DayCell ledger && column > 0)
                ledger.AddGuide();
            cell.BorderBrush = Ui.Brush(row == 0 ? "AgendaRule" : "AgendaRail");
            Grid.SetColumn(cell, column);
            Grid.SetRow(cell, row);
            Days.Children.Add(cell);
        }
        if (CompactAgenda) ArrangePanes();
    }

    private DayCell BuildDay(DateOnly date, ScheduleItem[] items)
    {
        var dateLabel = Ui.Text(date.Day.ToString(), fontSize: 13);
        dateLabel.FontWeight = FontWeights.Medium;
        dateLabel.HorizontalAlignment = HorizontalAlignment.Center;
        var chip = new Border { Child = dateLabel, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        if (date == _today)
        {
            chip.Background = Ui.Brush("Accent");
            dateLabel.Foreground = Ui.Brush("AccentInk");
        }
        else if (date.Month != _month.Month) dateLabel.Foreground = Ui.Brush("AgendaQuiet");
        else if (date.DayOfWeek == DayOfWeek.Saturday) dateLabel.Foreground = Ui.Brush("AgendaSaturday");
        else if (date.DayOfWeek == DayOfWeek.Sunday) dateLabel.Foreground = Ui.Brush("AgendaSunday");

        if (date == _today) DecorateToday(chip, dateLabel);
        var content = new Grid { VerticalAlignment = VerticalAlignment.Top };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 3; i++) content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(chip);
        var events = new StackPanel();
        Grid.SetRow(events, 1);
        Grid.SetColumnSpan(events, 2);
        content.Children.Add(events);
        var frame = new DayCell(content);
        AutomationProperties.SetName(frame, Ui.DateLabel(date));
        AutomationProperties.SetHelpText(frame, "Enter로 날짜별 일정 열기, Space로 우선 목록 날짜 선택");
        _cells.Add(date, frame);
        MarkPriorityDate(date, frame);
        frame.IsKeyboardFocusedChanged += (_, _) => MarkPriorityDate(date, frame);

        var countLabel = Ui.Text("");
        var more = Ui.Button(new Viewbox { Child = countLabel, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left }, () => ShowDay(date), "CellButton");
        RequireDoubleClick(more);
        more.Foreground = Ui.Brush("ActionInk");
        more.FontWeight = FontWeights.SemiBold;
        more.Padding = new Thickness(0);
        more.Visibility = Visibility.Collapsed;
        content.Children.Add(more);
        frame.SizeChanged += (_, e) =>
        {
            var height = Math.Max(0, e.NewSize.Height - frame.BorderThickness.Top);
            var shortCell = height < 56;
            var narrow = e.NewSize.Width < 65;
            var side = shortCell || narrow ? 3 : 5;
            var top = shortCell ? 0 : 4;
            var bottom = shortCell ? 1 : 5;
            content.Margin = new Thickness(side, top, side, bottom);
            chip.Width = narrow ? 19 : 24;
            chip.Height = Math.Min(height, shortCell ? 16 : 22);
            dateLabel.FontSize = shortCell ? 11 : 13;

            var rowHeight = shortCell || ThemeManager.Ui.Id == "compact" ? 16 : 20;
            var slots = Math.Max(0, (int)((height - top - chip.Height - bottom) / rowHeight));
            var visible = Math.Min(items.Length, Math.Min(3, slots));
            var besideDate = visible == slots;
            while (events.Children.Count > visible) events.Children.RemoveAt(events.Children.Count - 1);
            while (events.Children.Count < visible) events.Children.Add(CalendarEvent(items[events.Children.Count]));
            foreach (Button button in events.Children) button.Height = rowHeight;

            var hidden = items.Length - visible;
            more.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (hidden == 0) return;
            Grid.SetRow(more, besideDate ? 0 : 2);
            Grid.SetColumn(more, besideDate ? 1 : 0);
            Grid.SetColumnSpan(more, besideDate ? 1 : 2);
            more.Height = besideDate ? chip.Height : rowHeight;
            more.FontSize = besideDate && narrow ? 10 : 12;
            countLabel.Text = $"+{hidden}개";
            var description = $"{Ui.DateLabel(date)} 일정 {hidden}개 더 보기";
            more.ToolTip = description;
            AutomationProperties.SetName(more, description);
        };

        WireDayInput(frame, date);
        return frame;
    }

    private void WireDayInput(DayCell frame, DateOnly date)
    {
        Point pressedAt = default;
        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (EditingLayout || Ui.StartedOnButton(e.OriginalSource)) return;
            frame.Focus();
            StopHold();
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                ShowDay(date);
                return;
            }
            pressedAt = e.GetPosition(frame);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                StopHold();
                if (Mouse.LeftButton == MouseButtonState.Pressed && frame.IsMouseOver)
                    SelectPriorityDay(date, followToday: false);
            };
            _hold = timer;
            timer.Start();
        };
        frame.MouseMove += (_, e) =>
        {
            if (_hold is not null && (e.GetPosition(frame) - pressedAt).Length > 8) StopHold();
        };
        frame.PreviewMouseLeftButtonUp += (_, _) => StopHold();
        frame.MouseLeave += (_, _) => StopHold();
        frame.KeyDown += (_, e) =>
        {
            if (EditingLayout || !frame.IsKeyboardFocused) return;
            if (e.Key == Key.Enter) ShowDay(date);
            else if (e.Key == Key.Space) SelectPriorityDay(date, followToday: false);
            else return;
            e.Handled = true;
        };
    }

    private Button CalendarEvent(ScheduleItem item)
    {
        var done = item.CompletedOn is not null;
        var title = Ui.Text(item.Title, fontSize: 12);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        if (done)
        {
            title.Foreground = Ui.Brush("AgendaQuiet");
            title.TextDecorations = TextDecorations.Strikethrough;
        }
        if (ColorPalette.Ink(item.TitleColor) is { } ink) title.Foreground = ink;
        var button = Ui.Button(EventSurface(title, Ui.Brush(done ? "AgendaQuiet" : item.IsPriority ? "Accent" : "AgendaEvent")),
            () => ShowDay(item.ScheduledOn!.Value), "CellButton");
        RequireDoubleClick(button);
        button.Padding = new Thickness(0);
        AutomationProperties.SetName(button, done ? $"{item.Title}, 완료" : item.Title);
        button.ToolTip = done ? $"{item.Title} · {Ui.DateLabel(item.CompletedOn!.Value)} 완료" : item.Title;
        return button;
    }

    private void MarkPriorityDate(DateOnly day, DayCell frame)
    {
        var focus = frame.IsKeyboardFocused ? 1 : 0;
        var picked = day == _priorityDay && day != _today;
        frame.Highlight.BorderThickness = new Thickness(focus, picked ? 2 : focus, focus, focus);
    }

    private void StopHold()
    {
        _hold?.Stop();
        _hold = null;
    }

    private void SelectPriorityDay(DateOnly day, bool followToday)
    {
        var previous = _priorityDay;
        _priorityDay = day;
        _followingToday = followToday;
        if (_cells.TryGetValue(previous, out var oldCell)) MarkPriorityDate(previous, oldCell);
        if (_cells.TryGetValue(day, out var newCell)) MarkPriorityDate(day, newCell);
        RenderSidebars();
    }

    private void RenderSidebars()
    {
        UpdatePriorityDateLabel();
        TodayButton.Visibility = ShowingCurrentMonth && _priorityDay == _today ? Visibility.Collapsed : Visibility.Visible;
        RenderPriorities();
        RenderWishes();
    }

    private void RenderPriorities()
    {
        PriorityPreview.Children.Clear();
        _priorityExpiry.Stop();
        var now = DateTimeOffset.Now;
        DateTimeOffset? firstCompletion = null;
        foreach (var item in _store.Data.Ordered(PlannerData.PriorityKey(false), _store.Data.AgendaPriority(_priorityDay, now)))
        {
            var labels = new StackPanel();
            var title = SideLabel(item.Title, item.CompletedOn.HasValue ? "AgendaQuiet" : "Ink");
            if (item.CompletedAt is { } stamp && item.CompletedOn.HasValue)
            {
                title.TextDecorations = TextDecorations.Strikethrough;
                if (firstCompletion is null || stamp < firstCompletion) firstCompletion = stamp;
            }
            labels.Children.Add(SideHeader(title, item.CompletedOn.HasValue,
                done => Save(data => data.Put(item with { CompletedOn = done ? Ui.Today : null }), this),
                item.Subtasks.Length > 0, item.SubtasksExpanded,
                () => Save(data => data.Put(item with { SubtasksExpanded = !item.SubtasksExpanded }), this)));
            if (item.DueOn is { } due)
            {
                var detail = SideLabel($"마감 {Ui.ShortDate(due)}", "AgendaQuiet", 11);
                detail.Margin = new Thickness(0, 2, 0, 0);
                labels.Children.Add(detail);
            }
            if (item.SubtasksExpanded)
                SubtaskThread.AddSteps(labels, item.Subtasks,
                    steps => Save(data => data.Put(item with { Subtasks = steps }), this));
            AddSideRow(PriorityPreview, labels);
        }
        if (PriorityPreview.Children.Count == 0)
            AddSideRow(PriorityPreview, SideLabel("미완료 할 일이 없습니다.", "Muted", 13));

        if (firstCompletion is not { } earliest) return;
        var remaining = PlannerData.CompletionDisplayTime - (DateTimeOffset.Now - earliest);
        _priorityExpiry.Interval = TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 1, int.MaxValue));
        _priorityExpiry.Start();
    }

    private void RenderWishes()
    {
        WishesPreview.Children.Clear();
        foreach (var item in _store.Data.OrderedWishes(done: false))
        {
            var block = new StackPanel();
            block.Children.Add(SideHeader(SideLabel(item.Title), item.IsDone,
                done => Save(data => data.Put(item with { IsDone = done }), this),
                item.Subtasks.Length > 0, item.SubtasksExpanded,
                () => Save(data => data.Put(item with { SubtasksExpanded = !item.SubtasksExpanded }), this)));
            if (item.SubtasksExpanded)
                SubtaskThread.AddSteps(block, item.Subtasks,
                    steps => Save(data => data.Put(item with { Subtasks = steps }), this));
            AddSideRow(WishesPreview, block);
        }
        if (WishesPreview.Children.Count == 0)
            AddSideRow(WishesPreview, SideLabel("등록된 항목이 없습니다.", "Muted", 13));
    }

    private static DockPanel SideHeader(TextBlock title, bool done, Func<bool, bool> save,
        bool hasSteps, bool expanded, Action toggle)
    {
        var row = new DockPanel();
        var check = Ui.CompletionCheck(title.Text + " 완료", done, save);
        check.VerticalAlignment = VerticalAlignment.Center;
        check.Margin = new Thickness(0, 0, 4, 0);
        row.Children.Add(check);
        if (hasSteps) SubtaskThread.AddToggle(row, title.Text, expanded, toggle);
        row.Children.Add(title);
        return row;
    }

    internal void UpdatePriorityDateLabel()
    {
        var format = CompactAgenda ? "M.d (ddd)" : "M월 d일 (ddd)";
        PriorityDate.Text = _priorityDay.ToString(format, CultureInfo.GetCultureInfo("ko-KR"));
        PriorityDate.TextTrimming = TextTrimming.CharacterEllipsis;
        var fullDate = Ui.DateLabel(_priorityDay);
        PriorityDate.ToolTip = fullDate;
        AutomationProperties.SetName(PriorityDate, fullDate);
    }

    private static TextBlock SideLabel(string text, string brush = "Ink", double size = 14)
    {
        var label = Ui.Text(text, fontSize: size);
        label.Foreground = Ui.Brush(brush);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.ToolTip = text;
        AutomationProperties.SetName(label, text);
        return label;
    }

    private static void AddSideRow(StackPanel list, UIElement content)
    {
        list.Children.Add(new Border { Child = content, BorderBrush = Ui.Brush("AgendaRail"),
            BorderThickness = new Thickness(0, list.Children.Count == 0 ? 0 : 1, 0, 0), Padding = new Thickness(0, 7, 0, 7) });
    }

    private void ShowDay(DateOnly date) => new DayWindow(this, _store, date).ShowDialog();

    private bool ShowingCurrentMonth => _month.Year == _today.Year && _month.Month == _today.Month;

    private void PreviousMonth(object sender, RoutedEventArgs e) => StepMonth(-1);
    private void NextMonth(object sender, RoutedEventArgs e) => StepMonth(1);

    private void StepMonth(int step)
    {
        if ((step < 0 && _month == DateOnly.MinValue) || (step > 0 && _month == LastMonth)) return;
        var target = _month.AddMonths(step);
        UpdateToday();
        ShowMonth(target);
    }

    private void GoToday(object sender, RoutedEventArgs e)
    {
        CloseOptions(restoreFocus: true);
        UpdateToday();
        ShowMonth(_today);
    }

    private void ShowMonth(DateOnly date)
    {
        _month = new DateOnly(date.Year, date.Month, 1);
        _followingToday = ShowingCurrentMonth;
        _priorityDay = _followingToday ? _today : _month;
        SetTab(ScheduleTab, null);
        RefreshAgenda();
    }
}

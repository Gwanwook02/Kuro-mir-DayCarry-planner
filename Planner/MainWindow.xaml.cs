using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Planner;

public partial class MainWindow : Window
{
    private readonly PlannerStore _store;
    private readonly TextWorkspace _journal;
    private readonly TextWorkspace _ideas;
    private readonly DispatcherTimer _clock;
    private readonly DispatcherTimer _priorityExpiry = new();
    private readonly Grid[] _panes;
    private readonly Border[] _layoutOverlays;
    private SavedLayout _layout;
    private SavedLayout? _beforeEdit;
    private Point? _positionStart;
    internal DesktopLayer? Desktop { get; private set; }
    private Point _lastPointer;
    private DateOnly _today = Ui.Today;
    private DateOnly _month;
    private DateOnly _priorityDay;
    private bool _followingToday = true;
    private bool _syncingSliders;
    private bool EditingLayout => _beforeEdit is not null;
    private bool MovingWindow => _positionStart.HasValue;
    private bool CompactAgenda => AgendaCanvas.ActualWidth is > 0 and <= 600;

    internal MainWindow(PlannerStore store)
    {
        _store = store;
        _priorityDay = _today;
        _month = new(_today.Year, _today.Month, 1);
        _layout = SavedLayout.ForDisplay(store.Data.Layout);
        ThemeManager.Apply(store.Data.Theme);
        InitializeComponent();
        TransparencySlider.Maximum = SavedLayout.MaxTransparency;
        RequireDoubleClick(PriorityOpen);
        RequireDoubleClick(WishesOpen);
        _panes = [CalendarPane, PriorityPane, WishesPane];
        _layoutOverlays = [AddLayoutOverlay(0, "일정 기록"), AddLayoutOverlay(1, "우선 할 일"), AddLayoutOverlay(2, "하고 싶은 일")];
        PriorityPane.PreviewMouseLeftButtonDown += (_, args) => OpenOnDoubleClick(args, OpenPriorityList);
        WishesPane.PreviewMouseLeftButtonDown += (_, args) => OpenOnDoubleClick(args, OpenWishesList);
        RestoreWindow(_layout.Window);
        SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            SizeThemeTabs(e.NewSize.Width);
            BarActions.Margin = new Thickness(0, 0, e.NewSize.Width > 600 ? 7 : 0, 0);
        };
        SourceInitialized += (_, _) =>
        {
            var source = (HwndSource)PresentationSource.FromVisual(this);
            Desktop = new DesktopLayer(this, source.Handle);
            source.AddHook(WindowMessage);
        };
        Loaded += (_, _) => Desktop?.Pin();
        _journal = new TextWorkspace(this, store, journal: true);
        _ideas = new TextWorkspace(this, store, journal: false);
        foreach (var weekday in new[] { "일", "월", "화", "수", "목", "금", "토" })
        {
            var label = Ui.Text(weekday, "MutedText");
            if (weekday == "일") label.Foreground = Ui.Brush("AgendaSunday");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.FontSize = 12;
            Weekdays.Children.Add(label);
        }
        SetTab(ScheduleTab, null);
        InitializeThemes();
        _priorityExpiry.Tick += (_, _) => RenderSidebars();
        RefreshAgenda();
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clock.Tick += (_, _) => UpdateToday();
        _clock.Start();
        Activated += (_, _) => { UpdateToday(); RenderSidebars(); };
        Deactivated += (_, _) => CloseOptions();
        Closed += (_, _) => { Desktop?.Dispose(); _clock.Stop(); _priorityExpiry.Stop(); };
        InitializeSync();
    }

    internal bool Save(Func<PlannerData, PlannerData> change, Window owner)
    {
        try
        {
            _store.Update(change);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, $"기록을 저장할 수 없습니다.\n\n{error.Message}", "저장 오류",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        RefreshAgenda();
        return true;
    }

    private void UpdateToday()
    {
        var now = Ui.Today;
        if (now == _today) return;
        if (_month.Year == _today.Year && _month.Month == _today.Month)
            _month = new(now.Year, now.Month, 1);
        _today = now;
        if (_followingToday) _priorityDay = now;
        RefreshAgenda();
    }

    private void SetTab(Button active, TextWorkspace? content)
    {
        CloseOptions();
        foreach (var tab in new[] { ScheduleTab, JournalTab, IdeasTab })
        {
            tab.Style = Ui.Style(tab == active ? "BarSelected" : "BarButton");
            AutomationProperties.SetItemStatus(tab, tab == active ? "선택됨" : string.Empty);
        }
        AgendaCanvas.Visibility = content is null ? Visibility.Visible : Visibility.Collapsed;
        Workspace.Content = content;
        Workspace.Visibility = content is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowSchedule(object sender, RoutedEventArgs e) => SetTab(ScheduleTab, null);
    private void ShowJournal(object sender, RoutedEventArgs e) => SetTab(JournalTab, _journal);
    private void ShowIdeas(object sender, RoutedEventArgs e) => SetTab(IdeasTab, _ideas);
    private void NavigateTabs(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || Keyboard.FocusedElement is not Button current) return;
        Button[] tabs = [ScheduleTab, JournalTab, IdeasTab];
        var index = Array.IndexOf(tabs, current);
        if (index < 0) return;
        var next = tabs[(index + (e.Key == Key.Right ? 1 : tabs.Length - 1)) % tabs.Length];
        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, next));
        next.Focus();
        e.Handled = true;
    }

    private void ShowWindowMenu(object sender, MouseButtonEventArgs e)
    {
        if (Ui.StartedOnButton(e.OriginalSource)) return;
        var screen = PointToScreen(e.GetPosition(this));
        var device = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
        SystemCommands.ShowSystemMenu(this, device.Transform(screen));
        e.Handled = true;
    }
    private void OpenPriority(object sender, RoutedEventArgs e) => OpenPriorityList();
    private void OpenWishes(object sender, RoutedEventArgs e) => OpenWishesList();
    private void OpenPriorityList() => new PriorityWindow(this, _store, _priorityDay).ShowDialog();
    private void OpenWishesList() => new WishesWindow(this, _store).ShowDialog();

    private void OpenOnDoubleClick(MouseButtonEventArgs e, Action open)
    {
        if (EditingLayout || e.ClickCount != 2 || Ui.StartedOnButton(e.OriginalSource)) return;
        e.Handled = true;
        open();
    }

    // Mouse input opens agenda buttons on the second press. Keyboard and automation
    // still use the normal Button.Click path.
    private void RequireDoubleClick(Button button)
    {
        button.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (EditingLayout) return;
            e.Handled = true;
            button.Focus();
            if (e.ClickCount == 2)
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        };
    }

    private void RestoreWindow(Pane bounds)
    {
        var work = SystemParameters.WorkArea;
        MinWidth = Math.Min(320, work.Width);
        MinHeight = Math.Min(490, work.Height);
        var stored = bounds.Width >= MinWidth && bounds.Height >= MinHeight && double.IsFinite(bounds.X + bounds.Y);
        Width = stored ? Math.Min(bounds.Width, SystemParameters.VirtualScreenWidth) : Math.Min(1120, work.Width);
        Height = stored ? Math.Min(bounds.Height, SystemParameters.VirtualScreenHeight) : Math.Min(710, work.Height);
        var virtualBounds = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (stored && virtualBounds.Contains(new Point(bounds.X + 32, bounds.Y + 32)))
        {
            Left = bounds.X;
            Top = bounds.Y;
        }
        else
        {
            Left = work.Left + (work.Width - Width) / 2;
            Top = work.Top + (work.Height - Height) / 2;
        }
    }

    private void ShowOptionsPage(StackPanel page, Control focus)
    {
        MenuSurface.Visibility = Visibility.Visible;
        foreach (var section in new[] { OptionsPage, SettingsPage, LayoutPage, ThemePage, TransparencyPage })
            section.Visibility = section == page ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(OptionsButton, "열림");
        focus.Focus();
    }

    private void ToggleOptions(object sender, RoutedEventArgs e)
    {
        if (MenuSurface.IsVisible) CloseOptions(restoreFocus: true);
        else if (EditingLayout) ShowOptionsPage(LayoutPage, CancelLayoutButton);
        else ShowOptionsPage(OptionsPage, SettingsButton);
    }

    private void OpenSettings(object sender, RoutedEventArgs e) => ShowOptionsPage(SettingsPage, LayoutButton);
    private void ExitProgram(object sender, RoutedEventArgs e) => Close();
    private void CloseSettings(object sender, RoutedEventArgs e) => CloseOptions(restoreFocus: true);

    private void CloseOptions(bool restoreFocus = false)
    {
        if (MenuSurface.Visibility != Visibility.Visible) return;
        if (TransparencyPage.IsVisible) ApplyTransparency(_layout.BackgroundTransparency);
        RollbackTheme();
        MenuSurface.Visibility = Visibility.Collapsed;
        AutomationProperties.SetItemStatus(OptionsButton, string.Empty);
        if (restoreFocus) OptionsButton.Focus();
    }

    private void DismissMenuOutside(object sender, MouseButtonEventArgs e)
    {
        if (_beforeThemeEdit != null && (FontChoice.IsDropDownOpen || UiChoice.IsDropDownOpen)) return;
        if (MenuSurface.IsVisible && !Ui.IsWithin(e.OriginalSource, MenuSurface) && !Ui.IsWithin(e.OriginalSource, OptionsButton))
            CloseOptions();
    }

    private void HandleWindowKey(object sender, KeyEventArgs e)
    {
        // Also reachable when a desktop icon happens to overlap the menu button.
        if (e.Key == Key.M && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
            && !MovingWindow && !EditingLayout)
        {
            BeginPosition(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        if (MovingWindow) CancelPosition(this, e);
        else if (EditingLayout) CancelLayout(this, new RoutedEventArgs());
        else if (MenuSurface.IsVisible) CloseOptions(restoreFocus: true);
        else return;
        e.Handled = true;
    }

    private void BeginLayout(object sender, RoutedEventArgs e)
    {
        SetTab(ScheduleTab, null);
        _beforeEdit = _layout with { Window = new Pane(Left, Top, Width, Height) };
        SetLayoutControls(true);
        ShowOptionsPage(LayoutPage, CancelLayoutButton);
    }

    private void SaveLayout(object sender, RoutedEventArgs e)
    {
        if (!EditingLayout) return;
        if (!SaveWindowBounds()) return;
        _beforeEdit = null;
        SetLayoutControls(false);
    }

    private void CancelLayout(object sender, RoutedEventArgs e)
    {
        if (_beforeEdit is not { } previous) return;
        _layout = previous;
        RestoreWindow(previous.Window);
        _beforeEdit = null;
        ArrangePanes();
        SetLayoutControls(false);
    }

    private void SetLayoutControls(bool editing)
    {
        if (editing) Desktop?.Unpin();
        else Desktop?.Pin();
        WindowGrip.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        Tabs.IsEnabled = MonthNavigation.IsEnabled = !editing;
        WindowMoveArea.Cursor = editing ? Cursors.SizeAll : null;
        WindowMoveArea.ToolTip = editing ? "상단 여백을 끌어 창 이동" : null;
        OptionsButton.ToolTip = editing ? "배치 편집 · 저장 또는 취소" : "옵션";
        if (!editing) CloseOptions(restoreFocus: true);
        ArrangePanes();
    }

    private void SyncSliders()
    {
        _syncingSliders = true;
        try
        {
            var width = Math.Round(100 * _layout.Calendar.Width);
            var height = Math.Round(100 * _layout.Priority.Height);
            // A hand-positioned layout can have proportions outside the usual split-pane range.
            CalendarWidthSlider.Minimum = Math.Min(60, width);
            CalendarWidthSlider.Maximum = Math.Max(77, width);
            PriorityHeightSlider.Minimum = Math.Min(45, height);
            PriorityHeightSlider.Maximum = Math.Max(70, height);
            CalendarWidthSlider.Value = width;
            PriorityHeightSlider.Value = height;
            CalendarWidthValue.Text = $"{width}%";
            PriorityHeightValue.Text = $"{height}%";
        }
        finally { _syncingSliders = false; }
    }

    private void AdjustSplit(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!EditingLayout || _syncingSliders || CompactAgenda) return;
        _layout = _layout.SetProportion(sender == CalendarWidthSlider, e.NewValue / 100);
        ArrangePanes();
    }

    private Border AddLayoutOverlay(int index, string title)
    {
        var moving = new Thumb { Style = Ui.Style("MoveGrip") };
        AutomationProperties.SetName(moving, title + " 이동");
        moving.DragStarted += CapturePointer;
        moving.DragDelta += (_, _) => AdjustPane(index, resize: false);

        var grip = new Thumb { Style = Ui.Style("DragGrip"), Margin = new Thickness(5) };
        AutomationProperties.SetName(grip, title + " 크기 조절");
        grip.DragStarted += CapturePointer;
        grip.DragDelta += (_, _) => AdjustPane(index, resize: true);
        var shell = new Grid();
        shell.Children.Add(moving);
        shell.Children.Add(grip);
        var overlay = new Border { Child = shell, BorderBrush = Ui.Brush("Accent"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Visibility = Visibility.Collapsed };
        _panes[index].Children.Add(overlay);
        return overlay;
    }

    private void AgendaSizeChanged(object sender, SizeChangedEventArgs e) => ArrangePanes();

    private void ArrangePanes()
    {
        if (_panes is null) return;
        var compact = CompactAgenda;
        var agendaWidth = AgendaCanvas.ActualWidth;
        var agendaHeight = AgendaCanvas.ActualHeight;
        var regions = _layout.Panes;
        if (compact && agendaHeight > 0)
        {
            var weeks = Math.Max(Days.RowDefinitions.Count, 4);
            var calendarHeight = Math.Clamp(32 + weeks * 58, agendaHeight * .55, agendaHeight * .74) / agendaHeight;
            regions = [new(0, 0, 1, calendarHeight), new(0, calendarHeight, .5, 1 - calendarHeight),
                new(.5, calendarHeight, .5, 1 - calendarHeight)];
        }
        var padding = compact ? new Thickness(9, 12, 8, 8) : new Thickness(16, 16, 14, 10);
        PriorityDivider.Padding = WishesDivider.Padding = padding;
        PriorityDivider.BorderThickness = compact ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        if (EditingLayout)
        {
            LayoutFields.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            CompactLayoutHint.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            SyncSliders();
        }
        for (var index = 0; index < _panes.Length; index++)
        {
            var pane = regions[index].Scale(agendaWidth, agendaHeight);
            _layoutOverlays[index].Visibility = EditingLayout && !compact ? Visibility.Visible : Visibility.Collapsed;
            var gap = ThemeManager.Ui.PaneGap / 2;
            Canvas.SetLeft(_panes[index], pane.X + gap);
            Canvas.SetTop(_panes[index], pane.Y + gap);
            _panes[index].Width = Math.Max(0, pane.Width - 2 * gap);
            _panes[index].Height = Math.Max(0, pane.Height - 2 * gap);
        }
    }

    private void CapturePointer(object sender, DragStartedEventArgs e) => _lastPointer = PointToScreen(Mouse.GetPosition(this));
    private void StartWindowResize(object sender, DragStartedEventArgs e) => CapturePointer(sender, e);

    private Vector PointerDelta()
    {
        var current = PointToScreen(Mouse.GetPosition(this));
        var delta = current - _lastPointer;
        _lastPointer = current;
        return PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(delta);
    }

    private void ResizeWindow(object sender, DragDeltaEventArgs e)
    {
        var delta = PointerDelta();
        Width = Math.Clamp(Width + delta.X, MinWidth, Math.Max(Width, SystemParameters.VirtualScreenWidth));
        Height = Math.Clamp(Height + delta.Y, MinHeight, Math.Max(Height, SystemParameters.VirtualScreenHeight));
    }

    private void AdjustPane(int index, bool resize)
    {
        var delta = PointerDelta();
        var width = AgendaCanvas.ActualWidth;
        var height = AgendaCanvas.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var panes = _layout.Panes.Select(pane => pane.Scale(width, height)).ToArray();
        var next = PlannerLayout.Adjust(panes[index], panes.Where((_, i) => i != index).ToArray(), width, height,
            delta.X, delta.Y, resize, index == 0 ? 400 : 190, index == 0 ? 285 : 110).Scale(1 / width, 1 / height);
        _layout = index switch
        {
            0 => _layout with { Calendar = next },
            1 => _layout with { Priority = next },
            _ => _layout with { Wishes = next }
        };
        ArrangePanes();
    }

    private bool SaveWindowBounds()
    {
        var saved = _layout with { Window = new Pane(Left, Top, Width, Height) };
        if (!Save(data => data with { Layout = saved }, this)) return false;
        _layout = saved;
        return true;
    }

    private void BeginPosition(object sender, RoutedEventArgs e)
    {
        CloseOptions();
        _positionStart = new Point(Left, Top);
        Desktop?.Unpin();
        PositionLayer.Visibility = Visibility.Visible;
        CancelPositionButton.Focus();
    }

    private void CancelPosition(object sender, RoutedEventArgs e)
    {
        if (_positionStart is not { } start) return;
        Left = start.X;
        Top = start.Y;
        EndPosition();
    }

    private void SavePosition(object sender, RoutedEventArgs e)
    {
        if (MovingWindow && SaveWindowBounds()) EndPosition();
    }

    private void EndPosition()
    {
        _positionStart = null;
        PositionLayer.Visibility = Visibility.Collapsed;
        OptionsButton.Focus();
        Desktop?.Pin();
    }

    private void PositionKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: Left--; break;
            case Key.Right: Left++; break;
            case Key.Up: Top--; break;
            case Key.Down: Top++; break;
            default: return;
        }
        KeepPositionVisible();
        e.Handled = true;
    }

    private void KeepPositionVisible()
    {
        var area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (area.Width == SystemParameters.PrimaryScreenWidth && area.Height == SystemParameters.PrimaryScreenHeight)
            area = SystemParameters.WorkArea;
        Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
        Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if ((!EditingLayout && !MovingWindow) || e.LeftButton != MouseButtonState.Pressed || Ui.StartedOnButton(e.OriginalSource)) return;
        DragMove();
        if (MovingWindow) KeepPositionVisible();
    }

    private IntPtr WindowMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        Desktop?.WindowMessage(message, lParam);
        const int wmSysCommand = 0x112;
        var command = wParam.ToInt64() & 0xfff0;
        if (message == wmSysCommand && !EditingLayout && (command is 0xf000 or 0xf030 || command == 0xf010 && !MovingWindow))
            handled = true;
        return IntPtr.Zero;
    }
}

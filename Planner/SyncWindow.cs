using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static Planner.SyncUi;

namespace Planner;

internal static class SyncUi
{
    public static readonly (SyncScope Scope, string Name)[] Groups =
    [
        (SyncScope.Schedule, "일정 및 우선 할 일"), (SyncScope.Wishes, "하고 싶은 일"),
        (SyncScope.Journal, "개발 일지"), (SyncScope.Ideas, "아이디어"), (SyncScope.Settings, "테마 및 배치")
    ];

    public static TextBlock Hint(string text)
    {
        var label = Ui.Text(text, "MutedText", 12);
        label.Margin = new Thickness(0, 3, 8, 2);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }

    public static TextBlock Heading(string text)
    {
        var label = Ui.Text(text, "PaneTitle", 14);
        label.Margin = new Thickness(0, 16, 0, 9);
        return label;
    }

    public static StackPanel Details(string title, string? subtitle = null)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Ui.Text(title, null, 14);
        name.FontWeight = FontWeights.SemiBold;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = title;
        panel.Children.Add(name);
        if (subtitle != null) panel.Children.Add(Hint(subtitle));
        return panel;
    }

    public static Border Line(UIElement label, UIElement? action = null)
    {
        var panel = new DockPanel { MinHeight = 36 };
        if (action != null)
        {
            DockPanel.SetDock(action, Dock.Right);
            if (action is FrameworkElement f) f.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(action);
        }
        panel.Children.Add(label);
        return Ui.Row(panel);
    }

    public static WrapPanel Inline(params UIElement[] parts)
    {
        var panel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in parts)
        {
            if (child is FrameworkElement element)
            {
                element.VerticalAlignment = VerticalAlignment.Center;
                element.Margin = new Thickness(5, 2, 5, 2);
            }
            panel.Children.Add(child);
        }
        return panel;
    }

    public static CheckBox Check(string text, bool value, Action<bool> apply)
    {
        var box = new CheckBox { Content = text, IsChecked = value, VerticalAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => apply(box.IsChecked == true);
        return box;
    }

    public static ComboBox Choice(string name, string[] options, int current, Action<int> apply)
    {
        var box = new ComboBox { ItemsSource = options, SelectedIndex = current, MinWidth = 106,
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) apply(box.SelectedIndex); };
        return box;
    }

    public static bool Ask(Window owner, string title, string text) =>
        MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public static UIElement Icon(string path, bool accent = false, double size = 16) =>
        new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(path), Width = size, Height = size, Stretch = Stretch.Uniform,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Stroke = Ui.Brush(accent ? "Accent" : "Muted"), StrokeThickness = 1.5
        };
}

internal sealed partial class SyncWindow : PlannerDialog
{
    private readonly SyncService _service;
    private readonly DockPanel _root = new();
    private readonly StackPanel _body = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _status = Hint("");
    private readonly TextBlock _network = Hint("");
    private readonly WrapPanel _tabs = new();
    private readonly WrapPanel _actions = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Button _cancel;
    private SyncPreferences Prefs => _service.Settings;
    private int _page;

    public SyncWindow(Window owner, SyncService service, string? action)
        : base(owner, "동기화 및 백업", 806, 694)
    {
        MinWidth = Math.Min(620, Width);
        MinHeight = Math.Min(448, Height);
        _service = service;
        _page = action switch { "backup" or "backups" => 1, "trash" => 3, _ => 0 };
        _root.Margin = new Thickness(10, 4, 10, 4);
        _cancel = Ui.Button("작업 취소", _service.Cancel);
        var title = Inline(Icon("M6,17 A6,6 0 1 1 12,8 A4.6,4.6 0 1 1 17,17 Z", true, 23),
            Ui.Text("동기화 및 백업", "PaneTitle", 20));
        var header = Ui.Header(title, Inline(_network, _cancel));
        DockPanel.SetDock(header, Dock.Top);
        _root.Children.Add(header);
        var tabs = Ui.Row(_tabs);
        DockPanel.SetDock(tabs, Dock.Top);
        _root.Children.Add(tabs);
        var bottom = new Border { BorderBrush = Ui.Brush("Rule"), BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0) };
        var footer = new DockPanel();
        DockPanel.SetDock(_actions, Dock.Right);
        footer.Children.Add(_actions);
        footer.Children.Add(_status);
        bottom.Child = footer;
        DockPanel.SetDock(bottom, Dock.Bottom);
        _root.Children.Add(bottom);
        _scroll = Ui.Scroll(_body);
        _scroll.Margin = new Thickness(0, 0, 0, 10);
        _root.Children.Add(_scroll);
        SetContent(_root);
        _service.StateChanged += Refresh;
        Closing += (_, e) => { if (_service.Busy) { e.Cancel = true; _service.Cancel(); } };
        Closed += (_, _) => _service.StateChanged -= Refresh;
        Refresh();
        ContentRendered += (_, _) =>
        {
            if (action == "backup") BackupNow();
            if (action == "sync" && _service.Active != null) Review();
        };
    }

    private void Refresh()
    {
        var busy = _service.Busy;
        _scroll.IsEnabled = _tabs.IsEnabled = _actions.IsEnabled = !busy;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = _service.Status;
        _status.ToolTip = _service.Status;
        try { _network.Text = NetworkInterface.GetIsNetworkAvailable() ? "●  온라인" : "○  오프라인"; }
        catch (NetworkInformationException) { _network.Text = "네트워크 확인 불가"; }
        if (busy) return;
        _body.Children.Clear();
        _tabs.Children.Clear();
        _actions.Children.Clear();
        string[] labels = ["동기화", "백업 및 복원", "활동 기록", "휴지통"];
        string[] paths =
        [
            "M2,10 A8,8 0 0 1 16,5 L19,7 M19,2 V7 H14 M18,10 A8,8 0 0 1 4,15 L1,13 M1,18 V13 H6",
            "M2,4 A8,3 0 1 1 18,4 A8,3 0 1 1 2,4 V15 A8,3 0 0 0 18,15 V4 M2,10 A8,3 0 0 0 18,10",
            "M1,6 A9,9 0 1 1 1,13 M1,1 V6 H6 M10,5 V10 L14,12",
            "M1,4 H19 M7,4 V1 H13 V4 M4,4 V19 H16 V4 M8,8 V15 M12,8 V15"
        ];
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            var label = Ui.Text(labels[i]);
            label.Foreground = Ui.Brush(i == _page ? "Accent" : "Muted");
            var button = Ui.Button(Inline(Icon(paths[i], i == _page), label),
                () => { _page = index; _scroll.ScrollToTop(); Refresh(); }, "QuietButton");
            button.Padding = new Thickness(4);
            AutomationProperties.SetName(button, labels[i]);
            if (i == _page)
            {
                button.BorderBrush = Ui.Brush("Accent");
                button.BorderThickness = new Thickness(0, 0, 0, 2);
                AutomationProperties.SetItemStatus(button, "선택됨");
            }
            _tabs.Children.Add(button);
        }
        try
        {
            switch (_page)
            {
                case 0: SyncPage(); break;
                case 1: BackupPage(); break;
                case 2: HistoryPage(); break;
                case 3: TrashPage(); break;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Add(Hint("저장 폴더에서 목록을 읽을 수 없습니다. 폴더 권한과 파일 상태를 확인하세요."));
        }
    }

    private void Add(UIElement child) => _body.Children.Add(child);
    private void Footer(params Button[] buttons)
    {
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(6, 0, 0, 0);
            _actions.Children.Add(button);
        }
    }

    private async void Run(string label, Func<Task> job) => await _service.RunAsync(label, job, this);
    private void Do(string label, Action job) => Run(label, () => { job(); return Task.CompletedTask; });
    private void Save(SyncPreferences settings) => Do("설정 저장", () => _service.Configure(settings));

    private void SyncPage()
    {
        Add(Heading("연결 서비스"));
        var notion = _service.Notion;
        var card = new StackPanel();
        var button = Ui.Button(notion.Connected ? "관리" : "＋  연결", () => Manage(notion));
        AutomationProperties.SetName(button, notion.DisplayName + (notion.Connected ? " 관리" : " 연결"));
        card.Children.Add(Ui.Header(Inline(NotionIcon(), Details(notion.DisplayName,
            notion.Connected ? "●  연결됨" : "○  연결 안 됨")), button));
        card.Children.Add(Hint(notion.Connected ? notion.Account : "워크스페이스에서 기록 확인 및 편집"));
        Add(new Border { Style = Ui.Style("Panel"), Child = card, Background = Ui.Brush("WellBackground"),
            Padding = new Thickness(13, 14, 13, 12), Margin = new Thickness(0, 2, 0, 4) });
        Add(Heading("동기화 설정"));
        string[] names = notion.Connected ? ["이 PC만 사용", notion.DisplayName] : ["이 PC만 사용"];
        var chosen = _service.Active;
        var provider = Choice("기본 동기화 서비스", names, chosen == null ? 0 : Array.IndexOf(names, chosen.DisplayName),
            i => Do("서비스 변경", () => _service.SelectProvider(i == 0 ? null : names[i])));
        provider.Width = 176;
        Add(Line(Details("기본 동기화 서비스"), provider));
        var groups = Groups.Count(g => Prefs.Scope.HasFlag(g.Scope));
        var scope = Ui.Button($"{groups}개 그룹 선택됨   ›", () =>
        {
            var dialog = new ScopeDialog(this, Prefs.Scope, settingsAllowed: false);
            if (dialog.ShowDialog() == true) Save(Prefs with { Scope = dialog.Selected });
        }, "QuietButton");
        Add(Line(Details("동기화 항목"), scope));
        var minutes = Intervals("동기화 주기", [1, 5, 10, 30, 60], Prefs.SyncMinutes, n => Save(Prefs with { SyncMinutes = n }));
        var auto = Check("사용", Prefs.Automatic, value => Save(Prefs with { Automatic = value }));
        minutes.IsEnabled = Prefs.Automatic;
        Add(Line(Details("자동 동기화", "앱 실행 시 · 변경 10초 후 · 설정한 주기마다"), Inline(minutes, auto)));
        Add(Hint(chosen == null ? "서비스를 연결한 후 기본 동기화 서비스를 선택하세요." :
            Prefs.ApprovedTarget != chosen.Identity ? "첫 동기화와 항목 변경 시에는 전송할 내역을 먼저 확인합니다." :
            $"마지막 동기화   {Prefs.LastSync:yyyy.MM.dd HH:mm:ss}"));
        var preview = Ui.Button("변경 내역 보기", () => Review(true), "QuietButton");
        var start = Ui.Button("지금 동기화", () => Review(), "AccentButton");
        preview.IsEnabled = start.IsEnabled = chosen != null;
        Footer(preview, start);
    }

    private static UIElement NotionIcon()
    {
        var n = Ui.Text("N", null, 25);
        n.FontFamily = new FontFamily("Georgia");
        n.FontWeight = FontWeights.Bold;
        n.Foreground = Brushes.Black;
        n.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Child = n, Width = 33, Height = 34, BorderBrush = Brushes.Black, Background = Brushes.White,
            CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(2), LayoutTransform = new RotateTransform(-5) };
    }

    private static ComboBox Intervals(string label, int[] values, int value, Action<int> apply, string unit = "분") =>
        Choice(label, values.Select(n => n + unit).ToArray(), Array.IndexOf(values, value), i => apply(values[i]));

    private void Manage(ICloudProvider provider)
    {
        if (provider.Connected)
        {
            var dialog = new AccountDialog(this, provider);
            if (dialog.ShowDialog() != true) return;
            if (dialog.Disconnect)
            {
                Do("연결 해제", () =>
                {
                    if (_service.Active == provider) _service.SelectProvider(null);
                    provider.Disconnect();
                    _service.Log(provider.DisplayName + " 연결 해제");
                });
                return;
            }
        }
        Run(provider.DisplayName + " 연결", async () =>
        {
            if (!await provider.ConnectAsync(this, _service.Token)) return;
            if (_service.Active == provider || _service.Active == null) _service.SelectProvider(provider.DisplayName);
            _service.Log(provider.DisplayName + " 연결 완료 · 첫 동기화 확인 필요");
        });
    }

    private void Review(bool preview = false) => Run("동기화", () => _service.SyncAsync(result =>
    {
        var dialog = new ReviewDialog(this, _service.Active!, result, preview);
        return dialog.ShowDialog() == true ? dialog.Choices : null;
    }));
}

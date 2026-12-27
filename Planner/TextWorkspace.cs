using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Planner;

internal sealed partial class TextWorkspace : Grid
{
    private readonly MainWindow _main;
    private readonly PlannerStore _store;
    private readonly bool _journal;
    private readonly ListBox _list = new();
    private readonly TextBox _search = Ui.Input("제목·본문 검색");
    private readonly ComboBox _projects = new();
    private readonly ComboBox _tags = new();
    private readonly Expander _filters = new();
    private readonly TextBlock _listEmpty = Ui.Text("", "MutedText", 12);
    private readonly TextBlock _detailEmpty = Ui.Text("", "MutedText");
    private readonly StackPanel _article = new();
    private readonly TextBlock _heading = Ui.Text("", "PaneTitle", 21);
    private readonly TextBlock _created = Ui.Text("", "MutedText", 12);
    private readonly TextBlock _metadata = Ui.Text("", "MutedText", 12);
    private readonly TextBlock _body = Ui.Text("", fontSize: 14);
    private readonly TextBlock _location = Ui.Text("", "MutedText", 12);
    private WritingTree _tree;
    private readonly TextBlock _status = Ui.Text("", "MutedText", 12);
    private readonly Border _rail;
    private readonly Border _detail;
    private WritingEditor? _editor;
    private bool _updating;
    private Guid? _activeFile;

    private WritingEntry? Selected { get; set; }
    public bool HasChanges => _editor?.HasChanges == true;

    public void Reload()
    {
        if (!WorkspaceFiles.Any(f => f.Id == _activeFile)) _activeFile = null;
        RefreshFilters();
        RefreshList();
    }

    public TextWorkspace(MainWindow main, PlannerStore store, bool journal)
    {
        _main = main;
        _store = store;
        _journal = journal;
        _tree = new WritingTree(store.Data, journal);
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition());
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition());
        _rail = new Border { Child = BuildList(), BorderBrush = Ui.Brush("Rule"), Padding = new Thickness(8, 10, 8, 8) };
        _detail = new Border { Child = BuildDetail() };
        Children.Add(_rail);
        Children.Add(_detail);
        ArrangeReading(new Size(800, 600));
        SizeChanged += (_, e) => ArrangeReading(e.NewSize);
        _list.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            if ((_list.SelectedItem as ListBoxItem)?.Tag is not WritingEntry entry) return;
            Selected = entry;
            _activeFile = entry.FileId;
            ShowSelection();
        };
        _search.TextChanged += (_, _) => RefreshList();
        _projects.SelectionChanged += (_, _) => RefreshList();
        _tags.SelectionChanged += (_, _) => RefreshList();
        RefreshFilters();
        RefreshList();
    }

    private void ArrangeReading(Size size)
    {
        bool stacked = size.Width <= 400;
        ColumnDefinitions[0].Width = new GridLength(stacked ? 1 : 3, GridUnitType.Star);
        ColumnDefinitions[0].MinWidth = stacked ? 0 : 140;
        ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(7, GridUnitType.Star);
        RowDefinitions[0].Height = stacked ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        RowDefinitions[0].MaxHeight = stacked ? Math.Max(64, size.Height * .48) : double.PositiveInfinity;
        RowDefinitions[1].Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        SetRow(_detail, stacked ? 1 : 0);
        SetColumn(_detail, stacked ? 0 : 1);
        _rail.BorderThickness = stacked ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);
        _detail.Padding = new Thickness(stacked ? 15 : 22);
    }

    private UIElement BuildList()
    {
        var actions=new StackPanel { Orientation=Orientation.Horizontal };
        var fileButton=ReadingAction("새 파일","WritingNewFile",CreateFile);
        fileButton.ToolTip="새 파일";
        fileButton.Content=new System.Windows.Shapes.Path {
            Data=System.Windows.Media.Geometry.Parse("M2,1 L12,1 16,5 16,19 2,19 Z M12,1 V5 H16 M5,12 H13 M9,8 V16"),
            Stroke=Ui.Brush("Accent"),StrokeThickness=1.3 };
        actions.Children.Add(fileButton);
        actions.Children.Add(ReadingAction(_journal ? "새 일지" : "새 아이디어", "WritingNew", () => OpenEditor(null)));
        var header = Ui.Header(Ui.Text(_journal ? "개발 일지" : "아이디어", "PaneTitle", 14),actions);
        header.Margin = new Thickness(5, 0, 0, 6);
        var panel = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        if (_journal)
        {
            var fields = new StackPanel { Margin = new Thickness(4, 5, 4, 0) };
            fields.Children.Add(Field("제목·본문 검색", _search, "WritingSearch"));
            fields.Children.Add(Field("프로젝트", _projects, "WritingProjectFilter"));
            fields.Children.Add(Field("도구·기술 태그", _tags, "WritingTagFilter"));
            var scroll = Ui.Scroll(fields);
            _filters.Header = "검색 및 필터";
            _filters.Foreground = Ui.Brush("Muted");
            _filters.FontSize = 12;
            _filters.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _filters.Content = scroll;
            _filters.Margin = new Thickness(3, 0, 2, 5);
            AutomationProperties.SetName(_filters, "검색 및 필터");
            AutomationProperties.SetAutomationId(_filters, "WritingFilters");
            // Leave room for the list when the filter fields need their own scrollbar.
            panel.SizeChanged += (_, e) => scroll.MaxHeight = Math.Max(32, e.NewSize.Height - header.ActualHeight - 84);
            DockPanel.SetDock(_filters, Dock.Top);
            panel.Children.Add(_filters);
        }

        var rowStyle = new Style(typeof(ListBoxItem), (Style)Application.Current.FindResource(typeof(ListBoxItem)));
        rowStyle.Setters.Add(new Setter(Control.ForegroundProperty, Ui.Brush("Muted")));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.ForegroundProperty, Ui.Brush("Accent")));
        rowStyle.Triggers.Add(selected);
        _list.ItemContainerStyle = rowStyle;
        AutomationProperties.SetName(_list, _journal ? "개발 일지 목록" : "아이디어 목록");
        AutomationProperties.SetAutomationId(_list, "WritingList");
        var records = new Grid();
        records.Children.Add(_list);
        EnableTreeMoves(records);
        _listEmpty.Margin = new Thickness(5, 7, 3, 0);
        _listEmpty.VerticalAlignment = VerticalAlignment.Top;
        _listEmpty.TextWrapping = TextWrapping.Wrap;
        _listEmpty.IsHitTestVisible = false;
        records.Children.Add(_listEmpty);
        panel.Children.Add(records);
        return panel;
    }

    private UIElement BuildDetail()
    {
        _heading.TextWrapping = _body.TextWrapping = _metadata.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_heading, "WritingDetailTitle");
        AutomationProperties.SetAutomationId(_created, "WritingDetailCreatedOn");
        AutomationProperties.SetAutomationId(_body, "WritingDetailBody");
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(ReadingAction("수정", "WritingEdit", () => OpenEditor(Selected)));
        actions.Children.Add(ReadingAction("삭제", "WritingDelete", DeleteSelection));
        var header = Ui.Header(_heading, actions);
        header.Margin = new Thickness(0);
        _location.Margin = new Thickness(0, 0, 0, 8);
        _location.TextWrapping = TextWrapping.Wrap;
        ThemeManager.Prose(_heading);
        ThemeManager.Prose(_body);
        _article.Children.Add(_location);
        _article.Children.Add(header);
        var byline = new WrapPanel { Margin = new Thickness(0, 4, 0, 15) };
        byline.Children.Add(_created);
        byline.Children.Add(_metadata);
        _article.Children.Add(byline);
        _article.Children.Add(_body);
        if (!_journal)
        {
            var promote = ReadingAction("하고 싶은 일로", "WritingPromote", Promote);
            promote.ToolTip = "아이디어의 제목과 내용을 하고 싶은 일에 추가합니다.";
            promote.HorizontalAlignment = HorizontalAlignment.Left;
            promote.Margin = new Thickness(0, 12, 0, 0);
            _article.Children.Add(promote);
        }
        _detailEmpty.TextWrapping = _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var reading = new StackPanel();
        reading.Children.Add(_article);
        reading.Children.Add(_detailEmpty);
        reading.Children.Add(_status);
        return Ui.Scroll(reading);
    }

    private static Button ReadingAction(string label, string id, Action click)
    {
        var button = Ui.Button(label, click, "QuietButton");
        button.Padding = new Thickness(7, 4, 7, 4);
        button.VerticalAlignment = VerticalAlignment.Top;
        button.Foreground = Ui.Brush("ActionInk");
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, id);
        return button;
    }

    internal static StackPanel Field(string label, Control input, string id)
    {
        AutomationProperties.SetName(input, label);
        AutomationProperties.SetAutomationId(input, id);
        return Ui.Field(label, input);
    }

    internal static string CreationLabel(DateOnly? day, bool compact = false) => day is { } date
        ? "작성일 " + date.ToString(compact ? "yyyy.MM.dd" : "yyyy년 M월 d일", CultureInfo.InvariantCulture)
        : "작성일 미상";

    private void RefreshFilters()
    {
        if (!_journal) return;
        _updating = true;
        FillFilter(_projects, "모든 프로젝트", _store.Data.Journal.Select(entry => entry.Project));
        FillFilter(_tags, "모든 태그", _store.Data.Journal.SelectMany(entry => entry.Tags));
        _updating = false;
    }

    private static void FillFilter(ComboBox box, string all, IEnumerable<string> values)
    {
        var previous = box.SelectedIndex > 0 ? (string)box.SelectedItem : null;
        var names = values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToArray();
        box.ItemsSource = (string[])[all, .. names];
        box.SelectedIndex = Array.FindIndex(names, name => name.Equals(previous, StringComparison.OrdinalIgnoreCase)) + 1;
    }

    private IEnumerable<WritingEntry> MatchingRecords()
    {
        if (!_journal) return _store.Data.Ideas;
        var query = _search.Text.Trim();
        var project = _projects.SelectedIndex > 0 ? (string)_projects.SelectedItem : null;
        var tag = _tags.SelectedIndex > 0 ? (string)_tags.SelectedItem : null;
        return _store.Data.Journal
            .Where(entry => project is null || entry.Project.Equals(project, StringComparison.OrdinalIgnoreCase))
            .Where(entry => tag is null || entry.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            .Where(entry => entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Body.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void CreateFile()
    {
        var dialog = new CreateFileDialog(_main, WorkspaceFiles.Select(file => file.Name));
        if (dialog.ShowDialog() != true) return;
        var file = new WritingFile(Guid.NewGuid(), dialog.FileName, _journal, true);
        if (!_main.Save(data => data with { Files = [..data.Files, file] }, _main)) return;
        _activeFile = file.Id;
        Selected = null;
        RefreshList();
    }

    private IEnumerable<WritingFile> WorkspaceFiles => _store.Data.Files.Where(file => file.Journal == _journal);

    private void RefreshList(Guid? preferred = null)
    {
        if (_updating) return;
        preferred ??= Selected?.Id;
        _tree = new WritingTree(_store.Data, _journal);
        var records = MatchingRecords().ToDictionary(entry => entry.Id);
        _updating = true;
        try
        {
            _list.Items.Clear();
            _treeRows.Clear();
            void AddChildren(Guid? parent, int depth)
            {
                foreach (var node in _tree.Children(parent))
                {
                    if (node is WritingEntry && !records.ContainsKey(node.Id)) continue;
                    var row = node is WritingFile file ? BuildFileHeader(file) : BuildArticleRow((WritingEntry)node);
                    ConfigureTreeRow(row, node, depth);
                    _treeRows.Add(node.Id, row);
                    _list.Items.Add(row);
                    if (node is WritingFile { Open: true }) AddChildren(node.Id, depth + 1);
                }
            }
            AddChildren(null, 0);
            RestoreSelection(preferred is Guid id ? records.GetValueOrDefault(id) : null);
        }
        finally { _updating = false; }
        ShowSelection();
        if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
    }

    private WritingRow BuildFileHeader(WritingFile file)
    {
        var button = ReadingAction(file.Name, "WritingFile", () =>
        {
            if (!_main.Save(data => data.SetFileOpen(file.Id, !file.Open), _main)) return;
            _activeFile = file.Id;
            RefreshList();
        });
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        var outline = file.Open
            ? "M1,14 V3 H7 L9,5 H16 V7 M1,14 L4,7 H19 L16,14 Z"
            : "M1,14 V3 H7 L9,5 H17 V14 Z";
        label.Children.Add(new System.Windows.Shapes.Path
        {
            Data = System.Windows.Media.Geometry.Parse(outline), Stroke = Ui.Brush("Muted"),
            StrokeThickness = 1.3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0)
        });
        label.Children.Add(Ui.Text(file.Name, file.Id == _activeFile ? "PaneTitle" : "MutedText"));
        button.Content = label;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetHelpText(button, file.Open ? "펼쳐짐" : "접힘");
        var header = new WritingRow { Content = button, HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = false };
        AutomationProperties.SetName(header, file.Name);
        return header;
    }

    private static WritingRow BuildArticleRow(WritingEntry entry)
    {
        var title = Ui.Text(entry.Title);
        title.TextWrapping = TextWrapping.Wrap;
        var date = Ui.Text(CreationLabel(entry.CreatedOn, compact: true), "MutedText", 12);
        date.Margin = new Thickness(0, 2, 0, 0);
        AutomationProperties.SetAutomationId(date, "WritingRowCreatedOn");
        var labels = new StackPanel();
        labels.Children.Add(title);
        labels.Children.Add(date);
        var row = new WritingRow { Content = labels, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(row, entry.Title);
        AutomationProperties.SetHelpText(row, date.Text);
        return row;
    }

    private void RestoreSelection(WritingEntry? preferred)
    {
        var rows = _list.Items.Cast<ListBoxItem>().Where(row => row.Tag is WritingEntry);
        if (preferred is not null)
        {
            // Keep the article readable even when its file is collapsed.
            Selected = preferred;
            _list.SelectedItem = rows.FirstOrDefault(row => ((WritingEntry)row.Tag).Id == preferred.Id);
            return;
        }
        var first = rows.FirstOrDefault(row => ((WritingEntry)row.Tag).FileId == _activeFile)
            ?? (_activeFile is null ? rows.FirstOrDefault() : null);
        _list.SelectedItem = first;
        Selected = first?.Tag as WritingEntry;
        _activeFile ??= Selected?.FileId;
    }

    private void ShowSelection()
    {
        var entry = Selected;
        var filtered = _journal && (_search.Text.Trim().Length > 0 || _projects.SelectedIndex > 0 || _tags.SelectedIndex > 0);
        _filters.Header = filtered ? "검색 및 필터 · 적용 중" : "검색 및 필터";
        _listEmpty.Text = filtered ? "검색 결과가 없습니다." : _journal ? "표시할 일지가 없습니다." : "등록된 아이디어가 없습니다.";
        _detailEmpty.Text = filtered ? "검색어나 필터를 변경하세요." : _journal ? "새 일지를 눌러 첫 일지를 작성하세요." : "새 아이디어를 눌러 첫 아이디어를 작성하세요.";
        _detailEmpty.Visibility = entry is null ? Visibility.Visible : Visibility.Collapsed;
        _listEmpty.Visibility = _list.Items.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        _article.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        SetStatus("");
        if (entry is null) return;
        _heading.Text = entry.Title;
        _location.Text = (_journal ? "개발 일지" : "아이디어") +
            (entry.FileId.HasValue ? "  /  " + _tree.Path(entry.FileId) : "");
        _created.Text = CreationLabel(entry.CreatedOn);
        _body.Text = entry.Body;
        var parts = new List<string>();
        if (entry is JournalEntry journal)
        {
            if (journal.Date != default && journal.Date != journal.CreatedOn) parts.Add("기록 날짜 " + Ui.DateInput(journal.Date));
            if (journal.Project.Length > 0) parts.Add(journal.Project);
            parts.AddRange(journal.Tags.Select(tag => "#" + tag));
        }
        _metadata.Text = parts.Count > 0 ? "  ·  " + string.Join(" · ", parts) : "";
    }

    private void SetStatus(string message)
    {
        _status.Text = message;
        _status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenEditor(WritingEntry? entry)
    {
        var editor = new WritingEditor(_main, _journal, entry, _main.Save);
        editor.SetFiles(_tree, entry is null ? _activeFile : entry.FileId);
        _editor = editor;
        try
        {
            if (editor.ShowDialog() != true) return;
        }
        finally { _editor = null; }
        _activeFile = editor.SelectedFile;
        RefreshFilters();
        RefreshList(editor.EntryId);
        SetStatus(Selected?.Id == editor.EntryId ? "저장했습니다." : "저장했습니다. 현재 검색 및 필터 조건에서는 보이지 않습니다.");
    }

    private void Promote()
    {
        if (Selected is not Idea idea) return;
        if (_store.Data.Wishes.Any(wish => wish.SourceIdeaId == idea.Id))
        {
            SetStatus("이미 하고 싶은 일에 올라간 아이디어입니다.");
            return;
        }
        if (_main.Save(data => data.Put(new Wish(Guid.NewGuid(), idea.Title, idea.Body, false, idea.Id)), _main))
            SetStatus("하고 싶은 일에 추가했습니다.");
    }

    private void DeleteSelection()
    {
        if (Selected is not { } entry) return;
        var dialog = new DeleteWritingDialog(_main, _journal, entry.Title);
        if (dialog.ShowDialog() != true) return;
        var siblings = _list.Items.Cast<ListBoxItem>().Select(row => row.Tag).OfType<WritingEntry>()
            .Where(record => record.FileId == entry.FileId).ToArray();
        var index = Array.FindIndex(siblings, record => record.Id == entry.Id);
        Guid? adjacent = null;
        if (index >= 0 && siblings.Length > 1)
            adjacent = siblings[index + 1 < siblings.Length ? index + 1 : index - 1].Id;
        if (!_main.Save(data => _journal
            ? data with { Journal = data.Journal.Where(item => item.Id != entry.Id).ToArray() }
            : data with { Ideas = data.Ideas.Where(item => item.Id != entry.Id).ToArray() }, _main)) return;
        RefreshFilters();
        RefreshList(adjacent);
        SetStatus("삭제했습니다.");
    }
}

internal sealed class CreateFileDialog : PlannerDialog
{
    public string FileName { get; private set; }="";
    public CreateFileDialog(Window owner,IEnumerable<string> names) : base(owner,"새 파일",360,220,false)
    {
        var panel=new StackPanel();
        var input=Ui.Input("파일 이름");
        input.MaxLength=60;
        var error=Ui.Text("","MutedText",12);
        var submit=Ui.Button("만들기",()=>
        {
            var name=input.Text.Trim();
            if(name.Length==0 || name=="미분류" || names.Contains(name,StringComparer.CurrentCultureIgnoreCase))
            { error.Text="다른 파일 이름을 입력하세요.";input.Focus();return; }
            FileName=name;DialogResult=true;
        },"AccentButton");
        submit.IsDefault=true;
        panel.Children.Add(Ui.Field("파일 이름",input));panel.Children.Add(error);
        panel.Children.Add(Ui.Actions(Ui.Button("취소",Close),submit));
        SetContent(panel);Loaded+=(_,_)=>input.Focus();
    }
}

internal sealed class DeleteWritingDialog : PlannerDialog
{
    public DeleteWritingDialog(Window owner, bool journal, string title)
        : base(owner, journal ? "일지 삭제" : "아이디어 삭제", 400, 210, resizable: false)
    {
        MinHeight = Height;
        var prompt = Ui.Text($"「{title}」 항목을 삭제할까요?\n휴지통에서 30일 동안 복구할 수 있습니다.");
        prompt.TextWrapping = TextWrapping.Wrap;
        var cancel = Ui.Button("취소", Close, "QuietButton");
        var actions = Ui.Actions(cancel, Ui.Button("삭제", () => DialogResult = true, "AccentButton"));
        var panel = new DockPanel();
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(Ui.Scroll(prompt));
        SetContent(panel);
        Loaded += (_, _) => cancel.Focus();
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Planner;

internal sealed class WritingEditor : PlannerDialog
{
    private sealed record Draft(string Title, string Body, string Date, string Project, string Tags);

    private static readonly string[] TemplateHeadings = ["겪은 문제", "해결 방법", "배운 점"];
    private readonly bool _journal;
    private readonly WritingEntry? _entry;
    private readonly Func<Func<PlannerData, PlannerData>, Window, bool> _save;
    private readonly TimeProvider _clock;
    private readonly TextBlock _created = Ui.Text("", "MutedText", 12);
    private readonly TextBox _title = Ui.Input("제목");
    private readonly TextBox _body = Ui.Input("본문", multiline: true);
    private readonly TextBox _date = Ui.Input("기록 날짜");
    private readonly TextBox _project = Ui.Input("프로젝트");
    private readonly TextBox _tags = Ui.Input("도구·기술 태그");
    private readonly TextBlock _error = Ui.Text("", fontSize: 12);
    private readonly Draft _initial;
    private readonly ComboBox _files=new();
    private readonly FrameworkElement _fileField;
    private Guid? _originalFile;
    public Guid? SelectedFile => (_files.SelectedItem as ComboBoxItem)?.Tag as Guid?;
    public void SetFiles(WritingTree tree,Guid? selected)
    {
        _files.Items.Add(new ComboBoxItem {Content="최상위"});
        _files.SelectedIndex=0;
        foreach(var file in tree.Destinations())
        {
            var option=new ComboBoxItem { Content=tree.Path(file.Id),Tag=file.Id };
            _files.Items.Add(option);
            if(file.Id==selected) _files.SelectedItem=option;
        }
        _originalFile=SelectedFile;
        _fileField.Visibility=_files.Items.Count>1?Visibility.Visible:Visibility.Collapsed;
    }

    public Guid EntryId { get; }
    public bool HasChanges => Current != _initial || SelectedFile!=_originalFile;
    private Draft Current => new(_title.Text, _body.Text, _date.Text, _project.Text, _tags.Text);

    public WritingEditor(Window owner, bool journal, WritingEntry? entry,
        Func<Func<PlannerData, PlannerData>, Window, bool> save, TimeProvider? clock = null)
        : base(owner, journal ? (entry is null ? "새 일지" : "일지 수정") : (entry is null ? "새 아이디어" : "아이디어 수정"),
            440, journal ? 535 : 365)
    {
        ThemeManager.Prose(_title);
        ThemeManager.Prose(_body);
        _journal = journal;
        _entry = entry;
        _save = save;
        _clock = clock ?? TimeProvider.System;
        EntryId = entry?.Id ?? Guid.NewGuid();
        if (owner.ActualWidth > 0) Width = Math.Min(Width, Math.Max(MinWidth, owner.ActualWidth - 20));
        _title.Text = entry?.Title ?? "";
        _body.Text = entry?.Body ?? "";
        var openedOn = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        if (journal)
        {
            var record = entry as JournalEntry;
            _date.Text = record is null ? Ui.DateInput(openedOn) : record.Date == default ? "" : Ui.DateInput(record.Date);
            _project.Text = record?.Project ?? "";
            _tags.Text = string.Join(", ", record?.Tags ?? []);
        }
        _initial = Current;
        _created.Text = TextWorkspace.CreationLabel(entry is null ? openedOn : entry.CreatedOn);
        _created.Margin = new Thickness(0, 0, 0, 10);
        AutomationProperties.SetAutomationId(_created, "WritingEditorCreatedOn");
        if (entry is null)
        {
            _created.ToolTip = "처음 저장하는 날로 기록됩니다.";
            AutomationProperties.SetHelpText(_created, (string)_created.ToolTip);
            // An unsaved dialog may stay open overnight. The save callback samples its own clock.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            void UpdateDay()
            {
                var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
                if (openedOn == today) return;
                openedOn = today;
                _created.Text = TextWorkspace.CreationLabel(today);
            }
            timer.Tick += (_, _) => UpdateDay();
            Activated += (_, _) => UpdateDay();
            Loaded += (_, _) => timer.Start();
            Closed += (_, _) => timer.Stop();
        }

        var form = new StackPanel();
        form.Children.Add(TextWorkspace.Field("제목", _title, "WritingTitle"));
        var bodyLabel = Ui.Text("본문", "MutedText", 12);
        AutomationProperties.SetLabeledBy(_body, bodyLabel);
        AutomationProperties.SetAutomationId(_body, "WritingBody");
        if (journal)
        {
            var template = Ui.Button("양식 불러오기", ApplyJournalTemplate, "QuietButton");
            template.Padding = new Thickness(6, 2, 6, 2);
            template.Foreground = Ui.Brush("ActionInk");
            AutomationProperties.SetAutomationId(template, "WritingTemplate");
            var header = Ui.Header(bodyLabel, template);
            header.Margin = new Thickness(0, 0, 0, 3);
            form.Children.Add(header);
        }
        else
        {
            bodyLabel.Margin = new Thickness(0, 0, 0, 4);
            form.Children.Add(bodyLabel);
        }
        _body.MinLines = 4;
        _body.MaxLines = 8;
        form.Children.Add(_body);
        _fileField=TextWorkspace.Field("파일",_files,"WritingFileChoice");
        _fileField.Visibility=Visibility.Collapsed;
        form.Children.Add(_fileField);
        if (journal)
        {
            var metadata = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            metadata.ColumnDefinitions.Add(new ColumnDefinition());
            metadata.ColumnDefinitions.Add(new ColumnDefinition());
            _date.ToolTip = "YYYY-MM-DD";
            AutomationProperties.SetHelpText(_date, "YYYY-MM-DD");
            var dateField = TextWorkspace.Field("기록 날짜", _date, "WritingRecordDate");
            dateField.Margin = new Thickness(0, 0, 8, 10);
            metadata.Children.Add(dateField);
            var projectField = TextWorkspace.Field("프로젝트", _project, "WritingProject");
            Grid.SetColumn(projectField, 1);
            metadata.Children.Add(projectField);
            form.Children.Add(metadata);
            _tags.ToolTip = "쉼표로 구분";
            AutomationProperties.SetHelpText(_tags, "쉼표로 구분");
            form.Children.Add(TextWorkspace.Field("도구·기술 태그", _tags, "WritingTags"));
        }

        _error.Foreground = Ui.Brush("ActionInk");
        _error.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_error, "WritingError");
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        var cancel = Ui.Button("취소", Close, "QuietButton");
        var commit = Ui.Button("저장", Save, "AccentButton");
        AutomationProperties.SetAutomationId(cancel, "WritingCancel");
        AutomationProperties.SetAutomationId(commit, "WritingSave");
        commit.IsDefault = true;
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(_error);
        footer.Children.Add(Ui.Actions(cancel, commit));
        var root = new DockPanel();
        DockPanel.SetDock(_created, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(_created);
        root.Children.Add(footer);
        root.Children.Add(Ui.Scroll(form));
        SetContent(root);
        Loaded += (_, _) => _title.Focus();
    }

    private void ApplyJournalTemplate()
    {
        var lines = _body.Text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries);
        if (!TemplateHeadings.All(heading => lines.Contains(heading, StringComparer.Ordinal)))
        {
            var paragraph = Environment.NewLine + Environment.NewLine;
            var prefix = string.IsNullOrWhiteSpace(_body.Text) ? "" : _body.Text.TrimEnd() + paragraph;
            _body.Text = prefix + string.Join(paragraph, TemplateHeadings) + Environment.NewLine;
            _body.CaretIndex = prefix.Length + TemplateHeadings[0].Length + Environment.NewLine.Length;
        }
        _body.Focus();
    }

    private void Save()
    {
        var draft = Current;
        if (string.IsNullOrWhiteSpace(draft.Title))
        {
            _error.Text = "제목을 입력하세요.";
            _title.Focus();
            return;
        }
        DateOnly? date = null;
        if (_journal && (!Ui.TryDate(draft.Date, out date) || date is null))
        {
            _error.Text = "기록 날짜를 YYYY-MM-DD 형식으로 입력하세요.";
            _date.Focus();
            return;
        }

        var title = _entry is not null && draft.Title == _initial.Title ? _entry.Title : draft.Title.Trim();
        var body = _entry is not null && draft.Body == _initial.Body ? _entry.Body : draft.Body.Trim();
        var fileId = SelectedFile;
        var saved = _save(data =>
        {
            var stamp = _entry is null ? _clock.GetLocalNow() : _entry.CreatedAt;
            var tree = new WritingTree(data, _journal);
            data = _entry is not null && _entry.FileId != fileId
                ? tree.Move(_entry, fileId)
                : tree.OpenPath(fileId, data);
            if (!_journal) return data.Put(new Idea(EntryId, title, body, stamp) { FileId = fileId });
            var tags = draft.Tags.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return data.Put(new JournalEntry(EntryId, date!.Value, title, body, draft.Project.Trim(), tags, stamp) { FileId = fileId });
        }, this);
        if (saved) DialogResult = true;
        else _error.Text = "저장하지 못했습니다. 다시 시도하세요.";
    }
}

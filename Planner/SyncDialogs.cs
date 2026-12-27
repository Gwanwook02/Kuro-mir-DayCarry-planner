using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static Planner.SyncUi;

namespace Planner;

internal abstract class SyncDialog : PlannerDialog
{
    protected readonly StackPanel Body = new();
    protected SyncDialog(Window owner, string title, double width, double height) : base(owner, title, width, height)
    {
        MinWidth = Math.Min(495, Width);
        Body.Children.Add(Ui.Text(title, "PaneTitle", 18));
    }

    protected void Finish(params Button[] buttons)
    {
        var panel = new DockPanel();
        var actions = Ui.Actions([Ui.Button("취소", Close, "QuietButton"), ..buttons]);
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        panel.Children.Add(Ui.Scroll(Body));
        SetContent(panel);
    }
}

internal sealed class AccountDialog : SyncDialog
{
    public bool Disconnect { get; private set; }

    public AccountDialog(Window owner, ICloudProvider provider) : base(owner, provider.DisplayName + " 연결 관리", 520, 285)
    {
        Body.Children.Add(Heading("연결 계정 및 위치"));
        Body.Children.Add(Hint(provider.Account));
        Body.Children.Add(Hint("연결을 해제하면 이 PC에서 전송이 중지됩니다. 이미 저장된 로컬 기록과 클라우드 데이터는 남습니다."));
        Finish(Ui.Button("연결 해제", () =>
        {
            if (!Ask(this, "연결 해제", "이 PC의 인증 정보와 해당 계정의 대기 중인 전송을 지울까요?")) return;
            Disconnect = true;
            DialogResult = true;
        }), Ui.Button("다시 연결", () => DialogResult = true, "AccentButton"));
    }
}

internal sealed class ArchivePasswordDialog : SyncDialog
{
    public string Password { get; private set; } = "";

    public ArchivePasswordDialog(Window owner, bool create)
        : base(owner, create ? "백업 비밀번호 설정" : "암호화된 백업 열기", 505, create ? 355 : 270)
    {
        Body.Children.Add(Hint(create ? "8자 이상으로 설정하세요. 이 PC에는 Windows 사용자별로 보호해 저장합니다. 비밀번호를 잊으면 백업을 복원할 수 없습니다."
            : "이 백업을 만들 때 사용한 비밀번호를 입력하세요."));
        PasswordBox Input(string name)
        {
            var box = new PasswordBox { Padding = new Thickness(8), Margin = new Thickness(0, 2, 0, 0),
                Background = Ui.Brush("WellBackground"), Foreground = Ui.Brush("Ink"), BorderBrush = Ui.Brush("Rule") };
            AutomationProperties.SetName(box, name);
            Body.Children.Add(Ui.Field(name, box));
            return box;
        }
        var input = Input("비밀번호");
        var confirm = create ? Input("비밀번호 확인") : null;
        var error = Hint("");
        Body.Children.Add(error);
        Finish(Ui.Button(create ? "저장" : "열기", () =>
        {
            if (string.IsNullOrWhiteSpace(input.Password) || (create && input.Password.Length < 8))
            {
                error.Text = create ? "8자 이상의 비밀번호를 입력하세요." : "비밀번호를 입력하세요.";
                return;
            }
            if (create && input.Password != confirm!.Password) { error.Text = "비밀번호가 일치하지 않습니다."; return; }
            Password = input.Password;
            DialogResult = true;
        }, "AccentButton"));
        Loaded += (_, _) => input.Focus();
    }
}

internal sealed class ScopeDialog : SyncDialog
{
    public SyncScope Selected { get; private set; }
    public RestoreMode Mode { get; private set; }

    public ScopeDialog(Window owner, SyncScope current, bool settingsAllowed,
        PlannerData? backup = null, PlannerData? local = null, string? title = null)
        : base(owner, backup == null ? "동기화 항목" : "백업 복원", 620, backup == null ? 492 : 655)
    {
        Selected = current;
        if (title != null) Body.Children.Add(Hint(title));
        var options = new List<(CheckBox Box, SyncScope Flag)>();
        var all = new CheckBox { Content = "전체 선택" };
        var ok = Ui.Button(backup == null ? "저장" : "복원 내용 확인", () =>
        {
            if (backup != null)
            {
                var names = string.Join(", ", Groups.Where(g => Selected.HasFlag(g.Scope)).Select(g => g.Name));
                var method = Mode switch { RestoreMode.Overwrite => "덮어쓰기", RestoreMode.Copy => "복사본 추가", _ => "병합" };
                if (!Ask(this, "복원 내용 확인", $"{names}\n\n선택한 항목에 ‘{method}’ 방식을 적용할까요?\n현재 기록은 먼저 이 PC에 백업하고 자동 동기화는 확인 전까지 멈춥니다.")) return;
            }
            DialogResult = true;
        }, "AccentButton");
        void Recalculate()
        {
            Selected = options.Where(i => i.Box.IsChecked == true).Aggregate(SyncScope.None, (s, i) => s | i.Flag);
            all.IsChecked = options.All(i => i.Box.IsChecked == true);
            ok.IsEnabled = Selected != SyncScope.None;
        }
        all.Click += (_, _) =>
        {
            foreach (var (box, _) in options) box.IsChecked = all.IsChecked;
            Recalculate();
        };
        Body.Children.Add(Line(all, backup == null ? null : Hint("현재  →  백업본")));
        foreach (var (flag, name) in Groups)
        {
            if (!settingsAllowed && flag == SyncScope.Settings) continue;
            var check = Check(name, Selected.HasFlag(flag), _ => Recalculate());
            options.Add((check, flag));
            int Count(PlannerData d) => flag switch
            {
                SyncScope.Schedule => d.Schedule.Length, SyncScope.Wishes => d.Wishes.Length,
                SyncScope.Journal => d.Journal.Length, _ => d.Ideas.Length
            };
            var info = flag == SyncScope.Settings ? "색상 · 글꼴 · 배치" :
                backup == null ? "" : $"{Count(local!)}개  →  {Count(backup)}개";
            Body.Children.Add(Line(check, Hint(info)));
        }
        Recalculate();
        if (backup != null)
        {
            string[] hints = ["같은 ID의 항목은 현재 내용을 유지하고 없는 기록만 추가합니다.",
                "선택한 그룹을 백업본으로 교체합니다. 백업에 없는 기록은 삭제됩니다.",
                "선택한 기록을 새 ID로 복사합니다. 같은 기록이 중복될 수 있습니다."];
            var description = Hint(hints[0]);
            var method = Choice("복원 방식", ["병합하기", "덮어쓰기", "복사본 추가"], 0, i =>
            {
                Mode = (RestoreMode)i;
                description.Text = hints[i];
            });
            Body.Children.Add(Line(Details("복원 방식"), method));
            Body.Children.Add(description);
            Body.Children.Add(Hint("테마 및 배치를 선택하면 백업 설정이 적용됩니다."));
        }
        else Body.Children.Add(Hint("선택을 해제해도 이미 전송된 기록은 남습니다. 테마와 배치는 백업 및 복원에서 옮길 수 있습니다."));
        Finish(ok);
    }
}

internal sealed class ReviewDialog : SyncDialog
{
    public Dictionary<string, ConflictChoice> Choices { get; } = new();

    public ReviewDialog(Window owner, ICloudProvider provider, MergeResult result, bool preview)
        : base(owner, "동기화 변경 내역", 746, 620)
    {
        Body.Children.Add(Hint(provider.DisplayName + "  ·  " + provider.Account));
        var count = result.Changes.Count(c => c.Conflict);
        Body.Children.Add(Heading($"보낼 항목 {result.Changes.Count(c => c.Upload)}건   ·   받을 항목 {result.Changes.Count(c => c.Download)}건   ·   충돌 {count}건"));
        Body.Children.Add(Hint("적용하기 전에 이 PC에 백업을 만듭니다. 충돌 항목은 보관할 내용을 선택하세요."));
        var ok = Ui.Button(preview ? "동기화 적용" : "확인하고 동기화", () => DialogResult = true, "AccentButton");
        ok.IsEnabled = count == 0;
        if (result.Changes.Count == 0) Body.Children.Add(Hint("두 위치의 기록이 일치합니다."));
        foreach (var item in result.Changes.OrderByDescending(c => c.Conflict))
        {
            if (!item.Conflict)
            {
                var direction = item.Upload && item.Download ? "양쪽 병합" : item.Upload ? "보내기" : "받기";
                if (item.Deleted) direction = item.Upload ? provider.DisplayName + "에서 삭제" : "이 PC에서 삭제";
                var row = Line(Details(item.Title, item.Group), Hint(direction));
                row.ToolTip = $"이 PC\n{item.LocalText}\n\n{provider.DisplayName}\n{item.RemoteText}";
                Body.Children.Add(row);
                continue;
            }
            Body.Children.Add(Heading("충돌   ·   " + item.Group + "   /   " + item.Title));
            var cards = new UniformGrid { Columns = 2 };
            void Side(string name, string text)
            {
                var panel = Details(name);
                panel.Children.Add(Hint(text));
                cards.Children.Add(new Border { Style = Ui.Style("Panel"), Child = panel, Background = Ui.Brush("WellBackground"),
                    Margin = new Thickness(0, 4, 8, 4), Padding = new Thickness(12) });
            }
            Side("이 PC", item.LocalText);
            Side(provider.DisplayName, item.RemoteText);
            Body.Children.Add(cards);
            string[] options = ["보관할 내용 선택", "이 PC 유지", provider.DisplayName + " 유지", "둘 다 보관"];
            Body.Children.Add(Line(Hint("해결 방법"), Choice(item.Title + " 충돌 해결", item.CanCopy ? options : options[..3], 0, i =>
            {
                if (i == 0) Choices.Remove(item.Key);
                else Choices[item.Key] = (ConflictChoice)(i - 1);
                ok.IsEnabled = Choices.Count == count;
            })));
        }
        Finish(ok);
    }
}

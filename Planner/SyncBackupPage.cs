using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static Planner.SyncUi;

namespace Planner;

internal sealed partial class SyncWindow
{
    private void BackupPage()
    {
        Add(Heading("백업 설정"));
        Add(Line(Details("기본 저장 위치", "이 PC")));
        var choose = Ui.Button(Prefs.BackupFolder == null ? "사본 폴더 선택" : "사본 폴더 변경", () =>
        {
            var picker = new OpenFolderDialog { Title = "암호화 백업 사본을 저장할 폴더", InitialDirectory = Prefs.BackupFolder ?? "" };
            if (picker.ShowDialog(this) != true) return;
            if (Prefs.PendingCopies.Length > 0 &&
                !Ask(this, "사본 폴더 변경", "새 폴더부터 백업합니다. 이전 폴더로 저장 대기 중인 파일은 이 PC에 남습니다. 계속할까요?"))
                return;
            Do("사본 폴더 설정", () => _service.SelectBackupFolder(picker.FolderName));
        });
        choose.IsEnabled = Prefs.Password != null;
        var clearFolder = Ui.Button("해제", () =>
        {
            if (Prefs.PendingCopies.Length == 0 ||
                Ask(this, "사본 폴더 해제", "저장 대기 중인 백업은 이 PC에 남습니다. 계속할까요?"))
                Save(Prefs with { BackupFolder = null });
        }, "QuietButton");
        AutomationProperties.SetName(clearFolder, "사본 폴더 해제");
        clearFolder.Visibility = Prefs.BackupFolder == null ? Visibility.Collapsed : Visibility.Visible;
        Add(Line(Details("암호화 백업 사본", Prefs.BackupFolder ??
            (Prefs.Password == null ? "비밀번호 설정 후 폴더를 선택하세요." : "새 수동·자동 백업을 지정한 폴더에도 저장합니다.")),
            Inline(choose, clearFolder)));
        var auto = Check("사용", Prefs.AutoBackup, value => Save(Prefs with { AutoBackup = value }));
        var minutes = Intervals("자동 백업 주기", [5, 15, 30, 60, 180, 720, 1440], Prefs.BackupMinutes,
            n => Save(Prefs with { BackupMinutes = n }));
        var days = Intervals("PC 자동 백업 보관 기간", [7, 14, 30, 60, 90, 365], Prefs.KeepDays,
            n => Save(Prefs with { KeepDays = n }), "일");
        days.IsEnabled = minutes.IsEnabled = Prefs.AutoBackup;
        Add(Line(Details("자동 백업", "기록이 바뀐 경우 · 이 PC의 자동 백업 보관 기간"), Inline(minutes, days, auto)));
        var password = Ui.Button(Prefs.Password == null ? "비밀번호 설정" : "비밀번호 변경", () =>
        {
            var dialog = new ArchivePasswordDialog(this, true);
            if (dialog.ShowDialog() != true) return;
            if (Prefs.PendingCopies.Length > 0 && Prefs.Password != dialog.Password &&
                !Ask(this, "비밀번호 변경", "이전 백업의 사본 저장 대기를 취소합니다. PC 파일은 유지됩니다. 변경할까요?"))
                return;
            Save(Prefs with { Password = dialog.Password });
        });
        var off = Ui.Button("해제", () =>
        {
            if (Ask(this, "암호화 해제", "사본 폴더와 저장 대기도 해제됩니다. 새 PC 백업에는 비밀번호가 필요하지 않습니다. 해제할까요?"))
                Save(Prefs with { Password = null });
        }, "QuietButton");
        off.Visibility = Prefs.Password == null ? Visibility.Collapsed : Visibility.Visible;
        Add(Line(Details("백업 암호화", Prefs.Password == null ? "사용 안 함" : "새 백업에 적용 중 · 이전 백업은 기존 비밀번호 사용"), Inline(password, off)));
        var folder = Ui.Button("폴더 열기", () => Do("폴더 열기", () =>
        {
            Directory.CreateDirectory(_service.Backups.Folder);
            Process.Start(new ProcessStartInfo(_service.Backups.Folder) { UseShellExecute = true });
        }), "QuietButton");
        Add(Ui.Header(Heading("백업 기록"), folder));
        var local = _service.Backups.List();
        if (local.Count == 0) Add(Hint("아직 이 PC에 백업이 없습니다. ‘지금 백업’을 누르면 첫 백업이 만들어집니다."));
        foreach (var file in local)
        {
            var tags = file.Kind + " · 이 PC" + (file.Encrypted ? " · 암호화" : "");
            if (Prefs.PendingCopies.Contains(Path.GetFileName(file.Path))) tags += " · 사본 대기";
            Add(Line(Details($"{file.CreatedAt.ToLocalTime():yyyy.MM.dd HH:mm:ss}", tags),
                Ui.Button("복원", () => Do("복원", () => RestoreFile(file.Path, $"{file.CreatedAt.ToLocalTime():yyyy.MM.dd HH:mm:ss} · {file.Kind}")))));
        }
        if (_service.FolderBackups && Prefs.PendingCopies.Length > 0)
            Footer(Ui.Button("사본 저장 재시도", () => Run("폴더에 사본 저장", _service.CopyPendingBackupsAsync)));
        Footer(Ui.Button("백업 가져오기", Import, "QuietButton"), Ui.Button("지금 백업", BackupNow, "AccentButton"));
    }

    private void BackupNow() => Run("수동 백업", () => _service.BackupAsync("수동"));

    private void Import()
    {
        var dialog = new OpenFileDialog { Title = "백업 가져오기", InitialDirectory = Prefs.BackupFolder ?? "",
            Filter = "DayCarry 백업 또는 이전 일정 파일|*.daycarry;*.json" };
        if (dialog.ShowDialog(this) == true)
            Do("백업 가져오기", () => RestoreFile(dialog.FileName, dialog.SafeFileName));
    }

    private void RestoreFile(string path, string title)
    {
        string? password = null;
        if (_service.Backups.IsEncrypted(path))
        {
            var prompt = new ArchivePasswordDialog(this, false);
            if (prompt.ShowDialog() != true) return;
            password = prompt.Password;
        }
        var source = _service.Backups.Read(path, password);
        var dialog = new ScopeDialog(this, SyncScope.All, true, source, _service.Data, title);
        if (dialog.ShowDialog() == true) _service.Restore(source, dialog.Selected, dialog.Mode);
    }

    private void HistoryPage()
    {
        Add(Heading("최근 활동"));
        Add(Hint("이 PC에서 진행한 최근 100건을 보관합니다."));
        if (Prefs.History.Length == 0) Add(Hint("아직 활동 기록이 없습니다."));
        foreach (var activity in Prefs.History)
            Add(Line(Details(activity.Message), Hint(activity.Time.ToLocalTime().ToString("yyyy.MM.dd HH:mm:ss"))));
        Footer(Ui.Button("기록 지우기", () =>
        {
            if (Ask(this, "활동 기록 삭제", "이 PC의 활동 기록만 지울까요?")) Save(Prefs with { History = [] });
        }));
    }

    private void TrashPage()
    {
        Add(Heading("휴지통"));
        Add(Hint("이 PC에서 삭제한 기록은 30일 동안 복구할 수 있습니다. 백업 파일은 그대로 유지됩니다."));
        var trash = _service.Trash;
        var items = trash.List();
        if (items.Count == 0) Add(Hint("휴지통이 비어 있습니다."));
        foreach (var item in items)
        {
            var restore = Ui.Button("복구", () => Do("휴지통 복구", () =>
            {
                trash.Restore(item.Id);
                _service.Log(item.Group + " 복구 완료");
            }));
            var remove = Ui.Button("영구 삭제", () =>
            {
                if (Ask(this, "영구 삭제", $"「{item.Title}」 기록을 휴지통에서 영구 삭제할까요?"))
                    Do("영구 삭제", () => trash.Purge(item.Id));
            }, "QuietButton");
            Add(Line(Details(item.Title, $"{item.Group} · {item.At.ToLocalTime():yyyy.MM.dd HH:mm} 삭제"), Inline(restore, remove)));
        }
        var clear = Ui.Button("휴지통 비우기", () =>
        {
            if (Ask(this, "휴지통 비우기", $"휴지통에 있는 기록 {items.Count}개를 영구 삭제할까요?"))
                Do("휴지통 비우기", () => trash.Purge(null));
        });
        clear.IsEnabled = items.Count > 0;
        Footer(clear);
    }
}

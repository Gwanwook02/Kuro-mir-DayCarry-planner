using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Planner;

public partial class MainWindow
{
    private SyncService? _sync;
    private bool _syncDialog;

    private void InitializeSync()
    {
        try
        {
            _sync = new SyncService(_store, () => IsVisible && !_syncDialog && !EditingLayout && !MovingWindow &&
                !MenuSurface.IsVisible && OwnedWindows.Count == 0 && !_journal.HasChanges && !_ideas.HasChanges);
            void UpdateStatus()
            {
                SyncStatus.Text = _sync.Status;
                SyncStatus.ToolTip = _sync.Status;
                SyncIndicator.Visibility = _sync.Busy || _sync.Attention ? Visibility.Visible : Visibility.Collapsed;
            }
            _sync.StateChanged += UpdateStatus;
            _sync.DataReplaced += ReloadData;
            Closed += (_, _) => _sync.Dispose();
            UpdateStatus();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SyncStatus.Text = "연결 설정을 열 수 없습니다.";
            SyncIndicator.Visibility = Visibility.Visible;
        }
    }

    private void ReloadData(PlannerData previous)
    {
        var data = _store.Data;
        if (previous.Layout != data.Layout)
        {
            _layout = SavedLayout.ForDisplay(data.Layout);
            ApplyTransparency(_layout.BackgroundTransparency);
            RestoreWindow(_layout.Window);
            ArrangePanes();
        }
        if (previous.Theme != data.Theme) ApplyThemeVisuals(data.Theme ?? new());
        _journal.Reload();
        _ideas.Reload();
        RefreshAgenda();
    }

    private void OpenSync(object sender, RoutedEventArgs e)
    {
        CloseOptions(true);
        if (_sync == null)
        {
            MessageBox.Show(this, "Windows 사용자 계정과 데이터 폴더의 접근 권한을 확인하세요. 기존 일정은 그대로 유지됩니다.",
                "동기화 설정을 열 수 없습니다.");
            return;
        }
        _syncDialog = true;
        try { new SyncWindow(this, _sync, (sender as Button)?.Tag as string).ShowDialog(); }
        finally { _syncDialog = false; }
    }
}

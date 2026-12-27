using System.IO;
using System.Text.Json;
using System.Windows;

namespace Planner;

public partial class App : Application
{
    private PlannerStore? _store;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MySchedule");
        if (e.Args is ["--data-dir", var testDirectory]) directory = testDirectory;
        try
        {
            _store = new PlannerStore(directory);
            MainWindow = new MainWindow(_store);
            MainWindow.Show();
        }
        catch (PlannerAlreadyOpenException)
        {
            Shutdown();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            MessageBox.Show($"일정관리 기록을 열 수 없습니다.\n{directory}\n\n{error.Message}", "나만의 일정관리",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _store?.Dispose();
        base.OnExit(e);
    }
}

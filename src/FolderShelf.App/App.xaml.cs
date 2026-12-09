using System.IO;
using System.Threading;
using System.Windows;

namespace FolderShelf.App;

public partial class App : Application
{
    private Mutex? _instance;
    private bool _ownsInstance;
    internal bool RunApplicationStartup { get; init; } = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!RunApplicationStartup) return;
        var dataIndex = Array.IndexOf(e.Args, "--data-dir");
        var dataDir = dataIndex >= 0 && dataIndex + 1 < e.Args.Length ? Path.GetFullPath(e.Args[dataIndex + 1]) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderShelf");
        // A per-data-directory lock prevents two windows from overwriting the same library.
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dataDir.ToUpperInvariant())));
        _instance = new Mutex(true, "Local\\FolderShelf-" + hash, out _ownsInstance);
        if (!_ownsInstance)
        {
            MessageBox.Show("目录收藏已经在运行，请切换到已有窗口。", "目录收藏", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        var window = new MainWindow(dataDir);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsInstance) _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}

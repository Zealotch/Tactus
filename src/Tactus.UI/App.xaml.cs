using System.Windows;
using Tactus.Core;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;
using Tactus.UI.Views;

namespace Tactus.UI;

public partial class App : Application
{
    private Mutex? _uiMutex;
    private TactusDb? _db;
    private MainViewModel? _mainViewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var daemonBridge = new DaemonBridge();
        if (!daemonBridge.TryAcquireUiSingleInstance(out _uiMutex))
        {
            Shutdown(0);
            return;
        }

        var paths = new DataPaths();
        paths.EnsureDirectoriesExist();

        _db = new TactusDb(paths.DatabasePath);
        _db.Initialize();

        var backupService = new BackupService(_db);
        var iconCacheService = new IconCacheService(paths.IconsDirectory);
        var folderScanService = new FolderScanService();
        var runningProcessService = new RunningProcessService();
        var windowPlacementService = new WindowPlacementService(paths.DataDirectory);

        _mainViewModel = new MainViewModel(
            _db,
            backupService,
            daemonBridge,
            iconCacheService,
            folderScanService,
            runningProcessService,
            paths.DataDirectory);

        var noAutoDaemon = e.Args.Any(arg =>
            string.Equals(arg, "--no-auto-daemon", StringComparison.OrdinalIgnoreCase));

        var mainWindow = new MainWindow(_mainViewModel, windowPlacementService, autoStartDaemon: !noAutoDaemon);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        _db?.Dispose();
        if (_uiMutex is not null)
        {
            try
            {
                _uiMutex.ReleaseMutex();
            }
            catch
            {
            }

            _uiMutex.Dispose();
            _uiMutex = null;
        }

        base.OnExit(e);
    }
}

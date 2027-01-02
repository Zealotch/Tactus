using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Tactus.Core;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;
using Tactus.UI.Views;

namespace Tactus.UI;

public partial class App : Application
{
    private const long MaxUiErrorLogBytes = 256 * 1024;

    private Mutex? _uiMutex;
    private TactusDb? _db;
    private MainViewModel? _mainViewModel;
    private string? _uiErrorLogPath;

    internal static void LogUiException(string context, Exception ex)
    {
        try
        {
            var logPath = (Current as App)?._uiErrorLogPath
                ?? Path.Combine(new DataPaths().DataDirectory, "ui-error.log");
            var dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var line = $"{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)} [{context}] {ex}{Environment.NewLine}";
            if (File.Exists(logPath) && new FileInfo(logPath).Length >= MaxUiErrorLogBytes)
                File.WriteAllText(logPath, line);
            else
                File.AppendAllText(logPath, line);
        }
        catch
        {
        }
    }

    internal static bool IsFatalException(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException or AccessViolationException;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var daemonBridge = new DaemonBridge();
        if (!daemonBridge.TryAcquireUiSingleInstance(out _uiMutex))
        {
            Shutdown(0);
            return;
        }

        var paths = new DataPaths();
        paths.EnsureDirectoriesExist();
        _uiErrorLogPath = Path.Combine(paths.DataDirectory, "ui-error.log");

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

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogUiException("DispatcherUnhandledException", e.Exception);
        if (IsFatalException(e.Exception))
            return;

        e.Handled = true;
        if (_mainViewModel is not null)
        {
            try
            {
                _mainViewModel.StatusMessage = $"Unexpected UI error: {e.Exception.Message}";
            }
            catch
            {
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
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

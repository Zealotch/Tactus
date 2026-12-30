using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed partial class MainViewModel
{

    public bool IsDaemonRunning
    {
        get => _isDaemonRunning;
        private set
        {
            if (SetProperty(ref _isDaemonRunning, value))
            {
                OnPropertyChanged(nameof(DaemonStatusText));
                OnPropertyChanged(nameof(DaemonBadgeText));
                OnPropertyChanged(nameof(DaemonChipState));
                StartDaemonCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsGlobalTrackingPaused
    {
        get => _isGlobalTrackingPaused;
        private set
        {
            if (SetProperty(ref _isGlobalTrackingPaused, value))
            {
                OnPropertyChanged(nameof(DaemonStatusText));
                OnPropertyChanged(nameof(DaemonBadgeText));
                OnPropertyChanged(nameof(DaemonChipState));
                OnPropertyChanged(nameof(ToggleGlobalPauseMenuHeader));
            }
        }
    }

    public string DaemonChipState => !IsDaemonRunning ? "Stopped" : (IsGlobalTrackingPaused ? "Paused" : "Live");
    public string DaemonStatusText => !IsDaemonRunning ? "Daemon: Stopped" : (IsGlobalTrackingPaused ? "Daemon: Tracking Paused" : "Daemon: Running");
    public string DaemonBadgeText => !IsDaemonRunning ? "DAEMON STOPPED" : (IsGlobalTrackingPaused ? "TRACKING PAUSED" : "DAEMON LIVE");
    public string ToggleGlobalPauseMenuHeader => IsGlobalTrackingPaused ? "Resume Tracking" : "Pause All Tracking";

    public bool IsStartupEnabled
    {
        get => _isStartupEnabled;
        private set => SetProperty(ref _isStartupEnabled, value);
    }

    public bool IsTrackingOverlayEnabled
    {
        get => _isTrackingOverlayEnabled;
        private set => SetProperty(ref _isTrackingOverlayEnabled, value);
    }


    private async Task RunAutoBackupInBackgroundAsync()
    {
        try
        {
            await Task.Run(() => AutoBackupService.EnsurePeriodicBackupIfDue(_db, _dataDirectory));
        }
        catch
        {
        }
    }

    public void RefreshDaemonMenuState()
    {
        IsDaemonRunning = _daemonBridge.IsDaemonRunning();
        IsStartupEnabled = _daemonBridge.IsWindowsStartupEnabled();
        try
        {
            IsGlobalTrackingPaused = _db.IsGlobalTrackingPaused();
            IsTrackingOverlayEnabled = _db.IsTrackingOverlayEnabled();
        }
        catch
        {
        }
    }

    private async Task ToggleTrackingOverlayAsync()
    {
        var nextEnabled = !IsTrackingOverlayEnabled;
        try
        {
            await Task.Run(() => _db.SetTrackingOverlayEnabled(nextEnabled));
            IsTrackingOverlayEnabled = nextEnabled;
            _daemonBridge.SignalConfigReload();

            var message = nextEnabled ? "Tracking overlay enabled" : "Tracking overlay disabled";
            StatusMessage = message;
            ShowToast(message);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update overlay setting: {ex.Message}";
        }
    }

    private async Task ToggleGlobalPauseAsync()
    {
        var nextPaused = !IsGlobalTrackingPaused;
        try
        {
            await Task.Run(() => _db.SetGlobalTrackingPaused(nextPaused));
            IsGlobalTrackingPaused = nextPaused;
            _daemonBridge.SignalConfigReload();

            StatusMessage = nextPaused ? "All tracking paused." : "Tracking resumed.";
            ScheduleStatusClear();

            if (nextPaused && _activeOpenSessions.Count > 0)
            {
                await Task.Delay(200);
                if (!_isDisposed)
                    await RefreshAsync(SelectedGameItem?.Id, preserveSessionCount: Math.Max(SessionPageSize, _loadedSessions.Count));
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update tracking state: {ex.Message}";
        }
    }

    private void OnDaemonStatusSyncTimerTick(object? sender, EventArgs e)
    {
        if (_isDisposed || _isSyncingDaemonState || IsBusy)
            return;

        _ = SyncDaemonStatusAsync();
    }

    private async Task SyncDaemonStatusAsync()
    {
        if (_isSyncingDaemonState || _isDisposed)
            return;

        _isSyncingDaemonState = true;
        try
        {
            var (daemonRunning, globalPaused, overlayEnabled, openCount) = await Task.Run(() =>
            {
                var running = _daemonBridge.IsDaemonRunning();
                var paused = _db.IsGlobalTrackingPaused();
                var overlay = _db.IsTrackingOverlayEnabled();
                var open = _db.GetOpenSessions().Count;
                return (running, paused, overlay, open);
            });

            if (_isDisposed)
                return;

            var pausedChanged = globalPaused != IsGlobalTrackingPaused;
            IsDaemonRunning = daemonRunning;
            IsGlobalTrackingPaused = globalPaused;
            IsTrackingOverlayEnabled = overlayEnabled;

            if ((pausedChanged && (_activeOpenSessions.Count > 0 || openCount > 0)) ||
                (!_liveTimer.IsEnabled && openCount > 0))
            {
                await RefreshAsync(SelectedGameItem?.Id, preserveSessionCount: Math.Max(SessionPageSize, _loadedSessions.Count));
            }
        }
        catch
        {
        }
        finally
        {
            _isSyncingDaemonState = false;
        }
    }


    private async Task StartDaemonAsync()
    {
        var started = _daemonBridge.TryStartDaemon();
        if (!started)
        {
            StatusMessage = "Tactus.Daemon.exe was not found next to Tactus.UI.exe.";
            return;
        }

        for (var attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(250);
            if (await Task.Run(() => _daemonBridge.IsDaemonRunning()))
            {
                IsDaemonRunning = true;
                StatusMessage = "Daemon started.";
                return;
            }
        }

        IsDaemonRunning = await Task.Run(() => _daemonBridge.IsDaemonRunning());
        StatusMessage = IsDaemonRunning ? "Daemon started." : "Daemon launch requested.";
    }

    private void ToggleStartup()
    {
        var target = !IsStartupEnabled;
        var ok = _daemonBridge.SetWindowsStartupEnabled(target);
        _isStartupEnabled = _daemonBridge.IsWindowsStartupEnabled();
        OnPropertyChanged(nameof(IsStartupEnabled));

        if (ok)
        {
            StatusMessage = _isStartupEnabled
                ? "Daemon enabled on Windows startup."
                : "Daemon removed from Windows startup.";
        }
        else
        {
            StatusMessage = target
                ? "Could not enable Windows startup (Tactus.Daemon.exe not found)."
                : "Could not update Windows startup setting.";
        }
    }

    private void OpenDataFolder()
    {
        if (!_daemonBridge.OpenDataDirectory())
            StatusMessage = "Failed to open Tactus data folder.";
    }


    public async Task ExportSessionsCsvAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var includeHidden = ShowHidden;
            await Task.Run(() =>
            {
                var service = new ExportService(_db);
                var csv = service.ExportSessionsCsv(includeHidden);
                File.WriteAllText(targetPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            });
            StatusMessage = $"Exported sessions to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportSummaryMarkdownAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var includeHidden = ShowHidden;
            await Task.Run(() =>
            {
                var service = new ExportService(_db);
                var md = service.ExportSummaryMarkdown(includeHidden);
                File.WriteAllText(targetPath, md, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            });
            StatusMessage = $"Exported summary to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportBackupAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _backupService.Export(targetPath));
            StatusMessage = $"Backup exported to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ImportBackupAsync(string sourcePath)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _backupService.Import(sourcePath));
            _daemonBridge.SignalConfigReload();
            StatusMessage = $"Backup imported from {Path.GetFileName(sourcePath)}.";
            await RefreshAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

}

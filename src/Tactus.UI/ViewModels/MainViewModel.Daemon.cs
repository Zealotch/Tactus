using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed record WatchedFolderItem(string FolderPath, bool Exists)
{
    public bool IsMissing => !Exists;
}

public sealed record AutoBackupScheduleOption(AutoBackupSchedule Value, string Label)
{
    public override string ToString() => Label;
}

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

    public bool IsDriveLetterFallbackEnabled
    {
        get => _isDriveLetterFallbackEnabled;
        private set => SetProperty(ref _isDriveLetterFallbackEnabled, value);
    }

    public string BackupsDirectoryPath => Path.Combine(_dataDirectory, DataPaths.BackupsFolderName);

    public bool IsTrackingOverlayEnabled
    {
        get => _isTrackingOverlayEnabled;
        private set => SetProperty(ref _isTrackingOverlayEnabled, value);
    }

    public bool IsSessionEndOverlayEnabled
    {
        get => _isSessionEndOverlayEnabled;
        private set => SetProperty(ref _isSessionEndOverlayEnabled, value);
    }

    public OverlayCorner OverlayCorner
    {
        get => _overlayCorner;
        private set
        {
            if (SetProperty(ref _overlayCorner, value))
            {
                OnPropertyChanged(nameof(IsOverlayCornerTopLeft));
                OnPropertyChanged(nameof(IsOverlayCornerTopCenter));
                OnPropertyChanged(nameof(IsOverlayCornerTopRight));
                OnPropertyChanged(nameof(IsOverlayCornerBottomLeft));
                OnPropertyChanged(nameof(IsOverlayCornerBottomCenter));
                OnPropertyChanged(nameof(IsOverlayCornerBottomRight));
            }
        }
    }

    public bool IsOverlayCornerTopLeft => OverlayCorner == OverlayCorner.TopLeft;
    public bool IsOverlayCornerTopCenter => OverlayCorner == OverlayCorner.TopCenter;
    public bool IsOverlayCornerTopRight => OverlayCorner == OverlayCorner.TopRight;
    public bool IsOverlayCornerBottomLeft => OverlayCorner == OverlayCorner.BottomLeft;
    public bool IsOverlayCornerBottomCenter => OverlayCorner == OverlayCorner.BottomCenter;
    public bool IsOverlayCornerBottomRight => OverlayCorner == OverlayCorner.BottomRight;

    public int OverlayDurationSeconds
    {
        get => _overlayDurationSeconds;
        private set
        {
            var normalized = OverlayCornerHelper.NormalizeDurationSeconds(value);
            if (SetProperty(ref _overlayDurationSeconds, normalized))
            {
                OnPropertyChanged(nameof(IsOverlayDuration3s));
                OnPropertyChanged(nameof(IsOverlayDuration5s));
                OnPropertyChanged(nameof(IsOverlayDuration8s));
            }
        }
    }

    public bool IsOverlayDuration3s => OverlayDurationSeconds == 3;
    public bool IsOverlayDuration5s => OverlayDurationSeconds == 5;
    public bool IsOverlayDuration8s => OverlayDurationSeconds == 8;

    private void NotifySettingsAutoSaved() => SettingsAutoSaved?.Invoke(this, EventArgs.Empty);

    public bool HasWatchedFolders => WatchedFolders.Count > 0;

    public bool IsRescanningWatchedFolders
    {
        get => _isRescanningWatchedFolders;
        private set
        {
            if (SetProperty(ref _isRescanningWatchedFolders, value))
                RemoveWatchedFolderCommand.RaiseCanExecuteChanged();
        }
    }

    public void RefreshWatchedFolders()
    {
        try
        {
            var folders = _db.GetWatchedFolders();
            WatchedFolders.Clear();
            foreach (var folder in folders)
                WatchedFolders.Add(new WatchedFolderItem(folder, Directory.Exists(folder)));
            OnPropertyChanged(nameof(HasWatchedFolders));
        }
        catch
        {
        }
    }

    public async Task AddWatchedFolderAsync(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        try
        {
            var added = await Task.Run(() => _db.AddWatchedFolder(folderPath));
            RefreshWatchedFolders();
            if (added)
                NotifySettingsAutoSaved();
            StatusMessage = added ? "Watched folder added." : "Folder is already watched.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not add watched folder: {ex.Message}";
        }
    }

    private async Task RemoveWatchedFolderParameterAsync(object? parameter)
    {
        if (parameter is not string folderPath || string.IsNullOrWhiteSpace(folderPath))
            return;

        try
        {
            var removed = await Task.Run(() => _db.RemoveWatchedFolder(folderPath));
            RefreshWatchedFolders();
            if (removed)
            {
                NotifySettingsAutoSaved();
                StatusMessage = "Watched folder removed.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not remove watched folder: {ex.Message}";
        }
    }

    public async Task<FolderScanResult> ScanWatchedFoldersForNewGamesAsync()
    {
        var folders = WatchedFolders.Select(static w => w.FolderPath).ToList();
        if (folders.Count == 0)
            return new FolderScanResult([], 0);

        IsRescanningWatchedFolders = true;
        try
        {
            var (existingRules, driveFallback) = await Task.Run(() => (_db.GetAllRules(), _db.IsDriveLetterFallbackEnabled()));
            return await _folderScanService.ScanWatchedFoldersAsync(folders, existingRules, driveLetterFallback: driveFallback);
        }
        finally
        {
            IsRescanningWatchedFolders = false;
        }
    }

    private bool _screenshotScanCancelledByRemoval;

    public bool HasScreenshotFolders => ScreenshotFolders.Count > 0;
    public bool CanRescanScreenshots => HasScreenshotFolders && !IsScanningScreenshots;
    public bool CanExecuteScreenshotAction => IsScanningScreenshots || HasScreenshotFolders;
    public string ScreenshotActionButtonText => IsScanningScreenshots ? "Cancel" : "Rescan Now";

    public bool IsScanningScreenshots
    {
        get => _isScanningScreenshots;
        private set
        {
            if (SetProperty(ref _isScanningScreenshots, value))
            {
                OnPropertyChanged(nameof(CanRescanScreenshots));
                OnPropertyChanged(nameof(CanExecuteScreenshotAction));
                OnPropertyChanged(nameof(ScreenshotActionButtonText));
            }
        }
    }

    public string ScreenshotStatusText
    {
        get => _screenshotStatusText;
        private set => SetProperty(ref _screenshotStatusText, value);
    }

    public void RefreshScreenshotFolders()
    {
        try
        {
            var folders = _db.GetScreenshotFolders();
            ScreenshotFolders.Clear();
            foreach (var folder in folders)
                ScreenshotFolders.Add(new WatchedFolderItem(folder, Directory.Exists(folder)));
            OnPropertyChanged(nameof(HasScreenshotFolders));
            OnPropertyChanged(nameof(CanRescanScreenshots));
            OnPropertyChanged(nameof(CanExecuteScreenshotAction));

            if (!IsScanningScreenshots)
            {
                var stats = _db.GetScreenshotCacheStats();
                UpdateScreenshotStatusFromStats(stats);
            }
        }
        catch
        {
        }
    }

    private void UpdateScreenshotStatusFromStats(ScreenshotCacheStats stats)
    {
        if (ScreenshotFolders.Count == 0 && stats.TotalIndexed == 0)
        {
            ScreenshotStatusText = "Read-only — files are never modified";
            return;
        }

        if (stats.TotalIndexed == 0)
        {
            ScreenshotStatusText = stats.LastScanUtc.HasValue
                ? "0 screenshots indexed • Read-only"
                : "Ready to scan • Read-only — files are never modified";
            return;
        }

        ScreenshotStatusText = $"{stats.TotalIndexed} indexed • {stats.MatchedCount} matched to sessions • Read-only";
    }

    public async Task AddScreenshotFolderAsync(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        try
        {
            var added = await Task.Run(() => _db.AddScreenshotFolder(folderPath));
            RefreshScreenshotFolders();
            if (added)
            {
                NotifySettingsAutoSaved();
                StatusMessage = "Screenshot folder added.";
                _ = ScanScreenshotsAsync(silent: true);
            }
            else
            {
                StatusMessage = "Screenshot folder is already configured.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not add screenshot folder: {ex.Message}";
        }
    }

    public void CancelScreenshotScan()
    {
        _screenshotScanCancelledByRemoval = false;
        var cts = _screenshotScanCts;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            if (IsScanningScreenshots)
                ScreenshotStatusText = "Cancelling scan...";
        }
    }

    private async Task RemoveScreenshotFolderParameterAsync(object? parameter)
    {
        if (parameter is not string folderPath || string.IsNullOrWhiteSpace(folderPath))
            return;

        try
        {
            _screenshotScanCancelledByRemoval = true;
            var activeCts = _screenshotScanCts;
            if (activeCts is not null)
            {
                try
                {
                    activeCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            var (removed, pruned) = await Task.Run(() =>
            {
                var didRemove = _db.RemoveScreenshotFolder(folderPath);
                var deletedRows = _db.PruneScreenshotsForRootFolder(folderPath);
                return (didRemove, deletedRows);
            });

            RefreshScreenshotFolders();
            var stats = await Task.Run(() => _db.GetScreenshotCacheStats());
            UpdateScreenshotStatusFromStats(stats);

            if (removed || pruned > 0)
            {
                NotifySettingsAutoSaved();
                StatusMessage = "Screenshot folder removed.";

                if (SelectedGameItem is not null && !IsOverviewSelected)
                    await RefreshSelectedSessionScreenshotCountsAsync(SelectedGameItem.Id);
                if (IsOverviewSelected && IsOverviewActivityTab)
                    await LoadOnThisDayAsync();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not remove screenshot folder: {ex.Message}";
        }
    }

    public async Task SyncScreenshotsInBackgroundAsync(bool silent = true)
    {
        if (_isDisposed)
            return;

        try
        {
            var folders = await Task.Run(() => _db.GetScreenshotFolders());
            if (folders.Count == 0)
                return;

            await ScanScreenshotsAsync(silent);
        }
        catch
        {
        }
    }

    public async Task ScanScreenshotsAsync(bool silent = false)
    {
        if (_isDisposed || IsScanningScreenshots)
            return;

        _screenshotScanCancelledByRemoval = false;
        _screenshotScanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _screenshotScanCts = cts;
        var token = cts.Token;

        IsScanningScreenshots = true;
        ScreenshotStatusText = "Scanning... 0 files checked • 0 matched";
        var progress = new Progress<ScreenshotScanProgress>(p =>
        {
            if (token.IsCancellationRequested || _isDisposed || !IsScanningScreenshots)
                return;

            ScreenshotStatusText = $"Scanning... {p.CheckedFiles.ToString("N0", CultureInfo.InvariantCulture)} files checked • {p.MatchedCount.ToString("N0", CultureInfo.InvariantCulture)} matched";
        });

        try
        {
            var service = new ScreenshotMatcherService(_db);
            var result = await service.ScanAndSyncAsync(token, progress: progress);
            if (token.IsCancellationRequested || _isDisposed)
                return;

            ScreenshotStatusText = $"{result.TotalIndexed} indexed • {result.MatchedCount} matched to sessions • Read-only";
            if (!silent)
                ShowToast($"Screenshots synced: {result.TotalIndexed} indexed, {result.MatchedCount} matched.");

            if (result.AddedOrUpdatedCount > 0 || result.RemovedCount > 0 || !silent)
            {
                if (SelectedGameItem is not null && !IsOverviewSelected)
                    await RefreshSelectedSessionScreenshotCountsAsync(SelectedGameItem.Id);
                if (IsOverviewSelected && IsOverviewActivityTab)
                    await LoadOnThisDayAsync();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_isDisposed)
            {
                var stats = await Task.Run(() => _db.GetScreenshotCacheStats());
                if (_screenshotScanCancelledByRemoval)
                    UpdateScreenshotStatusFromStats(stats);
                else
                    ScreenshotStatusText = $"Scan cancelled — {stats.TotalIndexed} indexed • {stats.MatchedCount} matched";
            }
        }
        catch (Exception ex)
        {
            ScreenshotStatusText = $"Scan failed: {ex.Message}";
            if (!silent)
                StatusMessage = $"Screenshot scan failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_screenshotScanCts, cts))
            {
                _screenshotScanCts = null;
                IsScanningScreenshots = false;
            }

            cts.Dispose();
        }
    }


    public AutoBackupScheduleOption SelectedAutoBackupSchedule
    {
        get => _selectedAutoBackupSchedule;
        set
        {
            var next = value ?? AutoBackupScheduleOptions[0];
            if (SetProperty(ref _selectedAutoBackupSchedule, next))
            {
                OnPropertyChanged(nameof(IsAutoBackupCustomSchedule));
                OnPropertyChanged(nameof(IsAutoBackupEnabled));
                if (!_suppressAutoBackupSave)
                    _ = SaveAutoBackupConfigAsync();
            }
        }
    }

    public bool IsAutoBackupCustomSchedule => _selectedAutoBackupSchedule.Value == AutoBackupSchedule.Custom;
    public bool IsAutoBackupEnabled => _selectedAutoBackupSchedule.Value != AutoBackupSchedule.Off;

    public string AutoBackupCustomDaysText
    {
        get => _autoBackupCustomDaysText;
        set => SetProperty(ref _autoBackupCustomDaysText, value);
    }

    public string AutoBackupRetentionText
    {
        get => _autoBackupRetentionText;
        set => SetProperty(ref _autoBackupRetentionText, value);
    }

    public string AutoBackupDestinationDisplay =>
        AutoBackupService.ResolveDestinationFolder(_autoBackupConfig, _dataDirectory);

    public bool HasCustomAutoBackupDestination =>
        !string.IsNullOrWhiteSpace(_autoBackupConfig.DestinationFolder);

    public bool AutoBackupHasError => !string.IsNullOrWhiteSpace(_autoBackupConfig.LastError);

    public string AutoBackupLastStatusText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_autoBackupConfig.LastError))
                return $"Last error: {_autoBackupConfig.LastError}";

            if (_autoBackupConfig.LastBackupUtc.HasValue)
            {
                var local = _autoBackupConfig.LastBackupUtc.Value.ToLocalTime();
                return $"Last backup: {local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
            }

            return "Last backup: Never";
        }
    }

    public bool IsRunningAutoBackup
    {
        get => _isRunningAutoBackup;
        private set => SetProperty(ref _isRunningAutoBackup, value);
    }

    public void RefreshAutoBackupConfig()
    {
        try
        {
            var cfg = _db.GetAutoBackupConfig();
            ApplyAutoBackupConfigToUi(cfg);
        }
        catch
        {
        }
    }

    private void ApplyAutoBackupConfigToUi(AutoBackupConfig cfg)
    {
        _autoBackupConfig = cfg;
        _suppressAutoBackupSave = true;
        try
        {
            var opt = AutoBackupScheduleOptions.FirstOrDefault(o => o.Value == cfg.Schedule) ?? AutoBackupScheduleOptions[1];
            _selectedAutoBackupSchedule = opt;
            _autoBackupCustomDaysText = cfg.CustomIntervalDays.ToString(CultureInfo.InvariantCulture);
            _autoBackupRetentionText = cfg.RetentionCount.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _suppressAutoBackupSave = false;
        }

        OnPropertyChanged(nameof(SelectedAutoBackupSchedule));
        OnPropertyChanged(nameof(IsAutoBackupCustomSchedule));
        OnPropertyChanged(nameof(IsAutoBackupEnabled));
        OnPropertyChanged(nameof(AutoBackupCustomDaysText));
        OnPropertyChanged(nameof(AutoBackupRetentionText));
        OnPropertyChanged(nameof(AutoBackupDestinationDisplay));
        OnPropertyChanged(nameof(HasCustomAutoBackupDestination));
        OnPropertyChanged(nameof(AutoBackupHasError));
        OnPropertyChanged(nameof(AutoBackupLastStatusText));
    }

    public async Task SaveAutoBackupConfigAsync()
    {
        var customDays = int.TryParse(_autoBackupCustomDaysText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDays)
            ? Math.Clamp(parsedDays, 1, 365)
            : _autoBackupConfig.CustomIntervalDays;
        var retention = int.TryParse(_autoBackupRetentionText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRet)
            ? Math.Clamp(parsedRet, 1, 30)
            : _autoBackupConfig.RetentionCount;

        var updated = _autoBackupConfig with
        {
            Schedule = _selectedAutoBackupSchedule.Value,
            CustomIntervalDays = customDays,
            RetentionCount = retention
        };

        try
        {
            await Task.Run(() => _db.SetAutoBackupConfig(updated));
            ApplyAutoBackupConfigToUi(TactusDb.NormalizeAutoBackupConfig(updated));
            _daemonBridge.SignalConfigReload();
            NotifySettingsAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not save auto-backup config: {ex.Message}";
        }
    }

    public async Task SetAutoBackupDestinationAsync(string? folderPath)
    {
        var normalizedDest = string.IsNullOrWhiteSpace(folderPath) ? null : folderPath.Trim();
        var updated = _autoBackupConfig with
        {
            DestinationFolder = normalizedDest,
            LastError = null
        };

        try
        {
            await Task.Run(() => _db.SetAutoBackupConfig(updated));
            ApplyAutoBackupConfigToUi(TactusDb.NormalizeAutoBackupConfig(updated));
            _daemonBridge.SignalConfigReload();
            NotifySettingsAutoSaved();
            StatusMessage = normalizedDest is null
                ? "Auto-backup folder reset to default."
                : "Auto-backup destination updated.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update backup destination: {ex.Message}";
        }
    }

    public async Task RunAutoBackupNowAsync()
    {
        if (IsRunningAutoBackup)
            return;

        await SaveAutoBackupConfigAsync();
        IsRunningAutoBackup = true;
        try
        {
            var cfg = _autoBackupConfig;
            var appVer = GetAppVersionString();
            var result = await Task.Run(() =>
                AutoBackupService.RunAutoBackup(_db, _dataDirectory, cfg, DateTimeOffset.UtcNow, appVer));
            ApplyAutoBackupConfigToUi(result.UpdatedConfig);

            if (result.Success && !string.IsNullOrWhiteSpace(result.BackupFilePath))
            {
                var fileName = Path.GetFileName(result.BackupFilePath);
                var rotNote = result.RotatedDeletedCount > 0 ? $" ({result.RotatedDeletedCount} old rotated)" : string.Empty;
                StatusMessage = $"Backup saved: {fileName}{rotNote}.";
            }
            else
            {
                StatusMessage = $"Backup failed: {result.ErrorMessage ?? "Unknown error"}";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Backup failed: {ex.Message}";
        }
        finally
        {
            IsRunningAutoBackup = false;
        }
    }

    private async Task RunAutoBackupInBackgroundAsync()
    {
        try
        {
            var appVer = GetAppVersionString();
            await Task.Run(() =>
            {
                var cfg = _db.GetAutoBackupConfig();
                if (AutoBackupService.IsBackupDue(cfg, DateTimeOffset.UtcNow))
                    AutoBackupService.RunAutoBackup(_db, _dataDirectory, cfg, DateTimeOffset.UtcNow, appVer);
            });
            RefreshAutoBackupConfig();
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
            IsSessionEndOverlayEnabled = _db.IsSessionEndOverlayEnabled();
            OverlayCorner = _db.GetOverlayCorner();
            OverlayDurationSeconds = _db.GetOverlayDurationSeconds();
            IsDriveLetterFallbackEnabled = _db.IsDriveLetterFallbackEnabled();
            RefreshWatchedFolders();
            RefreshScreenshotFolders();
            RefreshAutoBackupConfig();
        }
        catch
        {
        }
    }

    private async Task ToggleDriveLetterFallbackAsync()
    {
        var nextEnabled = !IsDriveLetterFallbackEnabled;
        try
        {
            await Task.Run(() => _db.SetDriveLetterFallbackEnabled(nextEnabled));
            IsDriveLetterFallbackEnabled = nextEnabled;
            _daemonBridge.SignalConfigReload();
            NotifySettingsAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update Drive-Letter Fallback setting: {ex.Message}";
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
            NotifySettingsAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update overlay setting: {ex.Message}";
        }
    }

    private async Task ToggleSessionEndOverlayAsync()
    {
        var nextEnabled = !IsSessionEndOverlayEnabled;
        try
        {
            await Task.Run(() => _db.SetSessionEndOverlayEnabled(nextEnabled));
            IsSessionEndOverlayEnabled = nextEnabled;
            _daemonBridge.SignalConfigReload();
            NotifySettingsAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update overlay setting: {ex.Message}";
        }
    }

    private void SetOverlayCornerParameter(object? parameter)
    {
        if (parameter is not string raw)
            return;

        _ = SetOverlayCornerAsync(OverlayCornerHelper.ParseOverlayCorner(raw));
    }

    private async Task SetOverlayCornerAsync(OverlayCorner corner)
    {
        try
        {
            await Task.Run(() => _db.SetOverlayCorner(corner));
            OverlayCorner = corner;
            _daemonBridge.SignalConfigReload();
            NotifySettingsAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update overlay position: {ex.Message}";
        }
    }

    private void SetOverlayDurationParameter(object? parameter)
    {
        int seconds = parameter switch
        {
            int i => i,
            string s => OverlayCornerHelper.ParseDurationSeconds(s),
            _ => OverlayCornerHelper.DefaultDurationSeconds
        };

        _ = SetOverlayDurationAsync(seconds);
    }

    private async Task SetOverlayDurationAsync(int seconds)
    {
        var normalized = OverlayCornerHelper.NormalizeDurationSeconds(seconds);
        try
        {
            await Task.Run(() => _db.SetOverlayDurationSeconds(normalized));
            OverlayDurationSeconds = normalized;
            _daemonBridge.SignalConfigReload();
            NotifySettingsAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update overlay duration: {ex.Message}";
        }
    }

    private void PreviewOverlay(bool previewEnd)
    {
        var running = _daemonBridge.IsDaemonRunning();
        IsDaemonRunning = running;
        if (!running || !_daemonBridge.SendTestOverlay(previewEnd))
        {
            ShowToast("Start Daemon to preview overlay.");
            StatusMessage = "Start Daemon to preview overlay.";
            return;
        }

        ShowToast(previewEnd ? "Session-End preview sent." : "Start tracking preview sent.");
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
            var (daemonRunning, globalPaused, overlayEnabled, endOverlayEnabled, overlayCorner, overlayDuration, openCount) = await Task.Run(() =>
            {
                var running = _daemonBridge.IsDaemonRunning();
                var paused = _db.IsGlobalTrackingPaused();
                var overlay = _db.IsTrackingOverlayEnabled();
                var endOverlay = _db.IsSessionEndOverlayEnabled();
                var corner = _db.GetOverlayCorner();
                var duration = _db.GetOverlayDurationSeconds();
                var open = _db.GetOpenSessions().Count;
                return (running, paused, overlay, endOverlay, corner, duration, open);
            });

            if (_isDisposed)
                return;

            var pausedChanged = globalPaused != IsGlobalTrackingPaused;
            IsDaemonRunning = daemonRunning;
            IsGlobalTrackingPaused = globalPaused;
            IsTrackingOverlayEnabled = overlayEnabled;
            IsSessionEndOverlayEnabled = endOverlayEnabled;
            OverlayCorner = overlayCorner;
            OverlayDurationSeconds = overlayDuration;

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
            NotifySettingsAutoSaved();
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

    public async Task ExportOpenSessionsCsvAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => OpenDataExporter.ExportSessionsCsv(_db, targetPath, includeHidden: true));
            StatusMessage = $"Exported sessions CSV to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportOpenArchiveJsonAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var version = GetAppVersionString();
            await Task.Run(() => OpenDataExporter.ExportFullArchiveJson(_db, targetPath, version));
            StatusMessage = $"Exported full archive JSON to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportOpenPlayLogMarkdownAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var includeHidden = ShowHidden;
            await Task.Run(() => OpenDataExporter.ExportPlayLogMarkdown(_db, targetPath, includeHidden));
            StatusMessage = $"Exported Play Log Markdown to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportCompleteBackupZipAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var appVersion = GetAppVersionString();
            await Task.Run(() => _backupService.ExportCompleteBackupZip(targetPath, _dataDirectory, appVersion));
            var msg = $"Complete backup saved to {Path.GetFileName(targetPath)}.";
            StatusMessage = msg;
            ShowToast(msg);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<CompleteBackupRestoreResult> RestoreCompleteBackupZipAsync(string sourcePath)
    {
        IsBusy = true;
        var daemonWasRunning = false;
        try
        {
            daemonWasRunning = await _daemonBridge.StopDaemonGracefullyAsync();
            var result = await Task.Run(() => _backupService.RestoreCompleteBackupZip(sourcePath, _dataDirectory));
            if (daemonWasRunning)
            {
                _daemonBridge.TryStartDaemon();
                await Task.Delay(350);
            }
            else
            {
                _daemonBridge.SignalConfigReload();
            }

            await RefreshAsync();
            RefreshDaemonMenuState();
            var msg = $"Restored {result.GamesCount} games & {result.RestoredIconCount} icons from {Path.GetFileName(sourcePath)}.";
            StatusMessage = msg;
            ShowToast(msg);
            return result;
        }
        catch
        {
            if (daemonWasRunning && !_daemonBridge.IsDaemonRunning())
                _daemonBridge.TryStartDaemon();
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<CompleteBackupRestoreResult> RestoreRawDatabaseAsync(string sourcePath)
    {
        IsBusy = true;
        var daemonWasRunning = false;
        try
        {
            daemonWasRunning = await _daemonBridge.StopDaemonGracefullyAsync();
            var result = await Task.Run(() => _backupService.RestoreRawDatabaseFile(sourcePath, _dataDirectory));
            if (daemonWasRunning)
            {
                _daemonBridge.TryStartDaemon();
                await Task.Delay(350);
            }
            else
            {
                _daemonBridge.SignalConfigReload();
            }

            await RefreshAsync();
            RefreshDaemonMenuState();
            var msg = $"Restored database ({result.GamesCount} games • {result.SessionsCount} sessions) from {Path.GetFileName(sourcePath)}.";
            StatusMessage = msg;
            ShowToast(msg);
            return result;
        }
        catch
        {
            if (daemonWasRunning && !_daemonBridge.IsDaemonRunning())
                _daemonBridge.TryStartDaemon();
            throw;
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

    private static string GetAppVersionString()
    {
        var asm = typeof(MainViewModel).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }

        return asm.GetName().Version?.ToString(3) ?? "0.6.0";
    }

}

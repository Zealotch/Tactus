using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Tactus.Core;

namespace Tactus.Daemon;

internal static unsafe class Program
{
    private const long MaxErrorLogBytes = 256 * 1024;
    private const int ActiveTooltipRefreshTickModulo = 12;

    private readonly record struct PendingEndOverlay(
        string DisplayName,
        long DurationSeconds,
        long TotalSeconds,
        int ScreenshotCount,
        string? IconPath,
        OverlayCorner Corner,
        OverlayMonitorContext? Monitor,
        int OverlayDurationSeconds);

    private static void TryAppendStartupLog(string context, Exception? ex = null)
    {
        try
        {
            var dataPaths = new DataPaths();
            dataPaths.EnsureDirectoriesExist();
            var logPath = Path.Combine(dataPaths.DataDirectory, "daemon-error.log");
            string message = ex is null
                ? $"{DateTimeOffset.UtcNow:O} [{context}]{Environment.NewLine}"
                : $"{DateTimeOffset.UtcNow:O} [{context}] {ex}{Environment.NewLine}";

            if (File.Exists(logPath) && new FileInfo(logPath).Length >= MaxErrorLogBytes)
                File.WriteAllText(logPath, message);
            else
                File.AppendAllText(logPath, message);
        }
        catch
        {
        }
    }

    private static int Main()
    {
        try
        {
            NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
        }

        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: true, DataPaths.DaemonMutexName, out bool createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return 0;
            }
        }
        catch (UnauthorizedAccessException)
        {
            TryAppendStartupLog("MutexAcquire: Another elevated Tactus.Daemon instance already owns the daemon mutex.");
            return 0;
        }
        catch (AbandonedMutexException)
        {
        }

        string? errorLogPath = null;
        try
        {
            var dataPaths = new DataPaths();
            dataPaths.EnsureDirectoriesExist();
            errorLogPath = Path.Combine(dataPaths.DataDirectory, "daemon-error.log");

            void LogError(string context, Exception? ex = null)
            {
                try
                {
                    string message = ex is null
                        ? $"{DateTimeOffset.UtcNow:O} [{context}]{Environment.NewLine}"
                        : $"{DateTimeOffset.UtcNow:O} [{context}] {ex}{Environment.NewLine}";

                    if (File.Exists(errorLogPath) && new FileInfo(errorLogPath).Length >= MaxErrorLogBytes)
                        File.WriteAllText(errorLogPath, message);
                    else
                        File.AppendAllText(errorLogPath, message);
                }
                catch
                {
                }
            }

            using var db = new TactusDb(dataPaths.DatabasePath);
            db.Initialize();

            var unbiasedClock = new Win32UnbiasedClock();
            var systemClock = new SystemClock();
            var tracker = new SessionTracker(db, unbiasedClock, systemClock);
            tracker.RecoverOpenSessions();

            if (db.IsGlobalTrackingPaused())
                tracker.SetGlobalPause(true);

            bool isOverlayEnabled = db.IsTrackingOverlayEnabled();
            bool isSessionEndOverlayEnabled = db.IsSessionEndOverlayEnabled();
            OverlayCorner overlayCorner = db.GetOverlayCorner();
            int overlayDurationSeconds = db.GetOverlayDurationSeconds();

            var matcher = new RuleMatcher(db);
            var scanner = new ProcessScanner();
            var monitorCacheByGameId = new Dictionary<long, OverlayMonitorContext>();
            var pendingEndOverlays = new ConcurrentQueue<PendingEndOverlay>();
            int sessionShutdownDone = 0;
            nint trayHwnd = 0;
            int activeTickCounter = 0;
            int autoBackupInFlight = 0;
            DateTimeOffset nextAutoBackupCheckUtc = systemClock.UtcNow.AddSeconds(60);
            string daemonVersion = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.8.0";
            TrayWindowHost? trayHost = null;
            TrackingOverlayHost? overlayHost = null;

            const long MinSessionEndOverlaySeconds = 10;

            string? ResolveGameIconFilePath(long gameId, string? iconCachePath)
            {
                try
                {
                    var customPath = dataPaths.GetCustomIconPath(gameId);
                    if (File.Exists(customPath))
                        return customPath;

                    if (!string.IsNullOrWhiteSpace(iconCachePath))
                    {
                        var cachedPath = Path.Combine(dataPaths.IconsDirectory, iconCachePath);
                        if (File.Exists(cachedPath))
                            return cachedPath;
                    }
                }
                catch
                {
                }

                return null;
            }

            string? ResolvePreviewIconFilePath()
            {
                try
                {
                    var games = db.GetAllGames(includeHidden: true);
                    Game? firstWithIcon = null;
                    foreach (var g in games)
                    {
                        var path = ResolveGameIconFilePath(g.Id, g.IconCachePath);
                        if (path is null)
                            continue;

                        if (string.Equals(g.DisplayName, "Stellar Blade", StringComparison.OrdinalIgnoreCase))
                            return path;

                        firstWithIcon ??= g;
                    }

                    if (firstWithIcon is not null)
                        return ResolveGameIconFilePath(firstWithIcon.Id, firstWithIcon.IconCachePath);
                }
                catch
                {
                }

                return null;
            }

            void DrainPendingOverlaysSafe()
            {
                try
                {
                    PendingEndOverlay? latest = null;
                    while (pendingEndOverlays.TryDequeue(out var item))
                        latest = item;

                    if (!latest.HasValue ||
                        !isSessionEndOverlayEnabled ||
                        tracker.IsGloballyPaused ||
                        tracker.IsSuspended)
                    {
                        return;
                    }

                    var payload = latest.Value;
                    overlayHost?.ShowSessionSaved(
                        payload.DisplayName,
                        payload.DurationSeconds,
                        payload.TotalSeconds,
                        payload.ScreenshotCount,
                        payload.IconPath,
                        payload.Corner,
                        payload.Monitor,
                        payload.OverlayDurationSeconds);
                }
                catch (Exception ex)
                {
                    LogError("DrainPendingOverlays", ex);
                }
            }

            tracker.SessionClosed += closed =>
            {
                monitorCacheByGameId.TryGetValue(closed.GameId, out var cachedMonitor);
                bool hasCachedMonitor = monitorCacheByGameId.Remove(closed.GameId);

                if (!isSessionEndOverlayEnabled ||
                    tracker.IsGloballyPaused ||
                    tracker.IsSuspended ||
                    closed.EndReason != SessionEndReason.Normal ||
                    closed.DurationSeconds < MinSessionEndOverlaySeconds)
                {
                    return;
                }

                try
                {
                    var game = db.GetGameById(closed.GameId);
                    var displayName = game?.DisplayName ?? matcher.GetGameDisplayName(closed.GameId) ?? $"Game #{closed.GameId}";
                    var stats = db.GetGameDetailStats(closed.GameId, systemClock.UtcNow);
                    long totalSeconds = stats.RecordedSeconds + (game?.ManualOffsetSeconds ?? 0);
                    var iconPath = ResolveGameIconFilePath(closed.GameId, game?.IconCachePath);
                    OverlayMonitorContext? targetMonitor = hasCachedMonitor ? cachedMonitor : null;
                    var corner = overlayCorner;
                    int durationSec = overlayDurationSeconds;
                    var watchFolders = db.GetScreenshotFolders();

                    if (watchFolders.Count == 0)
                    {
                        overlayHost?.ShowSessionSaved(
                            displayName,
                            closed.DurationSeconds,
                            totalSeconds,
                            screenshotCount: 0,
                            iconPath,
                            corner,
                            targetMonitor,
                            durationSec);
                        return;
                    }

                    var sessionRow = db.GetSessionById(closed.SessionId);
                    var endedAtUtc = sessionRow?.EndedAtUtc ?? systemClock.UtcNow;
                    var startedAtUtc = sessionRow?.StartedAtUtc ?? endedAtUtc.AddSeconds(-Math.Max(0L, closed.DurationSeconds));
                    var exeName = game?.ExeName;

                    _ = Task.Run(() =>
                    {
                        int screenshotCount = 0;
                        try
                        {
                            screenshotCount = SessionScreenshotCounter.CountSessionScreenshotsBounded(
                                watchFolders,
                                startedAtUtc,
                                endedAtUtc,
                                displayName,
                                exeName);
                        }
                        catch (Exception ex)
                        {
                            LogError("CountSessionScreenshots", ex);
                        }

                        nint hwnd = Volatile.Read(ref trayHwnd);
                        if (hwnd == 0)
                            return;

                        pendingEndOverlays.Enqueue(new PendingEndOverlay(
                            displayName,
                            closed.DurationSeconds,
                            totalSeconds,
                            screenshotCount,
                            iconPath,
                            corner,
                            targetMonitor,
                            durationSec));
                        NativeMethods.PostMessageW(hwnd, NativeMethods.WM_TACTUS_SHOW_END_OVERLAY, 0, 0);
                    });
                }
                catch (Exception ex)
                {
                    LogError("ShowSessionEndOverlay", ex);
                }
            };

            List<ActiveTrayGame> GetActiveTrayGames()
            {
                var snapshots = tracker.GetActiveSessionSnapshots();
                if (snapshots.Count == 0)
                    return [];

                var list = new List<ActiveTrayGame>(snapshots.Count);
                foreach (var snap in snapshots)
                {
                    var name = matcher.GetGameDisplayName(snap.GameId) ?? $"Game #{snap.GameId}";
                    list.Add(new ActiveTrayGame(name, snap.DurationSeconds));
                }

                return list;
            }

            string FormatCurrentTooltip() =>
                TrayStatusFormatter.FormatTooltip(
                    tracker.IsGloballyPaused,
                    GetActiveTrayGames(),
                    matcher.TrackedGameCount);

            TrayMenuState GetMenuState()
            {
                var statusText = TrayStatusFormatter.FormatMenuStatus(
                    tracker.IsGloballyPaused,
                    GetActiveTrayGames(),
                    matcher.TrackedGameCount);
                return new TrayMenuState(statusText, tracker.IsGloballyPaused, isOverlayEnabled, isSessionEndOverlayEnabled);
            }

            void RefreshTooltipSafe()
            {
                try
                {
                    trayHost?.UpdateTooltip(FormatCurrentTooltip());
                }
                catch (Exception ex)
                {
                    LogError("UpdateTooltip", ex);
                }
            }

            void SyncSettingsFromDbSafe()
            {
                try
                {
                    bool pausedInDb = db.IsGlobalTrackingPaused();
                    if (pausedInDb != tracker.IsGloballyPaused)
                    {
                        tracker.SetGlobalPause(pausedInDb);
                        activeTickCounter = 0;
                        if (pausedInDb)
                            overlayHost?.HideImmediate();
                    }

                    isOverlayEnabled = db.IsTrackingOverlayEnabled();
                    isSessionEndOverlayEnabled = db.IsSessionEndOverlayEnabled();
                    overlayCorner = db.GetOverlayCorner();
                    overlayDurationSeconds = db.GetOverlayDurationSeconds();
                    if (!isOverlayEnabled && !isSessionEndOverlayEnabled)
                        overlayHost?.HideImmediate();

                    bool driveFallbackInDb = db.IsDriveLetterFallbackEnabled();
                    if (driveFallbackInDb != matcher.IsDriveLetterFallbackEnabled)
                        matcher.Reload(tracker.GetActiveGameIds());
                }
                catch (Exception ex)
                {
                    LogError("SyncSettingsFromDb", ex);
                }
            }

            void MaybeTriggerAutoBackupSafe(bool forceCheckNow)
            {
                try
                {
                    if (tracker.IsSuspended)
                        return;

                    var nowUtc = systemClock.UtcNow;
                    if (!forceCheckNow && nowUtc < nextAutoBackupCheckUtc)
                        return;

                    nextAutoBackupCheckUtc = nowUtc.AddMinutes(30);
                    var cfg = db.GetAutoBackupConfig();
                    if (!AutoBackupService.IsBackupDue(cfg, nowUtc))
                        return;

                    if (Interlocked.CompareExchange(ref autoBackupInFlight, 1, 0) != 0)
                        return;

                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            var result = AutoBackupService.RunAutoBackup(
                                db,
                                dataPaths.DataDirectory,
                                cfg,
                                systemClock.UtcNow,
                                daemonVersion);
                            if (!result.Success && !string.IsNullOrWhiteSpace(result.ErrorMessage))
                                LogError($"AutoBackup: {result.ErrorMessage}");
                        }
                        catch (Exception ex)
                        {
                            LogError("AutoBackup", ex);
                        }
                        finally
                        {
                            Interlocked.Exchange(ref autoBackupInFlight, 0);
                        }
                    });
                }
                catch (Exception ex)
                {
                    LogError("MaybeTriggerAutoBackup", ex);
                }
            }

            void ReloadRulesSafe()
            {
                try
                {
                    SyncSettingsFromDbSafe();
                    matcher.Reload(tracker.GetActiveGameIds());
                    RefreshTooltipSafe();
                    MaybeTriggerAutoBackupSafe(forceCheckNow: true);
                }
                catch (Exception ex)
                {
                    LogError("ReloadRules", ex);
                }
            }

            void PerformScanTickSafe()
            {
                try
                {
                    MaybeTriggerAutoBackupSafe(forceCheckNow: false);

                    if (tracker.IsSuspended || tracker.IsGloballyPaused)
                        return;

                    var beforeIds = tracker.GetActiveGameIds();
                    scanner.ScanActiveGames(matcher);
                    tracker.ProcessTick(scanner.ActivePidsByGameId, scanner.RunningPids);
                    var afterIds = tracker.GetActiveGameIds();

                    if (matcher.HasPreservedPausedRules && afterIds.Count < beforeIds.Count)
                        matcher.Reload(afterIds);

                    if (!tracker.IsGloballyPaused && afterIds.Count > 0)
                    {
                        bool shownStartOverlayThisTick = false;
                        foreach (var gameId in afterIds)
                        {
                            bool isNewlyStarted = !beforeIds.Contains(gameId);
                            if (isNewlyStarted || !monitorCacheByGameId.ContainsKey(gameId))
                            {
                                if (scanner.TryGetActivePid(gameId, out uint pid))
                                {
                                    var resolvedMonitor = overlayHost?.TryResolveMonitorForPid(pid);
                                    if (resolvedMonitor.HasValue)
                                        monitorCacheByGameId[gameId] = resolvedMonitor.Value;
                                }
                            }

                            if (isNewlyStarted && isOverlayEnabled && !shownStartOverlayThisTick)
                            {
                                shownStartOverlayThisTick = true;
                                var game = db.GetGameById(gameId);
                                var displayName = game?.DisplayName ?? matcher.GetGameDisplayName(gameId) ?? $"Game #{gameId}";
                                var stats = db.GetGameDetailStats(gameId, systemClock.UtcNow);
                                long baselineSeconds = stats.RecordedSeconds + (game?.ManualOffsetSeconds ?? 0);
                                var iconPath = ResolveGameIconFilePath(gameId, game?.IconCachePath);
                                OverlayMonitorContext? targetMonitor = monitorCacheByGameId.TryGetValue(gameId, out var cached)
                                    ? cached
                                    : null;
                                try
                                {
                                    overlayHost?.ShowStart(displayName, baselineSeconds, iconPath, overlayCorner, targetMonitor, overlayDurationSeconds);
                                }
                                catch (Exception ex)
                                {
                                    LogError("ShowTrackingOverlay", ex);
                                }
                            }
                        }
                    }

                    bool activeSetChanged = beforeIds.Count != afterIds.Count || !beforeIds.SetEquals(afterIds);
                    if (activeSetChanged)
                    {
                        activeTickCounter = 0;
                        RefreshTooltipSafe();
                    }
                    else if (afterIds.Count > 0)
                    {
                        activeTickCounter++;
                        if (activeTickCounter >= ActiveTooltipRefreshTickModulo)
                        {
                            activeTickCounter = 0;
                            RefreshTooltipSafe();
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogError("ScanTick", ex);
                }
            }

            void ToggleGlobalPauseSafe()
            {
                try
                {
                    bool nextPaused = !tracker.IsGloballyPaused;
                    db.SetGlobalTrackingPaused(nextPaused);
                    tracker.SetGlobalPause(nextPaused);
                    activeTickCounter = 0;

                    if (nextPaused)
                    {
                        overlayHost?.HideImmediate();
                    }
                    else
                    {
                        matcher.Reload(tracker.GetActiveGameIds());
                        PerformScanTickSafe();
                    }

                    RefreshTooltipSafe();
                }
                catch (Exception ex)
                {
                    LogError("ToggleGlobalPause", ex);
                }
            }

            void ToggleTrackingOverlaySafe()
            {
                try
                {
                    bool nextEnabled = !isOverlayEnabled;
                    db.SetTrackingOverlayEnabled(nextEnabled);
                    isOverlayEnabled = nextEnabled;
                    if (!nextEnabled && !isSessionEndOverlayEnabled)
                        overlayHost?.HideImmediate();
                }
                catch (Exception ex)
                {
                    LogError("ToggleTrackingOverlay", ex);
                }
            }

            void ToggleSessionEndOverlaySafe()
            {
                try
                {
                    bool nextEnabled = !isSessionEndOverlayEnabled;
                    db.SetSessionEndOverlayEnabled(nextEnabled);
                    isSessionEndOverlayEnabled = nextEnabled;
                    if (!nextEnabled && !isOverlayEnabled)
                        overlayHost?.HideImmediate();
                }
                catch (Exception ex)
                {
                    LogError("ToggleSessionEndOverlay", ex);
                }
            }

            void TestOverlaySafe(bool previewEnd)
            {
                try
                {
                    SyncSettingsFromDbSafe();
                    var fgMonitor = overlayHost?.TryResolveMonitorForForegroundWindow();
                    var sampleIconPath = ResolvePreviewIconFilePath();
                    if (previewEnd)
                        overlayHost?.ShowPreviewEnd(sampleIconPath, overlayCorner, fgMonitor, overlayDurationSeconds);
                    else
                        overlayHost?.ShowPreviewStart(sampleIconPath, overlayCorner, fgMonitor, overlayDurationSeconds);
                }
                catch (Exception ex)
                {
                    LogError("TestOverlay", ex);
                }
            }

            void DiscardActiveSessionSafe(long gameId)
            {
                try
                {
                    var matchedPids = scanner.GetActivePids(gameId);
                    tracker.DiscardActiveSession(gameId, matchedPids);
                    monitorCacheByGameId.Remove(gameId);
                    overlayHost?.HideImmediate();
                    activeTickCounter = 0;
                    RefreshTooltipSafe();
                }
                catch (Exception ex)
                {
                    LogError("DiscardActiveSession", ex);
                }
            }

            void SuspendSafe()
            {
                try
                {
                    overlayHost?.HideImmediate();
                    tracker.OnSystemSuspend();
                    monitorCacheByGameId.Clear();
                    activeTickCounter = 0;
                    if (matcher.HasPreservedPausedRules)
                        matcher.Reload();
                    RefreshTooltipSafe();
                }
                catch (Exception ex)
                {
                    LogError("OnSystemSuspend", ex);
                }
            }

            void ResumeSafe()
            {
                try
                {
                    tracker.OnSystemResume();
                    activeTickCounter = 0;
                    RefreshTooltipSafe();
                }
                catch (Exception ex)
                {
                    LogError("OnSystemResume", ex);
                }
            }

            void ShutdownSessionSafe()
            {
                if (Interlocked.Exchange(ref sessionShutdownDone, 1) != 0)
                    return;

                try
                {
                    tracker.OnAppShutdown();
                }
                catch (Exception ex)
                {
                    LogError("OnAppShutdown", ex);
                }

                try
                {
                    SqliteConnection.ClearAllPools();
                }
                catch
                {
                }
            }

            void OnProcessExit(object? sender, EventArgs e)
            {
                nint hwnd = Volatile.Read(ref trayHwnd);
                if (hwnd != 0)
                    NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, 0, 0);
                else
                    ShutdownSessionSafe();
            }

            void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
            {
                nint hwnd = Volatile.Read(ref trayHwnd);
                if (hwnd != 0)
                {
                    e.Cancel = true;
                    NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, 0, 0);
                }
            }

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            Console.CancelKeyPress += OnCancelKeyPress;
            using var sigTermReg = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
            {
                nint hwnd = Volatile.Read(ref trayHwnd);
                if (hwnd != 0)
                {
                    ctx.Cancel = true;
                    NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, 0, 0);
                }
            });

            using var configReloadEvent = new EventWaitHandle(false, EventResetMode.AutoReset, DataPaths.ConfigReloadEventName);

            try
            {
                using var overlay = new TrackingOverlayHost(LogError);
                overlayHost = overlay;

                using var host = new TrayWindowHost(
                    dataPaths.DataDirectory,
                    PerformScanTickSafe,
                    GetMenuState,
                    ToggleGlobalPauseSafe,
                    ToggleTrackingOverlaySafe,
                    ToggleSessionEndOverlaySafe,
                    TestOverlaySafe,
                    DiscardActiveSessionSafe,
                    DrainPendingOverlaysSafe,
                    SuspendSafe,
                    ResumeSafe,
                    ShutdownSessionSafe,
                    LogError,
                    FormatCurrentTooltip());
                trayHost = host;
                Volatile.Write(ref trayHwnd, host.Handle);

                PerformScanTickSafe();
                RefreshTooltipSafe();
                RunMessageLoop(configReloadEvent, ReloadRulesSafe, PerformScanTickSafe, LogError);
            }
            finally
            {
                Volatile.Write(ref trayHwnd, 0);
                AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                Console.CancelKeyPress -= OnCancelKeyPress;
                trayHost = null;
                overlayHost = null;
                ShutdownSessionSafe();
            }

            return 0;
        }
        catch (Exception ex)
        {
            if (errorLogPath is not null)
            {
                try
                {
                    string message = $"{DateTimeOffset.UtcNow:O} [Fatal] {ex}{Environment.NewLine}";
                    if (File.Exists(errorLogPath) && new FileInfo(errorLogPath).Length >= MaxErrorLogBytes)
                        File.WriteAllText(errorLogPath, message);
                    else
                        File.AppendAllText(errorLogPath, message);
                }
                catch
                {
                }
            }

            return 1;
        }
        finally
        {
            GC.KeepAlive(mutex);
            mutex?.Dispose();
        }
    }

    private static void RunMessageLoop(
        EventWaitHandle configReloadEvent,
        Action reloadRulesSafe,
        Action performScanTickSafe,
        Action<string, Exception?> logError)
    {
        bool addedRef = false;
        var waitHandle = configReloadEvent.SafeWaitHandle;

        try
        {
            waitHandle.DangerousAddRef(ref addedRef);
            nint reloadHandle = waitHandle.DangerousGetHandle();
            bool running = true;

            while (running)
            {
                while (NativeMethods.PeekMessageW(out var msg, 0, 0, 0, NativeMethods.PM_REMOVE))
                {
                    if (msg.message == NativeMethods.WM_QUIT)
                    {
                        running = false;
                        break;
                    }

                    NativeMethods.TranslateMessage(in msg);
                    NativeMethods.DispatchMessageW(in msg);
                }

                if (!running)
                    break;

                uint waitResult = NativeMethods.MsgWaitForMultipleObjectsEx(
                    1,
                    &reloadHandle,
                    NativeMethods.INFINITE,
                    NativeMethods.QS_ALLINPUT,
                    NativeMethods.MWMO_INPUTAVAILABLE);

                if (waitResult == NativeMethods.WAIT_OBJECT_0)
                {
                    reloadRulesSafe();
                    performScanTickSafe();
                }
                else if (waitResult == NativeMethods.WAIT_FAILED)
                {
                    logError($"MsgWaitForMultipleObjectsEx failed with Win32 error {Marshal.GetLastPInvokeError()}", null);
                    break;
                }
            }
        }
        finally
        {
            if (addedRef)
                waitHandle.DangerousRelease();
        }
    }
}

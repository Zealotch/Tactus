using System.Runtime.InteropServices;
using Tactus.Core;

namespace Tactus.Daemon;

internal static unsafe class Program
{
    private const long MaxErrorLogBytes = 256 * 1024;
    private const int ActiveTooltipRefreshTickModulo = 12;

    private static int Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, DataPaths.DaemonMutexName, out bool createdNew);
        if (!createdNew)
            return 0;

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

            var matcher = new RuleMatcher(db);
            var scanner = new ProcessScanner();
            bool sessionShutdownDone = false;
            int activeTickCounter = 0;
            TrayWindowHost? trayHost = null;
            TrackingOverlayHost? overlayHost = null;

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
                return new TrayMenuState(statusText, tracker.IsGloballyPaused, isOverlayEnabled);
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
                    if (!isOverlayEnabled)
                        overlayHost?.HideImmediate();
                }
                catch (Exception ex)
                {
                    LogError("SyncSettingsFromDb", ex);
                }
            }

            void ReloadRulesSafe()
            {
                try
                {
                    SyncSettingsFromDbSafe();
                    matcher.Reload(tracker.GetActiveGameIds());
                    RefreshTooltipSafe();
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
                    if (tracker.IsSuspended || tracker.IsGloballyPaused)
                        return;

                    var beforeIds = tracker.GetActiveGameIds();
                    var activeGameIds = scanner.ScanActiveGames(matcher);
                    tracker.ProcessTick(activeGameIds);
                    var afterIds = tracker.GetActiveGameIds();

                    if (matcher.HasPreservedPausedRules && afterIds.Count < beforeIds.Count)
                        matcher.Reload(afterIds);

                    if (isOverlayEnabled && !tracker.IsGloballyPaused && afterIds.Count > 0)
                    {
                        foreach (var gameId in afterIds)
                        {
                            if (!beforeIds.Contains(gameId))
                            {
                                var displayName = matcher.GetGameDisplayName(gameId) ?? $"Game #{gameId}";
                                try
                                {
                                    overlayHost?.Show(displayName);
                                }
                                catch (Exception ex)
                                {
                                    LogError("ShowTrackingOverlay", ex);
                                }
                                break;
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
                    if (!nextEnabled)
                        overlayHost?.HideImmediate();
                }
                catch (Exception ex)
                {
                    LogError("ToggleTrackingOverlay", ex);
                }
            }

            void SuspendSafe()
            {
                try
                {
                    tracker.OnSystemSuspend();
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
                if (sessionShutdownDone)
                    return;

                sessionShutdownDone = true;
                try
                {
                    tracker.OnAppShutdown();
                }
                catch (Exception ex)
                {
                    LogError("OnAppShutdown", ex);
                }
            }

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
                    SuspendSafe,
                    ResumeSafe,
                    ShutdownSessionSafe,
                    LogError,
                    FormatCurrentTooltip());
                trayHost = host;

                PerformScanTickSafe();
                RefreshTooltipSafe();
                RunMessageLoop(configReloadEvent, ReloadRulesSafe, PerformScanTickSafe, LogError);
            }
            finally
            {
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

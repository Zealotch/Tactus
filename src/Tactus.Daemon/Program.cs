using System.Runtime.InteropServices;
using Tactus.Core;

namespace Tactus.Daemon;

internal static unsafe class Program
{
    private const long MaxErrorLogBytes = 256 * 1024;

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

            var matcher = new RuleMatcher(db);
            var scanner = new ProcessScanner();
            bool sessionShutdownDone = false;

            void ReloadRulesSafe()
            {
                try
                {
                    matcher.Reload(tracker.GetActiveGameIds());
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
                    if (tracker.IsSuspended)
                        return;

                    var beforeCount = tracker.ActiveSessionCount;
                    var activeGameIds = scanner.ScanActiveGames(matcher);
                    tracker.ProcessTick(activeGameIds);
                    if (matcher.HasPreservedPausedRules && tracker.ActiveSessionCount < beforeCount)
                        matcher.Reload(tracker.GetActiveGameIds());
                }
                catch (Exception ex)
                {
                    LogError("ScanTick", ex);
                }
            }

            void SuspendSafe()
            {
                try
                {
                    tracker.OnSystemSuspend();
                    if (matcher.HasPreservedPausedRules)
                        matcher.Reload();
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
                using var trayHost = new TrayWindowHost(
                    PerformScanTickSafe,
                    ReloadRulesSafe,
                    SuspendSafe,
                    ResumeSafe,
                    ShutdownSessionSafe,
                    LogError);

                PerformScanTickSafe();
                RunMessageLoop(configReloadEvent, ReloadRulesSafe, PerformScanTickSafe, LogError);
            }
            finally
            {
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

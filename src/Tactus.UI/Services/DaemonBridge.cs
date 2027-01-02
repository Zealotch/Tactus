using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Tactus.Core;

namespace Tactus.UI.Services;

public sealed record DaemonRuntimeInfo
{
    public bool IsRunning { get; init; }
    public int? ProcessId { get; init; }
    public long? PrivateMemoryBytes { get; init; }
    public TimeSpan? Uptime { get; init; }
    public bool IsWindowsStartupEnabled { get; init; }
    public required string DataDirectory { get; init; }
    public required string ErrorLogPath { get; init; }
    public bool ErrorLogExists { get; init; }
    public long ErrorLogSizeBytes { get; init; }
    public DateTimeOffset? ErrorLogLastModifiedUtc { get; init; }
}

public sealed partial class DaemonBridge
{
    public const string UiMutexName = @"Local\Tactus_UiMutex";
    public const string MainWindowTitle = "Tactus";
    public const string DaemonWindowClassName = "TactusDaemonWindowClass";
    public const string StartupRegistryValueName = "TactusDaemon";

    private const string StartupRunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_TACTUS_TEST_OVERLAY = 0x8002;
    private const uint WM_TACTUS_DISCARD_ACTIVE_SESSION = 0x8003;
    private const int SW_RESTORE = 9;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    public bool TryAcquireUiSingleInstance(out Mutex? mutex)
    {
        var created = new Mutex(initiallyOwned: true, UiMutexName, out bool createdNew);
        if (!createdNew)
        {
            created.Dispose();
            mutex = null;
            FocusExistingUiWindow();
            return false;
        }

        mutex = created;
        return true;
    }

    public bool IsDaemonRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(DataPaths.DaemonMutexName, out var mutex))
            {
                mutex.Dispose();
                return true;
            }
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
        }

        return false;
    }

    public bool TryStartDaemon()
    {
        var daemonPath = GetDaemonExePath();
        if (!File.Exists(daemonPath))
            return false;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = daemonPath,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
            return proc is not null;
        }
        catch
        {
            return false;
        }
    }

    public bool IsWindowsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRunRegistrySubKey, writable: false);
            var rawValue = key?.GetValue(StartupRegistryValueName) as string;
            if (string.IsNullOrWhiteSpace(rawValue))
                return false;

            var configuredPath = ExtractExecutablePath(rawValue);
            if (string.IsNullOrWhiteSpace(configuredPath))
                return false;

            var normalizedConfigured = Path.GetFullPath(configuredPath);
            var normalizedExpected = GetDaemonExePath();
            return string.Equals(normalizedConfigured, normalizedExpected, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public bool SetWindowsStartupEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                var daemonPath = GetDaemonExePath();
                if (!File.Exists(daemonPath))
                    return false;

                using var key = Registry.CurrentUser.CreateSubKey(StartupRunRegistrySubKey, writable: true);
                if (key is null)
                    return false;

                key.SetValue(StartupRegistryValueName, $"\"{daemonPath}\"", RegistryValueKind.String);
                return true;
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRunRegistrySubKey, writable: true);
                key?.DeleteValue(StartupRegistryValueName, throwOnMissingValue: false);
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    public bool OpenDataDirectory()
    {
        try
        {
            var paths = new DataPaths();
            paths.EnsureDirectoriesExist();
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = paths.DataDirectory,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public DaemonRuntimeInfo GetDaemonRuntimeInfo()
    {
        var paths = new DataPaths();
        var errorLogPath = Path.Combine(paths.DataDirectory, "daemon-error.log");
        var isRunning = IsDaemonRunning();
        var startupEnabled = IsWindowsStartupEnabled();

        int? pid = null;
        long? privateMemoryBytes = null;
        TimeSpan? uptime = null;

        if (isRunning)
        {
            Process[] procs = [];
            try
            {
                procs = Process.GetProcessesByName("Tactus.Daemon");
                if (procs.Length > 0)
                {
                    var proc = procs[0];
                    pid = proc.Id;
                    try
                    {
                        privateMemoryBytes = proc.PrivateMemorySize64;
                    }
                    catch
                    {
                    }

                    try
                    {
                        var startUtc = proc.StartTime.ToUniversalTime();
                        var elapsed = DateTime.UtcNow - startUtc;
                        uptime = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            finally
            {
                foreach (var p in procs)
                    p.Dispose();
            }
        }

        bool logExists = false;
        long logSize = 0;
        DateTimeOffset? logModifiedUtc = null;
        try
        {
            if (File.Exists(errorLogPath))
            {
                var info = new FileInfo(errorLogPath);
                logExists = true;
                logSize = info.Length;
                logModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
            }
        }
        catch
        {
        }

        return new DaemonRuntimeInfo
        {
            IsRunning = isRunning,
            ProcessId = pid,
            PrivateMemoryBytes = privateMemoryBytes,
            Uptime = uptime,
            IsWindowsStartupEnabled = startupEnabled,
            DataDirectory = paths.DataDirectory,
            ErrorLogPath = errorLogPath,
            ErrorLogExists = logExists,
            ErrorLogSizeBytes = logSize,
            ErrorLogLastModifiedUtc = logModifiedUtc
        };
    }

    public bool TryOpenErrorLog(string errorLogPath)
    {
        if (string.IsNullOrWhiteSpace(errorLogPath) || !File.Exists(errorLogPath))
            return false;

        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = errorLogPath,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetDaemonExePath() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Tactus.Daemon.exe"));

    private static string? ExtractExecutablePath(string commandLine)
    {
        var trimmed = commandLine.Trim();
        if (trimmed.Length == 0)
            return null;

        if (trimmed[0] == '"')
        {
            var closingQuote = trimmed.IndexOf('"', 1);
            if (closingQuote > 1)
                return trimmed[1..closingQuote].Trim();

            return trimmed.Trim('"').Trim();
        }

        return trimmed;
    }

    public bool SendTestOverlay(bool previewEnd = false)
    {
        try
        {
            var hwnd = FindWindowW(DaemonWindowClassName, null);
            if (hwnd == 0)
                return false;

            return PostMessageW(hwnd, WM_TACTUS_TEST_OVERLAY, previewEnd ? (nuint)1 : (nuint)0, 0);
        }
        catch
        {
            return false;
        }
    }

    public bool SendDiscardActiveSession(long gameId)
    {
        if (gameId <= 0)
            return false;

        try
        {
            var hwnd = FindWindowW(DaemonWindowClassName, null);
            if (hwnd == 0)
                return false;

            var low = (nuint)(uint)(gameId & 0xFFFFFFFFL);
            var high = (nint)(int)((ulong)gameId >> 32);
            return PostMessageW(hwnd, WM_TACTUS_DISCARD_ACTIVE_SESSION, low, high);
        }
        catch
        {
            return false;
        }
    }

    public void SignalConfigReload()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(DataPaths.ConfigReloadEventName, out var reloadEvent))
            {
                using (reloadEvent)
                {
                    reloadEvent.Set();
                }
            }
        }
        catch (WaitHandleCannotBeOpenedException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (IOException)
        {
        }
    }

    public async Task<bool> StopDaemonGracefullyAsync(TimeSpan? timeout = null)
    {
        if (!IsDaemonRunning())
            return false;

        try
        {
            var hwnd = FindWindowW(DaemonWindowClassName, null);
            if (hwnd != 0)
                PostMessageW(hwnd, WM_CLOSE, 0, 0);
        }
        catch
        {
        }

        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(4));
        while (DateTime.UtcNow < deadline)
        {
            if (!IsDaemonRunning())
                return true;
            await Task.Delay(120);
        }

        // Fallback: terminate any remaining Tactus.Daemon process if WM_CLOSE timed out
        try
        {
            foreach (var proc in Process.GetProcessesByName("Tactus.Daemon"))
            {
                using (proc)
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: false);
                            proc.WaitForExit(1500);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch
        {
        }

        return true;
    }

    public static unsafe void FocusExistingUiWindow()
    {
        var context = new FocusSearchContext(GetCurrentProcessId());
        var gcHandle = GCHandle.Alloc(context);
        try
        {
            EnumWindows(&EnumUiWindowsCallback, GCHandle.ToIntPtr(gcHandle));
        }
        finally
        {
            gcHandle.Free();
        }

        if (context.MatchedHwnd != 0)
        {
            ShowWindow(context.MatchedHwnd, SW_RESTORE);
            SetForegroundWindow(context.MatchedHwnd);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int EnumUiWindowsCallback(nint hwnd, nint lParam)
    {
        try
        {
            var context = (FocusSearchContext?)GCHandle.FromIntPtr(lParam).Target;
            if (context is null)
                return 0;

            uint pid = 0;
            GetWindowThreadProcessId(hwnd, &pid);
            if (pid == 0 || pid == context.CurrentPid)
                return 1;

            var titleLength = GetWindowTextLengthW(hwnd);
            if (titleLength != MainWindowTitle.Length)
                return 1;

            char* titleBuf = stackalloc char[MainWindowTitle.Length + 2];
            var copied = GetWindowTextW(hwnd, titleBuf, MainWindowTitle.Length + 2);
            if (copied != MainWindowTitle.Length)
                return 1;

            var title = new string(titleBuf, 0, copied);
            if (!string.Equals(title, MainWindowTitle, StringComparison.Ordinal))
                return 1;

            var exePath = TryQueryProcessPath(pid);
            if (string.IsNullOrWhiteSpace(exePath))
                return 1;

            var processName = Path.GetFileNameWithoutExtension(exePath);
            if (!string.Equals(processName, "Tactus.UI", StringComparison.OrdinalIgnoreCase))
                return 1;

            context.MatchedHwnd = hwnd;
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private static unsafe string? TryQueryProcessPath(uint pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
            return null;

        try
        {
            var buffer = new char[1024];
            uint size = (uint)buffer.Length;
            fixed (char* ptr = buffer)
            {
                if (QueryFullProcessImageNameW(handle, 0, ptr, &size))
                    return new string(ptr, 0, (int)size);
            }

            if (Marshal.GetLastWin32Error() == ERROR_INSUFFICIENT_BUFFER)
            {
                buffer = new char[4096];
                size = (uint)buffer.Length;
                fixed (char* ptr = buffer)
                {
                    if (QueryFullProcessImageNameW(handle, 0, ptr, &size))
                        return new string(ptr, 0, (int)size);
                }
            }

            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private sealed class FocusSearchContext(uint currentPid)
    {
        public uint CurrentPid { get; } = currentPid;
        public nint MatchedHwnd { get; set; }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentProcessId();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, char* lpExeName, uint* lpdwSize);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetWindowThreadProcessId(nint hWnd, uint* lpdwProcessId);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hWnd);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowW(string lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);
}

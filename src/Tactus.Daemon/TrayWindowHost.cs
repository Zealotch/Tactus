using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tactus.Daemon;

internal readonly record struct TrayMenuState(
    string StatusText,
    bool IsGloballyPaused,
    bool IsOverlayEnabled,
    bool IsSessionEndOverlayEnabled);

internal sealed unsafe class TrayWindowHost : IDisposable
{
    private const string WindowClassName = "TactusDaemonWindowClass";
    private const string DefaultTooltip = "Tactus — Idle";
    private const string UiWindowTitle = "Tactus";
    private const uint TrayIconId = 1;
    private const uint WM_TRAYICON = NativeMethods.WM_APP + 1;
    private const nuint TIMER_ID_SCAN = 1;
    private const uint ScanIntervalMs = 5000;

    private const uint CMD_STATUS = 1000;
    private const uint CMD_OPEN = 1001;
    private const uint CMD_TOGGLE_PAUSE = 1002;
    private const uint CMD_TOGGLE_OVERLAY = 1003;
    private const uint CMD_TOGGLE_END_OVERLAY = 1004;
    private const uint CMD_OPEN_DATA = 1005;
    private const uint CMD_EXIT = 1006;

    private static TrayWindowHost? _activeInstance;

    private readonly string _dataDirectory;
    private readonly Action _onScanTick;
    private readonly Func<TrayMenuState> _getMenuState;
    private readonly Action _onToggleGlobalPause;
    private readonly Action _onToggleTrackingOverlay;
    private readonly Action _onToggleSessionEndOverlay;
    private readonly Action<bool> _onTestOverlay;
    private readonly Action<long> _onDiscardActiveSession;
    private readonly Action _onDrainPendingOverlays;
    private readonly Action _onSystemSuspend;
    private readonly Action _onSystemResume;
    private readonly Action _onSessionShutdown;
    private readonly Action<string, Exception?> _logError;

    private readonly nint _hInstance;
    private readonly uint _taskbarCreatedMessage;
    private nint _trayIcon;
    private bool _ownsTrayIcon;

    private nint _hwnd;
    private nint _powerNotifyHandle;
    private string _currentTooltip;
    private bool _classRegistered;
    private bool _trayIconAdded;
    private bool _timerStarted;
    private bool _menuOpen;
    private bool _windowDestroyed;
    private bool _disposed;

    public nint Handle => Volatile.Read(ref _hwnd);

    public TrayWindowHost(
        string dataDirectory,
        Action onScanTick,
        Func<TrayMenuState> getMenuState,
        Action onToggleGlobalPause,
        Action onToggleTrackingOverlay,
        Action onToggleSessionEndOverlay,
        Action<bool> onTestOverlay,
        Action<long> onDiscardActiveSession,
        Action onDrainPendingOverlays,
        Action onSystemSuspend,
        Action onSystemResume,
        Action onSessionShutdown,
        Action<string, Exception?> logError,
        string? initialTooltip = null)
    {
        _dataDirectory = dataDirectory;
        _onScanTick = onScanTick;
        _getMenuState = getMenuState;
        _onToggleGlobalPause = onToggleGlobalPause;
        _onToggleTrackingOverlay = onToggleTrackingOverlay;
        _onToggleSessionEndOverlay = onToggleSessionEndOverlay;
        _onTestOverlay = onTestOverlay;
        _onDiscardActiveSession = onDiscardActiveSession;
        _onDrainPendingOverlays = onDrainPendingOverlays;
        _onSystemSuspend = onSystemSuspend;
        _onSystemResume = onSystemResume;
        _onSessionShutdown = onSessionShutdown;
        _logError = logError;
        _currentTooltip = ClampTooltip(initialTooltip);

        _hInstance = NativeMethods.GetModuleHandleW(null);
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

        int cxSmIcon = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON);
        int cySmIcon = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSMICON);
        if (cxSmIcon <= 0) cxSmIcon = 16;
        if (cySmIcon <= 0) cySmIcon = 16;

        _trayIcon = NativeMethods.LoadImageW(
            _hInstance,
            NativeMethods.APP_ICON_RESOURCE_ID,
            NativeMethods.IMAGE_ICON,
            cxSmIcon,
            cySmIcon,
            NativeMethods.LR_DEFAULTCOLOR);

        if (_trayIcon != 0)
        {
            _ownsTrayIcon = true;
        }
        else
        {
            _trayIcon = NativeMethods.LoadIconW(0, NativeMethods.IDI_APPLICATION);
            _ownsTrayIcon = false;
        }

        try
        {
            fixed (char* pClassName = WindowClassName)
            {
                NativeMethods.WNDCLASSEXW wndClass = new()
                {
                    cbSize = (uint)sizeof(NativeMethods.WNDCLASSEXW),
                    lpfnWndProc = &WndProc,
                    hInstance = _hInstance,
                    lpszClassName = pClassName
                };

                if (NativeMethods.RegisterClassExW(in wndClass) == 0)
                    throw new Win32Exception(Marshal.GetLastPInvokeError());

                _classRegistered = true;
            }

            _activeInstance = this;

            nint createdHwnd = NativeMethods.CreateWindowExW(
                NativeMethods.WS_EX_TOOLWINDOW,
                WindowClassName,
                "Tactus Playtime Tracker",
                NativeMethods.WS_POPUP,
                0,
                0,
                0,
                0,
                0,
                0,
                _hInstance,
                0);

            if (createdHwnd == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            Volatile.Write(ref _hwnd, createdHwnd);

            _powerNotifyHandle = NativeMethods.RegisterSuspendResumeNotification(_hwnd, NativeMethods.DEVICE_NOTIFY_WINDOW_HANDLE);
            if (_powerNotifyHandle == 0)
                _logError($"RegisterSuspendResumeNotification failed with Win32 error {Marshal.GetLastPInvokeError()}", null);

            AddTrayIcon();

            if (NativeMethods.SetTimer(_hwnd, TIMER_ID_SCAN, ScanIntervalMs, 0) == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

            _timerStarted = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void UpdateTooltip(string? tooltip)
    {
        var clamped = ClampTooltip(tooltip);
        if (string.Equals(_currentTooltip, clamped, StringComparison.Ordinal))
            return;

        _currentTooltip = clamped;

        if (!_trayIconAdded || _hwnd == 0 || _windowDestroyed)
            return;

        NativeMethods.NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NativeMethods.NOTIFYICONDATAW);
        nid.hWnd = _hwnd;
        nid.uID = TrayIconId;
        nid.uFlags = NativeMethods.NIF_TIP;
        CopyTooltip(ref nid, _currentTooltip);

        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_MODIFY, in nid);
    }

    private static string ClampTooltip(string? tooltip)
    {
        if (string.IsNullOrWhiteSpace(tooltip))
            return DefaultTooltip;

        return tooltip.Length <= 127 ? tooltip : tooltip[..127];
    }

    private static void CopyTooltip(ref NativeMethods.NOTIFYICONDATAW nid, string text)
    {
        int tipLen = Math.Min(text.Length, 127);
        for (int i = 0; i < tipLen; i++)
            nid.szTip[i] = text[i];
        nid.szTip[tipLen] = '\0';
    }

    private void AddTrayIcon()
    {
        if (_hwnd == 0)
            return;

        NativeMethods.NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NativeMethods.NOTIFYICONDATAW);
        nid.hWnd = _hwnd;
        nid.uID = TrayIconId;
        nid.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP;
        nid.uCallbackMessage = WM_TRAYICON;
        nid.hIcon = _trayIcon;
        CopyTooltip(ref nid, _currentTooltip);

        if (NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, in nid))
            _trayIconAdded = true;
    }

    private void RemoveTrayIcon()
    {
        if (_hwnd == 0)
            return;

        NativeMethods.NOTIFYICONDATAW nid = default;
        nid.cbSize = (uint)sizeof(NativeMethods.NOTIFYICONDATAW);
        nid.hWnd = _hwnd;
        nid.uID = TrayIconId;

        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, in nid);
    }

    private void TryLaunchOrFocusUi()
    {
        try
        {
            if (TryFocusExistingUiWindow())
                return;

            string uiPath = Path.Combine(AppContext.BaseDirectory, "Tactus.UI.exe");
            if (!File.Exists(uiPath))
                return;

            using var process = Process.Start(new ProcessStartInfo(uiPath)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logError("LaunchUI", ex);
        }
    }

    private static bool TryFocusExistingUiWindow()
    {
        var context = new UiWindowSearchContext(NativeMethods.GetCurrentProcessId());
        var gcHandle = GCHandle.Alloc(context);
        try
        {
            NativeMethods.EnumWindows(&EnumUiWindowsCallback, GCHandle.ToIntPtr(gcHandle));
        }
        finally
        {
            gcHandle.Free();
        }

        if (context.MatchedHwnd == 0)
            return false;

        NativeMethods.ShowWindow(context.MatchedHwnd, NativeMethods.SW_RESTORE);
        NativeMethods.SetForegroundWindow(context.MatchedHwnd);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumUiWindowsCallback(nint hwnd, nint lParam)
    {
        try
        {
            var context = (UiWindowSearchContext?)GCHandle.FromIntPtr(lParam).Target;
            if (context is null)
                return 0;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == context.CurrentPid)
                return 1;

            int titleLen = NativeMethods.GetWindowTextLengthW(hwnd);
            if (titleLen != UiWindowTitle.Length)
                return 1;

            char* titleBuf = stackalloc char[UiWindowTitle.Length + 2];
            int copied = NativeMethods.GetWindowTextW(hwnd, titleBuf, UiWindowTitle.Length + 2);
            if (copied != UiWindowTitle.Length)
                return 1;

            var title = new string(titleBuf, 0, copied);
            if (!string.Equals(title, UiWindowTitle, StringComparison.Ordinal))
                return 1;

            var exePath = TryQueryProcessPath(pid);
            if (string.IsNullOrWhiteSpace(exePath))
                return 1;

            var procName = Path.GetFileNameWithoutExtension(exePath);
            if (!string.Equals(procName, "Tactus.UI", StringComparison.OrdinalIgnoreCase))
                return 1;

            context.MatchedHwnd = hwnd;
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private static string? TryQueryProcessPath(uint pid)
    {
        nint handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
            return null;

        try
        {
            char[] buffer = new char[1024];
            uint size = (uint)buffer.Length;
            fixed (char* ptr = buffer)
            {
                if (NativeMethods.QueryFullProcessImageNameW(handle, 0, ptr, ref size))
                    return new string(ptr, 0, (int)size);
            }

            if (Marshal.GetLastPInvokeError() == NativeMethods.ERROR_INSUFFICIENT_BUFFER)
            {
                buffer = new char[4096];
                size = (uint)buffer.Length;
                fixed (char* ptr = buffer)
                {
                    if (NativeMethods.QueryFullProcessImageNameW(handle, 0, ptr, ref size))
                        return new string(ptr, 0, (int)size);
                }
            }

            return null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private void TryOpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_dataDirectory}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logError("OpenDataFolder", ex);
        }
    }

    private void ShowContextMenu()
    {
        if (_menuOpen)
            return;

        if (!NativeMethods.GetCursorPos(out var pt))
            return;

        nint hMenu = NativeMethods.CreatePopupMenu();
        if (hMenu == 0)
            return;

        _menuOpen = true;
        try
        {
            var menuState = _getMenuState();

            NativeMethods.AppendMenuW(
                hMenu,
                NativeMethods.MF_STRING | NativeMethods.MF_GRAYED | NativeMethods.MF_DISABLED,
                CMD_STATUS,
                menuState.StatusText);
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_STRING, CMD_OPEN, "Open Tactus");
            NativeMethods.SetMenuDefaultItem(hMenu, CMD_OPEN, false);
            NativeMethods.AppendMenuW(
                hMenu,
                NativeMethods.MF_STRING,
                CMD_TOGGLE_PAUSE,
                menuState.IsGloballyPaused ? "Resume Tracking" : "Pause Tracking");
            NativeMethods.AppendMenuW(
                hMenu,
                NativeMethods.MF_STRING | (menuState.IsOverlayEnabled ? NativeMethods.MF_CHECKED : NativeMethods.MF_UNCHECKED),
                CMD_TOGGLE_OVERLAY,
                "Tracking Overlay");
            NativeMethods.AppendMenuW(
                hMenu,
                NativeMethods.MF_STRING | (menuState.IsSessionEndOverlayEnabled ? NativeMethods.MF_CHECKED : NativeMethods.MF_UNCHECKED),
                CMD_TOGGLE_END_OVERLAY,
                "Session-End Summary");
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_STRING, CMD_OPEN_DATA, "Open Data Folder");
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_STRING, CMD_EXIT, "Exit");

            NativeMethods.SetForegroundWindow(_hwnd);

            uint cmd = NativeMethods.TrackPopupMenuEx(
                hMenu,
                NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_NONOTIFY,
                pt.X,
                pt.Y,
                _hwnd,
                0);

            NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_NULL, 0, 0);

            switch (cmd)
            {
                case CMD_OPEN:
                    TryLaunchOrFocusUi();
                    break;
                case CMD_TOGGLE_PAUSE:
                    _onToggleGlobalPause();
                    break;
                case CMD_TOGGLE_OVERLAY:
                    _onToggleTrackingOverlay();
                    break;
                case CMD_TOGGLE_END_OVERLAY:
                    _onToggleSessionEndOverlay();
                    break;
                case CMD_OPEN_DATA:
                    TryOpenDataFolder();
                    break;
                case CMD_EXIT:
                    NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_CLOSE, 0, 0);
                    break;
            }
        }
        finally
        {
            _menuOpen = false;
            NativeMethods.DestroyMenu(hMenu);
        }
    }

    private void CleanupWindowResources()
    {
        if (_timerStarted && _hwnd != 0 && !_windowDestroyed)
        {
            NativeMethods.KillTimer(_hwnd, TIMER_ID_SCAN);
            _timerStarted = false;
        }

        if (_trayIconAdded && _hwnd != 0)
        {
            RemoveTrayIcon();
            _trayIconAdded = false;
        }

        if (_powerNotifyHandle != 0)
        {
            NativeMethods.UnregisterSuspendResumeNotification(_powerNotifyHandle);
            _powerNotifyHandle = 0;
        }
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            AddTrayIcon();
            return 0;
        }

        switch (msg)
        {
            case WM_TRAYICON:
            {
                uint trayEvent = (uint)(lParam & 0xFFFF);
                if (trayEvent == NativeMethods.WM_LBUTTONDBLCLK)
                {
                    TryLaunchOrFocusUi();
                    return 0;
                }

                if (trayEvent is NativeMethods.WM_RBUTTONUP or NativeMethods.WM_CONTEXTMENU)
                {
                    ShowContextMenu();
                    return 0;
                }

                return 0;
            }
            case NativeMethods.WM_TIMER:
            {
                if (wParam == TIMER_ID_SCAN)
                {
                    _onScanTick();
                    return 0;
                }

                break;
            }
            case NativeMethods.WM_TACTUS_TEST_OVERLAY:
                _onTestOverlay(wParam != 0);
                return 0;
            case NativeMethods.WM_TACTUS_DISCARD_ACTIVE_SESSION:
            {
                long gameId = ((long)(uint)lParam << 32) | (uint)wParam;
                if (gameId > 0)
                    _onDiscardActiveSession(gameId);
                return 0;
            }
            case NativeMethods.WM_TACTUS_SHOW_END_OVERLAY:
                _onDrainPendingOverlays();
                return 0;
            case NativeMethods.WM_POWERBROADCAST:
            {
                if (wParam == NativeMethods.PBT_APMSUSPEND)
                {
                    _onSystemSuspend();
                    return 1;
                }

                if (wParam is NativeMethods.PBT_APMRESUMEAUTOMATIC or NativeMethods.PBT_APMRESUMESUSPEND)
                {
                    _onSystemResume();
                    return 1;
                }

                break;
            }
            case NativeMethods.WM_QUERYENDSESSION:
                return 1;
            case NativeMethods.WM_ENDSESSION:
            {
                if (wParam != 0)
                    _onSessionShutdown();

                return 0;
            }
            case NativeMethods.WM_CLOSE:
                NativeMethods.DestroyWindow(hwnd);
                return 0;
            case NativeMethods.WM_DESTROY:
                CleanupWindowResources();
                _windowDestroyed = true;
                Volatile.Write(ref _hwnd, 0);
                NativeMethods.PostQuitMessage(0);
                return 0;
        }

        return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        var host = _activeInstance;
        if (host is null)
            return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);

        try
        {
            return host.HandleMessage(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            host._logError("WndProc", ex);
            return 0;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        CleanupWindowResources();

        nint hwndToDestroy = Volatile.Read(ref _hwnd);
        if (hwndToDestroy != 0 && !_windowDestroyed)
        {
            NativeMethods.DestroyWindow(hwndToDestroy);
            _windowDestroyed = true;
        }

        Volatile.Write(ref _hwnd, 0);

        if (_classRegistered)
        {
            NativeMethods.UnregisterClassW(WindowClassName, _hInstance);
            _classRegistered = false;
        }

        if (_ownsTrayIcon && _trayIcon != 0)
        {
            NativeMethods.DestroyIcon(_trayIcon);
            _trayIcon = 0;
            _ownsTrayIcon = false;
        }

        if (ReferenceEquals(_activeInstance, this))
            _activeInstance = null;
    }

    private sealed class UiWindowSearchContext(uint currentPid)
    {
        public uint CurrentPid { get; } = currentPid;
        public nint MatchedHwnd { get; set; }
    }
}

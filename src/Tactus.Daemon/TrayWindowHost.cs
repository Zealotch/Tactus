using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tactus.Daemon;

internal sealed unsafe class TrayWindowHost : IDisposable
{
    private const string WindowClassName = "TactusDaemonWindowClass";
    private const string TrayTooltip = "Tactus Playtime Tracker";
    private const uint TrayIconId = 1;
    private const uint WM_TRAYICON = NativeMethods.WM_APP + 1;
    private const nuint TIMER_ID_SCAN = 1;
    private const uint ScanIntervalMs = 5000;

    private const uint CMD_OPEN = 1001;
    private const uint CMD_RELOAD = 1002;
    private const uint CMD_EXIT = 1003;

    private static TrayWindowHost? _activeInstance;

    private readonly Action _onScanTick;
    private readonly Action _onReloadRules;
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
    private bool _classRegistered;
    private bool _trayIconAdded;
    private bool _timerStarted;
    private bool _menuOpen;
    private bool _windowDestroyed;
    private bool _disposed;

    public TrayWindowHost(
        Action onScanTick,
        Action onReloadRules,
        Action onSystemSuspend,
        Action onSystemResume,
        Action onSessionShutdown,
        Action<string, Exception?> logError)
    {
        _onScanTick = onScanTick;
        _onReloadRules = onReloadRules;
        _onSystemSuspend = onSystemSuspend;
        _onSystemResume = onSystemResume;
        _onSessionShutdown = onSessionShutdown;
        _logError = logError;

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

            _hwnd = NativeMethods.CreateWindowExW(
                NativeMethods.WS_EX_TOOLWINDOW,
                WindowClassName,
                TrayTooltip,
                NativeMethods.WS_POPUP,
                0,
                0,
                0,
                0,
                0,
                0,
                _hInstance,
                0);

            if (_hwnd == 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());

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

        int tipLen = Math.Min(TrayTooltip.Length, 127);
        for (int i = 0; i < tipLen; i++)
            nid.szTip[i] = TrayTooltip[i];
        nid.szTip[tipLen] = '\0';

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

    private void TryLaunchUi()
    {
        try
        {
            string uiPath = Path.Combine(AppContext.BaseDirectory, "Tactus.UI.exe");
            if (!File.Exists(uiPath))
                return;

            using var process = Process.Start(new ProcessStartInfo(uiPath)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logError("LaunchUI", ex);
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
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_STRING, CMD_OPEN, "Open Tactus");
            NativeMethods.AppendMenuW(hMenu, NativeMethods.MF_STRING, CMD_RELOAD, "Reload Rules");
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
                    TryLaunchUi();
                    break;
                case CMD_RELOAD:
                    _onReloadRules();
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
                    TryLaunchUi();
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
            case NativeMethods.WM_POWERBROADCAST:
            {
                if (wParam == NativeMethods.PBT_APMSUSPEND)
                {
                    _onSystemSuspend();
                    return 1;
                }

                if (wParam == NativeMethods.PBT_APMRESUMEAUTOMATIC)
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

        if (_hwnd != 0 && !_windowDestroyed)
        {
            NativeMethods.DestroyWindow(_hwnd);
            _windowDestroyed = true;
        }

        _hwnd = 0;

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
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Tactus.UI.Helpers;

public static partial class WindowMaximizeHelper
{
    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    public static void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != 0)
        {
            AttachHook(window, handle);
            return;
        }

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != 0)
                AttachHook(window, hwnd);
        }

        window.SourceInitialized += OnSourceInitialized;
    }

    private static void AttachHook(Window window, nint hwnd)
    {
        var source = HwndSource.FromHwnd(hwnd);
        if (source is null)
            return;

        source.AddHook(WndProc);

        void OnClosed(object? sender, EventArgs e)
        {
            window.Closed -= OnClosed;
            source.RemoveHook(WndProc);
        }

        window.Closed += OnClosed;
    }

    private static unsafe nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO && lParam != 0)
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != 0)
            {
                var monitorInfo = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
                if (GetMonitorInfoW(monitor, &monitorInfo))
                {
                    var rcWork = monitorInfo.rcWork;
                    var rcMonitor = monitorInfo.rcMonitor;
                    var mmi = (MINMAXINFO*)lParam;
                    mmi->ptMaxPosition.X = Math.Abs(rcWork.Left - rcMonitor.Left);
                    mmi->ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMonitor.Top);
                    mmi->ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
                    mmi->ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
                    handled = true;
                }
            }
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetMonitorInfoW(nint hMonitor, MONITORINFO* lpmi);
}

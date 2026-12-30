using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Tactus.UI.Services;

public sealed partial class WindowPlacementService
{
    private const uint MONITOR_DEFAULTTONULL = 0x00000000;
    private const int MinVisibleWidthPx = 160;
    private const int MinVisibleHeightPx = 64;

    private readonly string _statePath;

    public WindowPlacementService(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _statePath = Path.Combine(dataDirectory, "ui-state.json");
    }

    public string StateFilePath => _statePath;

    public WindowPlacementState? LoadValidated(double minWidth, double minHeight)
    {
        try
        {
            if (!File.Exists(_statePath))
                return null;

            var json = File.ReadAllText(_statePath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize(json, UiJsonContext.Default.WindowPlacementState);
            if (state is null)
                return null;

            if (!IsFiniteRect(state.Left, state.Top, state.Width, state.Height))
                return null;

            if (state.Width < minWidth || state.Height < minHeight || state.Width > 10000 || state.Height > 10000)
                return null;

            if (!IsVisibleOnActiveMonitor(state.Left, state.Top, state.Width, state.Height))
                return null;

            return state;
        }
        catch
        {
            return null;
        }
    }

    public void Save(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        try
        {
            var isMaximized = window.WindowState == WindowState.Maximized;
            Rect bounds = window.WindowState == WindowState.Normal
                ? new Rect(window.Left, window.Top, window.Width, window.Height)
                : window.RestoreBounds;

            if (bounds.IsEmpty ||
                !IsFiniteRect(bounds.Left, bounds.Top, bounds.Width, bounds.Height) ||
                bounds.Width < window.MinWidth ||
                bounds.Height < window.MinHeight)
            {
                return;
            }

            var state = new WindowPlacementState
            {
                Left = Math.Round(bounds.Left, 1),
                Top = Math.Round(bounds.Top, 1),
                Width = Math.Round(bounds.Width, 1),
                Height = Math.Round(bounds.Height, 1),
                IsMaximized = isMaximized
            };

            var dir = Path.GetDirectoryName(_statePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(state, UiJsonContext.Default.WindowPlacementState);
            var tempPath = $"{_statePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, _statePath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static bool IsFiniteRect(double left, double top, double width, double height) =>
        double.IsFinite(left) && double.IsFinite(top) && double.IsFinite(width) && double.IsFinite(height);

    private static unsafe bool IsVisibleOnActiveMonitor(double leftDip, double topDip, double widthDip, double heightDip)
    {
        double scale = 1.0;
        try
        {
            var dpi = GetDpiForSystem();
            if (dpi >= 96 && dpi <= 480)
                scale = dpi / 96.0;
        }
        catch
        {
        }

        var rect = new RECT
        {
            Left = (int)Math.Round(leftDip * scale),
            Top = (int)Math.Round(topDip * scale),
            Right = (int)Math.Round((leftDip + widthDip) * scale),
            Bottom = (int)Math.Round((topDip + heightDip) * scale)
        };

        var hMonitor = MonitorFromRect(&rect, MONITOR_DEFAULTTONULL);
        if (hMonitor == 0)
            return false;

        var monitorInfo = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!GetMonitorInfoW(hMonitor, &monitorInfo))
            return false;

        var work = monitorInfo.rcWork;
        var intersectLeft = Math.Max(rect.Left, work.Left);
        var intersectTop = Math.Max(rect.Top, work.Top);
        var intersectRight = Math.Min(rect.Right, work.Right);
        var intersectBottom = Math.Min(rect.Bottom, work.Bottom);

        var visibleWidth = intersectRight - intersectLeft;
        var visibleHeight = intersectBottom - intersectTop;

        return visibleWidth >= MinVisibleWidthPx &&
               visibleHeight >= MinVisibleHeightPx &&
               rect.Top >= work.Top - 24 &&
               rect.Top <= work.Bottom - 48;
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
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [LibraryImport("user32.dll")]
    private static unsafe partial nint MonitorFromRect(RECT* lprc, uint dwFlags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetMonitorInfoW(nint hMonitor, MONITORINFO* lpmi);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();
}

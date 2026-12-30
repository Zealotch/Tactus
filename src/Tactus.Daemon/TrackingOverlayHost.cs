using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tactus.Core;

namespace Tactus.Daemon;

internal readonly record struct OverlayMonitorContext(NativeMethods.RECT WorkArea, uint Dpi);

internal enum OverlayPillKind
{
    Start,
    SessionSaved
}

internal sealed unsafe class TrackingOverlayHost : IDisposable
{
    private const string WindowClassName = "TactusOverlayPillClass";
    private const nuint TIMER_ID_HOLD = 10;
    private const nuint TIMER_ID_FADE = 11;
    private const uint HoldDurationMs = 3500;
    private const uint FadeTickMs = 25;
    private const byte InitialAlpha = 238;
    private const int FadeStepAlpha = 24;

    private const uint ColorBackground = 0x00131414;
    private const uint ColorBorder = 0x002B2E2E;
    private const uint ColorAmber = 0x003E9FE0;
    private const uint ColorSavedDot = 0x00B0C94E;
    private const uint ColorMutedLabel = 0x00808A8E;
    private const uint ColorPrimaryText = 0x00EBF0F2;

    private static TrackingOverlayHost? _activeInstance;

    private readonly Action<string, Exception?> _logError;
    private readonly nint _hInstance;

    private bool _classRegistered;
    private nint _hwnd;
    private string _headerText = "TACTUS";
    private string _subtitleText = string.Empty;
    private uint _dotColor = ColorAmber;
    private int _width;
    private int _height;
    private double _dpiScale = 1.0;
    private int _currentAlpha;
    private bool _holdTimerActive;
    private bool _fadeTimerActive;
    private bool _disposed;

    public TrackingOverlayHost(Action<string, Exception?> logError)
    {
        _logError = logError;
        _hInstance = NativeMethods.GetModuleHandleW(null);
        _activeInstance = this;
        EnsureClassRegistered();
    }

    public OverlayMonitorContext? TryResolveMonitorForPid(uint pid)
    {
        if (pid == 0)
            return null;

        nint fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd != 0)
        {
            NativeMethods.GetWindowThreadProcessId(fgHwnd, out uint fgPid);
            if (fgPid == pid)
            {
                var fgMonitor = TryResolveMonitorForHwnd(fgHwnd);
                if (fgMonitor.HasValue)
                    return fgMonitor;
            }
        }

        var search = new PidWindowSearchContext(pid);
        var gcHandle = GCHandle.Alloc(search);
        try
        {
            NativeMethods.EnumWindows(&EnumPidWindowCallback, GCHandle.ToIntPtr(gcHandle));
        }
        finally
        {
            gcHandle.Free();
        }

        nint matched = search.TitledHwnd != 0 ? search.TitledHwnd : search.FallbackHwnd;
        return matched != 0 ? TryResolveMonitorForHwnd(matched) : null;
    }

    public OverlayMonitorContext? TryResolveMonitorForForegroundWindow()
    {
        nint fgHwnd = NativeMethods.GetForegroundWindow();
        return fgHwnd != 0 ? TryResolveMonitorForHwnd(fgHwnd) : null;
    }

    public void ShowStart(string gameDisplayName, OverlayCorner corner, OverlayMonitorContext? monitorContext)
    {
        var text = OverlayTextFormatter.FormatStartText(gameDisplayName);
        ShowCore(OverlayPillKind.Start, "TACTUS", text, corner, monitorContext);
    }

    public void ShowSessionSaved(
        string gameDisplayName,
        long sessionSeconds,
        long totalGameSeconds,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext)
    {
        var text = OverlayTextFormatter.FormatEndText(gameDisplayName, sessionSeconds, totalGameSeconds);
        ShowCore(OverlayPillKind.SessionSaved, "SESSION SAVED", text, corner, monitorContext);
    }

    public void ShowPreview(OverlayCorner corner, OverlayMonitorContext? monitorContext)
    {
        var text = OverlayTextFormatter.FormatPreviewText(corner);
        ShowCore(OverlayPillKind.Start, "TACTUS", text, corner, monitorContext);
    }

    private void ShowCore(
        OverlayPillKind kind,
        string headerLabel,
        string subtitleText,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext)
    {
        if (_disposed)
            return;

        if (!_classRegistered && !EnsureClassRegistered())
            return;

        HideImmediate();

        _headerText = headerLabel;
        _subtitleText = subtitleText;
        _dotColor = kind == OverlayPillKind.SessionSaved ? ColorSavedDot : ColorAmber;

        uint exStyle = NativeMethods.WS_EX_TOPMOST
            | NativeMethods.WS_EX_NOACTIVATE
            | NativeMethods.WS_EX_TRANSPARENT
            | NativeMethods.WS_EX_TOOLWINDOW
            | NativeMethods.WS_EX_LAYERED;

        _hwnd = NativeMethods.CreateWindowExW(
            exStyle,
            WindowClassName,
            string.Empty,
            NativeMethods.WS_POPUP,
            0,
            0,
            290,
            44,
            0,
            0,
            _hInstance,
            0);

        if (_hwnd == 0)
            return;

        uint resolvedDpi = monitorContext is { Dpi: > 0 } ctx ? ctx.Dpi : NativeMethods.GetDpiForWindow(_hwnd);
        _dpiScale = resolvedDpi > 0 ? resolvedDpi / 96.0 : 1.0;

        _height = Scale(44);
        int maxPillWidth96 = kind == OverlayPillKind.SessionSaved ? 430 : 370;
        _width = MeasurePillWidth(_hwnd, _subtitleText, maxPillWidth96);

        var workArea = monitorContext?.WorkArea ?? GetPrimaryWorkArea();
        int margin = Scale(20);
        var (x, y) = OverlayPositionCalculator.Compute(
            workArea.Left,
            workArea.Top,
            workArea.Right,
            workArea.Bottom,
            _width,
            _height,
            margin,
            corner);

        int cornerDiameter = Scale(14);
        nint region = NativeMethods.CreateRoundRectRgn(0, 0, _width + 1, _height + 1, cornerDiameter, cornerDiameter);
        if (region != 0)
        {
            if (NativeMethods.SetWindowRgn(_hwnd, region, false) == 0)
                NativeMethods.DeleteObject(region);
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            x,
            y,
            _width,
            _height,
            NativeMethods.SWP_NOACTIVATE);

        _currentAlpha = InitialAlpha;
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, InitialAlpha, NativeMethods.LWA_ALPHA);
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        NativeMethods.InvalidateRect(_hwnd, 0, false);

        if (NativeMethods.SetTimer(_hwnd, TIMER_ID_HOLD, HoldDurationMs, 0) != 0)
            _holdTimerActive = true;
    }

    public void HideImmediate()
    {
        if (_hwnd == 0)
            return;

        KillTimers(_hwnd);
        nint hwndToClose = _hwnd;
        _hwnd = 0;
        NativeMethods.DestroyWindow(hwndToClose);
    }

    private static OverlayMonitorContext? TryResolveMonitorForHwnd(nint hwnd)
    {
        nint hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMonitor == 0)
            return null;

        NativeMethods.MONITORINFO info = default;
        info.cbSize = (uint)sizeof(NativeMethods.MONITORINFO);
        if (!NativeMethods.GetMonitorInfoW(hMonitor, ref info))
            return null;

        if (info.rcWork.Right <= info.rcWork.Left || info.rcWork.Bottom <= info.rcWork.Top)
            return null;

        uint dpi = NativeMethods.GetDpiForWindow(hwnd);
        if (dpi == 0)
            dpi = 96;

        return new OverlayMonitorContext(info.rcWork, dpi);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumPidWindowCallback(nint hwnd, nint lParam)
    {
        try
        {
            if (GCHandle.FromIntPtr(lParam).Target is not PidWindowSearchContext context)
                return 0;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint windowPid);
            if (windowPid != context.TargetPid)
                return 1;

            if (!NativeMethods.IsWindowVisible(hwnd))
                return 1;

            if (NativeMethods.GetWindowTextLengthW(hwnd) > 0)
            {
                context.TitledHwnd = hwnd;
                return 0;
            }

            if (context.FallbackHwnd == 0)
                context.FallbackHwnd = hwnd;
        }
        catch
        {
        }

        return 1;
    }

    private bool EnsureClassRegistered()
    {
        if (_classRegistered)
            return true;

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
                return false;

            _classRegistered = true;
            return true;
        }
    }

    private int MeasurePillWidth(nint hwnd, string text, int maxWidth96)
    {
        int minWidth = Scale(260);
        int maxWidth = Scale(maxWidth96);
        int defaultWidth = Scale(300);

        nint hdc = NativeMethods.GetDC(hwnd);
        if (hdc == 0)
            return defaultWidth;

        nint font = 0;
        nint oldFont = 0;
        try
        {
            font = CreateUiFont(13, NativeMethods.FW_SEMIBOLD);
            if (font != 0)
                oldFont = NativeMethods.SelectObject(hdc, font);

            if (NativeMethods.GetTextExtentPoint32W(hdc, text, text.Length, out var size))
            {
                int desired = Scale(46) + size.cx + Scale(18);
                return Math.Clamp(desired, minWidth, maxWidth);
            }

            return defaultWidth;
        }
        finally
        {
            if (oldFont != 0)
                NativeMethods.SelectObject(hdc, oldFont);
            if (font != 0)
                NativeMethods.DeleteObject(font);
            NativeMethods.ReleaseDC(hwnd, hdc);
        }
    }

    private static NativeMethods.RECT GetPrimaryWorkArea()
    {
        NativeMethods.RECT rect = default;
        if (NativeMethods.SystemParametersInfoW(NativeMethods.SPI_GETWORKAREA, 0, ref rect, 0) &&
            rect.Right > rect.Left &&
            rect.Bottom > rect.Top)
        {
            return rect;
        }

        return new NativeMethods.RECT
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(800, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN)),
            Bottom = Math.Max(600, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN))
        };
    }

    private int Scale(int px96) => Math.Max(1, (int)Math.Round(px96 * _dpiScale));

    private nint CreateUiFont(int pixelHeight96, int weight) =>
        NativeMethods.CreateFontW(
            -Scale(pixelHeight96),
            0,
            0,
            0,
            weight,
            0,
            0,
            0,
            NativeMethods.DEFAULT_CHARSET,
            NativeMethods.OUT_DEFAULT_PRECIS,
            NativeMethods.CLIP_DEFAULT_PRECIS,
            NativeMethods.CLEARTYPE_QUALITY,
            NativeMethods.DEFAULT_PITCH | NativeMethods.FF_SWISS,
            "Segoe UI");

    private void KillTimers(nint hwnd)
    {
        if (hwnd == 0)
            return;

        if (_holdTimerActive)
        {
            NativeMethods.KillTimer(hwnd, TIMER_ID_HOLD);
            _holdTimerActive = false;
        }

        if (_fadeTimerActive)
        {
            NativeMethods.KillTimer(hwnd, TIMER_ID_FADE);
            _fadeTimerActive = false;
        }
    }

    private void Paint(nint hwnd)
    {
        nint hdc = NativeMethods.BeginPaint(hwnd, out var ps);
        if (hdc == 0)
            return;

        nint bgBrush = 0;
        nint borderPen = 0;
        nint dotBrush = 0;
        nint dotPen = 0;
        nint headerFont = 0;
        nint titleFont = 0;
        nint oldBrush = 0;
        nint oldPen = 0;
        nint oldFont = 0;

        try
        {
            bgBrush = NativeMethods.CreateSolidBrush(ColorBackground);
            borderPen = NativeMethods.CreatePen(NativeMethods.PS_SOLID, Math.Max(1, Scale(1)), ColorBorder);
            oldBrush = NativeMethods.SelectObject(hdc, bgBrush);
            oldPen = NativeMethods.SelectObject(hdc, borderPen);

            int cornerDiameter = Scale(14);
            NativeMethods.RoundRect(hdc, 0, 0, _width, _height, cornerDiameter, cornerDiameter);

            dotBrush = NativeMethods.CreateSolidBrush(_dotColor);
            dotPen = NativeMethods.CreatePen(NativeMethods.PS_SOLID, 1, _dotColor);
            NativeMethods.SelectObject(hdc, dotBrush);
            NativeMethods.SelectObject(hdc, dotPen);

            int dotSize = Scale(8);
            int dotLeft = Scale(15);
            int dotTop = (_height - dotSize) / 2;
            NativeMethods.Ellipse(hdc, dotLeft, dotTop, dotLeft + dotSize, dotTop + dotSize);

            NativeMethods.SetBkMode(hdc, NativeMethods.TRANSPARENT);

            int textLeft = Scale(34);
            int textRight = Math.Max(textLeft + 10, _width - Scale(14));

            headerFont = CreateUiFont(9, NativeMethods.FW_BOLD);
            oldFont = NativeMethods.SelectObject(hdc, headerFont);
            NativeMethods.SetTextColor(hdc, ColorMutedLabel);

            var headerRect = new NativeMethods.RECT
            {
                Left = textLeft,
                Top = Scale(6),
                Right = textRight,
                Bottom = Scale(18)
            };
            NativeMethods.DrawTextW(
                hdc,
                _headerText,
                _headerText.Length,
                ref headerRect,
                NativeMethods.DT_LEFT | NativeMethods.DT_VCENTER | NativeMethods.DT_SINGLELINE | NativeMethods.DT_NOPREFIX);

            titleFont = CreateUiFont(13, NativeMethods.FW_SEMIBOLD);
            NativeMethods.SelectObject(hdc, titleFont);
            NativeMethods.SetTextColor(hdc, ColorPrimaryText);

            var titleRect = new NativeMethods.RECT
            {
                Left = textLeft,
                Top = Scale(19),
                Right = textRight,
                Bottom = _height - Scale(5)
            };
            NativeMethods.DrawTextW(
                hdc,
                _subtitleText,
                _subtitleText.Length,
                ref titleRect,
                NativeMethods.DT_LEFT | NativeMethods.DT_VCENTER | NativeMethods.DT_SINGLELINE | NativeMethods.DT_NOPREFIX | NativeMethods.DT_END_ELLIPSIS);
        }
        finally
        {
            if (oldFont != 0)
                NativeMethods.SelectObject(hdc, oldFont);
            if (oldBrush != 0)
                NativeMethods.SelectObject(hdc, oldBrush);
            if (oldPen != 0)
                NativeMethods.SelectObject(hdc, oldPen);

            if (titleFont != 0)
                NativeMethods.DeleteObject(titleFont);
            if (headerFont != 0)
                NativeMethods.DeleteObject(headerFont);
            if (dotPen != 0)
                NativeMethods.DeleteObject(dotPen);
            if (dotBrush != 0)
                NativeMethods.DeleteObject(dotBrush);
            if (borderPen != 0)
                NativeMethods.DeleteObject(borderPen);
            if (bgBrush != 0)
                NativeMethods.DeleteObject(bgBrush);

            NativeMethods.EndPaint(hwnd, in ps);
        }
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_ERASEBKGND:
                return 1;
            case NativeMethods.WM_PAINT:
                Paint(hwnd);
                return 0;
            case NativeMethods.WM_TIMER:
            {
                if (wParam == TIMER_ID_HOLD)
                {
                    if (_holdTimerActive)
                    {
                        NativeMethods.KillTimer(hwnd, TIMER_ID_HOLD);
                        _holdTimerActive = false;
                    }

                    if (NativeMethods.SetTimer(hwnd, TIMER_ID_FADE, FadeTickMs, 0) != 0)
                    {
                        _fadeTimerActive = true;
                    }
                    else
                    {
                        NativeMethods.DestroyWindow(hwnd);
                    }

                    return 0;
                }

                if (wParam == TIMER_ID_FADE)
                {
                    _currentAlpha -= FadeStepAlpha;
                    if (_currentAlpha <= 0)
                    {
                        KillTimers(hwnd);
                        NativeMethods.DestroyWindow(hwnd);
                    }
                    else
                    {
                        NativeMethods.SetLayeredWindowAttributes(hwnd, 0, (byte)_currentAlpha, NativeMethods.LWA_ALPHA);
                    }

                    return 0;
                }

                break;
            }
            case NativeMethods.WM_DESTROY:
                KillTimers(hwnd);
                if (_hwnd == hwnd)
                    _hwnd = 0;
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
            host._logError("OverlayWndProc", ex);
            return 0;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        HideImmediate();

        if (_classRegistered)
        {
            NativeMethods.UnregisterClassW(WindowClassName, _hInstance);
            _classRegistered = false;
        }

        if (ReferenceEquals(_activeInstance, this))
            _activeInstance = null;
    }

    private sealed class PidWindowSearchContext(uint targetPid)
    {
        public uint TargetPid { get; } = targetPid;
        public nint TitledHwnd { get; set; }
        public nint FallbackHwnd { get; set; }
    }
}

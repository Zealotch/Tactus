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
    private const nuint TIMER_ID_FADE_IN = 9;
    private const nuint TIMER_ID_HOLD = 10;
    private const nuint TIMER_ID_FADE_OUT = 11;

    private const uint FadeInTickMs = 20;
    private const int FadeInStepAlpha = 43;
    private const uint FadeOutTickMs = 20;
    private const int FadeOutStepAlpha = 24;
    private const byte PeakAlpha = 255;

    private const uint ColorBackground = 0x00121313;
    private const uint ColorBorder = 0x00303434;
    private const uint ColorAmber = 0x003E9FE0;
    private const uint ColorSavedAccent = 0x00B0C94E;
    private const uint ColorMutedLabel = 0x00848A8A;
    private const uint ColorPrimaryText = 0x00EFF3F3;

    private static TrackingOverlayHost? _activeInstance;

    private readonly Action<string, Exception?> _logError;
    private readonly nint _hInstance;

    private bool _classRegistered;
    private nint _hwnd;
    private string _headerText = "TACTUS";
    private string _subtitleText = string.Empty;
    private uint _accentColor = ColorAmber;
    private int _width;
    private int _height;
    private double _dpiScale = 1.0;
    private uint _holdDurationMs = OverlayCornerHelper.DefaultDurationSeconds * 1000u;
    private int _currentAlpha;
    private bool _fadeInTimerActive;
    private bool _holdTimerActive;
    private bool _fadeOutTimerActive;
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

    public void ShowStart(
        string gameDisplayName,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        var text = OverlayTextFormatter.FormatStartText(gameDisplayName);
        ShowCore(OverlayPillKind.Start, "TACTUS", text, corner, monitorContext, durationSeconds);
    }

    public void ShowSessionSaved(
        string gameDisplayName,
        long sessionSeconds,
        long totalGameSeconds,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        var text = OverlayTextFormatter.FormatEndText(gameDisplayName, sessionSeconds, totalGameSeconds);
        ShowCore(OverlayPillKind.SessionSaved, "SESSION SAVED", text, corner, monitorContext, durationSeconds);
    }

    public void ShowPreview(
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        var text = OverlayTextFormatter.FormatPreviewText(corner);
        ShowCore(OverlayPillKind.Start, "TACTUS", text, corner, monitorContext, durationSeconds);
    }

    private void ShowCore(
        OverlayPillKind kind,
        string headerLabel,
        string subtitleText,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds)
    {
        if (_disposed)
            return;

        if (!_classRegistered && !EnsureClassRegistered())
            return;

        HideImmediate();

        _headerText = headerLabel;
        _subtitleText = subtitleText;
        _accentColor = kind == OverlayPillKind.SessionSaved ? ColorSavedAccent : ColorAmber;
        _holdDurationMs = (uint)OverlayCornerHelper.NormalizeDurationSeconds(durationSeconds) * 1000u;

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
            260,
            48,
            0,
            0,
            _hInstance,
            0);

        if (_hwnd == 0)
            return;

        uint resolvedDpi = monitorContext is { Dpi: > 0 } ctx
            ? ctx.Dpi
            : ResolveEffectiveDpiForHwnd(_hwnd);
        _dpiScale = resolvedDpi > 0 ? resolvedDpi / 96.0 : 1.0;

        _height = Scale(48);
        int maxPillWidth96 = kind == OverlayPillKind.SessionSaved ? 430 : 370;
        _width = MeasurePillWidth(_hwnd, _headerText, _subtitleText, maxPillWidth96);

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

        int cornerDiameter = Scale(6);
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

        _currentAlpha = 0;
        NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, 0, NativeMethods.LWA_ALPHA);
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
        NativeMethods.InvalidateRect(_hwnd, 0, false);

        if (NativeMethods.SetTimer(_hwnd, TIMER_ID_FADE_IN, FadeInTickMs, 0) != 0)
        {
            _fadeInTimerActive = true;
        }
        else
        {
            _currentAlpha = PeakAlpha;
            NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, PeakAlpha, NativeMethods.LWA_ALPHA);
            if (NativeMethods.SetTimer(_hwnd, TIMER_ID_HOLD, _holdDurationMs, 0) != 0)
                _holdTimerActive = true;
        }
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

    private static uint ResolveEffectiveDpiForMonitor(nint hMonitor, nint fallbackHwnd)
    {
        if (hMonitor != 0)
        {
            try
            {
                if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                    return dpiX;
            }
            catch
            {
            }
        }

        if (fallbackHwnd != 0)
        {
            uint winDpi = NativeMethods.GetDpiForWindow(fallbackHwnd);
            if (winDpi > 0)
                return winDpi;
        }

        return 96;
    }

    private static uint ResolveEffectiveDpiForHwnd(nint hwnd)
    {
        nint hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return ResolveEffectiveDpiForMonitor(hMonitor, hwnd);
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

        uint dpi = ResolveEffectiveDpiForMonitor(hMonitor, hwnd);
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

    private int MeasurePillWidth(nint hwnd, string eyebrowText, string headlineText, int maxWidth96)
    {
        int minWidth = Scale(215);
        int maxWidth = Scale(maxWidth96);
        int leftOffset = Scale(24);
        int rightPadding = Scale(18);
        int defaultWidth = Scale(280);

        nint hdc = NativeMethods.GetDC(hwnd);
        if (hdc == 0)
            return defaultWidth;

        nint eyebrowFont = 0;
        nint headlineFont = 0;
        nint oldFont = 0;
        try
        {
            eyebrowFont = CreateUiFont(10, NativeMethods.FW_BOLD);
            headlineFont = CreateUiFont(14, NativeMethods.FW_MEDIUM);

            int eyebrowWidth = 0;
            if (eyebrowFont != 0)
            {
                oldFont = NativeMethods.SelectObject(hdc, eyebrowFont);
                NativeMethods.RECT rcHeader = default;
                NativeMethods.DrawTextW(
                    hdc,
                    eyebrowText,
                    eyebrowText.Length,
                    ref rcHeader,
                    NativeMethods.DT_CALCRECT | NativeMethods.DT_SINGLELINE | NativeMethods.DT_NOPREFIX);
                eyebrowWidth = rcHeader.Right - rcHeader.Left;
            }

            int headlineWidth = 0;
            if (headlineFont != 0)
            {
                nint prev = NativeMethods.SelectObject(hdc, headlineFont);
                if (oldFont == 0)
                    oldFont = prev;
                NativeMethods.RECT rcHeadline = default;
                NativeMethods.DrawTextW(
                    hdc,
                    headlineText,
                    headlineText.Length,
                    ref rcHeadline,
                    NativeMethods.DT_CALCRECT | NativeMethods.DT_SINGLELINE | NativeMethods.DT_NOPREFIX);
                headlineWidth = rcHeadline.Right - rcHeadline.Left;
            }

            int maxTextWidth = Math.Max(eyebrowWidth, headlineWidth);
            return OverlayPositionCalculator.ComputeDynamicWidth(
                maxTextWidth,
                leftOffset,
                rightPadding,
                minWidth,
                maxWidth);
        }
        finally
        {
            if (oldFont != 0)
                NativeMethods.SelectObject(hdc, oldFont);
            if (headlineFont != 0)
                NativeMethods.DeleteObject(headlineFont);
            if (eyebrowFont != 0)
                NativeMethods.DeleteObject(eyebrowFont);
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
            NativeMethods.DEFAULT_PITCH,
            "Segoe UI");

    private void KillTimers(nint hwnd)
    {
        if (hwnd == 0)
            return;

        if (_fadeInTimerActive)
        {
            NativeMethods.KillTimer(hwnd, TIMER_ID_FADE_IN);
            _fadeInTimerActive = false;
        }

        if (_holdTimerActive)
        {
            NativeMethods.KillTimer(hwnd, TIMER_ID_HOLD);
            _holdTimerActive = false;
        }

        if (_fadeOutTimerActive)
        {
            NativeMethods.KillTimer(hwnd, TIMER_ID_FADE_OUT);
            _fadeOutTimerActive = false;
        }
    }

    private void Paint(nint hwnd)
    {
        nint hdc = NativeMethods.BeginPaint(hwnd, out var ps);
        if (hdc == 0)
            return;

        nint bgBrush = 0;
        nint borderPen = 0;
        nint accentBrush = 0;
        nint headerFont = 0;
        nint titleFont = 0;
        nint oldBrush = 0;
        nint oldPen = 0;
        nint oldFont = 0;

        try
        {
            bgBrush = NativeMethods.CreateSolidBrush(ColorBackground);
            borderPen = NativeMethods.CreatePen(NativeMethods.PS_SOLID, 1, ColorBorder);
            oldBrush = NativeMethods.SelectObject(hdc, bgBrush);
            oldPen = NativeMethods.SelectObject(hdc, borderPen);

            int cornerDiameter = Scale(6);
            NativeMethods.RoundRect(hdc, 0, 0, _width, _height, cornerDiameter, cornerDiameter);

            accentBrush = NativeMethods.CreateSolidBrush(_accentColor);
            var barLeft = Scale(12);
            var barWidth = Scale(3);
            var barTop = Scale(10);
            var barBottom = Math.Max(barTop + 4, _height - Scale(10));
            var barRect = new NativeMethods.RECT
            {
                Left = barLeft,
                Top = barTop,
                Right = barLeft + barWidth,
                Bottom = barBottom
            };
            NativeMethods.FillRect(hdc, in barRect, accentBrush);

            NativeMethods.SetBkMode(hdc, NativeMethods.TRANSPARENT);

            int textLeft = Scale(24);
            int textRight = Math.Max(textLeft + 16, _width - Scale(18));

            headerFont = CreateUiFont(10, NativeMethods.FW_BOLD);
            oldFont = NativeMethods.SelectObject(hdc, headerFont);
            NativeMethods.SetTextColor(hdc, ColorMutedLabel);

            int topPad = Scale(9);
            int eyebrowBottom = topPad + Scale(12);
            var headerRect = new NativeMethods.RECT
            {
                Left = textLeft,
                Top = topPad,
                Right = textRight,
                Bottom = eyebrowBottom
            };
            NativeMethods.DrawTextW(
                hdc,
                _headerText,
                _headerText.Length,
                ref headerRect,
                NativeMethods.DT_LEFT | NativeMethods.DT_VCENTER | NativeMethods.DT_SINGLELINE | NativeMethods.DT_NOPREFIX);

            titleFont = CreateUiFont(14, NativeMethods.FW_MEDIUM);
            NativeMethods.SelectObject(hdc, titleFont);
            NativeMethods.SetTextColor(hdc, ColorPrimaryText);

            int headlineTop = eyebrowBottom + Scale(2);
            int headlineBottom = Math.Max(headlineTop + Scale(16), _height - Scale(8));
            var titleRect = new NativeMethods.RECT
            {
                Left = textLeft,
                Top = headlineTop,
                Right = textRight,
                Bottom = headlineBottom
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
            if (accentBrush != 0)
                NativeMethods.DeleteObject(accentBrush);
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
                if (wParam == TIMER_ID_FADE_IN)
                {
                    _currentAlpha = Math.Min((int)PeakAlpha, _currentAlpha + FadeInStepAlpha);
                    NativeMethods.SetLayeredWindowAttributes(hwnd, 0, (byte)_currentAlpha, NativeMethods.LWA_ALPHA);

                    if (_currentAlpha >= PeakAlpha)
                    {
                        if (_fadeInTimerActive)
                        {
                            NativeMethods.KillTimer(hwnd, TIMER_ID_FADE_IN);
                            _fadeInTimerActive = false;
                        }

                        if (NativeMethods.SetTimer(hwnd, TIMER_ID_HOLD, _holdDurationMs, 0) != 0)
                            _holdTimerActive = true;
                        else
                            NativeMethods.DestroyWindow(hwnd);
                    }

                    return 0;
                }

                if (wParam == TIMER_ID_HOLD)
                {
                    if (_holdTimerActive)
                    {
                        NativeMethods.KillTimer(hwnd, TIMER_ID_HOLD);
                        _holdTimerActive = false;
                    }

                    if (NativeMethods.SetTimer(hwnd, TIMER_ID_FADE_OUT, FadeOutTickMs, 0) != 0)
                        _fadeOutTimerActive = true;
                    else
                        NativeMethods.DestroyWindow(hwnd);

                    return 0;
                }

                if (wParam == TIMER_ID_FADE_OUT)
                {
                    _currentAlpha -= FadeOutStepAlpha;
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

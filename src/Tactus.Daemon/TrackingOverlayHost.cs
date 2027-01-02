using System.Globalization;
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
    private const nuint TIMER_ID_HOLD_TICK = 10;
    private const nuint TIMER_ID_FADE_OUT = 11;

    private const uint FadeInTickMs = 16;
    private const int FadeInStepAlpha = 45;
    private const uint HoldProgressTickMs = 33;
    private const uint FadeOutTickMs = 16;
    private const int FadeOutStepAlpha = 26;
    private const byte PeakAlpha = 255;

    // GDI+ ARGB colors (0xAARRGGBB) — Matte Chronograph palette
    private const uint ArgbPillBg = 0xFF141418;
    private const uint ArgbPillBorder = 0xFF2A2A32;
    private const uint ArgbPillTopHighlight = 0x16FFFFFF;
    private const uint ArgbIconFrameBg = 0xFF0E0E11;
    private const uint ArgbIconFrameBorder = 0xFF2A2A32;
    private const uint ArgbDivider = 0xFF2A2A32;
    private const uint ArgbTitleText = 0xFFF5F5F7;
    private const uint ArgbSageGreen = 0xFF4FA389;
    private const uint ArgbAmberGold = 0xFFE5A93C;
    private const uint ArgbMutedZinc = 0xFF9696A2;
    private const uint ArgbTotalBright = 0xFFE8E8EF;
    private const uint ArgbShotPillBg = 0xFF1D1D24;
    private const uint ArgbShotPillBorder = 0xFF343440;
    private const uint ArgbShotText = 0xFFE8E8F0;
    private const uint ArgbProgressTrack = 0x1EFFFFFF;

    // GDI+ constants
    private const int SmoothingModeAntiAlias = 4;
    private const int TextRenderingHintAntiAliasGridFit = 3;
    private const int InterpolationModeHighQualityBicubic = 7;
    private const int PixelOffsetModeHalf = 4;
    private const int PixelFormat32bppPARGB = 0x000E200B;
    private const long MaxIconFileBytes = 8 * 1024 * 1024;
    private const int UnitPixel = 2;
    private const int FontStyleRegular = 0;
    private const int FontStyleBold = 1;
    private const int StringFormatFlagsNoWrap = 0x1000;
    private const int StringFormatFlagsMeasureTrailingSpaces = 0x0800;
    private const int StringTrimmingEllipsisCharacter = 3;
    private const int StringAlignmentNear = 0;
    private const int StringAlignmentCenter = 1;
    private const int StringAlignmentFar = 2;
    private const int CombineModeReplace = 0;

    private static TrackingOverlayHost? _activeInstance;

    private readonly Action<string, Exception?> _logError;
    private readonly nint _hInstance;
    private nuint _gdiplusToken;
    private nint _cachedLeftEllipsisFormat;
    private nint _cachedLeftPlainFormat;

    private bool _classRegistered;
    private nint _hwnd;
    private OverlayPillKind _kind = OverlayPillKind.Start;
    private string _titleText = string.Empty;
    private string _sublineText = string.Empty;
    private string _rightTotalText = string.Empty;
    private int _screenshotCount;
    private nint _iconImage;

    private int _windowX;
    private int _windowY;
    private int _width;
    private int _height;
    private double _dpiScale = 1.0;
    private uint _holdDurationMs = OverlayCornerHelper.DefaultDurationSeconds * 1000u;
    private long _holdStartTickMs;
    private float _progressRemaining = 1.0f;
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

        try
        {
            var input = new NativeMethods.GdiplusStartupInput { GdiplusVersion = 1 };
            if (NativeMethods.GdiplusStartup(out var token, in input, 0) == 0)
            {
                _gdiplusToken = token;
                _cachedLeftEllipsisFormat = CreateTypographicFormat(StringAlignmentNear, ellipsis: true);
                _cachedLeftPlainFormat = CreateTypographicFormat(StringAlignmentNear, ellipsis: false);
            }
        }
        catch (Exception ex)
        {
            _logError("GdiplusStartup", ex);
        }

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
        long baselineTotalSeconds,
        string? iconFilePath,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        var title = string.IsNullOrWhiteSpace(gameDisplayName) ? "Game" : gameDisplayName.Trim();
        var baselineText = FormatPillPlaytime(baselineTotalSeconds);
        ShowCore(
            OverlayPillKind.Start,
            title,
            "TRACKING",
            baselineText,
            screenshotCount: 0,
            iconFilePath,
            corner,
            monitorContext,
            durationSeconds);
    }

    public void ShowSessionSaved(
        string gameDisplayName,
        long sessionSeconds,
        long totalGameSeconds,
        int screenshotCount,
        string? iconFilePath,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        var title = string.IsNullOrWhiteSpace(gameDisplayName) ? "Game" : gameDisplayName.Trim();
        var deltaText = $"+{OverlayTextFormatter.FormatDurationCompact(sessionSeconds)}";
        var totalText = FormatPillPlaytime(totalGameSeconds);
        ShowCore(
            OverlayPillKind.SessionSaved,
            title,
            deltaText,
            totalText,
            Math.Max(0, screenshotCount),
            iconFilePath,
            corner,
            monitorContext,
            durationSeconds);
    }

    public void ShowPreviewStart(
        string? iconFilePath,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        ShowStart(
            "Stellar Blade",
            baselineTotalSeconds: (37L * 3600L) + (25L * 60L),
            iconFilePath,
            corner,
            monitorContext,
            durationSeconds);
    }

    public void ShowPreviewEnd(
        string? iconFilePath,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds = OverlayCornerHelper.DefaultDurationSeconds)
    {
        ShowSessionSaved(
            "Stellar Blade",
            sessionSeconds: (1L * 3600L) + (51L * 60L),
            totalGameSeconds: (39L * 3600L) + (16L * 60L),
            screenshotCount: 12,
            iconFilePath,
            corner,
            monitorContext,
            durationSeconds);
    }

    private static string FormatPillPlaytime(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        return OverlayTextFormatter.FormatDurationCompact(totalSeconds);
    }

    private void ShowCore(
        OverlayPillKind kind,
        string titleText,
        string sublineText,
        string rightTotalText,
        int screenshotCount,
        string? iconFilePath,
        OverlayCorner corner,
        OverlayMonitorContext? monitorContext,
        int durationSeconds)
    {
        if (_disposed || _gdiplusToken == 0)
            return;

        if (!_classRegistered && !EnsureClassRegistered())
            return;

        HideImmediate();

        _kind = kind;
        _titleText = titleText;
        _sublineText = sublineText;
        _rightTotalText = rightTotalText;
        _screenshotCount = screenshotCount;
        _holdDurationMs = (uint)OverlayCornerHelper.NormalizeDurationSeconds(durationSeconds) * 1000u;
        _progressRemaining = 1.0f;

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
            320,
            52,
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

        LoadIconImage(iconFilePath, Scale(28));

        _height = Scale(52);
        _width = MeasurePillWidth();

        var workArea = monitorContext?.WorkArea ?? GetPrimaryWorkArea();
        int margin = Scale(20);
        (_windowX, _windowY) = OverlayPositionCalculator.Compute(
            workArea.Left,
            workArea.Top,
            workArea.Right,
            workArea.Bottom,
            _width,
            _height,
            margin,
            corner);

        _currentAlpha = 0;
        RenderAndPresentLayered((byte)_currentAlpha);

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            _windowX,
            _windowY,
            _width,
            _height,
            NativeMethods.SWP_NOACTIVATE);
        NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);

        if (NativeMethods.SetTimer(_hwnd, TIMER_ID_FADE_IN, FadeInTickMs, 0) != 0)
        {
            _fadeInTimerActive = true;
        }
        else
        {
            _currentAlpha = PeakAlpha;
            RenderAndPresentLayered(PeakAlpha);
            StartHoldTimer(_hwnd);
        }
    }

    private void StartHoldTimer(nint hwnd)
    {
        _holdStartTickMs = Environment.TickCount64;
        _progressRemaining = 1.0f;
        if (NativeMethods.SetTimer(hwnd, TIMER_ID_HOLD_TICK, HoldProgressTickMs, 0) != 0)
            _holdTimerActive = true;
        else
            NativeMethods.DestroyWindow(hwnd);
    }

    private void LoadIconImage(string? iconFilePath, int targetPixelSize)
    {
        DisposeIconImage();
        if (string.IsNullOrWhiteSpace(iconFilePath))
            return;

        byte[] bytes;
        try
        {
            var info = new FileInfo(iconFilePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxIconFileBytes)
                return;

            bytes = File.ReadAllBytes(iconFilePath);
            if (bytes.Length == 0 || bytes.Length > MaxIconFileBytes)
                return;
        }
        catch
        {
            return;
        }

        nint iStream = 0;
        nint sourceImg = 0;
        nint scaledBmp = 0;
        nint bmpGraphics = 0;

        try
        {
            fixed (byte* pBytes = bytes)
            {
                iStream = NativeMethods.SHCreateMemStream(pBytes, (uint)bytes.Length);
            }

            if (iStream == 0)
                return;

            if (NativeMethods.GdipLoadImageFromStream(iStream, out sourceImg) != 0 || sourceImg == 0)
                return;

            int dim = Math.Clamp(targetPixelSize, 16, 128);
            if (NativeMethods.GdipCreateBitmapFromScan0(dim, dim, 0, PixelFormat32bppPARGB, 0, out scaledBmp) != 0 || scaledBmp == 0)
                return;

            if (NativeMethods.GdipGetImageGraphicsContext(scaledBmp, out bmpGraphics) != 0 || bmpGraphics == 0)
                return;

            NativeMethods.GdipSetSmoothingMode(bmpGraphics, SmoothingModeAntiAlias);
            NativeMethods.GdipSetInterpolationMode(bmpGraphics, InterpolationModeHighQualityBicubic);
            NativeMethods.GdipSetPixelOffsetMode(bmpGraphics, PixelOffsetModeHalf);
            NativeMethods.GdipGraphicsClear(bmpGraphics, 0x00000000);

            if (NativeMethods.GdipDrawImageRect(bmpGraphics, sourceImg, 0f, 0f, dim, dim) == 0)
            {
                _iconImage = scaledBmp;
                scaledBmp = 0;
            }
        }
        catch
        {
            _iconImage = 0;
        }
        finally
        {
            DeleteIfNonZero(bmpGraphics, NativeMethods.GdipDeleteGraphics);
            DeleteIfNonZero(scaledBmp, NativeMethods.GdipDisposeImage);
            DeleteIfNonZero(sourceImg, NativeMethods.GdipDisposeImage);
            if (iStream != 0)
                Marshal.Release(iStream);
        }
    }

    private void DisposeIconImage()
    {
        if (_iconImage != 0)
        {
            NativeMethods.GdipDisposeImage(_iconImage);
            _iconImage = 0;
        }
    }

    public void HideImmediate()
    {
        if (_hwnd == 0)
        {
            DisposeIconImage();
            return;
        }

        KillTimers(_hwnd);
        nint hwndToClose = _hwnd;
        _hwnd = 0;
        NativeMethods.DestroyWindow(hwndToClose);
        DisposeIconImage();
    }

    private readonly record struct PillLayoutMetrics(
        float PadLeft,
        float IconSize,
        float GapIconCenter,
        float CenterX,
        float CenterWidth,
        float GapCenterDivider,
        float DividerX,
        float GapDividerRight,
        float RightX,
        float TotalTextWidth,
        float ShotGap,
        float ShotPillWidth,
        float ShotPillPadX,
        float ShotCamWidth,
        float ShotCamGap,
        float PadRight,
        int TotalPillWidth);

    private PillLayoutMetrics ComputeLayoutMetrics(
        nint g,
        nint titleFont,
        nint subFont,
        nint totalFont,
        nint shotFont,
        nint measureFormat,
        int? constrainedWidth = null)
    {
        float padLeft = ScaleF(12f);
        float iconSize = ScaleF(28f);
        float gapIconCenter = ScaleF(10f);
        float gapCenterDivider = ScaleF(14f);
        float dividerWidth = MathF.Max(1f, MathF.Round(ScaleF(1f)));
        float gapDividerRight = ScaleF(12f);
        float padRight = ScaleF(14f);

        float titleW = MathF.Ceiling(MeasureTextWidth(g, _titleText, titleFont, measureFormat));
        float glyphW = _kind == OverlayPillKind.SessionSaved ? ScaleF(8f) : ScaleF(5f);
        float glyphGap = ScaleF(5f);
        float subTextW = MathF.Ceiling(MeasureTextWidth(g, _sublineText, subFont, measureFormat));
        float naturalCenterW = MathF.Max(titleW, glyphW + glyphGap + subTextW);

        float totalTextW = MathF.Ceiling(MeasureTextWidth(g, _rightTotalText, totalFont, measureFormat));
        float shotGap = 0f;
        float shotPillW = 0f;
        float shotPadX = ScaleF(7f);
        float shotCamW = ScaleF(10f);
        float shotCamGap = ScaleF(5f);

        if (_kind == OverlayPillKind.SessionSaved && _screenshotCount > 0)
        {
            var shotText = _screenshotCount.ToString(CultureInfo.InvariantCulture);
            float shotTextW = MathF.Ceiling(MeasureTextWidth(g, shotText, shotFont, measureFormat));
            shotGap = ScaleF(9f);
            shotPillW = MathF.Ceiling((shotPadX * 2f) + shotCamW + shotCamGap + shotTextW);
        }

        float fixedOverhead = padLeft + iconSize + gapIconCenter + gapCenterDivider + dividerWidth + gapDividerRight + totalTextW + shotGap + shotPillW + padRight;
        int maxPillW = Scale(460);
        float maxCenterW = MathF.Max(ScaleF(64f), maxPillW - fixedOverhead);
        float centerW = MathF.Min(naturalCenterW, maxCenterW);

        int totalPillW = constrainedWidth ?? Math.Min(maxPillW, (int)MathF.Ceiling(fixedOverhead + centerW));
        if (constrainedWidth.HasValue)
        {
            float availableCenter = constrainedWidth.Value - fixedOverhead;
            centerW = MathF.Max(ScaleF(48f), MathF.Min(naturalCenterW, availableCenter));
        }

        float centerX = MathF.Round(padLeft + iconSize + gapIconCenter);
        float dividerX = MathF.Floor(centerX + centerW + gapCenterDivider) + 0.5f;
        float rightX = MathF.Round(dividerX + (dividerWidth * 0.5f) + gapDividerRight);

        return new PillLayoutMetrics(
            padLeft,
            iconSize,
            gapIconCenter,
            centerX,
            centerW,
            gapCenterDivider,
            dividerX,
            gapDividerRight,
            rightX,
            totalTextW,
            shotGap,
            shotPillW,
            shotPadX,
            shotCamW,
            shotCamGap,
            padRight,
            totalPillW);
    }

    private int MeasurePillWidth()
    {
        nint screenDc = NativeMethods.GetDC(0);
        if (screenDc == 0)
            return Scale(280);

        nint memDc = 0;
        nint graphics = 0;
        nint titleFamily = 0;
        nint monoFamily = 0;
        nint titleFont = 0;
        nint subFont = 0;
        nint totalFont = 0;
        nint shotFont = 0;

        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == 0 || NativeMethods.GdipCreateFromHDC(memDc, out graphics) != 0 || graphics == 0)
                return Scale(280);

            NativeMethods.GdipSetTextRenderingHint(graphics, TextRenderingHintAntiAliasGridFit);

            CreatePillFonts(out titleFamily, out monoFamily, out titleFont, out subFont, out totalFont, out shotFont);

            var metrics = ComputeLayoutMetrics(graphics, titleFont, subFont, totalFont, shotFont, _cachedLeftPlainFormat);
            return metrics.TotalPillWidth;
        }
        finally
        {
            DeleteIfNonZero(shotFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(totalFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(subFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(titleFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(monoFamily, NativeMethods.GdipDeleteFontFamily);
            DeleteIfNonZero(titleFamily, NativeMethods.GdipDeleteFontFamily);
            DeleteIfNonZero(graphics, NativeMethods.GdipDeleteGraphics);
            if (memDc != 0)
                NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(0, screenDc);
        }
    }

    private void CreatePillFonts(
        out nint titleFamily,
        out nint monoFamily,
        out nint titleFont,
        out nint subFont,
        out nint totalFont,
        out nint shotFont)
    {
        bool hasSemibold = NativeMethods.GdipCreateFontFamilyFromName("Segoe UI Semibold", 0, out titleFamily) == 0 && titleFamily != 0;
        if (!hasSemibold)
            titleFamily = CreateFontFamilyOrFallback("Segoe UI");

        monoFamily = CreateFontFamilyOrFallback("Consolas");

        int uiWeightStyle = hasSemibold ? FontStyleRegular : FontStyleBold;
        titleFont = CreateFont(titleFamily, ScaleF(13f), uiWeightStyle);
        subFont = _kind == OverlayPillKind.SessionSaved
            ? CreateFont(monoFamily, ScaleF(11f), FontStyleBold)
            : CreateFont(titleFamily, ScaleF(9.5f), uiWeightStyle);
        totalFont = CreateFont(monoFamily, ScaleF(12f), FontStyleBold);
        shotFont = CreateFont(monoFamily, ScaleF(10f), FontStyleBold);
    }

    private void RenderAndPresentLayered(byte constantAlpha)
    {
        if (_hwnd == 0 || _width <= 0 || _height <= 0 || _gdiplusToken == 0)
            return;

        nint screenDc = NativeMethods.GetDC(0);
        if (screenDc == 0)
            return;

        nint memDc = 0;
        nint hBitmap = 0;
        nint oldBitmap = 0;
        nint graphics = 0;

        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == 0)
                return;

            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(NativeMethods.BITMAPINFOHEADER),
                    biWidth = _width,
                    biHeight = -_height, // top-down 32bpp DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB
                }
            };

            hBitmap = NativeMethods.CreateDIBSection(memDc, in bmi, NativeMethods.DIB_RGB_COLORS, out _, 0, 0);
            if (hBitmap == 0)
                return;

            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);
            if (NativeMethods.GdipCreateFromHDC(memDc, out graphics) != 0 || graphics == 0)
                return;

            NativeMethods.GdipSetSmoothingMode(graphics, SmoothingModeAntiAlias);
            NativeMethods.GdipSetTextRenderingHint(graphics, TextRenderingHintAntiAliasGridFit);
            NativeMethods.GdipSetInterpolationMode(graphics, InterpolationModeHighQualityBicubic);
            NativeMethods.GdipSetPixelOffsetMode(graphics, PixelOffsetModeHalf);
            NativeMethods.GdipGraphicsClear(graphics, 0x00000000);

            DrawPillContents(graphics);

            var ptDst = new NativeMethods.POINT { X = _windowX, Y = _windowY };
            var size = new NativeMethods.SIZE { cx = _width, cy = _height };
            var ptSrc = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = constantAlpha,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };

            NativeMethods.UpdateLayeredWindow(
                _hwnd,
                screenDc,
                ref ptDst,
                ref size,
                memDc,
                ref ptSrc,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA);
        }
        catch (Exception ex)
        {
            _logError("RenderPillLayered", ex);
        }
        finally
        {
            DeleteIfNonZero(graphics, NativeMethods.GdipDeleteGraphics);
            if (oldBitmap != 0 && memDc != 0)
                NativeMethods.SelectObject(memDc, oldBitmap);
            if (hBitmap != 0)
                NativeMethods.DeleteObject(hBitmap);
            if (memDc != 0)
                NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(0, screenDc);
        }
    }

    private void DrawPillContents(nint g)
    {
        float w = _width;
        float h = _height;
        float radius = ScaleF(10f);
        float borderWidth = Math.Max(1f, ScaleF(1f));
        float halfBorder = borderWidth * 0.5f;

        nint pillPath = CreateRoundedRectPath(halfBorder, halfBorder, w - borderWidth, h - borderWidth, radius);
        nint innerClipPath = CreateRoundedRectPath(borderWidth, borderWidth, w - (borderWidth * 2f), h - (borderWidth * 2f), Math.Max(1f, radius - 1f));
        nint bgBrush = 0;
        nint borderPen = 0;
        nint topHighlightPen = 0;
        nint dividerPen = 0;
        nint titleFamily = 0;
        nint monoFamily = 0;
        nint titleFont = 0;
        nint subFont = 0;
        nint totalFont = 0;
        nint shotFont = 0;
        nint titleBrush = 0;
        nint accentBrush = 0;
        nint totalBrush = 0;

        try
        {
            uint accentArgb = _kind == OverlayPillKind.SessionSaved ? ArgbAmberGold : ArgbSageGreen;

            // 1. Pill obsidian background
            if (pillPath != 0 && NativeMethods.GdipCreateSolidFill(ArgbPillBg, out bgBrush) == 0 && bgBrush != 0)
                NativeMethods.GdipFillPath(g, bgBrush, pillPath);

            // 2. Subtle machined top bezel highlight + bottom 1.5px countdown bar (clipped inside pill)
            if (innerClipPath != 0)
            {
                NativeMethods.GdipSetClipPath(g, innerClipPath, CombineModeReplace);
                if (NativeMethods.GdipCreatePen1(ArgbPillTopHighlight, 1f, UnitPixel, out topHighlightPen) == 0 && topHighlightPen != 0)
                    NativeMethods.GdipDrawLine(g, topHighlightPen, radius, borderWidth + 0.5f, w - radius, borderWidth + 0.5f);

                float barH = MathF.Max(1.5f, ScaleF(1.75f));
                float barY = h - borderWidth - barH;
                float clampedProgress = Math.Clamp(_progressRemaining, 0f, 1f);

                if (NativeMethods.GdipCreateSolidFill(ArgbProgressTrack, out var trackBrush) == 0 && trackBrush != 0)
                {
                    NativeMethods.GdipFillRectangle(g, trackBrush, 0f, barY, w, barH + 1f);
                    NativeMethods.GdipDeleteBrush(trackBrush);
                }

                if (clampedProgress > 0.002f &&
                    NativeMethods.GdipCreateSolidFill(accentArgb, out var progBrush) == 0 &&
                    progBrush != 0)
                {
                    float barW = w * clampedProgress;
                    NativeMethods.GdipFillRectangle(g, progBrush, 0f, barY, barW, barH + 1f);
                    NativeMethods.GdipDeleteBrush(progBrush);
                }

                NativeMethods.GdipResetClip(g);
            }

            // 3. Crisp 1px metallic outer border
            if (pillPath != 0 && NativeMethods.GdipCreatePen1(ArgbPillBorder, borderWidth, UnitPixel, out borderPen) == 0 && borderPen != 0)
                NativeMethods.GdipDrawPath(g, borderPen, pillPath);

            // Create fonts & reuse cached typographic string formats (zero per-frame GpStringFormat allocation)
            CreatePillFonts(out titleFamily, out monoFamily, out titleFont, out subFont, out totalFont, out shotFont);
            nint leftEllipsisFmt = _cachedLeftEllipsisFormat;
            nint leftPlainFmt = _cachedLeftPlainFormat;

            var layout = ComputeLayoutMetrics(g, titleFont, subFont, totalFont, shotFont, leftPlainFmt, constrainedWidth: _width);

            NativeMethods.GdipCreateSolidFill(ArgbTitleText, out titleBrush);
            NativeMethods.GdipCreateSolidFill(accentArgb, out accentBrush);
            NativeMethods.GdipCreateSolidFill(
                _kind == OverlayPillKind.SessionSaved ? ArgbTotalBright : ArgbMutedZinc,
                out totalBrush);

            float contentBottom = h - MathF.Max(2f, ScaleF(2.5f));
            float iconX = MathF.Round(layout.PadLeft);
            float iconY = MathF.Round((contentBottom - layout.IconSize) * 0.5f);

            // Column 0: 28x28 rounded game icon (CornerRadius 6), clean with no floating status dot/star
            DrawGameIconTile(g, iconX, iconY, layout.IconSize, accentArgb);

            // Column 1: Left-aligned Game Title + Inline Status Row (tight next to icon)
            float textBlockH = ScaleF(32f);
            float textBlockTop = (contentBottom - textBlockH) * 0.5f;
            float titleH = ScaleF(18f);
            var titleRect = new NativeMethods.RectF(layout.CenterX, textBlockTop, layout.CenterWidth + ScaleF(2f), titleH);
            NativeMethods.GdipDrawString(g, _titleText, _titleText.Length, titleFont, in titleRect, leftEllipsisFmt, titleBrush);

            float subRowY = textBlockTop + titleH + ScaleF(0.5f);
            float subRowH = ScaleF(13.5f);
            float subRowCenterY = subRowY + (subRowH * 0.5f) - ScaleF(0.4f);
            float subTextX;

            if (_kind == OverlayPillKind.Start)
            {
                // Inline Sage Green dot (5x5) + 5px gap + TRACKING
                float dotD = ScaleF(5f);
                NativeMethods.GdipFillEllipse(g, accentBrush, layout.CenterX, subRowCenterY - (dotD * 0.5f), dotD, dotD);
                subTextX = layout.CenterX + dotD + ScaleF(5f);
            }
            else
            {
                // Inline Amber/Gold 4-point star (8x8) + 5px gap + session delta
                float starHalf = ScaleF(4f);
                DrawFourPointStar(g, accentBrush, layout.CenterX + starHalf, subRowCenterY, starHalf);
                subTextX = layout.CenterX + (starHalf * 2f) + ScaleF(5f);
            }

            float subAvailW = MathF.Max(ScaleF(20f), (layout.CenterX + layout.CenterWidth + ScaleF(2f)) - subTextX);
            var subRect = new NativeMethods.RectF(subTextX, subRowY, subAvailW, subRowH);
            NativeMethods.GdipDrawString(g, _sublineText, _sublineText.Length, subFont, in subRect, leftEllipsisFmt, accentBrush);

            // Column 2: 1px vertical hairline divider centered inside the icon vertical span (3px inset)
            float divInset = ScaleF(3f);
            if (NativeMethods.GdipCreatePen1(ArgbDivider, 1f, UnitPixel, out dividerPen) == 0 && dividerPen != 0)
                NativeMethods.GdipDrawLine(g, dividerPen, layout.DividerX, iconY + divInset, layout.DividerX, iconY + layout.IconSize - divInset);

            // Column 3: Right Telemetry (tabular total playtime + optional symmetrically padded screenshot pill)
            var totalRect = new NativeMethods.RectF(layout.RightX, 0f, layout.TotalTextWidth + ScaleF(4f), contentBottom);
            NativeMethods.GdipDrawString(g, _rightTotalText, _rightTotalText.Length, totalFont, in totalRect, leftPlainFmt, totalBrush);

            if (_kind == OverlayPillKind.SessionSaved && _screenshotCount > 0 && layout.ShotPillWidth > 0f)
            {
                var countText = _screenshotCount.ToString(CultureInfo.InvariantCulture);
                float shotPillX = MathF.Round(layout.RightX + layout.TotalTextWidth + layout.ShotGap);
                float shotPillH = ScaleF(20f);
                float shotPillY = MathF.Round((contentBottom - shotPillH) * 0.5f);

                DrawScreenshotMicroPill(
                    g,
                    shotPillX,
                    shotPillY,
                    layout.ShotPillWidth,
                    shotPillH,
                    layout.ShotPillPadX,
                    layout.ShotCamWidth,
                    layout.ShotCamGap,
                    countText,
                    shotFont,
                    leftPlainFmt);
            }
        }
        finally
        {
            DeleteIfNonZero(totalBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(accentBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(titleBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(shotFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(totalFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(subFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(titleFont, NativeMethods.GdipDeleteFont);
            DeleteIfNonZero(monoFamily, NativeMethods.GdipDeleteFontFamily);
            DeleteIfNonZero(titleFamily, NativeMethods.GdipDeleteFontFamily);
            DeleteIfNonZero(dividerPen, NativeMethods.GdipDeletePen);
            DeleteIfNonZero(topHighlightPen, NativeMethods.GdipDeletePen);
            DeleteIfNonZero(borderPen, NativeMethods.GdipDeletePen);
            DeleteIfNonZero(bgBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(innerClipPath, NativeMethods.GdipDeletePath);
            DeleteIfNonZero(pillPath, NativeMethods.GdipDeletePath);
        }
    }

    private void DrawGameIconTile(nint g, float x, float y, float boxSize, uint accentArgb)
    {
        float radius = ScaleF(6f);
        nint tilePath = CreateRoundedRectPath(x + 0.5f, y + 0.5f, boxSize - 1f, boxSize - 1f, radius);
        nint innerIconPath = CreateRoundedRectPath(x + 1f, y + 1f, boxSize - 2f, boxSize - 2f, MathF.Max(1f, radius - 0.5f));
        nint bgBrush = 0;
        nint borderPen = 0;

        try
        {
            if (tilePath != 0 && NativeMethods.GdipCreateSolidFill(ArgbIconFrameBg, out bgBrush) == 0 && bgBrush != 0)
                NativeMethods.GdipFillPath(g, bgBrush, tilePath);

            if (_iconImage != 0 && innerIconPath != 0)
            {
                NativeMethods.GdipSetClipPath(g, innerIconPath, CombineModeReplace);
                NativeMethods.GdipDrawImageRect(g, _iconImage, x + 1f, y + 1f, boxSize - 2f, boxSize - 2f);
                NativeMethods.GdipResetClip(g);
            }
            else
            {
                // Minimalist geometric chronograph fallback glyph
                float pad = ScaleF(6f);
                float ringSize = boxSize - (pad * 2f);
                float cx = x + (boxSize * 0.5f);
                float cy = y + (boxSize * 0.5f);
                if (NativeMethods.GdipCreatePen1(accentArgb, MathF.Max(1.2f, ScaleF(1.3f)), UnitPixel, out var ringPen) == 0 && ringPen != 0)
                {
                    NativeMethods.GdipDrawEllipse(g, ringPen, x + pad, y + pad, ringSize, ringSize);
                    NativeMethods.GdipDrawLine(g, ringPen, cx, cy, cx + ScaleF(3.5f), cy - ScaleF(3f));
                    NativeMethods.GdipDeletePen(ringPen);
                }

                if (NativeMethods.GdipCreateSolidFill(accentArgb, out var dotBrush) == 0 && dotBrush != 0)
                {
                    float d = ScaleF(2.6f);
                    NativeMethods.GdipFillEllipse(g, dotBrush, cx - (d * 0.5f), cy - (d * 0.5f), d, d);
                    NativeMethods.GdipDeleteBrush(dotBrush);
                }
            }

            if (tilePath != 0 && NativeMethods.GdipCreatePen1(ArgbIconFrameBorder, 1f, UnitPixel, out borderPen) == 0 && borderPen != 0)
                NativeMethods.GdipDrawPath(g, borderPen, tilePath);
        }
        finally
        {
            DeleteIfNonZero(borderPen, NativeMethods.GdipDeletePen);
            DeleteIfNonZero(bgBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(innerIconPath, NativeMethods.GdipDeletePath);
            DeleteIfNonZero(tilePath, NativeMethods.GdipDeletePath);
        }
    }

    private void DrawScreenshotMicroPill(
        nint g,
        float x,
        float y,
        float w,
        float h,
        float padX,
        float camW,
        float camGap,
        string countText,
        nint font,
        nint format)
    {
        float radius = ScaleF(4.5f);
        nint path = CreateRoundedRectPath(x + 0.5f, y + 0.5f, w - 1f, h - 1f, radius);
        nint bgBrush = 0;
        nint borderPen = 0;
        nint iconPen = 0;
        nint textBrush = 0;

        try
        {
            if (path != 0 && NativeMethods.GdipCreateSolidFill(ArgbShotPillBg, out bgBrush) == 0 && bgBrush != 0)
                NativeMethods.GdipFillPath(g, bgBrush, path);
            if (path != 0 && NativeMethods.GdipCreatePen1(ArgbShotPillBorder, 1f, UnitPixel, out borderPen) == 0 && borderPen != 0)
                NativeMethods.GdipDrawPath(g, borderPen, path);

            // Crisp micro camera glyph symmetrically inset by padX
            float camX = x + padX;
            float camH = ScaleF(7f);
            float camY = y + ((h - camH) * 0.5f) + ScaleF(0.6f);
            if (NativeMethods.GdipCreatePen1(ArgbShotText, MathF.Max(1f, ScaleF(1.0f)), UnitPixel, out iconPen) == 0 && iconPen != 0)
            {
                nint bodyPath = CreateRoundedRectPath(camX, camY, camW, camH, ScaleF(1.4f));
                if (bodyPath != 0)
                {
                    NativeMethods.GdipDrawPath(g, iconPen, bodyPath);
                    NativeMethods.GdipDeletePath(bodyPath);
                }

                float bumpW = camW * 0.38f;
                float bumpX = camX + ((camW - bumpW) * 0.5f);
                NativeMethods.GdipDrawLine(g, iconPen, bumpX, camY - ScaleF(1.2f), bumpX + bumpW, camY - ScaleF(1.2f));

                float lensD = ScaleF(3.1f);
                NativeMethods.GdipDrawEllipse(
                    g,
                    iconPen,
                    camX + ((camW - lensD) * 0.5f),
                    camY + ((camH - lensD) * 0.5f),
                    lensD,
                    lensD);
            }

            if (NativeMethods.GdipCreateSolidFill(ArgbShotText, out textBrush) == 0 && textBrush != 0)
            {
                float textX = camX + camW + camGap;
                float textW = MathF.Max(ScaleF(8f), (x + w - padX) - textX + ScaleF(2f));
                var rect = new NativeMethods.RectF(textX, y, textW, h);
                NativeMethods.GdipDrawString(g, countText, countText.Length, font, in rect, format, textBrush);
            }
        }
        finally
        {
            DeleteIfNonZero(textBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(iconPen, NativeMethods.GdipDeletePen);
            DeleteIfNonZero(borderPen, NativeMethods.GdipDeletePen);
            DeleteIfNonZero(bgBrush, NativeMethods.GdipDeleteBrush);
            DeleteIfNonZero(path, NativeMethods.GdipDeletePath);
        }
    }

    private static void DrawFourPointStar(nint g, nint brush, float cx, float cy, float r)
    {
        float inner = r * 0.34f;
        var pts = stackalloc NativeMethods.PointF[8];
        pts[0] = new NativeMethods.PointF(cx, cy - r);
        pts[1] = new NativeMethods.PointF(cx + inner, cy - inner);
        pts[2] = new NativeMethods.PointF(cx + r, cy);
        pts[3] = new NativeMethods.PointF(cx + inner, cy + inner);
        pts[4] = new NativeMethods.PointF(cx, cy + r);
        pts[5] = new NativeMethods.PointF(cx - inner, cy + inner);
        pts[6] = new NativeMethods.PointF(cx - r, cy);
        pts[7] = new NativeMethods.PointF(cx - inner, cy - inner);

        if (NativeMethods.GdipCreatePath(0, out var path) == 0 && path != 0)
        {
            NativeMethods.GdipAddPathPolygon(path, pts, 8);
            NativeMethods.GdipClosePathFigure(path);
            NativeMethods.GdipFillPath(g, brush, path);
            NativeMethods.GdipDeletePath(path);
        }
    }

    private static nint CreateRoundedRectPath(float x, float y, float width, float height, float radius)
    {
        if (width <= 0 || height <= 0)
            return 0;

        float r = Math.Min(radius, Math.Min(width, height) * 0.5f);
        float d = Math.Max(0.5f, r * 2f);
        if (NativeMethods.GdipCreatePath(0, out var path) != 0 || path == 0)
            return 0;

        NativeMethods.GdipAddPathArc(path, x, y, d, d, 180f, 90f);
        NativeMethods.GdipAddPathArc(path, x + width - d, y, d, d, 270f, 90f);
        NativeMethods.GdipAddPathArc(path, x + width - d, y + height - d, d, d, 0f, 90f);
        NativeMethods.GdipAddPathArc(path, x, y + height - d, d, d, 90f, 90f);
        NativeMethods.GdipClosePathFigure(path);
        return path;
    }

    private static nint CreateFontFamilyOrFallback(string preferredName)
    {
        if (NativeMethods.GdipCreateFontFamilyFromName(preferredName, 0, out var family) == 0 && family != 0)
            return family;

        if (NativeMethods.GdipCreateFontFamilyFromName("Segoe UI", 0, out var fallback) == 0 && fallback != 0)
            return fallback;

        NativeMethods.GdipCreateFontFamilyFromName("Arial", 0, out var arial);
        return arial;
    }

    private static nint CreateFont(nint family, float pixelSize, int style)
    {
        if (family == 0)
            return 0;

        return NativeMethods.GdipCreateFont(family, pixelSize, style, UnitPixel, out var font) == 0
            ? font
            : 0;
    }

    private static nint CreateTypographicFormat(int horizontalAlign, bool ellipsis)
    {
        if (NativeMethods.GdipStringFormatGetGenericTypographic(out var template) != 0 || template == 0)
            return 0;

        try
        {
            if (NativeMethods.GdipCloneStringFormat(template, out var fmt) != 0 || fmt == 0)
                return 0;

            NativeMethods.GdipSetStringFormatFlags(fmt, StringFormatFlagsNoWrap | StringFormatFlagsMeasureTrailingSpaces);
            NativeMethods.GdipSetStringFormatAlign(fmt, horizontalAlign);
            NativeMethods.GdipSetStringFormatLineAlign(fmt, StringAlignmentCenter);
            if (ellipsis)
                NativeMethods.GdipSetStringFormatTrimming(fmt, StringTrimmingEllipsisCharacter);
            return fmt;
        }
        finally
        {
            NativeMethods.GdipDeleteStringFormat(template);
        }
    }

    private static float MeasureTextWidth(nint graphics, string text, nint font, nint format)
    {
        if (graphics == 0 || font == 0 || string.IsNullOrEmpty(text))
            return 0f;

        var layout = new NativeMethods.RectF(0f, 0f, 2000f, 100f);
        if (NativeMethods.GdipMeasureString(graphics, text, text.Length, font, in layout, format, out var box, out _, out _) == 0)
            return Math.Max(0f, box.Width);

        return 0f;
    }

    private static void DeleteIfNonZero(nint handle, Func<nint, int> deleter)
    {
        if (handle != 0)
            deleter(handle);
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
    private float ScaleF(float px96) => (float)(px96 * _dpiScale);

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
            NativeMethods.KillTimer(hwnd, TIMER_ID_HOLD_TICK);
            _holdTimerActive = false;
        }

        if (_fadeOutTimerActive)
        {
            NativeMethods.KillTimer(hwnd, TIMER_ID_FADE_OUT);
            _fadeOutTimerActive = false;
        }
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case NativeMethods.WM_ERASEBKGND:
                return 1;
            case NativeMethods.WM_TIMER:
            {
                if (wParam == TIMER_ID_FADE_IN)
                {
                    _currentAlpha = Math.Min((int)PeakAlpha, _currentAlpha + FadeInStepAlpha);
                    RenderAndPresentLayered((byte)_currentAlpha);

                    if (_currentAlpha >= PeakAlpha)
                    {
                        if (_fadeInTimerActive)
                        {
                            NativeMethods.KillTimer(hwnd, TIMER_ID_FADE_IN);
                            _fadeInTimerActive = false;
                        }

                        StartHoldTimer(hwnd);
                    }

                    return 0;
                }

                if (wParam == TIMER_ID_HOLD_TICK)
                {
                    long elapsedMs = Math.Max(0L, Environment.TickCount64 - _holdStartTickMs);
                    float remaining = _holdDurationMs > 0
                        ? Math.Clamp(1.0f - ((float)elapsedMs / _holdDurationMs), 0f, 1f)
                        : 0f;
                    _progressRemaining = remaining;
                    RenderAndPresentLayered(PeakAlpha);

                    if (remaining <= 0f)
                    {
                        if (_holdTimerActive)
                        {
                            NativeMethods.KillTimer(hwnd, TIMER_ID_HOLD_TICK);
                            _holdTimerActive = false;
                        }

                        if (NativeMethods.SetTimer(hwnd, TIMER_ID_FADE_OUT, FadeOutTickMs, 0) != 0)
                            _fadeOutTimerActive = true;
                        else
                            NativeMethods.DestroyWindow(hwnd);
                    }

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
                        RenderAndPresentLayered((byte)_currentAlpha);
                    }

                    return 0;
                }

                break;
            }
            case NativeMethods.WM_DESTROY:
                KillTimers(hwnd);
                DisposeIconImage();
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

        if (_gdiplusToken != 0)
        {
            DeleteIfNonZero(_cachedLeftEllipsisFormat, NativeMethods.GdipDeleteStringFormat);
            _cachedLeftEllipsisFormat = 0;
            DeleteIfNonZero(_cachedLeftPlainFormat, NativeMethods.GdipDeleteStringFormat);
            _cachedLeftPlainFormat = 0;
            NativeMethods.GdiplusShutdown(_gdiplusToken);
            _gdiplusToken = 0;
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

using System.Globalization;

namespace Tactus.Core;

public enum OverlayCorner
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

public static class OverlayCornerHelper
{
    public const int DefaultDurationSeconds = 5;

    public static OverlayCorner ParseOverlayCorner(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return OverlayCorner.TopRight;

        return raw.Trim().ToLowerInvariant() switch
        {
            "topleft" or "top-left" => OverlayCorner.TopLeft,
            "topcenter" or "top-center" => OverlayCorner.TopCenter,
            "topright" or "top-right" => OverlayCorner.TopRight,
            "bottomleft" or "bottom-left" => OverlayCorner.BottomLeft,
            "bottomcenter" or "bottom-center" => OverlayCorner.BottomCenter,
            "bottomright" or "bottom-right" => OverlayCorner.BottomRight,
            _ => OverlayCorner.TopRight
        };
    }

    public static string ToStorageString(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopLeft => "TopLeft",
        OverlayCorner.TopCenter => "TopCenter",
        OverlayCorner.TopRight => "TopRight",
        OverlayCorner.BottomLeft => "BottomLeft",
        OverlayCorner.BottomCenter => "BottomCenter",
        OverlayCorner.BottomRight => "BottomRight",
        _ => "TopRight"
    };

    public static string ToDisplayLabel(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopLeft => "Top-Left",
        OverlayCorner.TopCenter => "Top-Center",
        OverlayCorner.TopRight => "Top-Right",
        OverlayCorner.BottomLeft => "Bottom-Left",
        OverlayCorner.BottomCenter => "Bottom-Center",
        OverlayCorner.BottomRight => "Bottom-Right",
        _ => "Top-Right"
    };

    public static int NormalizeDurationSeconds(int seconds) => seconds switch
    {
        <= 3 => 3,
        >= 8 => 8,
        _ => 5
    };

    public static int ParseDurationSeconds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return DefaultDurationSeconds;

        return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? NormalizeDurationSeconds(parsed)
            : DefaultDurationSeconds;
    }
}

public static class OverlayPositionCalculator
{
    public static (int X, int Y) Compute(
        int workLeft,
        int workTop,
        int workRight,
        int workBottom,
        int pillWidth,
        int pillHeight,
        int margin,
        OverlayCorner corner)
    {
        var safeMargin = Math.Max(0, margin);
        var safeWidth = Math.Max(1, pillWidth);
        var safeHeight = Math.Max(1, pillHeight);
        var workWidth = Math.Max(0, workRight - workLeft);

        int rawX = corner switch
        {
            OverlayCorner.TopLeft or OverlayCorner.BottomLeft => workLeft + safeMargin,
            OverlayCorner.TopCenter or OverlayCorner.BottomCenter => workLeft + ((workWidth - safeWidth) / 2),
            _ => workRight - safeWidth - safeMargin
        };

        int rawY = corner is OverlayCorner.TopLeft or OverlayCorner.TopCenter or OverlayCorner.TopRight
            ? workTop + safeMargin
            : workBottom - safeHeight - safeMargin;

        int maxX = Math.Max(workLeft, workRight - safeWidth);
        int maxY = Math.Max(workTop, workBottom - safeHeight);

        int x = Math.Clamp(rawX, workLeft, maxX);
        int y = Math.Clamp(rawY, workTop, maxY);
        return (x, y);
    }

    public static int ComputeDynamicWidth(
        int maxTextWidth,
        int leftOffset,
        int rightPadding,
        int minWidth,
        int maxWidth)
    {
        var safeMin = Math.Max(1, minWidth);
        var safeMax = Math.Max(safeMin, maxWidth);
        var desired = Math.Max(0, leftOffset) + Math.Max(0, maxTextWidth) + Math.Max(0, rightPadding);
        return Math.Clamp(desired, safeMin, safeMax);
    }
}

public static class OverlayTextFormatter
{
    public static string TruncateTitle(string? displayName, int maxLength = 32)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return "Game";

        var trimmed = displayName.Trim();
        if (maxLength < 4 || trimmed.Length <= maxLength)
            return trimmed;

        return $"{trimmed[..(maxLength - 3)].TrimEnd()}...";
    }

    public static string FormatDurationCompact(long totalSeconds)
    {
        var clamped = Math.Max(0L, totalSeconds);
        if (clamped < 60)
            return $"{clamped.ToString(CultureInfo.InvariantCulture)}s";

        var totalMinutes = clamped / 60;
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;

        if (hours == 0)
            return $"{minutes.ToString(CultureInfo.InvariantCulture)}m";

        return minutes == 0
            ? $"{hours.ToString(CultureInfo.InvariantCulture)}h"
            : $"{hours.ToString(CultureInfo.InvariantCulture)}h {minutes.ToString(CultureInfo.InvariantCulture)}m";
    }

    public static string FormatStartText(string? displayName, int maxTitleLength = 32) =>
        $"Tracking {TruncateTitle(displayName, maxTitleLength)}";

    public static string FormatEndText(string? displayName, long sessionSeconds, long totalGameSeconds, int maxTitleLength = 26)
    {
        var title = TruncateTitle(displayName, maxTitleLength);
        var sessionPart = FormatDurationCompact(sessionSeconds);
        var totalPart = FormatDurationCompact(totalGameSeconds);
        return $"{title} \u2022 +{sessionPart} (Total {totalPart})";
    }

    public static string FormatPreviewText(OverlayCorner corner) =>
        $"Tracking Overlay Preview \u2014 {OverlayCornerHelper.ToDisplayLabel(corner)}";

    public static string FormatDiagnosticsSummary(bool startEnabled, bool endEnabled, OverlayCorner corner, int? durationSeconds = null)
    {
        if (!startEnabled && !endEnabled)
            return "Disabled";

        var mode = startEnabled && endEnabled
            ? "Start + End"
            : startEnabled
                ? "Start Only"
                : "End Only";

        var cornerLabel = OverlayCornerHelper.ToDisplayLabel(corner);
        return durationSeconds.HasValue
            ? $"{mode} \u2022 {cornerLabel} \u2022 {OverlayCornerHelper.NormalizeDurationSeconds(durationSeconds.Value)}s"
            : $"{mode} \u2022 {cornerLabel}";
    }
}

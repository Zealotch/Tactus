using System.Globalization;

namespace Tactus.Core;

public enum OverlayCorner
{
    TopRight,
    TopLeft,
    BottomRight,
    BottomLeft
}

public static class OverlayCornerHelper
{
    public static OverlayCorner ParseOverlayCorner(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return OverlayCorner.TopRight;

        return raw.Trim().ToLowerInvariant() switch
        {
            "topright" or "top-right" => OverlayCorner.TopRight,
            "topleft" or "top-left" => OverlayCorner.TopLeft,
            "bottomright" or "bottom-right" => OverlayCorner.BottomRight,
            "bottomleft" or "bottom-left" => OverlayCorner.BottomLeft,
            _ => OverlayCorner.TopRight
        };
    }

    public static string ToStorageString(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopRight => "TopRight",
        OverlayCorner.TopLeft => "TopLeft",
        OverlayCorner.BottomRight => "BottomRight",
        OverlayCorner.BottomLeft => "BottomLeft",
        _ => "TopRight"
    };

    public static string ToDisplayLabel(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopRight => "Top-Right",
        OverlayCorner.TopLeft => "Top-Left",
        OverlayCorner.BottomRight => "Bottom-Right",
        OverlayCorner.BottomLeft => "Bottom-Left",
        _ => "Top-Right"
    };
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

        int rawX = corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft
            ? workLeft + safeMargin
            : workRight - safeWidth - safeMargin;

        int rawY = corner is OverlayCorner.TopLeft or OverlayCorner.TopRight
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

    public static string FormatDiagnosticsSummary(bool startEnabled, bool endEnabled, OverlayCorner corner)
    {
        if (!startEnabled && !endEnabled)
            return "Disabled";

        var mode = startEnabled && endEnabled
            ? "Start + End"
            : startEnabled
                ? "Start Only"
                : "End Only";

        return $"{mode} \u2022 {OverlayCornerHelper.ToDisplayLabel(corner)}";
    }
}

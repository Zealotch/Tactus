using System.Globalization;

namespace Tactus.Core;

public readonly record struct ActiveTrayGame(string DisplayName, long DurationSeconds);

public static class TrayStatusFormatter
{
    public const int MaxTooltipLength = 127;

    public static string FormatTooltip(
        bool isGloballyPaused,
        IReadOnlyList<ActiveTrayGame>? activeGames,
        int trackedGameCount)
    {
        if (isGloballyPaused)
            return "Tactus — Tracking Paused";

        var count = activeGames?.Count ?? 0;
        if (count == 1)
        {
            var game = activeGames![0];
            var duration = FormatDurationCompact(game.DurationSeconds);
            const string prefix = "Tactus — Playing: ";
            var suffix = $" ({duration})";
            var name = NormalizeName(game.DisplayName);
            return FitWithEllipsis(prefix, name, suffix, MaxTooltipLength);
        }

        if (count > 1)
        {
            var first = activeGames![0];
            var prefix = $"Tactus — Playing {count.ToString(CultureInfo.InvariantCulture)} games (";
            var suffix = $" +{(count - 1).ToString(CultureInfo.InvariantCulture)})";
            var name = NormalizeName(first.DisplayName);
            return FitWithEllipsis(prefix, name, suffix, MaxTooltipLength);
        }

        if (trackedGameCount > 0)
        {
            var noun = trackedGameCount == 1 ? "game" : "games";
            return $"Tactus — Idle (Monitoring {trackedGameCount.ToString(CultureInfo.InvariantCulture)} {noun})";
        }

        return "Tactus — Idle";
    }

    public static string FormatMenuStatus(
        bool isGloballyPaused,
        IReadOnlyList<ActiveTrayGame>? activeGames,
        int trackedGameCount)
    {
        if (isGloballyPaused)
            return "Tracking Paused";

        var count = activeGames?.Count ?? 0;
        if (count == 1)
        {
            var game = activeGames![0];
            var duration = FormatDurationCompact(game.DurationSeconds);
            return FitWithEllipsis("Playing: ", NormalizeName(game.DisplayName), $" ({duration})", 64);
        }

        if (count > 1)
        {
            var first = activeGames![0];
            return FitWithEllipsis(
                $"Playing {count.ToString(CultureInfo.InvariantCulture)} games (",
                NormalizeName(first.DisplayName),
                $" +{(count - 1).ToString(CultureInfo.InvariantCulture)})",
                64);
        }

        if (trackedGameCount > 0)
        {
            var noun = trackedGameCount == 1 ? "game" : "games";
            return $"Idle • {trackedGameCount.ToString(CultureInfo.InvariantCulture)} {noun} tracked";
        }

        return "Idle • No games tracked";
    }

    public static string FormatDurationCompact(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        if (totalSeconds < 60)
            return "< 1m";

        var totalMinutes = totalSeconds / 60;
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;

        if (hours == 0)
            return $"{minutes.ToString(CultureInfo.InvariantCulture)}m";

        return minutes == 0
            ? $"{hours.ToString(CultureInfo.InvariantCulture)}h"
            : $"{hours.ToString(CultureInfo.InvariantCulture)}h {minutes.ToString(CultureInfo.InvariantCulture)}m";
    }

    private static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Unknown Game";

        return name.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    private static string FitWithEllipsis(string prefix, string middle, string suffix, int maxLength)
    {
        var combinedLength = prefix.Length + middle.Length + suffix.Length;
        if (combinedLength <= maxLength)
            return string.Concat(prefix, middle, suffix);

        const string ellipsis = "...";
        var availableForMiddle = maxLength - prefix.Length - suffix.Length;
        if (availableForMiddle <= 0)
        {
            var fallback = string.Concat(prefix, suffix);
            return fallback.Length <= maxLength
                ? fallback
                : fallback[..Math.Max(0, maxLength - ellipsis.Length)] + ellipsis;
        }

        if (availableForMiddle <= ellipsis.Length)
            return string.Concat(prefix, ellipsis[..availableForMiddle], suffix);

        var keep = availableForMiddle - ellipsis.Length;
        var truncated = middle[..keep].TrimEnd();
        return string.Concat(prefix, truncated, ellipsis, suffix);
    }
}

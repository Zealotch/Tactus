using System.Globalization;

namespace Tactus.Core;

public enum PrestigeStatusIconKind
{
    None = 0,
    CompletedStar = 1,
    EndlessInfinity = 2,
    OnHoldPause = 3,
    PlayingTriangle = 4
}

public readonly record struct SplitPathDisplay(string ParentPrefix, string FileName);

public static class DossierDisplayHelpers
{
    public const double MinRating = 0.5;
    public const double MaxRating = 10.0;

    public static double? NormalizeRating(double? rating)
    {
        if (!rating.HasValue || double.IsNaN(rating.Value) || double.IsInfinity(rating.Value))
            return null;

        var snapped = Math.Round(rating.Value * 2.0, MidpointRounding.AwayFromZero) / 2.0;
        return Math.Clamp(snapped, MinRating, MaxRating);
    }

    public static double? ToggleRating(double? currentRating, double clickedScore)
    {
        var normalized = NormalizeRating(clickedScore)!.Value;
        var current = NormalizeRating(currentRating);
        return current.HasValue && Math.Abs(current.Value - normalized) < 0.001 ? null : normalized;
    }

    public static double ResolveTickHalfStepScore(int tickIndex, bool isLeftHalf)
    {
        var clampedTick = Math.Clamp(tickIndex, 1, 10);
        return isLeftHalf ? clampedTick - 0.5 : clampedTick;
    }

    public static double ResolveScrubberScoreFromRatio(double ratio)
    {
        if (double.IsNaN(ratio) || double.IsInfinity(ratio))
            return MinRating;

        var clamped = Math.Clamp(ratio, 0.0, 1.0);
        var snapped = Math.Round(clamped * 20.0, MidpointRounding.AwayFromZero) / 2.0;
        return Math.Clamp(snapped, MinRating, MaxRating);
    }

    public static double ScoreToScrubberRatio(double? rating)
    {
        var normalized = NormalizeRating(rating);
        return normalized.HasValue ? Math.Clamp(normalized.Value / MaxRating, 0.0, 1.0) : 0.0;
    }

    public static double? StepRatingByHalf(double? currentRating, int deltaSteps)
    {
        var normalized = NormalizeRating(currentRating);
        if (deltaSteps == 0)
            return normalized;

        if (!normalized.HasValue)
            return deltaSteps > 0 ? Math.Clamp(deltaSteps * 0.5, MinRating, MaxRating) : null;

        var next = normalized.Value + (deltaSteps * 0.5);
        return Math.Clamp(Math.Round(next * 2.0, MidpointRounding.AwayFromZero) / 2.0, MinRating, MaxRating);
    }

    public static string FormatRating(double? rating)
    {
        var normalized = NormalizeRating(rating);
        if (!normalized.HasValue)
            return string.Empty;

        var v = normalized.Value;
        return Math.Abs(v - Math.Round(v)) < 0.001
            ? ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
            : v.ToString("0.0", CultureInfo.InvariantCulture);
    }

    public static string FormatRatingScore(double? rating) =>
        rating.HasValue ? FormatRating(rating) : "—";

    public static string FormatRatingOutOfTen(double? rating)
    {
        var formatted = FormatRating(rating);
        return string.IsNullOrEmpty(formatted) ? string.Empty : $"{formatted}/10";
    }

    public static DateOnly? ResolveHeatmapClickDate(DailyActivityPoint point, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (point.Date > today)
            return null;

        return point.TotalSeconds > 0 || point.SessionCount > 0 ? point.Date : null;
    }

    public static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        int count = 0;
        bool inWord = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }

        return count;
    }

    public static string FormatWordCount(string? text)
    {
        var words = CountWords(text);
        return words == 1 ? "1 word" : $"{words.ToString(CultureInfo.InvariantCulture)} words";
    }

    public static SplitPathDisplay FormatMiddleTruncatedPath(string? fullPath, int maxParentLength = 34)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return new SplitPathDisplay(string.Empty, string.Empty);

        var cleaned = fullPath.Trim().TrimEnd('\\', '/');
        if (cleaned.Length == 0)
            return new SplitPathDisplay(string.Empty, fullPath.Trim());

        var lastSep = Math.Max(cleaned.LastIndexOf('\\'), cleaned.LastIndexOf('/'));
        if (lastSep < 0)
            return new SplitPathDisplay(string.Empty, cleaned);

        var fileName = cleaned[(lastSep + 1)..];
        var rawParent = cleaned[..(lastSep + 1)];

        if (maxParentLength < 10)
            maxParentLength = 10;

        if (rawParent.Length <= maxParentLength)
            return new SplitPathDisplay(rawParent, fileName);

        var trimmedParent = rawParent.TrimEnd('\\', '/');
        var segments = trimmedParent.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 3)
        {
            var firstTwo = $"{segments[0]}\\{segments[1]}";
            var lastSeg = segments[^1];
            var candidate = $"{firstTwo}\\...\\{lastSeg}\\";
            if (candidate.Length <= maxParentLength)
                return new SplitPathDisplay(candidate, fileName);

            var rootAndLast = $"{segments[0]}\\...\\{lastSeg}\\";
            if (rootAndLast.Length <= maxParentLength)
                return new SplitPathDisplay(rootAndLast, fileName);
        }

        const string ellipsis = "...\\";
        var budget = maxParentLength - ellipsis.Length;
        var leftLen = Math.Max(3, budget / 2);
        var rightLen = Math.Max(3, budget - leftLen);
        if (leftLen + rightLen > trimmedParent.Length)
            return new SplitPathDisplay(rawParent, fileName);

        var left = trimmedParent[..leftLen].TrimEnd('\\', '/');
        var right = trimmedParent[^rightLen..].TrimStart('\\', '/');
        var compact = $"{left}\\{ellipsis}{right}\\";
        if (compact.Length > maxParentLength)
            compact = $"{trimmedParent[..Math.Max(3, maxParentLength - 4)]}...\\";

        return new SplitPathDisplay(compact, fileName);
    }

    public static string FormatBytesCompact(long bytes)
    {
        if (bytes < 0)
            return "0 B";

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : $"{value.ToString(value >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }

    public static string FormatInstallSize(long? sizeBytes, bool isInstalledOnDisk)
    {
        if (!sizeBytes.HasValue)
            return "Not calculated";

        var formatted = FormatBytesCompact(sizeBytes.Value);
        return isInstalledOnDisk ? formatted : $"{formatted} (last recorded)";
    }

    public static PrestigeStatusIconKind ResolvePrestigeStatusIcon(GameStatus status) => status switch
    {
        GameStatus.Playing => PrestigeStatusIconKind.PlayingTriangle,
        GameStatus.Completed => PrestigeStatusIconKind.CompletedStar,
        GameStatus.Endless => PrestigeStatusIconKind.EndlessInfinity,
        GameStatus.OnHold => PrestigeStatusIconKind.OnHoldPause,
        _ => PrestigeStatusIconKind.None
    };

    public static string GetStatusDisplayLabel(GameStatus status) => status switch
    {
        GameStatus.None => "None",
        GameStatus.Playing => "Playing",
        GameStatus.Completed => "Completed",
        GameStatus.OnHold => "On Hold",
        GameStatus.Endless => "Endless",
        _ => status.ToString()
    };

    public static string? GetPrestigeStatusToolTip(GameStatus status) => status switch
    {
        GameStatus.Playing => "Playing",
        GameStatus.Completed => "Completed",
        GameStatus.Endless => "Endless",
        GameStatus.OnHold => "On Hold",
        _ => null
    };

    public const int MinCompletionYear = 1990;

    public static int ClampDayOfMonth(int year, int month, int day)
    {
        var clampedYear = Math.Clamp(year, 1, 9999);
        var clampedMonth = Math.Clamp(month, 1, 12);
        var maxDay = DateTime.DaysInMonth(clampedYear, clampedMonth);
        return Math.Clamp(day, 1, maxDay);
    }

    public static DateOnly ClampCompletionDate(int year, int month, int day)
    {
        var clampedYear = Math.Clamp(year, 1, 9999);
        var clampedMonth = Math.Clamp(month, 1, 12);
        var clampedDay = ClampDayOfMonth(clampedYear, clampedMonth, day);
        return new DateOnly(clampedYear, clampedMonth, clampedDay);
    }

    public static IReadOnlyList<int> BuildCompletionYears(int maxYear, int minYear = MinCompletionYear)
    {
        var low = Math.Clamp(minYear, 1, 9999);
        var high = Math.Clamp(Math.Max(maxYear, low), low, 9999);
        var years = new List<int>(high - low + 1);
        for (int y = high; y >= low; y--)
            years.Add(y);
        return years;
    }

    public static DateTimeOffset ToLocalCompletedDateTime(DateTimeOffset completedAtUtc, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        return TimeZoneInfo.ConvertTime(completedAtUtc.ToUniversalTime(), tz);
    }

    public static DateOnly ToLocalCompletedDate(DateTimeOffset completedAtUtc, TimeZoneInfo? localTimeZone = null) =>
        DateOnly.FromDateTime(ToLocalCompletedDateTime(completedAtUtc, localTimeZone).DateTime);

    public static DateTimeOffset CreateCompletedAtUtcFromLocalDate(DateOnly localDate, TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var localNoon = new DateTime(localDate.Year, localDate.Month, localDate.Day, 12, 0, 0, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(localNoon))
            localNoon = localNoon.AddHours(1);
        var utcDt = TimeZoneInfo.ConvertTimeToUtc(localNoon, tz);
        return new DateTimeOffset(utcDt, TimeSpan.Zero);
    }

    public static DateOnly? ResolveLastSessionLocalDate(DateTimeOffset? latestSessionUtc, TimeZoneInfo? localTimeZone = null) =>
        latestSessionUtc.HasValue ? ToLocalCompletedDate(latestSessionUtc.Value, localTimeZone) : null;

    public static string FormatCompletedDateIso(DateTimeOffset? completedAtUtc, TimeZoneInfo? localTimeZone = null) =>
        completedAtUtc.HasValue
            ? ToLocalCompletedDate(completedAtUtc.Value, localTimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;

    public static string FormatCompletedDateFriendly(DateTimeOffset? completedAtUtc, TimeZoneInfo? localTimeZone = null) =>
        completedAtUtc.HasValue
            ? ToLocalCompletedDate(completedAtUtc.Value, localTimeZone).ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
            : string.Empty;

    public static string SanitizeSingleLineText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var normalized = raw.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (normalized.Contains("  ", StringComparison.Ordinal))
            normalized = normalized.Replace("  ", " ", StringComparison.Ordinal);
        return normalized;
    }
}

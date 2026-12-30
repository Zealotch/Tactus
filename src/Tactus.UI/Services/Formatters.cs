using System.Globalization;

namespace Tactus.UI.Services;

public static class Formatters
{
    public static string FormatDuration(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        if (hours > 0)
            return $"{hours}h {minutes}m";
        if (minutes > 0)
            return $"{minutes}m";
        return $"{seconds}s";
    }

    public static string FormatSessionDuration(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "< 1m";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        if (hours > 0)
            return $"{hours}h {minutes}m";
        if (minutes > 0)
            return $"{minutes}m {seconds}s";
        return $"{seconds}s";
    }

    public static string FormatLiveSessionDuration(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0s";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        if (hours > 0)
            return $"{hours}h {minutes:D2}m {seconds:D2}s";
        if (minutes > 0)
            return $"{minutes}m {seconds:D2}s";
        return $"{seconds}s";
    }

    public static string FormatUptime(TimeSpan uptime)
    {
        if (uptime < TimeSpan.Zero)
            uptime = TimeSpan.Zero;

        var totalDays = (int)uptime.TotalDays;
        if (totalDays > 0)
            return $"{totalDays}d {uptime.Hours}h {uptime.Minutes}m";
        if (uptime.Hours > 0)
            return $"{uptime.Hours}h {uptime.Minutes}m {uptime.Seconds}s";
        if (uptime.Minutes > 0)
            return $"{uptime.Minutes}m {uptime.Seconds}s";
        return $"{uptime.Seconds}s";
    }

    public static string FormatLastPlayed(DateTimeOffset? lastPlayedUtc, DateTimeOffset? referenceLocal = null)
    {
        if (!lastPlayedUtc.HasValue)
            return "Never";

        var local = lastPlayedUtc.Value.ToLocalTime();
        var now = referenceLocal ?? DateTimeOffset.Now;
        var dayDiff = (now.Date - local.Date).Days;

        if (dayDiff == 0)
            return "Today";
        if (dayDiff == 1)
            return "Yesterday";
        if (dayDiff > 1 && dayDiff < 14)
            return $"{dayDiff}d ago";

        return local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string FormatLocalDateTime(DateTimeOffset? utc)
    {
        if (!utc.HasValue)
            return "—";

        return utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{(long)value} B"
            : $"{value.ToString("0.##", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }
}

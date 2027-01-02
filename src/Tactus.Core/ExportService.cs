using System.Globalization;
using System.Text;

namespace Tactus.Core;

public sealed class ExportService
{
    private readonly TactusDb _db;
    private readonly ISystemClock _systemClock;
    private readonly TimeZoneInfo _localTimeZone;

    public ExportService(TactusDb db, ISystemClock? systemClock = null, TimeZoneInfo? localTimeZone = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _systemClock = systemClock ?? new SystemClock();
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
    }

    public string ExportSessionsCsv(bool includeHidden = false)
    {
        var sb = new StringBuilder();
        sb.Append("GameName,Developer,Status,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,SessionStatus,EndReason,Note\r\n");

        var includeHiddenParam = includeHidden ? 1L : 0L;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT g.DisplayName, g.Developer, g.Status,
                   s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen, s.EndReason, s.Note
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
            ORDER BY s.StartedAtUtc DESC, s.Id DESC;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var gameName = reader.GetString(0);
            var developer = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            var gameStatus = reader.GetString(2);
            var startedUtc = DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
            var endedUtc = DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
            var durationSeconds = reader.GetInt64(5);
            var isOpen = reader.GetInt64(6) != 0;
            var endReason = reader.IsDBNull(7) ? string.Empty : reader.GetString(7);
            var note = reader.IsDBNull(8) ? string.Empty : reader.GetString(8);

            var startedLocal = TimeZoneInfo.ConvertTime(startedUtc, _localTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var endedLocal = TimeZoneInfo.ConvertTime(endedUtc, _localTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            sb.Append(EscapeCsv(gameName)).Append(',');
            sb.Append(EscapeCsv(developer)).Append(',');
            sb.Append(EscapeCsv(gameStatus)).Append(',');
            sb.Append(EscapeCsv(startedLocal)).Append(',');
            sb.Append(EscapeCsv(endedLocal)).Append(',');
            sb.Append(durationSeconds.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(EscapeCsv(FormatDuration(durationSeconds))).Append(',');
            sb.Append(isOpen ? "Open" : "Closed").Append(',');
            sb.Append(EscapeCsv(endReason)).Append(',');
            sb.Append(EscapeCsv(note)).Append("\r\n");
        }

        return sb.ToString();
    }

    public string ExportSummaryMarkdown(bool includeHidden = false)
    {
        var nowUtc = _systemClock.UtcNow.ToUniversalTime();
        var generatedLocal = TimeZoneInfo.ConvertTime(nowUtc, _localTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var stats = _db.GetGlobalOverviewStats(includeHidden, nowUtc, _localTimeZone);
        var summaries = _db.GetGameSummaries(includeHidden)
            .OrderByDescending(g => g.TotalSeconds)
            .ThenBy(g => g.Game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("# Tactus Playtime Summary");
        sb.AppendLine();
        sb.AppendLine($"Generated: {generatedLocal} ({(includeHidden ? "All games including hidden" : "Visible library")})");
        sb.AppendLine();
        sb.AppendLine("## Global Overview");
        sb.AppendLine();
        sb.AppendLine($"- **Total Playtime:** {FormatDuration(stats.TotalPlaytimeSeconds)} (Recorded: {FormatDuration(stats.TotalRecordedSeconds)}, Manual Offset: {FormatDuration(stats.TotalManualOffsetSeconds)})");
        sb.AppendLine($"- **Last 7 Days:** {FormatDuration(stats.Last7DaysSeconds)}");
        sb.AppendLine($"- **Last 30 Days:** {FormatDuration(stats.Last30DaysSeconds)}");
        sb.AppendLine($"- **Active Days (30D):** {stats.ActiveDaysLast30Days}");
        sb.AppendLine($"- **Total Sessions:** {stats.TotalSessionCount}");
        sb.AppendLine($"- **Played Games:** {stats.PlayedGamesCount}");
        sb.AppendLine();
        sb.AppendLine("## Games");
        sb.AppendLine();
        sb.AppendLine("| Game | Developer | Status | Total Playtime | Recorded | Offset | Last Played |");
        sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | --- |");

        foreach (var item in summaries)
        {
            var lastPlayed = item.LastPlayedUtc.HasValue
                ? TimeZoneInfo.ConvertTime(item.LastPlayedUtc.Value, _localTimeZone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "Never";

            sb.Append("| ");
            sb.Append(EscapeMarkdownCell(item.Game.DisplayName)).Append(" | ");
            sb.Append(EscapeMarkdownCell(item.Game.Developer ?? "—")).Append(" | ");
            sb.Append(item.Game.Status.ToDbString()).Append(" | ");
            sb.Append(FormatDuration(item.TotalSeconds)).Append(" | ");
            sb.Append(FormatDuration(item.RecordedSeconds)).Append(" | ");
            sb.Append(FormatDuration(item.Game.ManualOffsetSeconds)).Append(" | ");
            sb.Append(lastPlayed).AppendLine(" |");
        }

        return sb.ToString();
    }

    public string ExportPeriodRecapMarkdown(PeriodRecap recap, string periodLabel)
    {
        ArgumentNullException.ThrowIfNull(recap);
        var label = string.IsNullOrWhiteSpace(periodLabel)
            ? $"{recap.StartDateLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} – {recap.EndDateLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            : periodLabel.Trim();

        var sb = new StringBuilder();
        sb.AppendLine($"# Tactus Period Recap — {label}");
        sb.AppendLine();
        sb.AppendLine($"Range: {recap.StartDateLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} to {recap.EndDateLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        sb.AppendLine();
        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine($"- **Total Playtime:** {FormatDuration(recap.TotalSeconds)}");
        sb.AppendLine($"- **Active Days:** {recap.ActiveDays} / {recap.TotalDaysInPeriod}");
        sb.AppendLine($"- **Sessions:** {recap.SessionCount}");
        sb.AppendLine($"- **Average Session:** {(recap.SessionCount > 0 ? FormatDuration(recap.AverageSessionSeconds) : "—")}");

        var longestText = recap.SessionCount > 0 && recap.LongestSessionGameName is not null
            ? $"{FormatDuration(recap.LongestSessionSeconds)} ({EscapeMarkdownCell(recap.LongestSessionGameName)}{(recap.LongestSessionDateLocal.HasValue ? $", {recap.LongestSessionDateLocal.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" : string.Empty)})"
            : "—";
        sb.AppendLine($"- **Longest Session:** {longestText}");

        var streakText = recap.LongestStreakDays > 0
            ? $"{recap.LongestStreakDays} {(recap.LongestStreakDays == 1 ? "day" : "days")}"
            : "—";
        sb.AppendLine($"- **Longest Streak:** {streakText}");

        var peakDayText = recap.PeakDayDateLocal.HasValue && recap.PeakDaySeconds > 0
            ? $"{recap.PeakDayDateLocal.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ({FormatDuration(recap.PeakDaySeconds)})"
            : "—";
        sb.AppendLine($"- **Peak Day:** {peakDayText}");

        var peakHourText = recap.PeakHour.HasValue
            ? $"{recap.PeakHour.Value.ToString("D2", CultureInfo.InvariantCulture)}:00–{recap.PeakHour.Value.ToString("D2", CultureInfo.InvariantCulture)}:59"
            : "—";
        sb.AppendLine($"- **Peak Hour:** {peakHourText}");
        sb.AppendLine();
        sb.AppendLine("## Weekly Rhythm (Mon–Sun)");
        sb.AppendLine();
        sb.AppendLine("| Day | Playtime | Sessions | Share |");
        sb.AppendLine("| --- | ---: | ---: | ---: |");

        foreach (var day in recap.DayOfWeekBreakdown)
        {
            sb.Append("| ");
            sb.Append(FormatShortWeekday(day.DayOfWeek)).Append(" | ");
            sb.Append(FormatDuration(day.TotalSeconds)).Append(" | ");
            sb.Append(day.SessionCount.ToString(CultureInfo.InvariantCulture)).Append(" | ");
            sb.Append(FormatSharePercent(day.ShareRatio)).AppendLine(" |");
        }

        sb.AppendLine();
        sb.AppendLine("## Time of Day");
        sb.AppendLine();
        sb.AppendLine("| Block | Playtime | Sessions | Share |");
        sb.AppendLine("| --- | ---: | ---: | ---: |");

        (string Label, int StartHour, int EndHour)[] timeBlocks =
        [
            ("Night (00–05)", 0, 5),
            ("Morning (06–11)", 6, 11),
            ("Afternoon (12–17)", 12, 17),
            ("Evening (18–23)", 18, 23)
        ];

        foreach (var block in timeBlocks)
        {
            long blockSeconds = 0;
            int blockSessions = 0;
            foreach (var h in recap.HourlyBreakdown)
            {
                if (h.Hour >= block.StartHour && h.Hour <= block.EndHour)
                {
                    blockSeconds += h.TotalSeconds;
                    blockSessions += h.SessionCount;
                }
            }

            var blockShare = recap.TotalSeconds > 0 ? (double)blockSeconds / recap.TotalSeconds : 0.0;
            sb.Append("| ");
            sb.Append(block.Label).Append(" | ");
            sb.Append(FormatDuration(blockSeconds)).Append(" | ");
            sb.Append(blockSessions.ToString(CultureInfo.InvariantCulture)).Append(" | ");
            sb.Append(FormatSharePercent(blockShare)).AppendLine(" |");
        }

        sb.AppendLine();
        sb.AppendLine("## Top Games");
        sb.AppendLine();

        if (recap.TopGames.Count == 0)
        {
            sb.AppendLine("_No sessions recorded in this period._");
        }
        else
        {
            sb.AppendLine("| # | Game | Playtime | Sessions | Share |");
            sb.AppendLine("| ---: | --- | ---: | ---: | ---: |");
            for (int i = 0; i < recap.TopGames.Count; i++)
            {
                var g = recap.TopGames[i];
                sb.Append("| ");
                sb.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(" | ");
                sb.Append(EscapeMarkdownCell(g.DisplayName)).Append(" | ");
                sb.Append(FormatDuration(g.DurationSeconds)).Append(" | ");
                sb.Append(g.SessionCount.ToString(CultureInfo.InvariantCulture)).Append(" | ");
                sb.Append(FormatSharePercent(g.ShareRatio)).AppendLine(" |");
            }
        }

        return sb.ToString();
    }

    private static string FormatShortWeekday(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Mon",
        DayOfWeek.Tuesday => "Tue",
        DayOfWeek.Wednesday => "Wed",
        DayOfWeek.Thursday => "Thu",
        DayOfWeek.Friday => "Fri",
        DayOfWeek.Saturday => "Sat",
        DayOfWeek.Sunday => "Sun",
        _ => day.ToString()
    };

    private static string FormatSharePercent(double ratio) => ratio switch
    {
        <= 0 => "0%",
        < 0.005 => "<1%",
        _ => $"{Math.Round(ratio * 100).ToString("0", CultureInfo.InvariantCulture)}%"
    };

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (value.Contains(',') || value.Contains('"') || value.Contains('\r') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

        return value;
    }

    private static string EscapeMarkdownCell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "—";

        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal);
    }

    private static string FormatDuration(long totalSeconds)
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
}

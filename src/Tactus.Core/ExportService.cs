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
        sb.Append("GameName,Developer,Status,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,SessionStatus,EndReason\r\n");

        var includeHiddenParam = includeHidden ? 1L : 0L;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT g.DisplayName, g.Developer, g.Status,
                   s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen, s.EndReason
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
            sb.Append(EscapeCsv(endReason)).Append("\r\n");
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

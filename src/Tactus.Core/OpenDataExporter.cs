using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tactus.Core;

public static class OpenDataExporter
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void ExportSessionsCsv(
        TactusDb db,
        string outputPath,
        bool includeHidden = true,
        TimeZoneInfo? localTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var gamesById = db.GetAllGames().ToDictionary(static g => g.Id);
        var sessions = db.GetAllSessions()
            .OrderByDescending(static s => s.StartedAtUtc)
            .ThenByDescending(static s => s.Id)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("SessionId,GameName,StartedAtUtc,EndedAtUtc,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,Status,Note");

        foreach (var session in sessions)
        {
            if (!gamesById.TryGetValue(session.GameId, out var game))
                continue;

            if (!includeHidden && game.IsHidden)
                continue;

            var startedUtc = session.StartedAtUtc.ToUniversalTime();
            var endedUtc = session.EndedAtUtc.ToUniversalTime();
            var startedLocal = TimeZoneInfo.ConvertTime(startedUtc, tz);
            var endedLocal = TimeZoneInfo.ConvertTime(endedUtc, tz);
            var sessionStatus = session.IsOpen
                ? "Open"
                : session.EndReason?.ToDbString() ?? "Closed";

            sb.Append(session.Id.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsvField(game.DisplayName));
            sb.Append(',');
            sb.Append(EscapeCsvField(startedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
            sb.Append(',');
            sb.Append(EscapeCsvField(endedUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));
            sb.Append(',');
            sb.Append(EscapeCsvField(startedLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            sb.Append(',');
            sb.Append(EscapeCsvField(endedLocal.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            sb.Append(',');
            sb.Append(session.DurationSeconds.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(EscapeCsvField(FormatDurationCompact(session.DurationSeconds)));
            sb.Append(',');
            sb.Append(EscapeCsvField(sessionStatus));
            sb.Append(',');
            sb.AppendLine(EscapeCsvField(session.Note ?? string.Empty));
        }

        WriteTextAtomically(outputPath, sb.ToString(), Utf8WithBom);
    }

    public static void ExportFullArchiveJson(
        TactusDb db,
        string outputPath,
        string appVersion = TactusAppVersion.Fallback,
        DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var games = db.GetAllGames();
        var allRules = db.GetAllRules();
        var rulesByGame = allRules
            .GroupBy(static r => r.GameId)
            .ToDictionary(static g => g.Key, static g => g.ToList());
        var gamesById = games.ToDictionary(static g => g.Id);
        var sessions = db.GetAllSessions()
            .OrderByDescending(static s => s.StartedAtUtc)
            .ThenByDescending(static s => s.Id)
            .ToList();

        var archiveGames = new List<OpenDataArchiveGame>(games.Count);
        foreach (var game in games)
        {
            var rules = rulesByGame.TryGetValue(game.Id, out var rList)
                ? rList.Select(static r => new OpenDataArchiveRule
                {
                    Id = r.Id,
                    MatchMode = r.MatchMode,
                    ExeName = r.ExeName,
                    ExePath = r.ExePath,
                    TitleRegex = r.TitleRegex
                }).ToList()
                : [];

            archiveGames.Add(new OpenDataArchiveGame
            {
                Id = game.Id,
                DisplayName = game.DisplayName,
                Developer = game.Developer,
                Status = game.Status,
                PersonalRating = game.PersonalRating,
                CompletedAtUtc = game.CompletedAtUtc,
                ManualOffsetSeconds = game.ManualOffsetSeconds,
                Tags = LibraryFilter.ParseTags(game.TagsCsv).ToList(),
                Notes = game.Notes,
                IsHidden = game.IsHidden,
                IsTrackingPaused = game.IsTrackingPaused,
                CreatedAtUtc = game.CreatedAtUtc,
                Rules = rules
            });
        }

        var archiveSessions = new List<OpenDataArchiveSession>(sessions.Count);
        foreach (var session in sessions)
        {
            var gameName = gamesById.TryGetValue(session.GameId, out var g) ? g.DisplayName : $"Game #{session.GameId}";
            archiveSessions.Add(new OpenDataArchiveSession
            {
                Id = session.Id,
                GameId = session.GameId,
                GameName = gameName,
                StartedAtUtc = session.StartedAtUtc,
                EndedAtUtc = session.EndedAtUtc,
                DurationSeconds = session.DurationSeconds,
                IsOpen = session.IsOpen,
                EndReason = session.EndReason,
                Note = session.Note
            });
        }

        var tierListRecords = db.GetAllTierLists();
        var archiveTierLists = new List<OpenDataArchiveTierList>(tierListRecords.Count);
        foreach (var record in tierListRecords)
        {
            var detail = db.GetTierListDetail(record.Id);
            var entries = detail is not null
                ? detail.Entries.Select(e => new OpenDataArchiveTierEntry
                {
                    GameId = e.GameId,
                    GameName = gamesById.TryGetValue(e.GameId, out var g) ? g.DisplayName : $"Game #{e.GameId}",
                    TierKey = e.TierKey,
                    SortOrder = e.SortOrder
                }).ToList()
                : [];

            archiveTierLists.Add(new OpenDataArchiveTierList
            {
                Id = record.Id,
                Name = record.Name,
                CreatedAtUtc = record.CreatedAtUtc,
                UpdatedAtUtc = record.UpdatedAtUtc,
                Tiers = record.Tiers.ToList(),
                Entries = entries
            });
        }

        var payload = new OpenDataArchivePayload
        {
            ExportedAtUtc = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            AppVersion = string.IsNullOrWhiteSpace(appVersion) ? TactusAppVersion.Current : appVersion.Trim(),
            SchemaVersion = TactusDb.CurrentSchemaVersion,
            Games = archiveGames,
            Sessions = archiveSessions,
            TierLists = archiveTierLists
        };

        var json = JsonSerializer.Serialize(payload, TactusJsonContext.Default.OpenDataArchivePayload);
        WriteTextAtomically(outputPath, json, Utf8NoBom);
    }

    public static OpenDataArchivePayload? DeserializeArchiveJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize(json, TactusJsonContext.Default.OpenDataArchivePayload);
    }

    public static void ExportPlayLogMarkdown(
        TactusDb db,
        string outputPath,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz);

        var summaries = db.GetGameSummaries(includeHidden, utcNow: nowUtc);
        var sessionCountsByGame = db.GetAllSessions()
            .GroupBy(static s => s.GameId)
            .ToDictionary(static g => g.Key, static g => g.Count());

        long totalPlaytimeSeconds = 0;
        int totalSessions = 0;
        int completedCount = 0;
        foreach (var item in summaries)
        {
            totalPlaytimeSeconds += item.TotalSeconds;
            if (sessionCountsByGame.TryGetValue(item.Game.Id, out var c))
                totalSessions += c;
            if (item.Game.Status == GameStatus.Completed)
                completedCount++;
        }

        var sb = new StringBuilder();
        sb.AppendLine("# Tactus Play Log");
        sb.AppendLine();
        sb.AppendLine($"- **Exported:** {nowLocal.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} (Local)");
        sb.AppendLine($"- **Games:** {summaries.Count} ({completedCount} completed)");
        sb.AppendLine($"- **Total Playtime:** {FormatDurationSummary(totalPlaytimeSeconds)}");
        sb.AppendLine($"- **Total Sessions:** {totalSessions}");
        sb.AppendLine();

        sb.AppendLine("## Completed Games");
        sb.AppendLine();

        var completedGames = summaries
            .Where(static s => s.Game.Status == GameStatus.Completed)
            .OrderByDescending(static s => s.Game.CompletedAtUtc.HasValue)
            .ThenByDescending(static s => s.Game.CompletedAtUtc ?? DateTimeOffset.MinValue)
            .ThenBy(static s => s.Game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (completedGames.Count == 0)
        {
            sb.AppendLine("_No completed games yet._");
            sb.AppendLine();
        }
        else
        {
            foreach (var item in completedGames)
            {
                var game = item.Game;
                sb.AppendLine($"### {game.DisplayName}");
                var metaParts = new List<string>();
                if (game.CompletedAtUtc.HasValue)
                {
                    var compLocal = DossierDisplayHelpers.ToLocalCompletedDateTime(game.CompletedAtUtc.Value, tz);
                    metaParts.Add($"**Completed:** {compLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
                }

                if (game.PersonalRating.HasValue)
                    metaParts.Add($"**Rating:** {DossierDisplayHelpers.FormatRatingOutOfTen(game.PersonalRating)}");

                metaParts.Add($"**Playtime:** {FormatDurationSummary(item.TotalSeconds)}");

                var tags = LibraryFilter.ParseTags(game.TagsCsv);
                if (tags.Count > 0)
                    metaParts.Add($"**Tags:** {string.Join(", ", tags)}");

                sb.AppendLine($"- {string.Join(" • ", metaParts)}");

                if (!string.IsNullOrWhiteSpace(game.Notes))
                {
                    sb.AppendLine();
                    var lines = game.Notes.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    foreach (var line in lines)
                        sb.AppendLine(string.IsNullOrWhiteSpace(line) ? ">" : $"> {line}");
                }

                sb.AppendLine();
            }
        }

        sb.AppendLine("## Library Overview");
        sb.AppendLine();
        sb.AppendLine("| Game | Status | Rating | Playtime | Sessions | Tags |");
        sb.AppendLine("| --- | --- | --- | ---: | ---: | --- |");

        var orderedLibrary = summaries
            .OrderByDescending(static s => s.TotalSeconds)
            .ThenBy(static s => s.Game.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in orderedLibrary)
        {
            var g = item.Game;
            var statusLabel = g.Status == GameStatus.OnHold ? "On Hold" : g.Status.ToDbString();
            var ratingLabel = g.PersonalRating.HasValue ? DossierDisplayHelpers.FormatRatingOutOfTen(g.PersonalRating) : "—";
            var playtimeLabel = FormatDurationSummary(item.TotalSeconds);
            var sessCount = sessionCountsByGame.TryGetValue(g.Id, out var sc) ? sc : 0;
            var tagsLabel = string.Join(", ", LibraryFilter.ParseTags(g.TagsCsv));
            if (string.IsNullOrEmpty(tagsLabel))
                tagsLabel = "—";

            sb.Append("| ");
            sb.Append(EscapeMarkdownCell(g.DisplayName));
            sb.Append(" | ");
            sb.Append(EscapeMarkdownCell(statusLabel));
            sb.Append(" | ");
            sb.Append(ratingLabel);
            sb.Append(" | ");
            sb.Append(playtimeLabel);
            sb.Append(" | ");
            sb.Append(sessCount.ToString(CultureInfo.InvariantCulture));
            sb.Append(" | ");
            sb.Append(EscapeMarkdownCell(tagsLabel));
            sb.AppendLine(" |");
        }

        WriteTextAtomically(outputPath, sb.ToString(), Utf8NoBom);
    }

    public static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private static string EscapeMarkdownCell(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value
            .Replace("\\", "\\\\")
            .Replace("|", "\\|")
            .Replace("\r\n", " ")
            .Replace("\n", " ")
            .Replace("\r", " ");
    }

    private static string FormatDurationCompact(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0s";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        if (hours > 0)
            return $"{hours}h {minutes}m {seconds}s";
        if (minutes > 0)
            return $"{minutes}m {seconds}s";
        return $"{seconds}s";
    }

    private static string FormatDurationSummary(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        if (hours > 0)
            return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        if (minutes > 0)
            return $"{minutes}m";
        return "< 1m";
    }

    private static void WriteTextAtomically(string targetPath, string content, Encoding encoding)
    {
        var fullTargetPath = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullTargetPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = $"{fullTargetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(fs, encoding))
            {
                writer.Write(content);
                writer.Flush();
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullTargetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }

            throw;
        }
    }
}

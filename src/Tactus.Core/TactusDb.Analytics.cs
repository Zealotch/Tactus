using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed partial class TactusDb
{
    public static long GetEffectiveSessionDurationSeconds(
        long storedDurationSeconds,
        DateTimeOffset startedAtUtc,
        bool isOpen,
        DateTimeOffset utcNow)
    {
        var stored = Math.Max(0L, storedDurationSeconds);
        if (!isOpen)
            return stored;

        var elapsed = (long)Math.Max(0, (utcNow.ToUniversalTime() - startedAtUtc.ToUniversalTime()).TotalSeconds);
        return Math.Max(stored, elapsed);
    }

    public LibrarySummary GetLibrarySummary(bool includeHidden = false, DateTimeOffset? utcNow = null)
    {
        var includeHiddenParam = includeHidden ? 1L : 0L;
        using var conn = OpenConnection();

        int gameCount = 0;
        long totalSeconds = 0;

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(g.ManualOffsetSeconds + COALESCE(s.ClosedRecorded, 0)), 0)
                FROM Games g
                LEFT JOIN (
                    SELECT GameId, SUM(DurationSeconds) AS ClosedRecorded
                    FROM Sessions
                    WHERE IsOpen = 0
                    GROUP BY GameId
                ) s ON s.GameId = g.Id
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                gameCount = (int)reader.GetInt64(0);
                totalSeconds = reader.GetInt64(1);
            }
        }

        using (var openCmd = conn.CreateCommand())
        {
            openCmd.CommandText = """
                SELECT s.StartedAtUtc, s.DurationSeconds
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE s.IsOpen = 1
                  AND (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            openCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = openCmd.ExecuteReader();
            while (reader.Read())
            {
                var startedUtc = ParseUtc(reader.GetString(0));
                var stored = reader.GetInt64(1);
                totalSeconds += utcNow.HasValue
                    ? GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen: true, utcNow.Value)
                    : Math.Max(0L, stored);
            }
        }

        return new LibrarySummary
        {
            GameCount = gameCount,
            TotalSeconds = totalSeconds
        };
    }


    public IReadOnlyList<GameSummary> GetGameSummaries(bool includeHidden = true, DateTimeOffset? utcNow = null)
    {
        var liveNowUtc = utcNow?.ToUniversalTime();
        using var conn = OpenConnection();

        var openSecondsByGame = new Dictionary<long, long>();
        using (var openCmd = conn.CreateCommand())
        {
            openCmd.CommandText = """
                SELECT GameId, StartedAtUtc, DurationSeconds
                FROM Sessions
                WHERE IsOpen = 1;
                """;
            using var openReader = openCmd.ExecuteReader();
            while (openReader.Read())
            {
                var gameId = openReader.GetInt64(0);
                var startedUtc = ParseUtc(openReader.GetString(1));
                var stored = openReader.GetInt64(2);
                var effective = liveNowUtc.HasValue
                    ? GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen: true, liveNowUtc.Value)
                    : Math.Max(0L, stored);
                if (openSecondsByGame.TryGetValue(gameId, out var prev))
                    openSecondsByGame[gameId] = prev + effective;
                else
                    openSecondsByGame[gameId] = effective;
            }
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = includeHidden
            ? """
              SELECT g.Id, g.DisplayName, g.ExePath, g.ExeName, g.TitleRegex, g.Developer,
                     g.ManualOffsetSeconds, g.Status, g.TagsCsv, g.Notes, g.IconCachePath, g.IsHidden, g.CreatedAtUtc,
                     g.InstallSizeBytes, g.InstallSizeUpdatedAtUtc, g.IsTrackingPaused, g.MatchMode, g.CompletedAtUtc, g.PersonalRating, g.FirstPlayedOverrideUtc,
                     COALESCE(SUM(CASE WHEN s.IsOpen = 0 THEN s.DurationSeconds ELSE 0 END), 0),
                     MAX(s.EndedAtUtc),
                     COALESCE(MAX(s.IsOpen), 0)
              FROM Games g
              LEFT JOIN Sessions s ON s.GameId = g.Id
              GROUP BY g.Id
              ORDER BY g.Id ASC;
              """
            : """
              SELECT g.Id, g.DisplayName, g.ExePath, g.ExeName, g.TitleRegex, g.Developer,
                     g.ManualOffsetSeconds, g.Status, g.TagsCsv, g.Notes, g.IconCachePath, g.IsHidden, g.CreatedAtUtc,
                     g.InstallSizeBytes, g.InstallSizeUpdatedAtUtc, g.IsTrackingPaused, g.MatchMode, g.CompletedAtUtc, g.PersonalRating, g.FirstPlayedOverrideUtc,
                     COALESCE(SUM(CASE WHEN s.IsOpen = 0 THEN s.DurationSeconds ELSE 0 END), 0),
                     MAX(s.EndedAtUtc),
                     COALESCE(MAX(s.IsOpen), 0)
              FROM Games g
              LEFT JOIN Sessions s ON s.GameId = g.Id
              WHERE g.IsHidden = 0
              GROUP BY g.Id
              ORDER BY g.Id ASC;
              """;

        using var reader = cmd.ExecuteReader();
        var list = new List<GameSummary>();
        while (reader.Read())
        {
            var game = ReadGame(reader);
            var closedRecorded = reader.GetInt64(20);
            var isPlaying = reader.GetInt64(22) != 0;
            var openRecorded = openSecondsByGame.TryGetValue(game.Id, out var o) ? o : 0L;
            var lastPlayed = reader.IsDBNull(21) ? (DateTimeOffset?)null : ParseUtc(reader.GetString(21));
            if (isPlaying && liveNowUtc.HasValue && (!lastPlayed.HasValue || liveNowUtc.Value > lastPlayed.Value))
                lastPlayed = liveNowUtc.Value;

            list.Add(new GameSummary
            {
                Game = game,
                RecordedSeconds = closedRecorded + openRecorded,
                LastPlayedUtc = lastPlayed,
                IsCurrentlyPlaying = isPlaying
            });
        }

        return list;
    }

    public GameDetailStats GetGameDetailStats(long gameId, DateTimeOffset utcNow)
    {
        var nowUtc = utcNow.ToUniversalTime();
        var cutoff7 = nowUtc.AddDays(-7);
        var cutoff30 = nowUtc.AddDays(-30);

        using var conn = OpenConnection();

        DateTimeOffset? firstPlayedOverrideUtc = null;
        using (var overrideCmd = conn.CreateCommand())
        {
            overrideCmd.CommandText = "SELECT FirstPlayedOverrideUtc FROM Games WHERE Id = @gameId;";
            overrideCmd.Parameters.AddWithValue("@gameId", gameId);
            var scalar = overrideCmd.ExecuteScalar();
            if (scalar is string str && !string.IsNullOrWhiteSpace(str))
                firstPlayedOverrideUtc = ParseUtc(str);
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen
            FROM Sessions
            WHERE GameId = @gameId;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);

        long recorded = 0;
        DateTimeOffset? earliestSessionUtc = null;
        DateTimeOffset? lastPlayedUtc = null;
        int count = 0;
        long longest = 0;
        long last7 = 0;
        long last30 = 0;
        bool isPlaying = false;

        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var startedAtUtc = ParseUtc(reader.GetString(0));
                var endedAtUtc = ParseUtc(reader.GetString(1));
                var storedDuration = reader.GetInt64(2);
                var isOpen = reader.GetInt64(3) != 0;

                var effectiveDuration = GetEffectiveSessionDurationSeconds(storedDuration, startedAtUtc, isOpen, nowUtc);
                var effectiveEndedUtc = isOpen && nowUtc > endedAtUtc ? nowUtc : endedAtUtc;

                recorded += effectiveDuration;
                count++;
                if (effectiveDuration > longest)
                    longest = effectiveDuration;
                if (!earliestSessionUtc.HasValue || startedAtUtc < earliestSessionUtc.Value)
                    earliestSessionUtc = startedAtUtc;
                if (!lastPlayedUtc.HasValue || effectiveEndedUtc > lastPlayedUtc.Value)
                    lastPlayedUtc = effectiveEndedUtc;
                if (effectiveEndedUtc >= cutoff7)
                    last7 += effectiveDuration;
                if (effectiveEndedUtc >= cutoff30)
                    last30 += effectiveDuration;
                if (isOpen)
                    isPlaying = true;
            }
        }

        var isPossibleBootstrapper = EvaluatePossibleBootstrapper(conn, gameId);
        var effectiveFirstPlayedUtc = firstPlayedOverrideUtc ?? earliestSessionUtc;

        return new GameDetailStats
        {
            RecordedSeconds = recorded,
            FirstPlayedUtc = effectiveFirstPlayedUtc,
            EarliestSessionUtc = earliestSessionUtc,
            IsFirstPlayedOverridden = firstPlayedOverrideUtc.HasValue,
            LastPlayedUtc = lastPlayedUtc,
            SessionCount = count,
            AverageSessionSeconds = count > 0 ? recorded / count : 0,
            LongestSessionSeconds = longest,
            Last7DaysSeconds = last7,
            Last30DaysSeconds = last30,
            IsCurrentlyPlaying = isPlaying,
            IsPossibleBootstrapper = isPossibleBootstrapper
        };
    }

    private static bool EvaluatePossibleBootstrapper(SqliteConnection conn, long gameId)
    {
        var normalReason = SessionEndReason.Normal.ToDbString();

        using (var aggCmd = conn.CreateCommand())
        {
            aggCmd.CommandText = """
                SELECT COUNT(*), COALESCE(MAX(DurationSeconds), 0)
                FROM Sessions
                WHERE GameId = @gameId AND IsOpen = 0 AND EndReason = @normal;
                """;
            aggCmd.Parameters.AddWithValue("@gameId", gameId);
            aggCmd.Parameters.AddWithValue("@normal", normalReason);

            using var reader = aggCmd.ExecuteReader();
            if (!reader.Read())
                return false;

            var normalCount = reader.GetInt64(0);
            var maxNormalDuration = reader.GetInt64(1);
            if (normalCount < 3 || maxNormalDuration >= 120)
                return false;
        }

        using var recentCmd = conn.CreateCommand();
        recentCmd.CommandText = """
            SELECT DurationSeconds
            FROM Sessions
            WHERE GameId = @gameId AND IsOpen = 0 AND EndReason = @normal
            ORDER BY StartedAtUtc DESC, Id DESC
            LIMIT 3;
            """;
        recentCmd.Parameters.AddWithValue("@gameId", gameId);
        recentCmd.Parameters.AddWithValue("@normal", normalReason);

        int checkedCount = 0;
        using var recentReader = recentCmd.ExecuteReader();
        while (recentReader.Read())
        {
            checkedCount++;
            if (recentReader.GetInt64(0) >= 20)
                return false;
        }

        return checkedCount == 3;
    }

    public GlobalOverviewStats GetGlobalOverviewStats(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var cutoff7 = nowUtc.AddDays(-7);
        var cutoff30 = nowUtc.AddDays(-30);
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();

        long totalManualOffset = 0;
        var gameTotals = new Dictionary<long, long>();

        using (var gamesCmd = conn.CreateCommand())
        {
            gamesCmd.CommandText = """
                SELECT Id, ManualOffsetSeconds
                FROM Games
                WHERE (@includeHidden = 1 OR IsHidden = 0);
                """;
            gamesCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = gamesCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var offset = reader.GetInt64(1);
                totalManualOffset += offset;
                gameTotals[gameId] = offset;
            }
        }

        long totalRecorded = 0;
        int totalSessionCount = 0;
        long last7Seconds = 0;
        long last30Seconds = 0;
        var activeDays = new HashSet<DateOnly>();

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT s.GameId, s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var startedAtUtc = ParseUtc(reader.GetString(1));
                var endedAtUtc = ParseUtc(reader.GetString(2));
                var storedDuration = reader.GetInt64(3);
                var isOpen = reader.GetInt64(4) != 0;

                var duration = GetEffectiveSessionDurationSeconds(storedDuration, startedAtUtc, isOpen, nowUtc);
                var effectiveEndedUtc = isOpen && nowUtc > endedAtUtc ? nowUtc : endedAtUtc;

                totalRecorded += duration;
                totalSessionCount++;
                if (gameTotals.TryGetValue(gameId, out var prevTotal))
                    gameTotals[gameId] = prevTotal + duration;

                if (effectiveEndedUtc >= cutoff30)
                {
                    if (effectiveEndedUtc >= cutoff7)
                        last7Seconds += duration;

                    last30Seconds += duration;
                    var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedAtUtc, tz).DateTime);
                    activeDays.Add(localDate);
                }
            }
        }

        int playedGamesCount = 0;
        foreach (var total in gameTotals.Values)
        {
            if (total > 0)
                playedGamesCount++;
        }

        return new GlobalOverviewStats
        {
            TotalRecordedSeconds = totalRecorded,
            TotalManualOffsetSeconds = totalManualOffset,
            Last7DaysSeconds = last7Seconds,
            Last30DaysSeconds = last30Seconds,
            TotalSessionCount = totalSessionCount,
            ActiveDaysLast30Days = activeDays.Count,
            PlayedGamesCount = playedGamesCount
        };
    }

    public IReadOnlyList<DailyActivityPoint> GetDailyActivity(
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        bool includeHidden = false,
        TimeZoneInfo? localTimeZone = null,
        DateTimeOffset? utcNow = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var liveNowUtc = utcNow?.ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var totalsByDate = new Dictionary<DateOnly, (long Seconds, int Count, Dictionary<long, (long Seconds, string Name)> ByGame)>();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.StartedAtUtc, s.DurationSeconds, s.IsOpen, g.Id, g.DisplayName
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
              AND s.StartedAtUtc >= @startBound
              AND s.StartedAtUtc < @endBound;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
        cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedAtUtc = ParseUtc(reader.GetString(0));
            var storedDuration = reader.GetInt64(1);
            var isOpen = reader.GetInt64(2) != 0;
            var gameId = reader.GetInt64(3);
            var gameName = reader.GetString(4);
            var duration = liveNowUtc.HasValue
                ? GetEffectiveSessionDurationSeconds(storedDuration, startedAtUtc, isOpen, liveNowUtc.Value)
                : Math.Max(0L, storedDuration);
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedAtUtc, tz).DateTime);
            if (localDate < startDateLocal || localDate > endDateLocal)
                continue;

            if (!totalsByDate.TryGetValue(localDate, out var acc))
                acc = (0L, 0, new Dictionary<long, (long Seconds, string Name)>());

            if (acc.ByGame.TryGetValue(gameId, out var gAcc))
                acc.ByGame[gameId] = (gAcc.Seconds + duration, gAcc.Name);
            else
                acc.ByGame[gameId] = (duration, gameName);

            totalsByDate[localDate] = (acc.Seconds + duration, acc.Count + 1, acc.ByGame);
        }

        var dayCount = endDateLocal.DayNumber - startDateLocal.DayNumber + 1;
        var result = new List<DailyActivityPoint>(dayCount);
        for (int i = 0; i < dayCount; i++)
        {
            var date = startDateLocal.AddDays(i);
            if (totalsByDate.TryGetValue(date, out var acc))
            {
                long? topGameId = null;
                string? topGameName = null;
                long topSeconds = -1;
                foreach (var g in acc.ByGame)
                {
                    if (g.Value.Seconds > topSeconds ||
                        (g.Value.Seconds == topSeconds && string.Compare(g.Value.Name, topGameName, StringComparison.OrdinalIgnoreCase) < 0))
                    {
                        topSeconds = g.Value.Seconds;
                        topGameId = g.Key;
                        topGameName = g.Value.Name;
                    }
                }

                result.Add(new DailyActivityPoint
                {
                    Date = date,
                    TotalSeconds = acc.Seconds,
                    SessionCount = acc.Count,
                    TopGameId = topGameId,
                    TopGameName = topGameName
                });
            }
            else
            {
                result.Add(new DailyActivityPoint
                {
                    Date = date,
                    TotalSeconds = 0,
                    SessionCount = 0
                });
            }
        }

        return result;
    }

    public IReadOnlyList<TopGameEntry> GetTopGamesByPeriod(
        TimeframePeriod period,
        int limit = 10,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var cutoff = period == TimeframePeriod.Last7Days
            ? nowUtc.AddDays(-7)
            : period == TimeframePeriod.Last30Days
                ? nowUtc.AddDays(-30)
                : DateTimeOffset.MinValue;

        using var conn = OpenConnection();

        var totalsByGame = new Dictionary<long, (string Name, string? Icon, long Duration, int Sessions)>();

        if (period == TimeframePeriod.AllTime)
        {
            using var gamesCmd = conn.CreateCommand();
            gamesCmd.CommandText = """
                SELECT Id, DisplayName, IconCachePath, ManualOffsetSeconds
                FROM Games
                WHERE (@includeHidden = 1 OR IsHidden = 0);
                """;
            gamesCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var gReader = gamesCmd.ExecuteReader();
            while (gReader.Read())
            {
                totalsByGame[gReader.GetInt64(0)] = (
                    gReader.GetString(1),
                    gReader.IsDBNull(2) ? null : gReader.GetString(2),
                    gReader.GetInt64(3),
                    0);
            }
        }

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT g.Id, g.DisplayName, g.IconCachePath, s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var name = reader.GetString(1);
                var icon = reader.IsDBNull(2) ? null : reader.GetString(2);
                var startedUtc = ParseUtc(reader.GetString(3));
                var endedUtc = ParseUtc(reader.GetString(4));
                var stored = reader.GetInt64(5);
                var isOpen = reader.GetInt64(6) != 0;

                var effectiveEndedUtc = isOpen && nowUtc > endedUtc ? nowUtc : endedUtc;
                if (period != TimeframePeriod.AllTime && effectiveEndedUtc < cutoff)
                    continue;

                var duration = GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen, nowUtc);
                if (totalsByGame.TryGetValue(gameId, out var acc))
                    totalsByGame[gameId] = (acc.Name, acc.Icon, acc.Duration + duration, acc.Sessions + 1);
                else
                    totalsByGame[gameId] = (name, icon, duration, 1);
            }
        }

        var ranked = totalsByGame
            .Where(static kvp => kvp.Value.Duration > 0)
            .OrderByDescending(static kvp => kvp.Value.Duration)
            .ThenBy(static kvp => kvp.Value.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long totalPeriodDuration = 0;
        foreach (var kvp in ranked)
            totalPeriodDuration += kvp.Value.Duration;

        var result = new List<TopGameEntry>(Math.Min(limit, ranked.Count));
        for (int i = 0; i < ranked.Count && i < limit; i++)
        {
            var kvp = ranked[i];
            result.Add(new TopGameEntry
            {
                GameId = kvp.Key,
                DisplayName = kvp.Value.Name,
                IconCachePath = kvp.Value.Icon,
                DurationSeconds = kvp.Value.Duration,
                SessionCount = kvp.Value.Sessions,
                ShareRatio = totalPeriodDuration > 0 ? (double)kvp.Value.Duration / totalPeriodDuration : 0.0
            });
        }

        return result;
    }

    public IReadOnlyList<RecentActivityEntry> GetRecentSessionsAcrossGames(
        int limit = 15,
        bool includeHidden = false)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");

        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.GameId, g.DisplayName, g.IconCachePath, s.StartedAtUtc, s.DurationSeconds, s.IsOpen, s.EndReason
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
            ORDER BY s.StartedAtUtc DESC, s.Id DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        var list = new List<RecentActivityEntry>();
        while (reader.Read())
        {
            list.Add(new RecentActivityEntry
            {
                SessionId = reader.GetInt64(0),
                GameId = reader.GetInt64(1),
                GameName = reader.GetString(2),
                IconCachePath = reader.IsDBNull(3) ? null : reader.GetString(3),
                StartedAtUtc = ParseUtc(reader.GetString(4)),
                DurationSeconds = reader.GetInt64(5),
                IsOpen = reader.GetInt64(6) != 0,
                EndReason = reader.IsDBNull(7) ? null : EnumStorage.ParseSessionEndReason(reader.GetString(7))
            });
        }

        return list;
    }

    private static readonly DayOfWeek[] OrderedWeekdays =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
        DayOfWeek.Sunday
    ];

    public AvailableRecapPeriods GetAvailableRecapPeriods(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime((utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime(), tz);
        var years = new HashSet<int> { nowLocal.Year };
        var months = new HashSet<RecapMonthKey> { new(nowLocal.Year, nowLocal.Month) };
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.StartedAtUtc
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0);
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedUtc = ParseUtc(reader.GetString(0));
            var localDt = TimeZoneInfo.ConvertTime(startedUtc, tz).DateTime;
            years.Add(localDt.Year);
            months.Add(new RecapMonthKey(localDt.Year, localDt.Month));
        }

        return new AvailableRecapPeriods
        {
            Years = years.OrderByDescending(static y => y).ToList(),
            Months = months
                .OrderByDescending(static m => m.Year)
                .ThenByDescending(static m => m.Month)
                .ToList()
        };
    }

    public PeriodRecap GetPeriodRecap(
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        bool includeHidden = false,
        TimeZoneInfo? localTimeZone = null,
        DateTimeOffset? utcNow = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var liveNowUtc = utcNow?.ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var totalDaysInPeriod = endDateLocal.DayNumber - startDateLocal.DayNumber + 1;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        long totalSeconds = 0;
        int sessionCount = 0;
        long longestSessionSeconds = 0;
        long? longestSessionGameId = null;
        string? longestSessionGameName = null;
        DateOnly? longestSessionDateLocal = null;

        var dailySeconds = new Dictionary<DateOnly, long>();
        var weekdayTotals = new Dictionary<DayOfWeek, (long Seconds, int Count)>(7);
        foreach (var dow in OrderedWeekdays)
            weekdayTotals[dow] = (0, 0);

        var hourlyTotals = new (long Seconds, int Count)[24];
        var gameTotals = new Dictionary<long, (string DisplayName, string? IconCachePath, long Seconds, int Count)>();
        var todBucketGames = CreateTimeOfDayGameMaps();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.GameId, g.DisplayName, g.IconCachePath, s.StartedAtUtc, s.DurationSeconds, s.IsOpen
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
              AND s.StartedAtUtc >= @startBound
              AND s.StartedAtUtc < @endBound
            ORDER BY s.StartedAtUtc ASC, s.Id ASC;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
        cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var gameId = reader.GetInt64(0);
            var gameName = reader.GetString(1);
            var iconPath = reader.IsDBNull(2) ? null : reader.GetString(2);
            var startedUtc = ParseUtc(reader.GetString(3));
            var storedDuration = reader.GetInt64(4);
            var isOpen = reader.GetInt64(5) != 0;
            var duration = liveNowUtc.HasValue
                ? GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, liveNowUtc.Value)
                : Math.Max(0L, storedDuration);

            var localDt = TimeZoneInfo.ConvertTime(startedUtc, tz).DateTime;
            var localDate = DateOnly.FromDateTime(localDt);
            if (localDate < startDateLocal || localDate > endDateLocal)
                continue;

            totalSeconds += duration;
            sessionCount++;

            if (duration > longestSessionSeconds || (longestSessionGameId is null && duration >= 0))
            {
                longestSessionSeconds = duration;
                longestSessionGameId = gameId;
                longestSessionGameName = gameName;
                longestSessionDateLocal = localDate;
            }

            if (dailySeconds.TryGetValue(localDate, out var existingDay))
                dailySeconds[localDate] = existingDay + duration;
            else
                dailySeconds[localDate] = duration;

            var dow = localDate.DayOfWeek;
            var wd = weekdayTotals[dow];
            weekdayTotals[dow] = (wd.Seconds + duration, wd.Count + 1);

            var hour = localDt.Hour;
            var ht = hourlyTotals[hour];
            hourlyTotals[hour] = (ht.Seconds + duration, ht.Count + 1);

            AccumulateTimeOfDayGame(todBucketGames[GetTimeOfDayBucketIndex(hour)], gameId, gameName, iconPath, duration);

            if (gameTotals.TryGetValue(gameId, out var gt))
                gameTotals[gameId] = (gt.DisplayName, gt.IconCachePath, gt.Seconds + duration, gt.Count + 1);
            else
                gameTotals[gameId] = (gameName, iconPath, duration, 1);
        }

        var activeDates = new List<DateOnly>();
        DateOnly? peakDayDateLocal = null;
        long peakDaySeconds = 0;

        foreach (var kvp in dailySeconds.OrderBy(static k => k.Key))
        {
            if (kvp.Value <= 0)
                continue;

            activeDates.Add(kvp.Key);
            if (kvp.Value > peakDaySeconds)
            {
                peakDaySeconds = kvp.Value;
                peakDayDateLocal = kvp.Key;
            }
        }

        int longestStreakDays = 0;
        int currentStreak = 0;
        for (int i = 0; i < activeDates.Count; i++)
        {
            if (i == 0 || activeDates[i].DayNumber == activeDates[i - 1].DayNumber + 1)
                currentStreak++;
            else
                currentStreak = 1;

            if (currentStreak > longestStreakDays)
                longestStreakDays = currentStreak;
        }

        long maxWeekdaySeconds = 0;
        foreach (var dow in OrderedWeekdays)
        {
            if (weekdayTotals[dow].Seconds > maxWeekdaySeconds)
                maxWeekdaySeconds = weekdayTotals[dow].Seconds;
        }

        var breakdown = new List<WeekdayActivityEntry>(7);
        foreach (var dow in OrderedWeekdays)
        {
            var (sec, cnt) = weekdayTotals[dow];
            breakdown.Add(new WeekdayActivityEntry
            {
                DayOfWeek = dow,
                TotalSeconds = sec,
                SessionCount = cnt,
                ShareRatio = totalSeconds > 0 ? (double)sec / totalSeconds : 0.0,
                RelativeBarRatio = maxWeekdaySeconds > 0 ? (double)sec / maxWeekdaySeconds : 0.0
            });
        }

        long maxHourlySeconds = 0;
        int? peakHour = null;
        for (int h = 0; h < 24; h++)
        {
            if (hourlyTotals[h].Seconds > maxHourlySeconds)
            {
                maxHourlySeconds = hourlyTotals[h].Seconds;
                peakHour = h;
            }
        }

        var hourlyBreakdown = new List<HourlyActivityEntry>(24);
        var timeOfDaySeconds = new long[4];
        var timeOfDayCounts = new int[4];
        for (int h = 0; h < 24; h++)
        {
            var (sec, cnt) = hourlyTotals[h];
            hourlyBreakdown.Add(new HourlyActivityEntry
            {
                Hour = h,
                TotalSeconds = sec,
                SessionCount = cnt,
                RelativeBarRatio = maxHourlySeconds > 0 ? (double)sec / maxHourlySeconds : 0.0
            });

            var todIdx = GetTimeOfDayBucketIndex(h);
            timeOfDaySeconds[todIdx] += sec;
            timeOfDayCounts[todIdx] += cnt;
        }

        var timeOfDay = BuildTimeOfDayProfile(timeOfDaySeconds, timeOfDayCounts, todBucketGames);

        var topGames = gameTotals
            .Where(static kvp => kvp.Value.Seconds > 0)
            .OrderByDescending(static kvp => kvp.Value.Seconds)
            .ThenBy(static kvp => kvp.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .Select(kvp => new TopGameEntry
            {
                GameId = kvp.Key,
                DisplayName = kvp.Value.DisplayName,
                IconCachePath = kvp.Value.IconCachePath,
                DurationSeconds = kvp.Value.Seconds,
                SessionCount = kvp.Value.Count,
                ShareRatio = totalSeconds > 0 ? (double)kvp.Value.Seconds / totalSeconds : 0.0
            })
            .ToList();

        var completedGames = QueryCompletedGamesInRange(
            conn,
            startDateLocal,
            endDateLocal,
            includeHiddenParam,
            tz,
            gameId => gameTotals.TryGetValue(gameId, out var gt) ? gt.Seconds : 0L);

        return new PeriodRecap
        {
            StartDateLocal = startDateLocal,
            EndDateLocal = endDateLocal,
            TotalSeconds = totalSeconds,
            SessionCount = sessionCount,
            ActiveDays = activeDates.Count,
            TotalDaysInPeriod = totalDaysInPeriod,
            AverageSessionSeconds = sessionCount > 0 ? totalSeconds / sessionCount : 0,
            LongestSessionSeconds = longestSessionSeconds,
            LongestSessionGameId = longestSessionGameId,
            LongestSessionGameName = longestSessionGameName,
            LongestSessionDateLocal = longestSessionDateLocal,
            LongestStreakDays = longestStreakDays,
            PeakDayDateLocal = peakDayDateLocal,
            PeakDaySeconds = peakDaySeconds,
            DayOfWeekBreakdown = breakdown,
            HourlyBreakdown = hourlyBreakdown,
            PeakHour = peakHour,
            TimeOfDay = timeOfDay,
            TopGames = topGames,
            CompletedGames = completedGames
        };
    }

    private static List<AnnualCompletedGame> QueryCompletedGamesInRange(
        SqliteConnection conn,
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        long includeHiddenParam,
        TimeZoneInfo tz,
        Func<long, long> getPeriodPlaytimeSeconds)
    {
        var completedGames = new List<AnnualCompletedGame>();
        using var compCmd = conn.CreateCommand();
        compCmd.CommandText = """
            SELECT Id, DisplayName, CompletedAtUtc, PersonalRating, IconCachePath
            FROM Games
            WHERE Status = @completed
              AND CompletedAtUtc IS NOT NULL
              AND (@includeHidden = 1 OR IsHidden = 0);
            """;
        compCmd.Parameters.AddWithValue("@completed", GameStatus.Completed.ToDbString());
        compCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

        using var reader = compCmd.ExecuteReader();
        while (reader.Read())
        {
            var completedUtc = ParseUtc(reader.GetString(2));
            var completedLocal = DossierDisplayHelpers.ToLocalCompletedDateTime(completedUtc, tz);
            var completedDate = DateOnly.FromDateTime(completedLocal.DateTime);
            if (completedDate < startDateLocal || completedDate > endDateLocal)
                continue;

            var gameId = reader.GetInt64(0);
            var displayName = reader.GetString(1);
            double? rating = reader.IsDBNull(3) ? null : DossierDisplayHelpers.NormalizeRating(reader.GetDouble(3));
            string? iconPath = reader.IsDBNull(4) ? null : reader.GetString(4);

            completedGames.Add(new AnnualCompletedGame
            {
                GameId = gameId,
                DisplayName = displayName,
                IconPath = iconPath,
                CompletedAtLocal = completedLocal,
                PersonalRating = rating,
                YearPlaytimeSeconds = getPeriodPlaytimeSeconds(gameId)
            });
        }

        completedGames.Sort(static (a, b) =>
        {
            var cmp = b.CompletedAtLocal.CompareTo(a.CompletedAtLocal);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });

        return completedGames;
    }

    private static int GetTimeOfDayBucketIndex(int hour) => hour switch
    {
        >= 6 and < 12 => 0,
        >= 12 and < 18 => 1,
        >= 18 and < 24 => 2,
        _ => 3
    };

    private static Dictionary<long, (string DisplayName, string? IconCachePath, long Seconds, int Count)>[] CreateTimeOfDayGameMaps() =>
    [
        new Dictionary<long, (string, string?, long, int)>(),
        new Dictionary<long, (string, string?, long, int)>(),
        new Dictionary<long, (string, string?, long, int)>(),
        new Dictionary<long, (string, string?, long, int)>()
    ];

    private static void AccumulateTimeOfDayGame(
        Dictionary<long, (string DisplayName, string? IconCachePath, long Seconds, int Count)> map,
        long gameId,
        string displayName,
        string? iconCachePath,
        long duration)
    {
        if (map.TryGetValue(gameId, out var acc))
            map[gameId] = (acc.DisplayName, acc.IconCachePath ?? iconCachePath, acc.Seconds + duration, acc.Count + 1);
        else
            map[gameId] = (displayName, iconCachePath, duration, 1);
    }

    private static TimeOfDayProfile BuildTimeOfDayProfile(
        long[] bucketSeconds,
        int[] bucketCounts,
        Dictionary<long, (string DisplayName, string? IconCachePath, long Seconds, int Count)>[]? perBucketGames = null)
    {
        ReadOnlySpan<string> labels = ["Morning", "Afternoon", "Evening", "Late Night"];
        ReadOnlySpan<string> ranges = ["06:00–11:59", "12:00–17:59", "18:00–23:59", "00:00–05:59"];

        long totalSeconds = 0;
        int totalSessions = 0;
        long maxSeconds = 0;
        int peakIndex = -1;

        for (int i = 0; i < 4; i++)
        {
            totalSeconds += bucketSeconds[i];
            totalSessions += bucketCounts[i];
            if (bucketSeconds[i] > maxSeconds)
            {
                maxSeconds = bucketSeconds[i];
                peakIndex = i;
            }
        }

        var buckets = new List<TimeOfDayBucket>(4);
        for (int i = 0; i < 4; i++)
        {
            var topGames = new List<TimeOfDayBucketGame>();
            if (perBucketGames is not null && perBucketGames[i].Count > 0)
            {
                var ranked = perBucketGames[i]
                    .Where(static kvp => kvp.Value.Seconds > 0 || kvp.Value.Count > 0)
                    .OrderByDescending(static kvp => kvp.Value.Seconds)
                    .ThenByDescending(static kvp => kvp.Value.Count)
                    .ThenBy(static kvp => kvp.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Take(8)
                    .ToList();

                long bucketMaxGame = ranked.Count > 0 ? ranked[0].Value.Seconds : 0;
                foreach (var kvp in ranked)
                {
                    topGames.Add(new TimeOfDayBucketGame
                    {
                        GameId = kvp.Key,
                        DisplayName = kvp.Value.DisplayName,
                        IconCachePath = kvp.Value.IconCachePath,
                        DurationSeconds = kvp.Value.Seconds,
                        SessionCount = kvp.Value.Count,
                        SharePercent = bucketSeconds[i] > 0 ? (double)kvp.Value.Seconds * 100.0 / bucketSeconds[i] : 0.0,
                        BarRatio = bucketMaxGame > 0 ? (double)kvp.Value.Seconds / bucketMaxGame : 0.0
                    });
                }
            }

            buckets.Add(new TimeOfDayBucket
            {
                Label = labels[i],
                RangeText = ranges[i],
                TotalSeconds = bucketSeconds[i],
                SessionCount = bucketCounts[i],
                SharePercent = totalSeconds > 0 ? (double)bucketSeconds[i] * 100.0 / totalSeconds : 0.0,
                BarRatio = maxSeconds > 0 ? (double)bucketSeconds[i] / maxSeconds : 0.0,
                TopGames = topGames
            });
        }

        return new TimeOfDayProfile
        {
            Buckets = buckets,
            PeakBucketLabel = totalSessions > 0 && peakIndex >= 0 && maxSeconds > 0 ? labels[peakIndex] : null,
            TotalSeconds = totalSeconds
        };
    }

    public TimeOfDayProfile GetTimeOfDayProfile(
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var liveNowUtc = utcNow?.ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var bucketSeconds = new long[4];
        var bucketCounts = new int[4];
        var perBucketGames = CreateTimeOfDayGameMaps();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.StartedAtUtc, s.DurationSeconds, s.IsOpen, s.GameId, g.DisplayName, g.IconCachePath
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
              AND s.StartedAtUtc >= @startBound
              AND s.StartedAtUtc < @endBound;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
        cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedUtc = ParseUtc(reader.GetString(0));
            var storedDuration = reader.GetInt64(1);
            var isOpen = reader.GetInt64(2) != 0;
            var gameId = reader.GetInt64(3);
            var gameName = reader.GetString(4);
            var iconPath = reader.IsDBNull(5) ? null : reader.GetString(5);
            var duration = liveNowUtc.HasValue
                ? GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, liveNowUtc.Value)
                : Math.Max(0L, storedDuration);

            var localDt = TimeZoneInfo.ConvertTime(startedUtc, tz).DateTime;
            var localDate = DateOnly.FromDateTime(localDt);
            if (localDate < startDateLocal || localDate > endDateLocal)
                continue;

            var idx = GetTimeOfDayBucketIndex(localDt.Hour);
            bucketSeconds[idx] += duration;
            bucketCounts[idx]++;
            AccumulateTimeOfDayGame(perBucketGames[idx], gameId, gameName, iconPath, duration);
        }

        return BuildTimeOfDayProfile(bucketSeconds, bucketCounts, perBucketGames);
    }

    public MonthlyCalendarReport GetMonthlyCalendar(
        int year,
        int month,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        if (year < 1 || year > 9999)
            throw new ArgumentOutOfRangeException(nameof(year), "Year must be between 1 and 9999.");
        if (month < 1 || month > 12)
            throw new ArgumentOutOfRangeException(nameof(month), "Month must be between 1 and 12.");

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, tz).DateTime);
        var includeHiddenParam = includeHidden ? 1L : 0L;

        var firstOfMonth = new DateOnly(year, month, 1);
        var mondayOffset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        var gridStart = firstOfMonth.AddDays(-mondayOffset);
        var gridEnd = gridStart.AddDays(41);

        var startBoundUtc = new DateTimeOffset(gridStart.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(gridEnd.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var sessionsByDate = new Dictionary<DateOnly, List<CalendarDaySessionEntry>>();
        var gameMetaById = new Dictionary<long, (string DisplayName, string? IconCachePath, string? ExePath)>();
        long monthTotalSeconds = 0;
        int monthTotalSessions = 0;
        var monthActiveDays = new HashSet<DateOnly>();

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.GameId, g.DisplayName, s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen, s.EndReason, s.Note,
                   g.IconCachePath, g.ExePath
            FROM Sessions s
            INNER JOIN Games g ON g.Id = s.GameId
            WHERE (@includeHidden = 1 OR g.IsHidden = 0)
              AND s.StartedAtUtc >= @startBound
              AND s.StartedAtUtc < @endBound
            ORDER BY s.StartedAtUtc ASC, s.Id ASC;
            """;
        cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
        cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
        cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var sessionId = reader.GetInt64(0);
            var gameId = reader.GetInt64(1);
            var gameName = reader.GetString(2);
            var startedUtc = ParseUtc(reader.GetString(3));
            var endedUtc = ParseUtc(reader.GetString(4));
            var storedDuration = reader.GetInt64(5);
            var isOpen = reader.GetInt64(6) != 0;
            var endReason = reader.IsDBNull(7) ? (SessionEndReason?)null : EnumStorage.ParseSessionEndReason(reader.GetString(7));
            var note = reader.IsDBNull(8) ? null : reader.GetString(8);
            var iconCachePath = reader.IsDBNull(9) ? null : reader.GetString(9);
            var exePath = reader.IsDBNull(10) ? null : reader.GetString(10);

            var startedLocal = TimeZoneInfo.ConvertTime(startedUtc, tz);
            var localDate = DateOnly.FromDateTime(startedLocal.DateTime);
            if (localDate < gridStart || localDate > gridEnd)
                continue;

            gameMetaById.TryAdd(gameId, (gameName, iconCachePath, exePath));

            var duration = GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, nowUtc);
            var effectiveEndedUtc = isOpen ? startedUtc.AddSeconds(duration) : endedUtc;
            var endedLocal = TimeZoneInfo.ConvertTime(effectiveEndedUtc, tz);

            if (!sessionsByDate.TryGetValue(localDate, out var list))
            {
                list = [];
                sessionsByDate[localDate] = list;
            }

            list.Add(new CalendarDaySessionEntry
            {
                SessionId = sessionId,
                GameId = gameId,
                GameDisplayName = gameName,
                IconCachePath = iconCachePath,
                StartedAtLocal = startedLocal,
                EndedAtLocal = endedLocal,
                DurationSeconds = duration,
                IsOpen = isOpen,
                EndReason = endReason,
                Note = note
            });

            if (localDate.Year == year && localDate.Month == month)
            {
                monthTotalSeconds += duration;
                monthTotalSessions++;
                if (duration > 0)
                    monthActiveDays.Add(localDate);
            }
        }

        var days = new List<CalendarDayCell>(42);
        for (int i = 0; i < 42; i++)
        {
            var date = gridStart.AddDays(i);
            var isCurrentMonth = date.Year == year && date.Month == month;
            if (sessionsByDate.TryGetValue(date, out var daySessions))
            {
                long daySeconds = 0;
                var perGame = new Dictionary<long, (long Seconds, int Count, string Name)>();
                foreach (var s in daySessions)
                {
                    daySeconds += s.DurationSeconds;
                    if (perGame.TryGetValue(s.GameId, out var acc))
                        perGame[s.GameId] = (acc.Seconds + s.DurationSeconds, acc.Count + 1, acc.Name);
                    else
                        perGame[s.GameId] = (s.DurationSeconds, 1, s.GameDisplayName);
                }

                long? topGameId = null;
                string? topGameName = null;
                string? topGameIconCachePath = null;
                string? topGameExePath = null;
                if (perGame.Count > 0)
                {
                    var top = perGame
                        .OrderByDescending(static kvp => kvp.Value.Seconds)
                        .ThenByDescending(static kvp => kvp.Value.Count)
                        .ThenBy(static kvp => kvp.Value.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(static kvp => kvp.Key)
                        .First();

                    topGameId = top.Key;
                    if (gameMetaById.TryGetValue(top.Key, out var meta))
                    {
                        topGameName = meta.DisplayName;
                        topGameIconCachePath = meta.IconCachePath;
                        topGameExePath = meta.ExePath;
                    }
                    else
                    {
                        topGameName = top.Value.Name;
                    }
                }

                days.Add(new CalendarDayCell
                {
                    Date = date,
                    IsCurrentMonth = isCurrentMonth,
                    IsToday = date == todayLocal,
                    TotalSeconds = daySeconds,
                    SessionCount = daySessions.Count,
                    IntensityLevel = ComputeCalendarIntensityLevel(daySeconds),
                    TopGameId = topGameId,
                    TopGameName = topGameName,
                    TopGameIconCachePath = topGameIconCachePath,
                    TopGameExePath = topGameExePath,
                    DistinctGameCount = perGame.Count,
                    Sessions = daySessions
                });
            }
            else
            {
                days.Add(new CalendarDayCell
                {
                    Date = date,
                    IsCurrentMonth = isCurrentMonth,
                    IsToday = date == todayLocal,
                    TotalSeconds = 0,
                    SessionCount = 0,
                    IntensityLevel = 0,
                    DistinctGameCount = 0,
                    Sessions = []
                });
            }
        }

        return new MonthlyCalendarReport
        {
            Year = year,
            Month = month,
            TotalSeconds = monthTotalSeconds,
            TotalSessions = monthTotalSessions,
            ActiveDays = monthActiveDays.Count,
            Days = days
        };
    }

    private static int ComputeCalendarIntensityLevel(long totalSeconds) => totalSeconds switch
    {
        <= 0 => 0,
        < 1800 => 1,
        < 5400 => 2,
        < 10800 => 3,
        _ => 4
    };

    public IReadOnlyList<WeeklyActivityEntry> GetGameWeeklyActivity(long gameId, int weeks = 12, DateTimeOffset? utcNow = null)
    {
        if (weeks <= 0)
            throw new ArgumentOutOfRangeException(nameof(weeks), "Weeks must be positive.");

        var referenceUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var todayLocal = DateOnly.FromDateTime(referenceUtc.ToLocalTime().Date);
        var mondayOffset = ((int)todayLocal.DayOfWeek + 6) % 7;
        var currentWeekStart = todayLocal.AddDays(-mondayOffset);
        var oldestWeekStart = currentWeekStart.AddDays(-((weeks - 1) * 7));
        var endExclusiveLocal = currentWeekStart.AddDays(7);

        var totals = new long[weeks];
        var counts = new int[weeks];

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT StartedAtUtc, DurationSeconds, IsOpen
            FROM Sessions
            WHERE GameId = @gameId;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var startedUtc = ParseUtc(reader.GetString(0));
            var startedLocalDate = DateOnly.FromDateTime(startedUtc.ToLocalTime().Date);
            if (startedLocalDate < oldestWeekStart || startedLocalDate >= endExclusiveLocal)
                continue;

            var weekIndex = (startedLocalDate.DayNumber - oldestWeekStart.DayNumber) / 7;
            if (weekIndex < 0 || weekIndex >= weeks)
                continue;

            var duration = GetEffectiveSessionDurationSeconds(
                reader.GetInt64(1),
                startedUtc,
                reader.GetInt64(2) != 0,
                referenceUtc);

            totals[weekIndex] += duration;
            counts[weekIndex]++;
        }

        long maxSeconds = 0;
        int peakIndex = -1;
        for (int i = 0; i < weeks; i++)
        {
            if (totals[i] > maxSeconds)
            {
                maxSeconds = totals[i];
                peakIndex = i;
            }
        }

        var result = new List<WeeklyActivityEntry>(weeks);
        for (int i = 0; i < weeks; i++)
        {
            var weekStart = oldestWeekStart.AddDays(i * 7);
            result.Add(new WeeklyActivityEntry
            {
                WeekStartLocal = weekStart,
                WeekLabel = weekStart.ToString("MMM d", CultureInfo.InvariantCulture),
                TotalSeconds = totals[i],
                SessionCount = counts[i],
                RelativeBarRatio = maxSeconds > 0 ? (double)totals[i] / maxSeconds : 0.0,
                IsPeak = peakIndex == i && maxSeconds > 0
            });
        }

        return result;
    }

    public LibraryBreakdownSummary GetLibraryBreakdowns(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null)
    {
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();

        var games = new Dictionary<long, (GameStatus Status, string TagsCsv, long TotalSeconds)>();
        using (var gamesCmd = conn.CreateCommand())
        {
            gamesCmd.CommandText = """
                SELECT Id, Status, TagsCsv, ManualOffsetSeconds
                FROM Games
                WHERE (@includeHidden = 1 OR IsHidden = 0);
                """;
            gamesCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = gamesCmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var status = EnumStorage.ParseGameStatus(reader.GetString(1));
                var tagsCsv = reader.GetString(2);
                var offset = reader.GetInt64(3);
                games[id] = (status, tagsCsv, offset);
            }
        }

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT s.GameId, s.StartedAtUtc, s.DurationSeconds, s.IsOpen
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                if (!games.TryGetValue(gameId, out var acc))
                    continue;

                var startedUtc = ParseUtc(reader.GetString(1));
                var stored = reader.GetInt64(2);
                var isOpen = reader.GetInt64(3) != 0;
                var duration = GetEffectiveSessionDurationSeconds(stored, startedUtc, isOpen, nowUtc);
                games[gameId] = (acc.Status, acc.TagsCsv, acc.TotalSeconds + duration);
            }
        }

        long totalPlaytimeSeconds = 0;
        var statusBuckets = new Dictionary<GameStatus, (int Count, long Seconds)>();
        var tagBuckets = new Dictionary<string, (string Label, int Count, long Seconds)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (_, info) in games)
        {
            totalPlaytimeSeconds += info.TotalSeconds;

            if (statusBuckets.TryGetValue(info.Status, out var sb))
                statusBuckets[info.Status] = (sb.Count + 1, sb.Seconds + info.TotalSeconds);
            else
                statusBuckets[info.Status] = (1, info.TotalSeconds);

            var parsedTags = LibraryFilter.ParseTags(info.TagsCsv);
            foreach (var tag in parsedTags)
            {
                if (tagBuckets.TryGetValue(tag, out var tb))
                    tagBuckets[tag] = (tb.Label, tb.Count + 1, tb.Seconds + info.TotalSeconds);
                else
                    tagBuckets[tag] = (tag, 1, info.TotalSeconds);
            }
        }

        var orderedStatuses = statusBuckets
            .OrderByDescending(static kvp => kvp.Value.Seconds)
            .ThenByDescending(static kvp => kvp.Value.Count)
            .ThenBy(static kvp => kvp.Key.ToDbString(), StringComparer.OrdinalIgnoreCase)
            .ToList();

        long maxStatusSeconds = orderedStatuses.Count > 0 ? orderedStatuses[0].Value.Seconds : 0;
        var byStatus = new List<BreakdownEntry>(orderedStatuses.Count);
        foreach (var (status, agg) in orderedStatuses)
        {
            var label = status switch
            {
                GameStatus.OnHold => "On Hold",
                _ => status.ToDbString()
            };
            byStatus.Add(new BreakdownEntry
            {
                Key = status.ToDbString(),
                Label = label,
                GameCount = agg.Count,
                TotalSeconds = agg.Seconds,
                SharePercent = totalPlaytimeSeconds > 0 ? (double)agg.Seconds * 100.0 / totalPlaytimeSeconds : 0.0,
                BarRatio = maxStatusSeconds > 0 ? (double)agg.Seconds / maxStatusSeconds : 0.0
            });
        }

        var orderedTags = tagBuckets.Values
            .OrderByDescending(static x => x.Seconds)
            .ThenByDescending(static x => x.Count)
            .ThenBy(static x => x.Label, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();

        long maxTagSeconds = orderedTags.Count > 0 ? orderedTags[0].Seconds : 0;
        var byTag = new List<BreakdownEntry>(orderedTags.Count);
        foreach (var agg in orderedTags)
        {
            byTag.Add(new BreakdownEntry
            {
                Key = agg.Label,
                Label = agg.Label,
                GameCount = agg.Count,
                TotalSeconds = agg.Seconds,
                SharePercent = totalPlaytimeSeconds > 0 ? (double)agg.Seconds * 100.0 / totalPlaytimeSeconds : 0.0,
                BarRatio = maxTagSeconds > 0 ? (double)agg.Seconds / maxTagSeconds : 0.0
            });
        }

        return new LibraryBreakdownSummary
        {
            TotalPlaytimeSeconds = totalPlaytimeSeconds,
            ByStatus = byStatus,
            ByTag = byTag
        };
    }

    private static readonly string[] ShortMonthLabels =
    [
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"
    ];

    private static readonly string[] FullMonthLabels =
    [
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"
    ];

    public IReadOnlyList<int> GetAvailableRecapYears(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime((utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime(), tz);
        var years = new HashSet<int> { nowLocal.Year };
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT s.StartedAtUtc
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var startedUtc = ParseUtc(reader.GetString(0));
                years.Add(TimeZoneInfo.ConvertTime(startedUtc, tz).Year);
            }
        }

        using (var compCmd = conn.CreateCommand())
        {
            compCmd.CommandText = """
                SELECT CompletedAtUtc
                FROM Games
                WHERE Status = @completed
                  AND CompletedAtUtc IS NOT NULL
                  AND (@includeHidden = 1 OR IsHidden = 0);
                """;
            compCmd.Parameters.AddWithValue("@completed", GameStatus.Completed.ToDbString());
            compCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = compCmd.ExecuteReader();
            while (reader.Read())
            {
                var completedUtc = ParseUtc(reader.GetString(0));
                years.Add(DossierDisplayHelpers.ToLocalCompletedDateTime(completedUtc, tz).Year);
            }
        }

        return years.OrderByDescending(static y => y).ToList();
    }

    public int GetDefaultAnnualRecapYear(
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var nowLocal = TimeZoneInfo.ConvertTime((utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime(), tz);
        var includeHiddenParam = includeHidden ? 1L : 0L;

        int? latestSessionYear = null;
        using var conn = OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT s.StartedAtUtc
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0);
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var startedUtc = ParseUtc(reader.GetString(0));
                var y = TimeZoneInfo.ConvertTime(startedUtc, tz).Year;
                if (!latestSessionYear.HasValue || y > latestSessionYear.Value)
                    latestSessionYear = y;
            }
        }

        return latestSessionYear ?? nowLocal.Year;
    }

    public AnnualRecapReport GetAnnualRecap(
        int year,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        if (year < 1 || year > 9999)
            throw new ArgumentOutOfRangeException(nameof(year), "Year must be between 1 and 9999.");

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        return GetAnnualRecapCore(year, includeHidden, nowUtc, tz, computeYoY: true, ytdCutoffDateLocal: null);
    }

    private AnnualRecapReport GetAnnualRecapCore(
        int year,
        bool includeHidden,
        DateTimeOffset nowUtc,
        TimeZoneInfo tz,
        bool computeYoY,
        DateOnly? ytdCutoffDateLocal)
    {
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, tz);
        var includeOpenSessions = year == localNow.Year;
        var includeHiddenParam = includeHidden ? 1L : 0L;

        var startDateLocal = new DateOnly(year, 1, 1);
        var endDateLocal = ytdCutoffDateLocal ?? new DateOnly(year, 12, 31);
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        long totalSeconds = 0;
        int totalSessions = 0;
        var activeDates = new HashSet<DateOnly>();
        var monthlyTotals = new long[12];
        var monthlyCounts = new int[12];
        var timeOfDaySeconds = new long[4];
        var timeOfDayCounts = new int[4];
        var timeOfDayGames = CreateTimeOfDayGameMaps();
        var weekdayTotals = new Dictionary<DayOfWeek, (long Seconds, int Count)>(7);
        foreach (var dow in OrderedWeekdays)
            weekdayTotals[dow] = (0, 0);

        AnnualLongestSession? longestSession = null;
        var gameTotals = new Dictionary<long, (string DisplayName, string? Developer, string? IconPath, long Seconds, int Sessions)>();

        using var conn = OpenConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT s.GameId, g.DisplayName, g.Developer, g.IconCachePath, s.StartedAtUtc, s.DurationSeconds, s.IsOpen, s.Note
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                  AND s.StartedAtUtc >= @startBound
                  AND s.StartedAtUtc < @endBound
                ORDER BY s.StartedAtUtc ASC, s.Id ASC;
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
            cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
            cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var isOpen = reader.GetInt64(6) != 0;
                if (isOpen && !includeOpenSessions)
                    continue;

                var startedUtc = ParseUtc(reader.GetString(4));
                var startedLocal = TimeZoneInfo.ConvertTime(startedUtc, tz);
                var localDate = DateOnly.FromDateTime(startedLocal.DateTime);
                if (localDate.Year != year || localDate > endDateLocal)
                    continue;

                var gameId = reader.GetInt64(0);
                var displayName = reader.GetString(1);
                var developer = reader.IsDBNull(2) ? null : reader.GetString(2);
                var iconPath = reader.IsDBNull(3) ? null : reader.GetString(3);
                var storedDuration = reader.GetInt64(5);
                var note = reader.IsDBNull(7) ? null : reader.GetString(7);

                var duration = isOpen
                    ? GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen: true, nowUtc)
                    : Math.Max(0L, storedDuration);

                totalSeconds += duration;
                totalSessions++;
                activeDates.Add(localDate);

                var monthIdx = localDate.Month - 1;
                monthlyTotals[monthIdx] += duration;
                monthlyCounts[monthIdx]++;

                var todIdx = GetTimeOfDayBucketIndex(startedLocal.Hour);
                timeOfDaySeconds[todIdx] += duration;
                timeOfDayCounts[todIdx]++;
                AccumulateTimeOfDayGame(timeOfDayGames[todIdx], gameId, displayName, iconPath, duration);

                var dow = localDate.DayOfWeek;
                var wd = weekdayTotals[dow];
                weekdayTotals[dow] = (wd.Seconds + duration, wd.Count + 1);

                if (longestSession is null || duration > longestSession.DurationSeconds)
                {
                    longestSession = new AnnualLongestSession
                    {
                        GameId = gameId,
                        GameDisplayName = displayName,
                        IconPath = iconPath,
                        DurationSeconds = duration,
                        StartedAtLocal = startedLocal,
                        Note = note
                    };
                }

                if (gameTotals.TryGetValue(gameId, out var acc))
                    gameTotals[gameId] = (acc.DisplayName, acc.Developer, acc.IconPath, acc.Seconds + duration, acc.Sessions + 1);
                else
                    gameTotals[gameId] = (displayName, developer, iconPath, duration, 1);
            }
        }

        int longestDailyStreak = 0;
        if (activeDates.Count > 0)
        {
            var sortedDates = activeDates.OrderBy(static d => d).ToList();
            int currentStreak = 0;
            for (int i = 0; i < sortedDates.Count; i++)
            {
                if (i == 0 || sortedDates[i].DayNumber == sortedDates[i - 1].DayNumber + 1)
                    currentStreak++;
                else
                    currentStreak = 1;

                if (currentStreak > longestDailyStreak)
                    longestDailyStreak = currentStreak;
            }
        }

        long maxMonthSeconds = 0;
        int peakMonthIdx = -1;
        for (int i = 0; i < 12; i++)
        {
            if (monthlyTotals[i] > maxMonthSeconds)
            {
                maxMonthSeconds = monthlyTotals[i];
                peakMonthIdx = i;
            }
        }

        var monthlyActivity = new List<AnnualMonthBucket>(12);
        for (int i = 0; i < 12; i++)
        {
            monthlyActivity.Add(new AnnualMonthBucket
            {
                MonthIndex = i + 1,
                MonthLabel = ShortMonthLabels[i],
                TotalSeconds = monthlyTotals[i],
                SessionCount = monthlyCounts[i],
                RelativeBarRatio = maxMonthSeconds > 0 ? (double)monthlyTotals[i] / maxMonthSeconds : 0.0,
                IsPeak = peakMonthIdx == i && maxMonthSeconds > 0
            });
        }

        AnnualPeakMonth? peakMonth = peakMonthIdx >= 0 && maxMonthSeconds > 0
            ? new AnnualPeakMonth
            {
                MonthIndex = peakMonthIdx + 1,
                MonthLabel = FullMonthLabels[peakMonthIdx],
                TotalSeconds = maxMonthSeconds
            }
            : null;

        string? favoriteDayOfWeek = null;
        long favoriteDaySeconds = 0;
        if (totalSessions > 0)
        {
            long bestWeekdaySeconds = -1;
            int bestWeekdayCount = -1;
            DayOfWeek? bestDay = null;
            foreach (var dow in OrderedWeekdays)
            {
                var (sec, cnt) = weekdayTotals[dow];
                if (cnt == 0)
                    continue;

                if (sec > bestWeekdaySeconds || (sec == bestWeekdaySeconds && cnt > bestWeekdayCount))
                {
                    bestWeekdaySeconds = sec;
                    bestWeekdayCount = cnt;
                    bestDay = dow;
                }
            }

            if (bestDay.HasValue)
            {
                favoriteDayOfWeek = bestDay.Value.ToString();
                favoriteDaySeconds = Math.Max(0L, bestWeekdaySeconds);
            }
        }

        var rankedGames = gameTotals
            .Where(static kvp => kvp.Value.Seconds > 0 || kvp.Value.Sessions > 0)
            .OrderByDescending(static kvp => kvp.Value.Seconds)
            .ThenByDescending(static kvp => kvp.Value.Sessions)
            .ThenBy(static kvp => kvp.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long maxGameSeconds = rankedGames.Count > 0 ? rankedGames[0].Value.Seconds : 0;
        var topGames = new List<AnnualTopGame>(Math.Min(5, rankedGames.Count));
        for (int i = 0; i < rankedGames.Count && i < 5; i++)
        {
            var kvp = rankedGames[i];
            topGames.Add(new AnnualTopGame
            {
                GameId = kvp.Key,
                DisplayName = kvp.Value.DisplayName,
                Developer = kvp.Value.Developer,
                IconPath = kvp.Value.IconPath,
                TotalSeconds = kvp.Value.Seconds,
                SessionCount = kvp.Value.Sessions,
                SharePercent = totalSeconds > 0 ? (double)kvp.Value.Seconds * 100.0 / totalSeconds : 0.0,
                BarRatio = maxGameSeconds > 0 ? (double)kvp.Value.Seconds / maxGameSeconds : 0.0
            });
        }

        var completedGames = new List<AnnualCompletedGame>();
        using (var compCmd = conn.CreateCommand())
        {
            compCmd.CommandText = """
                SELECT Id, DisplayName, CompletedAtUtc, PersonalRating, IconCachePath
                FROM Games
                WHERE Status = @completed
                  AND CompletedAtUtc IS NOT NULL
                  AND (@includeHidden = 1 OR IsHidden = 0);
                """;
            compCmd.Parameters.AddWithValue("@completed", GameStatus.Completed.ToDbString());
            compCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = compCmd.ExecuteReader();
            while (reader.Read())
            {
                var completedUtc = ParseUtc(reader.GetString(2));
                var completedLocal = DossierDisplayHelpers.ToLocalCompletedDateTime(completedUtc, tz);
                if (completedLocal.Year != year)
                    continue;

                var gameId = reader.GetInt64(0);
                var displayName = reader.GetString(1);
                double? rating = reader.IsDBNull(3) ? null : DossierDisplayHelpers.NormalizeRating(reader.GetDouble(3));
                string? iconPath = reader.IsDBNull(4) ? null : reader.GetString(4);
                long yearPlaytime = gameTotals.TryGetValue(gameId, out var gt) ? gt.Seconds : 0L;

                completedGames.Add(new AnnualCompletedGame
                {
                    GameId = gameId,
                    DisplayName = displayName,
                    IconPath = iconPath,
                    CompletedAtLocal = completedLocal,
                    PersonalRating = rating,
                    YearPlaytimeSeconds = yearPlaytime
                });
            }
        }

        completedGames.Sort(static (a, b) =>
        {
            var cmp = b.CompletedAtLocal.CompareTo(a.CompletedAtLocal);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });

        var timeOfDay = BuildTimeOfDayProfile(timeOfDaySeconds, timeOfDayCounts, timeOfDayGames);
        var weekendSeconds = weekdayTotals[DayOfWeek.Saturday].Seconds + weekdayTotals[DayOfWeek.Sunday].Seconds;
        var archetypes = ComputePlaystyleArchetypes(
            year,
            totalSeconds,
            totalSessions,
            activeDates.Count,
            gameTotals.Count,
            longestSession?.DurationSeconds ?? 0L,
            completedGames.Count,
            timeOfDay,
            weekendSeconds,
            topGames.Count > 0 ? topGames[0] : null);

        AnnualYoYComparison? yoy = null;
        if (computeYoY && year > 1)
        {
            var isInProgressCurrentYear = year == localNow.Year;
            DateOnly? prevCutoff = null;
            if (isInProgressCurrentYear)
            {
                var prevYear = year - 1;
                var prevMonth = localNow.Month;
                var prevDay = Math.Min(localNow.Day, DateTime.DaysInMonth(prevYear, prevMonth));
                prevCutoff = new DateOnly(prevYear, prevMonth, prevDay);
            }

            var prev = GetAnnualRecapCore(year - 1, includeHidden, nowUtc, tz, computeYoY: false, ytdCutoffDateLocal: prevCutoff);
            if (prev.TotalSeconds > 0)
            {
                var deltaSeconds = totalSeconds - prev.TotalSeconds;
                var deltaPercent = (double)deltaSeconds * 100.0 / prev.TotalSeconds;
                yoy = new AnnualYoYComparison
                {
                    PreviousYear = year - 1,
                    PreviousTotalSeconds = prev.TotalSeconds,
                    DeltaSeconds = deltaSeconds,
                    DeltaPercent = deltaPercent,
                    PreviousTotalSessions = prev.TotalSessions,
                    PreviousTopGameName = prev.TopGames.Count > 0 ? prev.TopGames[0].DisplayName : null,
                    IsYtdComparison = isInProgressCurrentYear
                };
            }
        }

        return new AnnualRecapReport
        {
            Year = year,
            TotalSeconds = totalSeconds,
            TotalSessions = totalSessions,
            ActiveDays = activeDates.Count,
            PlayedGamesCount = gameTotals.Count,
            LongestDailyStreakDays = longestDailyStreak,
            PeakMonth = peakMonth,
            FavoriteDayOfWeek = favoriteDayOfWeek,
            FavoriteDaySeconds = favoriteDaySeconds,
            LongestSession = longestSession,
            MonthlyActivity = monthlyActivity,
            TopGames = topGames,
            CompletedGames = completedGames,
            TimeOfDay = timeOfDay,
            Archetypes = archetypes,
            YearOverYear = yoy
        };
    }

    private const int MinActiveDaysForHabitArchetypes = 5;

    private static IReadOnlyList<PlaystyleArchetype> ComputePlaystyleArchetypes(
        int year,
        long totalSeconds,
        int totalSessions,
        int activeDays,
        int playedGamesCount,
        long longestSessionSeconds,
        int completedGamesCount,
        TimeOfDayProfile timeOfDay,
        long weekendSeconds,
        AnnualTopGame? topGame)
    {
        if (totalSessions <= 0 && completedGamesCount < 2)
            return [];

        var list = new List<PlaystyleArchetype>(6);

        // 1. Time of Day (strictly matching unrounded TimeOfDay peak bucket seconds)
        if (totalSeconds > 0 && timeOfDay.Buckets.Count == 4)
        {
            TimeOfDayBucket? peakBucket = null;
            foreach (var b in timeOfDay.Buckets)
            {
                if (b.TotalSeconds > 0 && (peakBucket is null || b.TotalSeconds > peakBucket.TotalSeconds))
                    peakBucket = b;
            }

            if (peakBucket is not null && peakBucket.SharePercent >= 35.0)
            {
                var (id, title, rangeLabel) = peakBucket.Label switch
                {
                    "Morning" => ("dawn-chaser", "Dawn Chaser", "06:00–11:59"),
                    "Afternoon" => ("afternoon-regular", "Afternoon Regular", "12:00–17:59"),
                    "Evening" => ("evening-specialist", "Evening Specialist", "18:00–23:59"),
                    _ => ("night-owl", "Night Owl", "00:00–05:59")
                };

                list.Add(new PlaystyleArchetype
                {
                    Id = id,
                    Title = title,
                    Reason = $"{Math.Round(peakBucket.SharePercent).ToString("0", CultureInfo.InvariantCulture)}% playtime between {rangeLabel}",
                    Category = "Tempo"
                });
            }
        }

        // 2. Finisher (>= 2 titles completed in this year)
        if (completedGamesCount >= 2)
        {
            list.Add(new PlaystyleArchetype
            {
                Id = "finisher",
                Title = "Finisher",
                Reason = $"{completedGamesCount} titles completed in {year}",
                Category = "Achievement"
            });
        }

        // 3. Guard consistency/habit archetypes behind active-day floor (>= 5 active days)
        if (activeDays < MinActiveDaysForHabitArchetypes)
        {
            if (totalSessions > 0)
            {
                list.Add(new PlaystyleArchetype
                {
                    Id = "opening-chapter",
                    Title = "Opening Chapter",
                    Reason = $"{totalSessions} {(totalSessions == 1 ? "session" : "sessions")} logged across {activeDays} active {(activeDays == 1 ? "day" : "days")}",
                    Category = "Milestone"
                });
            }

            return list.Count > 4 ? list.GetRange(0, 4) : list;
        }

        // 4. Weekend Warrior (>= 55% playtime on Sat-Sun with >= 5 active days)
        if (totalSeconds > 0)
        {
            var weekendShare = (double)weekendSeconds * 100.0 / totalSeconds;
            if (weekendShare >= 55.0)
            {
                list.Add(new PlaystyleArchetype
                {
                    Id = "weekend-warrior",
                    Title = "Weekend Warrior",
                    Reason = $"{Math.Round(weekendShare).ToString("0", CultureInfo.InvariantCulture)}% playtime logged on Sat–Sun",
                    Category = "Tempo"
                });
            }
        }

        // 5. Session Pacing (when >= 3 sessions)
        if (totalSessions >= 3 && totalSeconds > 0)
        {
            var avgSeconds = totalSeconds / totalSessions;
            var avgLabel = FormatArchetypeDuration(avgSeconds);
            var longestLabel = FormatArchetypeDuration(longestSessionSeconds);

            if (avgSeconds >= 7200 || longestSessionSeconds >= 10800)
            {
                list.Add(new PlaystyleArchetype
                {
                    Id = "marathon-runner",
                    Title = "Marathon Runner",
                    Reason = avgSeconds >= 7200
                        ? $"Avg session {avgLabel} across {totalSessions} sessions"
                        : $"Longest session {longestLabel} (avg {avgLabel})",
                    Category = "Pattern"
                });
            }
            else if (avgSeconds >= 2700)
            {
                list.Add(new PlaystyleArchetype
                {
                    Id = "focused-tactician",
                    Title = "Focused Tactician",
                    Reason = $"Avg session {avgLabel} across {totalSessions} sessions",
                    Category = "Pattern"
                });
            }
            else
            {
                list.Add(new PlaystyleArchetype
                {
                    Id = "quick-hit-sprinter",
                    Title = "Quick-Hit Sprinter",
                    Reason = $"Avg session {avgLabel} across {totalSessions} sessions",
                    Category = "Pattern"
                });
            }
        }

        // 6. Library Focus (Deep Diver / Library Explorer)
        if (topGame is not null && totalSeconds > 0 && playedGamesCount >= 3 && topGame.SharePercent >= 60.0)
        {
            list.Add(new PlaystyleArchetype
            {
                Id = "deep-diver",
                Title = "Deep Diver",
                Reason = $"{topGame.DisplayName} leads with {Math.Round(topGame.SharePercent).ToString("0", CultureInfo.InvariantCulture)}% of playtime",
                Category = "Focus"
            });
        }
        else if (playedGamesCount >= 8)
        {
            list.Add(new PlaystyleArchetype
            {
                Id = "library-explorer",
                Title = "Library Explorer",
                Reason = $"{playedGamesCount} distinct titles played in {year}",
                Category = "Focus"
            });
        }

        // 7. Steady Grinder (strictly guarded by >= 5 active days)
        if (list.Count < 4)
        {
            list.Add(new PlaystyleArchetype
            {
                Id = "steady-grinder",
                Title = "Steady Grinder",
                Reason = $"{activeDays} active days logged in {year}",
                Category = "Habit"
            });
        }

        return list.Count > 4 ? list.GetRange(0, 4) : list;
    }

    private static string FormatArchetypeDuration(long totalSeconds)
    {
        if (totalSeconds >= 3600)
            return $"{totalSeconds / 3600}h {(totalSeconds % 3600) / 60}m";
        if (totalSeconds >= 60)
            return $"{totalSeconds / 60}m";
        return $"{Math.Max(0, totalSeconds)}s";
    }

    public HallOfFameReport GetHallOfFame(
        bool includeHidden = false,
        int leaderboardLimit = 10,
        int classicsLimit = 8,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;

        using var conn = OpenConnection();

        var games = new Dictionary<long, Game>();
        using (var gameCmd = conn.CreateCommand())
        {
            gameCmd.CommandText = """
                SELECT Id, DisplayName, ExePath, ExeName, TitleRegex, Developer,
                       ManualOffsetSeconds, Status, TagsCsv, Notes, IconCachePath, IsHidden, CreatedAtUtc,
                       InstallSizeBytes, InstallSizeUpdatedAtUtc, IsTrackingPaused, MatchMode, CompletedAtUtc, PersonalRating, FirstPlayedOverrideUtc
                FROM Games
                WHERE (@includeHidden = 1 OR IsHidden = 0)
                ORDER BY Id ASC;
                """;
            gameCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = gameCmd.ExecuteReader();
            while (reader.Read())
            {
                var g = ReadGame(reader);
                games[g.Id] = g;
            }
        }

        var recordedByGame = new Dictionary<long, (long RecordedSeconds, int SessionCount, DateTimeOffset? EarliestUtc, DateTimeOffset? LatestUtc)>();
        var dailyTotals = new Dictionary<DateOnly, (long Seconds, int Sessions, Dictionary<long, (long Seconds, string Name, string? IconCachePath)> ByGame)>();
        HallOfFameLongestSession? longestSession = null;

        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT s.GameId, g.DisplayName, s.StartedAtUtc, s.EndedAtUtc, s.DurationSeconds, s.IsOpen, g.IconCachePath
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                ORDER BY s.StartedAtUtc ASC, s.Id ASC;
                """;
            sessCmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = sessCmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var displayName = reader.GetString(1);
                var startedUtc = ParseUtc(reader.GetString(2));
                var endedUtc = ParseUtc(reader.GetString(3));
                var storedDuration = reader.GetInt64(4);
                var isOpen = reader.GetInt64(5) != 0;
                var iconCachePath = reader.IsDBNull(6) ? null : reader.GetString(6);

                var duration = GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, nowUtc);
                var effectiveEndedUtc = isOpen && nowUtc > endedUtc ? nowUtc : endedUtc;
                var startedLocal = TimeZoneInfo.ConvertTime(startedUtc, tz);
                var localDate = DateOnly.FromDateTime(startedLocal.DateTime);

                if (recordedByGame.TryGetValue(gameId, out var acc))
                {
                    var earliest = acc.EarliestUtc.HasValue && acc.EarliestUtc.Value <= startedUtc ? acc.EarliestUtc : startedUtc;
                    var latest = acc.LatestUtc.HasValue && acc.LatestUtc.Value >= effectiveEndedUtc ? acc.LatestUtc : effectiveEndedUtc;
                    recordedByGame[gameId] = (acc.RecordedSeconds + duration, acc.SessionCount + 1, earliest, latest);
                }
                else
                {
                    recordedByGame[gameId] = (duration, 1, startedUtc, effectiveEndedUtc);
                }

                if (longestSession is null || duration > longestSession.DurationSeconds)
                {
                    longestSession = new HallOfFameLongestSession
                    {
                        GameId = gameId,
                        GameDisplayName = displayName,
                        IconCachePath = iconCachePath,
                        DurationSeconds = duration,
                        StartedAtLocal = startedLocal
                    };
                }

                if (!dailyTotals.TryGetValue(localDate, out var dayAcc))
                    dayAcc = (0L, 0, new Dictionary<long, (long Seconds, string Name, string? IconCachePath)>());

                if (dayAcc.ByGame.TryGetValue(gameId, out var gDay))
                    dayAcc.ByGame[gameId] = (gDay.Seconds + duration, gDay.Name, gDay.IconCachePath ?? iconCachePath);
                else
                    dayAcc.ByGame[gameId] = (duration, displayName, iconCachePath);

                dailyTotals[localDate] = (dayAcc.Seconds + duration, dayAcc.Sessions + 1, dayAcc.ByGame);
            }
        }

        long totalPlaytime = 0;
        var rankedCandidates = new List<HallOfFameLeaderboardEntry>(games.Count);
        foreach (var game in games.Values)
        {
            recordedByGame.TryGetValue(game.Id, out var rec);
            var total = rec.RecordedSeconds + game.ManualOffsetSeconds;
            totalPlaytime += total;

            if (total <= 0)
                continue;

            rankedCandidates.Add(new HallOfFameLeaderboardEntry
            {
                GameId = game.Id,
                DisplayName = game.DisplayName,
                Developer = game.Developer,
                IconCachePath = game.IconCachePath,
                ExePath = game.ExePath,
                RecordedSeconds = rec.RecordedSeconds,
                ManualOffsetSeconds = game.ManualOffsetSeconds,
                SessionCount = rec.SessionCount,
                Status = game.Status,
                PersonalRating = game.PersonalRating,
                IsHidden = game.IsHidden,
                FirstPlayedUtc = game.FirstPlayedOverrideUtc ?? rec.EarliestUtc,
                IsFirstPlayedOverridden = game.FirstPlayedOverrideUtc.HasValue,
                LastPlayedUtc = rec.LatestUtc
            });
        }

        var orderedLeaderboard = rankedCandidates
            .OrderByDescending(static e => e.TotalSeconds)
            .ThenByDescending(static e => e.RecordedSeconds)
            .ThenBy(static e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, leaderboardLimit))
            .Select(static (e, idx) => e with { Rank = idx + 1 })
            .ToList();

        HallOfFameMostActiveDay? mostActiveDay = null;
        if (dailyTotals.Count > 0)
        {
            var bestDay = dailyTotals
                .OrderByDescending(static kvp => kvp.Value.Seconds)
                .ThenByDescending(static kvp => kvp.Value.Sessions)
                .ThenByDescending(static kvp => kvp.Key)
                .First();

            if (bestDay.Value.Seconds > 0)
            {
                var topDayGame = bestDay.Value.ByGame
                    .OrderByDescending(static kvp => kvp.Value.Seconds)
                    .ThenBy(static kvp => kvp.Value.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(static kvp => kvp.Key)
                    .FirstOrDefault();

                mostActiveDay = new HallOfFameMostActiveDay
                {
                    DateLocal = bestDay.Key,
                    TotalSeconds = bestDay.Value.Seconds,
                    SessionCount = bestDay.Value.Sessions,
                    TopGameId = topDayGame.Key > 0 ? topDayGame.Key : null,
                    TopGameName = topDayGame.Key > 0 ? topDayGame.Value.Name : null,
                    TopGameIconCachePath = topDayGame.Key > 0 ? topDayGame.Value.IconCachePath : null
                };
            }
        }

        HallOfFameLongestStreak? longestStreak = null;
        var activeDates = dailyTotals
            .Where(static kvp => kvp.Value.Seconds > 0 || kvp.Value.Sessions > 0)
            .Select(static kvp => kvp.Key)
            .OrderBy(static d => d)
            .ToList();
        if (activeDates.Count > 0)
        {
            int bestLen = 1;
            DateOnly bestStart = activeDates[0];
            DateOnly bestEnd = activeDates[0];

            int curLen = 1;
            DateOnly curStart = activeDates[0];
            for (int i = 1; i < activeDates.Count; i++)
            {
                if (activeDates[i].DayNumber == activeDates[i - 1].DayNumber + 1)
                {
                    curLen++;
                }
                else
                {
                    curLen = 1;
                    curStart = activeDates[i];
                }

                if (curLen > bestLen || (curLen == bestLen && activeDates[i] > bestEnd))
                {
                    bestLen = curLen;
                    bestStart = curStart;
                    bestEnd = activeDates[i];
                }
            }

            int streakSessions = 0;
            long streakSeconds = 0;
            for (var d = bestStart; d <= bestEnd; d = d.AddDays(1))
            {
                if (dailyTotals.TryGetValue(d, out var dayInfo))
                {
                    streakSessions += dayInfo.Sessions;
                    streakSeconds += dayInfo.Seconds;
                }
            }

            longestStreak = new HallOfFameLongestStreak
            {
                Days = bestLen,
                StartDateLocal = bestStart,
                EndDateLocal = bestEnd,
                TotalSessions = streakSessions,
                TotalSeconds = streakSeconds
            };
        }

        var classics = games.Values
            .Where(static g => g.PersonalRating.HasValue || g.Status == GameStatus.Completed)
            .Select(g =>
            {
                recordedByGame.TryGetValue(g.Id, out var rec);
                return new HallOfFameClassicEntry
                {
                    GameId = g.Id,
                    DisplayName = g.DisplayName,
                    Developer = g.Developer,
                    IconCachePath = g.IconCachePath,
                    Status = g.Status,
                    PersonalRating = g.PersonalRating,
                    IsHidden = g.IsHidden,
                    TotalSeconds = rec.RecordedSeconds + g.ManualOffsetSeconds,
                    CompletedAtLocal = g.CompletedAtUtc.HasValue
                        ? DossierDisplayHelpers.ToLocalCompletedDateTime(g.CompletedAtUtc.Value, tz)
                        : null
                };
            })
            .OrderByDescending(static c => c.PersonalRating ?? -1.0)
            .ThenByDescending(static c => c.Status == GameStatus.Completed ? 1 : 0)
            .ThenByDescending(static c => c.TotalSeconds)
            .ThenBy(static c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, classicsLimit))
            .ToList();

        return new HallOfFameReport
        {
            IncludeHidden = includeHidden,
            TotalGames = games.Count,
            TotalPlaytimeSeconds = totalPlaytime,
            Leaderboard = orderedLeaderboard,
            LongestSession = longestSession,
            MostActiveDay = mostActiveDay,
            LongestStreak = longestStreak,
            TopRatedClassics = classics
        };
    }

    public OnThisDayReport GetOnThisDayMemories(
        bool includeHidden = false,
        DateOnly? todayLocal = null,
        TimeZoneInfo? localTimeZone = null,
        DateTimeOffset? utcNow = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var today = todayLocal ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, tz).DateTime);
        var includeHiddenParam = includeHidden ? 1 : 0;

        var matchingSessions = new List<(long SessionId, long GameId, string DisplayName, string? IconCachePath, string? ExePath, int Year, DateOnly DateLocal, long DurationSeconds)>();

        using var conn = OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT s.Id, s.GameId, g.DisplayName, g.IconCachePath, g.ExePath,
                       s.StartedAtUtc, s.DurationSeconds, s.IsOpen
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                ORDER BY s.StartedAtUtc ASC, s.Id ASC;
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var sessionId = reader.GetInt64(0);
                var gameId = reader.GetInt64(1);
                var displayName = reader.GetString(2);
                var iconCachePath = reader.IsDBNull(3) ? null : reader.GetString(3);
                var exePath = reader.IsDBNull(4) ? null : reader.GetString(4);
                var startedUtc = ParseUtc(reader.GetString(5));
                var storedDuration = reader.GetInt64(6);
                var isOpen = reader.GetInt64(7) != 0;

                var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startedUtc, tz).DateTime);
                if (localDate.Year >= today.Year || localDate.Month != today.Month || localDate.Day != today.Day)
                    continue;

                var duration = GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, nowUtc);
                matchingSessions.Add((sessionId, gameId, displayName, iconCachePath, exePath, localDate.Year, localDate, duration));
            }
        }

        if (matchingSessions.Count == 0)
        {
            return new OnThisDayReport
            {
                TodayLocal = today,
                Years = []
            };
        }

        var screenshotsBySession = GetScreenshotsForSessions(
            conn,
            null,
            matchingSessions.Select(static s => s.SessionId).Distinct().ToList());

        var yearGroups = new List<OnThisDayYearGroup>();
        foreach (var yearBucket in matchingSessions
            .GroupBy(static s => s.Year)
            .OrderByDescending(static g => g.Key))
        {
            var year = yearBucket.Key;
            var dateLocal = yearBucket.First().DateLocal;
            long yearTotalSeconds = 0;
            int yearSessionCount = 0;

            var gamesList = new List<OnThisDayGameEntry>();
            foreach (var gameBucket in yearBucket.GroupBy(static s => s.GameId))
            {
                long gameSeconds = 0;
                int gameSessions = 0;
                var first = gameBucket.First();
                var gameScreenshots = new List<CachedScreenshot>();

                foreach (var item in gameBucket)
                {
                    gameSeconds += item.DurationSeconds;
                    gameSessions++;
                    if (screenshotsBySession.TryGetValue(item.SessionId, out var shots))
                    {
                        foreach (var shot in shots)
                        {
                            if (gameScreenshots.Count < 3)
                                gameScreenshots.Add(shot);
                        }
                    }
                }

                yearTotalSeconds += gameSeconds;
                yearSessionCount += gameSessions;

                gamesList.Add(new OnThisDayGameEntry
                {
                    GameId = first.GameId,
                    DisplayName = first.DisplayName,
                    IconCachePath = first.IconCachePath,
                    ExePath = first.ExePath,
                    TotalSeconds = gameSeconds,
                    SessionCount = gameSessions,
                    Screenshots = gameScreenshots
                });
            }

            gamesList.Sort(static (a, b) =>
            {
                var cmp = b.TotalSeconds.CompareTo(a.TotalSeconds);
                if (cmp != 0)
                    return cmp;
                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            yearGroups.Add(new OnThisDayYearGroup
            {
                Year = year,
                DateLocal = dateLocal,
                YearsAgo = Math.Max(1, today.Year - year),
                TotalSeconds = yearTotalSeconds,
                SessionCount = yearSessionCount,
                Games = gamesList
            });
        }

        return new OnThisDayReport
        {
            TodayLocal = today,
            Years = yearGroups
        };
    }

    public ReplayDeckReport GetAnnualReplayDeck(
        int year,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        if (year < 1 || year > 9999)
            throw new ArgumentOutOfRangeException(nameof(year), "Year must be between 1 and 9999.");

        var start = new DateOnly(year, 1, 1);
        var end = new DateOnly(year, 12, 31);
        var yearText = year.ToString(CultureInfo.InvariantCulture);
        return GetReplayDeckReport(
            start,
            end,
            kicker: $"ANNUAL REPLAY • {yearText}",
            periodTitle: yearText,
            dateSpanLabel: $"Jan 1 – Dec 31, {yearText}",
            fileSlug: yearText,
            includeHidden: includeHidden,
            utcNow: utcNow,
            localTimeZone: localTimeZone);
    }

    public ReplayDeckReport GetSeasonalReplayDeck(
        MeteorologicalSeason season,
        int year,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var range = SeasonRangeHelper.GetSeasonRange(season, year);
        return GetReplayDeckReport(
            range.StartDateLocal,
            range.EndDateLocal,
            kicker: $"SEASONAL REPLAY • {range.Label.ToUpperInvariant()}",
            periodTitle: range.Label,
            dateSpanLabel: range.DateSpanLabel,
            fileSlug: range.FileSlug,
            includeHidden: includeHidden,
            utcNow: utcNow,
            localTimeZone: localTimeZone);
    }

    public ReplayDeckReport GetReplayDeckReport(
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        string kicker,
        string periodTitle,
        string dateSpanLabel,
        string fileSlug,
        bool includeHidden = false,
        DateTimeOffset? utcNow = null,
        TimeZoneInfo? localTimeZone = null)
    {
        if (endDateLocal < startDateLocal)
            throw new ArgumentException("endDateLocal cannot be earlier than startDateLocal.", nameof(endDateLocal));

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var includeHiddenParam = includeHidden ? 1L : 0L;
        var startBoundUtc = new DateTimeOffset(startDateLocal.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var endBoundUtc = new DateTimeOffset(endDateLocal.AddDays(2).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        long totalSeconds = 0;
        int totalSessions = 0;
        var dailySeconds = new Dictionary<DateOnly, long>();
        var timeOfDaySeconds = new long[4];
        var timeOfDayCounts = new int[4];
        var timeOfDayGames = CreateTimeOfDayGameMaps();
        AnnualLongestSession? longestSession = null;
        var gameTotals = new Dictionary<long, (string DisplayName, string? Developer, string? IconPath, GameStatus Status, double? PersonalRating, long Seconds, int Sessions)>();

        using var conn = OpenConnection();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT s.GameId, g.DisplayName, g.Developer, g.IconCachePath, s.StartedAtUtc, s.DurationSeconds, s.IsOpen,
                       g.Status, g.PersonalRating, s.Note
                FROM Sessions s
                INNER JOIN Games g ON g.Id = s.GameId
                WHERE (@includeHidden = 1 OR g.IsHidden = 0)
                  AND s.StartedAtUtc >= @startBound
                  AND s.StartedAtUtc < @endBound
                ORDER BY s.StartedAtUtc ASC, s.Id ASC;
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
            cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
            cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetInt64(0);
                var displayName = reader.GetString(1);
                var developer = reader.IsDBNull(2) ? null : reader.GetString(2);
                var iconPath = reader.IsDBNull(3) ? null : reader.GetString(3);
                var startedUtc = ParseUtc(reader.GetString(4));
                var storedDuration = reader.GetInt64(5);
                var isOpen = reader.GetInt64(6) != 0;
                var status = EnumStorage.ParseGameStatus(reader.GetString(7));
                double? personalRating = reader.IsDBNull(8) ? null : DossierDisplayHelpers.NormalizeRating(reader.GetDouble(8));
                var note = reader.IsDBNull(9) ? null : reader.GetString(9);

                var startedLocal = TimeZoneInfo.ConvertTime(startedUtc, tz);
                var localDate = DateOnly.FromDateTime(startedLocal.DateTime);
                if (localDate < startDateLocal || localDate > endDateLocal)
                    continue;

                var duration = GetEffectiveSessionDurationSeconds(storedDuration, startedUtc, isOpen, nowUtc);
                totalSeconds += duration;
                totalSessions++;

                if (dailySeconds.TryGetValue(localDate, out var existingDay))
                    dailySeconds[localDate] = existingDay + duration;
                else
                    dailySeconds[localDate] = duration;

                var todIdx = GetTimeOfDayBucketIndex(startedLocal.Hour);
                timeOfDaySeconds[todIdx] += duration;
                timeOfDayCounts[todIdx]++;
                AccumulateTimeOfDayGame(timeOfDayGames[todIdx], gameId, displayName, iconPath, duration);

                if (longestSession is null || duration > longestSession.DurationSeconds)
                {
                    longestSession = new AnnualLongestSession
                    {
                        GameId = gameId,
                        GameDisplayName = displayName,
                        IconPath = iconPath,
                        DurationSeconds = duration,
                        StartedAtLocal = startedLocal,
                        Note = note
                    };
                }

                if (gameTotals.TryGetValue(gameId, out var acc))
                    gameTotals[gameId] = (acc.DisplayName, acc.Developer, acc.IconPath, acc.Status, acc.PersonalRating, acc.Seconds + duration, acc.Sessions + 1);
                else
                    gameTotals[gameId] = (displayName, developer, iconPath, status, personalRating, duration, 1);
            }
        }

        var activeDates = new List<DateOnly>();
        DateOnly? mostActiveDayDateLocal = null;
        long mostActiveDaySeconds = 0;

        foreach (var kvp in dailySeconds.OrderBy(static k => k.Key))
        {
            if (kvp.Value <= 0)
                continue;

            activeDates.Add(kvp.Key);
            if (kvp.Value > mostActiveDaySeconds)
            {
                mostActiveDaySeconds = kvp.Value;
                mostActiveDayDateLocal = kvp.Key;
            }
        }

        int longestStreakDays = 0;
        int currentStreak = 0;
        for (int i = 0; i < activeDates.Count; i++)
        {
            if (i == 0 || activeDates[i].DayNumber == activeDates[i - 1].DayNumber + 1)
                currentStreak++;
            else
                currentStreak = 1;

            if (currentStreak > longestStreakDays)
                longestStreakDays = currentStreak;
        }

        var rankedGames = gameTotals
            .Where(static kvp => kvp.Value.Seconds > 0 || kvp.Value.Sessions > 0)
            .OrderByDescending(static kvp => kvp.Value.Seconds)
            .ThenByDescending(static kvp => kvp.Value.Sessions)
            .ThenBy(static kvp => kvp.Value.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long maxGameSeconds = rankedGames.Count > 0 ? rankedGames[0].Value.Seconds : 0;
        var topGames = new List<ReplayDeckTopGame>(Math.Min(5, rankedGames.Count));
        for (int i = 0; i < rankedGames.Count && i < 5; i++)
        {
            var kvp = rankedGames[i];
            topGames.Add(new ReplayDeckTopGame
            {
                Rank = i + 1,
                GameId = kvp.Key,
                DisplayName = kvp.Value.DisplayName,
                Developer = kvp.Value.Developer,
                IconCachePath = kvp.Value.IconPath,
                Status = kvp.Value.Status,
                PersonalRating = kvp.Value.PersonalRating,
                TotalSeconds = kvp.Value.Seconds,
                SessionCount = kvp.Value.Sessions,
                SharePercent = totalSeconds > 0 ? (double)kvp.Value.Seconds * 100.0 / totalSeconds : 0.0,
                BarRatio = maxGameSeconds > 0 ? (double)kvp.Value.Seconds / maxGameSeconds : 0.0
            });
        }

        var completedGames = QueryCompletedGamesInRange(
            conn,
            startDateLocal,
            endDateLocal,
            includeHiddenParam,
            tz,
            gameId => gameTotals.TryGetValue(gameId, out var gt) ? gt.Seconds : 0L)
            .Take(5)
            .ToList();

        var capturedMoments = QueryCuratedReplayMoments(
            conn,
            startDateLocal,
            endDateLocal,
            startBoundUtc,
            endBoundUtc,
            includeHiddenParam,
            tz,
            maxMoments: 4);

        var timeOfDay = BuildTimeOfDayProfile(timeOfDaySeconds, timeOfDayCounts, timeOfDayGames);

        var slides = new List<ReplayDeckSlideKind>(6);
        if (totalSessions > 0 || completedGames.Count > 0)
        {
            slides.Add(ReplayDeckSlideKind.Cover);
            if (topGames.Count > 0)
                slides.Add(ReplayDeckSlideKind.Headliner);
            if (totalSessions > 0)
                slides.Add(ReplayDeckSlideKind.Rhythm);
            if (longestSession is not null || completedGames.Count > 0)
                slides.Add(ReplayDeckSlideKind.Highlights);
            if (capturedMoments.Count > 0)
                slides.Add(ReplayDeckSlideKind.Memories);
            slides.Add(ReplayDeckSlideKind.Summary);
        }

        return new ReplayDeckReport
        {
            Kicker = kicker,
            PeriodTitle = periodTitle,
            DateSpanLabel = dateSpanLabel,
            FileSlug = fileSlug,
            StartDateLocal = startDateLocal,
            EndDateLocal = endDateLocal,
            TotalSeconds = totalSeconds,
            TotalSessions = totalSessions,
            ActiveDays = activeDates.Count,
            PlayedGamesCount = gameTotals.Count,
            AverageSessionSeconds = totalSessions > 0 ? totalSeconds / totalSessions : 0,
            LongestStreakDays = longestStreakDays,
            MostActiveDayDateLocal = mostActiveDayDateLocal,
            MostActiveDaySeconds = mostActiveDaySeconds,
            TopGames = topGames,
            TimeOfDay = timeOfDay,
            LongestSession = longestSession,
            CompletedGames = completedGames,
            CapturedMoments = capturedMoments,
            ActiveSlides = slides
        };
    }

    private static List<ReplayDeckMoment> QueryCuratedReplayMoments(
        SqliteConnection conn,
        DateOnly startDateLocal,
        DateOnly endDateLocal,
        DateTimeOffset startBoundUtc,
        DateTimeOffset endBoundUtc,
        long includeHiddenParam,
        TimeZoneInfo tz,
        int maxMoments)
    {
        var candidates = new List<ReplayDeckMoment>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT sc.Id, sc.FilePath, sc.RootFolder, sc.FileSizeBytes, sc.LastWriteUtc, sc.CapturedUtc,
                       sc.MatchedGameId, sc.MatchedSessionId, g.DisplayName, g.IconCachePath
                FROM ScreenshotCache sc
                INNER JOIN Games g ON g.Id = sc.MatchedGameId
                WHERE sc.MatchedSessionId IS NOT NULL
                  AND sc.MatchedGameId IS NOT NULL
                  AND (@includeHidden = 1 OR g.IsHidden = 0)
                  AND sc.CapturedUtc >= @startBound
                  AND sc.CapturedUtc < @endBound
                ORDER BY sc.CapturedUtc DESC, sc.Id DESC;
                """;
            cmd.Parameters.AddWithValue("@includeHidden", includeHiddenParam);
            cmd.Parameters.AddWithValue("@startBound", FormatUtc(startBoundUtc));
            cmd.Parameters.AddWithValue("@endBound", FormatUtc(endBoundUtc));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var capturedUtc = ParseUtc(reader.GetString(5));
                var capturedLocal = TimeZoneInfo.ConvertTime(capturedUtc, tz);
                var localDate = DateOnly.FromDateTime(capturedLocal.DateTime);
                if (localDate < startDateLocal || localDate > endDateLocal)
                    continue;

                var shot = new CachedScreenshot
                {
                    Id = reader.GetInt64(0),
                    FilePath = reader.GetString(1),
                    RootFolder = reader.GetString(2),
                    FileSizeBytes = reader.GetInt64(3),
                    LastWriteUtc = ParseUtc(reader.GetString(4)),
                    CapturedUtc = capturedUtc,
                    MatchedGameId = reader.GetInt64(6),
                    MatchedSessionId = reader.GetInt64(7)
                };

                candidates.Add(new ReplayDeckMoment
                {
                    Screenshot = shot,
                    GameId = shot.MatchedGameId.Value,
                    GameDisplayName = reader.GetString(8),
                    IconCachePath = reader.IsDBNull(9) ? null : reader.GetString(9),
                    CapturedAtLocal = capturedLocal
                });
            }
        }

        if (candidates.Count <= maxMoments)
            return candidates;

        // Diversify: first pick 1 per distinct game (newest first), then 1 per distinct session, then fill remaining.
        var selected = new List<ReplayDeckMoment>(maxMoments);
        var selectedIds = new HashSet<long>();
        var seenGames = new HashSet<long>();
        var seenSessions = new HashSet<long>();

        foreach (var item in candidates)
        {
            if (selected.Count >= maxMoments)
                break;

            if (seenGames.Add(item.GameId))
            {
                selected.Add(item);
                selectedIds.Add(item.Screenshot.Id);
                if (item.Screenshot.MatchedSessionId.HasValue)
                    seenSessions.Add(item.Screenshot.MatchedSessionId.Value);
            }
        }

        foreach (var item in candidates)
        {
            if (selected.Count >= maxMoments)
                break;

            if (selectedIds.Contains(item.Screenshot.Id))
                continue;

            var sessionId = item.Screenshot.MatchedSessionId ?? -1;
            if (seenSessions.Add(sessionId))
            {
                selected.Add(item);
                selectedIds.Add(item.Screenshot.Id);
            }
        }

        foreach (var item in candidates)
        {
            if (selected.Count >= maxMoments)
                break;

            if (selectedIds.Add(item.Screenshot.Id))
                selected.Add(item);
        }

        return selected;
    }

}

using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed partial class TactusDb
{
    public const string LastScreenshotScanUtcSettingKey = "LastScreenshotScanUtc";

    public DateTimeOffset? GetLastScreenshotScanUtc()
    {
        var raw = GetSetting(LastScreenshotScanUtcSettingKey);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.ToUniversalTime()
            : null;
    }

    public ScreenshotCacheStats GetScreenshotCacheStats()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COUNT(*),
                SUM(CASE WHEN MatchedSessionId IS NOT NULL THEN 1 ELSE 0 END)
            FROM ScreenshotCache;
            """;

        int total = 0;
        int matched = 0;
        using (var reader = cmd.ExecuteReader())
        {
            if (reader.Read())
            {
                total = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                matched = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
            }
        }

        var lastRaw = GetSetting(conn, null, LastScreenshotScanUtcSettingKey);
        DateTimeOffset? lastScan = null;
        if (!string.IsNullOrWhiteSpace(lastRaw) &&
            DateTimeOffset.TryParse(lastRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            lastScan = parsed.ToUniversalTime();
        }

        return new ScreenshotCacheStats
        {
            TotalIndexed = total,
            MatchedCount = matched,
            LastScanUtc = lastScan
        };
    }

    public Dictionary<long, int> GetScreenshotCountsBySessionForGame(long gameId)
    {
        var counts = new Dictionary<long, int>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT MatchedSessionId, COUNT(*)
            FROM ScreenshotCache
            WHERE MatchedGameId = @gameId AND MatchedSessionId IS NOT NULL
            GROUP BY MatchedSessionId;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            counts[reader.GetInt64(0)] = reader.GetInt32(1);
        }

        return counts;
    }

    public IReadOnlyList<CachedScreenshot> GetScreenshotsForSession(long sessionId)
    {
        var list = new List<CachedScreenshot>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, FilePath, RootFolder, FileSizeBytes, LastWriteUtc, CapturedUtc, MatchedGameId, MatchedSessionId
            FROM ScreenshotCache
            WHERE MatchedSessionId = @sessionId
            ORDER BY CapturedUtc ASC, Id ASC;
            """;
        cmd.Parameters.AddWithValue("@sessionId", sessionId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadCachedScreenshot(reader));

        return list;
    }

    public IReadOnlyList<CachedScreenshot> GetScreenshotsForGame(long gameId)
    {
        var list = new List<CachedScreenshot>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, FilePath, RootFolder, FileSizeBytes, LastWriteUtc, CapturedUtc, MatchedGameId, MatchedSessionId
            FROM ScreenshotCache
            WHERE MatchedGameId = @gameId
            ORDER BY CapturedUtc DESC, Id DESC;
            """;
        cmd.Parameters.AddWithValue("@gameId", gameId);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadCachedScreenshot(reader));

        return list;
    }

    public int PruneScreenshotsForRootFolder(string rootFolder)
    {
        var normalized = NormalizeWatchedFolderPath(rootFolder);
        var trimmed = string.IsNullOrWhiteSpace(rootFolder) ? null : rootFolder.Trim();
        var target = normalized ?? trimmed;
        if (string.IsNullOrEmpty(target))
            return 0;

        var targetNoTrail = Path.TrimEndingDirectorySeparator(target);

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM ScreenshotCache
            WHERE LOWER(RootFolder) = LOWER(@exact)
               OR LOWER(RTRIM(RootFolder, '\/')) = LOWER(@noTrail);
            """;
        cmd.Parameters.AddWithValue("@exact", target);
        cmd.Parameters.AddWithValue("@noTrail", targetNoTrail);
        var deleted = cmd.ExecuteNonQuery();
        tx.Commit();
        return deleted;
    }

    internal List<CachedScreenshot> GetAllCachedScreenshots(SqliteConnection conn, SqliteTransaction? tx)
    {
        var list = new List<CachedScreenshot>();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, FilePath, RootFolder, FileSizeBytes, LastWriteUtc, CapturedUtc, MatchedGameId, MatchedSessionId
            FROM ScreenshotCache;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadCachedScreenshot(reader));

        return list;
    }

    public Dictionary<long, List<CachedScreenshot>> GetScreenshotsForSessions(IReadOnlyCollection<long> sessionIds)
    {
        if (sessionIds is null || sessionIds.Count == 0)
            return [];

        using var conn = OpenConnection();
        return GetScreenshotsForSessions(conn, null, sessionIds);
    }

    internal Dictionary<long, List<CachedScreenshot>> GetScreenshotsForSessions(
        SqliteConnection conn,
        SqliteTransaction? tx,
        IReadOnlyCollection<long> sessionIds)
    {
        var map = new Dictionary<long, List<CachedScreenshot>>();
        if (sessionIds.Count == 0)
            return map;

        const int chunkSize = 500;
        var distinctIds = new List<long>(sessionIds.Count);
        var seen = new HashSet<long>();
        foreach (var id in sessionIds)
        {
            if (seen.Add(id))
                distinctIds.Add(id);
        }

        for (int offset = 0; offset < distinctIds.Count; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, distinctIds.Count - offset);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            var paramNames = new string[count];
            for (int i = 0; i < count; i++)
            {
                var name = $"@p{i.ToString(CultureInfo.InvariantCulture)}";
                paramNames[i] = name;
                cmd.Parameters.AddWithValue(name, distinctIds[offset + i]);
            }

            cmd.CommandText = $"""
                SELECT Id, FilePath, RootFolder, FileSizeBytes, LastWriteUtc, CapturedUtc, MatchedGameId, MatchedSessionId
                FROM ScreenshotCache
                WHERE MatchedSessionId IN ({string.Join(",", paramNames)})
                ORDER BY CapturedUtc ASC, Id ASC;
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var item = ReadCachedScreenshot(reader);
                if (!item.MatchedSessionId.HasValue)
                    continue;

                if (!map.TryGetValue(item.MatchedSessionId.Value, out var bucket))
                {
                    bucket = [];
                    map[item.MatchedSessionId.Value] = bucket;
                }

                bucket.Add(item);
            }
        }

        return map;
    }

    internal void ApplyScreenshotCacheSync(
        IReadOnlyList<CachedScreenshot> upserts,
        IReadOnlyList<(long Id, long? MatchedGameId, long? MatchedSessionId)> matchUpdates,
        IReadOnlyList<long> deleteIds,
        DateTimeOffset completedAtUtc)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);

        HashSet<long>? liveGameIds = null;
        HashSet<long>? liveSessionIds = null;
        if (upserts.Count > 0 || matchUpdates.Count > 0)
        {
            liveGameIds = new HashSet<long>();
            using (var gCmd = conn.CreateCommand())
            {
                gCmd.Transaction = tx;
                gCmd.CommandText = "SELECT Id FROM Games;";
                using var reader = gCmd.ExecuteReader();
                while (reader.Read())
                    liveGameIds.Add(reader.GetInt64(0));
            }

            liveSessionIds = new HashSet<long>();
            using (var sCmd = conn.CreateCommand())
            {
                sCmd.Transaction = tx;
                sCmd.CommandText = "SELECT Id FROM Sessions;";
                using var reader = sCmd.ExecuteReader();
                while (reader.Read())
                    liveSessionIds.Add(reader.GetInt64(0));
            }
        }

        (long? GameId, long? SessionId) SanitizeMatchIds(long? gameId, long? sessionId)
        {
            if (!gameId.HasValue || liveGameIds is null || !liveGameIds.Contains(gameId.Value))
                return (null, null);

            if (!sessionId.HasValue || liveSessionIds is null || !liveSessionIds.Contains(sessionId.Value))
                return (gameId, null);

            return (gameId, sessionId);
        }

        if (deleteIds.Count > 0)
        {
            using var delCmd = conn.CreateCommand();
            delCmd.Transaction = tx;
            delCmd.CommandText = "DELETE FROM ScreenshotCache WHERE Id = @id;";
            var idParam = delCmd.Parameters.Add("@id", SqliteType.Integer);
            foreach (var id in deleteIds)
            {
                idParam.Value = id;
                delCmd.ExecuteNonQuery();
            }
        }

        if (upserts.Count > 0)
        {
            using var upsertCmd = conn.CreateCommand();
            upsertCmd.Transaction = tx;
            upsertCmd.CommandText = """
                INSERT INTO ScreenshotCache (
                    FilePath, RootFolder, FileSizeBytes, LastWriteUtc, CapturedUtc, MatchedGameId, MatchedSessionId
                )
                VALUES (
                    @filePath, @rootFolder, @fileSizeBytes, @lastWriteUtc, @capturedUtc, @matchedGameId, @matchedSessionId
                )
                ON CONFLICT(FilePath) DO UPDATE SET
                    RootFolder = excluded.RootFolder,
                    FileSizeBytes = excluded.FileSizeBytes,
                    LastWriteUtc = excluded.LastWriteUtc,
                    CapturedUtc = excluded.CapturedUtc,
                    MatchedGameId = excluded.MatchedGameId,
                    MatchedSessionId = excluded.MatchedSessionId;
                """;
            var pFilePath = upsertCmd.Parameters.Add("@filePath", SqliteType.Text);
            var pRootFolder = upsertCmd.Parameters.Add("@rootFolder", SqliteType.Text);
            var pFileSize = upsertCmd.Parameters.Add("@fileSizeBytes", SqliteType.Integer);
            var pLastWrite = upsertCmd.Parameters.Add("@lastWriteUtc", SqliteType.Text);
            var pCaptured = upsertCmd.Parameters.Add("@capturedUtc", SqliteType.Text);
            var pGameId = upsertCmd.Parameters.Add("@matchedGameId", SqliteType.Integer);
            var pSessionId = upsertCmd.Parameters.Add("@matchedSessionId", SqliteType.Integer);

            foreach (var item in upserts)
            {
                var (safeGameId, safeSessionId) = SanitizeMatchIds(item.MatchedGameId, item.MatchedSessionId);
                pFilePath.Value = item.FilePath;
                pRootFolder.Value = item.RootFolder;
                pFileSize.Value = item.FileSizeBytes;
                pLastWrite.Value = FormatUtc(item.LastWriteUtc);
                pCaptured.Value = FormatUtc(item.CapturedUtc);
                pGameId.Value = safeGameId.HasValue ? safeGameId.Value : DBNull.Value;
                pSessionId.Value = safeSessionId.HasValue ? safeSessionId.Value : DBNull.Value;
                upsertCmd.ExecuteNonQuery();
            }
        }

        if (matchUpdates.Count > 0)
        {
            using var updCmd = conn.CreateCommand();
            updCmd.Transaction = tx;
            updCmd.CommandText = """
                UPDATE ScreenshotCache
                SET MatchedGameId = @matchedGameId,
                    MatchedSessionId = @matchedSessionId
                WHERE Id = @id;
                """;
            var pId = updCmd.Parameters.Add("@id", SqliteType.Integer);
            var pGameId = updCmd.Parameters.Add("@matchedGameId", SqliteType.Integer);
            var pSessionId = updCmd.Parameters.Add("@matchedSessionId", SqliteType.Integer);

            foreach (var (id, matchedGameId, matchedSessionId) in matchUpdates)
            {
                var (safeGameId, safeSessionId) = SanitizeMatchIds(matchedGameId, matchedSessionId);
                pId.Value = id;
                pGameId.Value = safeGameId.HasValue ? safeGameId.Value : DBNull.Value;
                pSessionId.Value = safeSessionId.HasValue ? safeSessionId.Value : DBNull.Value;
                updCmd.ExecuteNonQuery();
            }
        }

        SetSetting(conn, tx, LastScreenshotScanUtcSettingKey, FormatUtc(completedAtUtc), completedAtUtc);
        tx.Commit();
    }

    private static CachedScreenshot ReadCachedScreenshot(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        FilePath = reader.GetString(1),
        RootFolder = reader.GetString(2),
        FileSizeBytes = reader.GetInt64(3),
        LastWriteUtc = ParseUtc(reader.GetString(4)),
        CapturedUtc = ParseUtc(reader.GetString(5)),
        MatchedGameId = reader.IsDBNull(6) ? null : reader.GetInt64(6),
        MatchedSessionId = reader.IsDBNull(7) ? null : reader.GetInt64(7)
    };
}

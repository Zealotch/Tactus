using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public sealed partial class TactusDb
{
    public DatabaseDiagnostics GetDatabaseDiagnostics()
    {
        using var conn = OpenConnection();

        var schemaVersion = GetSchemaVersion(conn, null);

        string journalMode;
        using (var jmCmd = conn.CreateCommand())
        {
            jmCmd.CommandText = "PRAGMA journal_mode;";
            journalMode = Convert.ToString(jmCmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "unknown";
        }

        int totalGames = 0;
        int activeTrackedGames = 0;
        int pausedGames = 0;
        int hiddenGames = 0;
        using (var gamesCmd = conn.CreateCommand())
        {
            gamesCmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN IsTrackingPaused = 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN IsTrackingPaused != 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN IsHidden != 0 THEN 1 ELSE 0 END), 0)
                FROM Games;
                """;
            using var reader = gamesCmd.ExecuteReader();
            if (reader.Read())
            {
                totalGames = (int)reader.GetInt64(0);
                activeTrackedGames = (int)reader.GetInt64(1);
                pausedGames = (int)reader.GetInt64(2);
                hiddenGames = (int)reader.GetInt64(3);
            }
        }

        int totalSessions = 0;
        int openSessions = 0;
        using (var sessCmd = conn.CreateCommand())
        {
            sessCmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN IsOpen != 0 THEN 1 ELSE 0 END), 0)
                FROM Sessions;
                """;
            using var reader = sessCmd.ExecuteReader();
            if (reader.Read())
            {
                totalSessions = (int)reader.GetInt64(0);
                openSessions = (int)reader.GetInt64(1);
            }
        }

        return new DatabaseDiagnostics
        {
            DatabasePath = DatabasePath,
            DatabaseSizeBytes = TryGetFileLength(DatabasePath),
            WalSizeBytes = TryGetFileLength(DatabasePath + "-wal"),
            ShmSizeBytes = TryGetFileLength(DatabasePath + "-shm"),
            SchemaVersion = schemaVersion,
            JournalMode = journalMode,
            TotalGames = totalGames,
            ActiveTrackedGames = activeTrackedGames,
            PausedGames = pausedGames,
            HiddenGames = hiddenGames,
            TotalSessions = totalSessions,
            OpenSessions = openSessions
        };
    }

    public DatabaseOptimizationResult OptimizeDatabase()
    {
        var bytesBefore = GetTotalDatabaseBytes();
        try
        {
            using (var conn = OpenConnection())
            {
                using (var checkpointCmd = conn.CreateCommand())
                {
                    checkpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    checkpointCmd.ExecuteNonQuery();
                }

                using (var vacuumCmd = conn.CreateCommand())
                {
                    vacuumCmd.CommandText = "VACUUM;";
                    vacuumCmd.ExecuteNonQuery();
                }

                using (var postCheckpointCmd = conn.CreateCommand())
                {
                    postCheckpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    postCheckpointCmd.ExecuteNonQuery();
                }
            }

            var bytesAfter = GetTotalDatabaseBytes();
            var saved = Math.Max(0L, bytesBefore - bytesAfter);
            return new DatabaseOptimizationResult
            {
                Success = true,
                Message = saved > 0
                    ? $"Optimized (saved {FormatCompactBytes(saved)})."
                    : "Database optimized (already compact).",
                BytesBefore = bytesBefore,
                BytesAfter = bytesAfter,
                SavedBytes = saved
            };
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            var bytesAfter = GetTotalDatabaseBytes();
            return new DatabaseOptimizationResult
            {
                Success = false,
                Message = "Database is currently busy (background checkpoint). Try again shortly.",
                BytesBefore = bytesBefore,
                BytesAfter = bytesAfter,
                SavedBytes = 0
            };
        }
        catch (SqliteException ex)
        {
            var bytesAfter = GetTotalDatabaseBytes();
            return new DatabaseOptimizationResult
            {
                Success = false,
                Message = $"Optimization failed: {ex.Message}",
                BytesBefore = bytesBefore,
                BytesAfter = bytesAfter,
                SavedBytes = 0
            };
        }
    }

    private long GetTotalDatabaseBytes() =>
        TryGetFileLength(DatabasePath) +
        TryGetFileLength(DatabasePath + "-wal") +
        TryGetFileLength(DatabasePath + "-shm");

    private static string FormatCompactBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = Math.Max(0, bytes);
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{(long)value} B"
            : $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {units[unitIndex]}";
    }

    private static long TryGetFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch
        {
            return 0;
        }
    }

}

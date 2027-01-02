using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Tactus.Core;

public static class DatabaseMaintenanceService
{
    private static readonly HashSet<string> IconExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".ico",
        ".jpg",
        ".jpeg",
        ".bmp"
    };

    public static IntegrityCheckResult VerifyIntegrity(TactusDb db)
    {
        ArgumentNullException.ThrowIfNull(db);

        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";

        var rows = new List<string>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                    rows.Add(reader.GetString(0));
            }
        }

        if (rows.Count == 1 && string.Equals(rows[0], "ok", StringComparison.OrdinalIgnoreCase))
            return new IntegrityCheckResult(true, "Integrity check passed (ok).");

        var detail = rows.Count == 0 ? "No integrity check output returned." : string.Join("; ", rows.Take(5));
        return new IntegrityCheckResult(false, $"Integrity issues found: {detail}");
    }

    public static CompactDatabaseResult CompactDatabase(TactusDb db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var beforeBytes = GetDatabaseFootprintBytes(db.DatabasePath);
        if (db.GetOpenSessions().Count > 0)
        {
            return new CompactDatabaseResult(
                Success: false,
                Message: "Cannot compact database while a game session is active.",
                BeforeBytes: beforeBytes,
                AfterBytes: beforeBytes,
                ReclaimedBytes: 0);
        }

        try
        {
            using (var conn = db.OpenConnection())
            {
                using (var cp1 = conn.CreateCommand())
                {
                    cp1.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cp1.ExecuteNonQuery();
                }

                using (var vacuum = conn.CreateCommand())
                {
                    vacuum.CommandText = "VACUUM;";
                    vacuum.ExecuteNonQuery();
                }

                using (var cp2 = conn.CreateCommand())
                {
                    cp2.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                    cp2.ExecuteNonQuery();
                }
            }

            var afterBytes = GetDatabaseFootprintBytes(db.DatabasePath);
            var reclaimed = Math.Max(0L, beforeBytes - afterBytes);
            var message = reclaimed > 0
                ? $"Compacted database (reclaimed {FormatCompactBytes(reclaimed)})."
                : "Database compacted (already optimal).";

            return new CompactDatabaseResult(
                Success: true,
                Message: message,
                BeforeBytes: beforeBytes,
                AfterBytes: afterBytes,
                ReclaimedBytes: reclaimed);
        }
        catch (SqliteException ex)
        {
            var afterBytes = GetDatabaseFootprintBytes(db.DatabasePath);
            return new CompactDatabaseResult(
                Success: false,
                Message: $"Compact failed: {ex.Message}",
                BeforeBytes: beforeBytes,
                AfterBytes: afterBytes,
                ReclaimedBytes: 0);
        }
    }

    public static IconCacheStats GetIconCacheStats(string iconsDirectory)
    {
        if (string.IsNullOrWhiteSpace(iconsDirectory) || !Directory.Exists(iconsDirectory))
            return new IconCacheStats(0, 0);

        int count = 0;
        long bytes = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(iconsDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                var ext = Path.GetExtension(file);
                if (!IconExtensions.Contains(ext))
                    continue;

                try
                {
                    bytes += new FileInfo(file).Length;
                    count++;
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return new IconCacheStats(count, bytes);
    }

    public static OrphanIconCleanupResult CleanOrphanIcons(TactusDb db, string iconsDirectory)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (string.IsNullOrWhiteSpace(iconsDirectory) || !Directory.Exists(iconsDirectory))
            return new OrphanIconCleanupResult(0, 0, 0);

        var referencedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var games = db.GetAllGames();
        foreach (var game in games)
        {
            referencedFiles.Add(DataPaths.GetCustomIconFileName(game.Id));
            if (!string.IsNullOrWhiteSpace(game.IconCachePath))
                referencedFiles.Add(Path.GetFileName(game.IconCachePath));
        }

        int scanned = 0;
        int removed = 0;
        long reclaimedBytes = 0;

        foreach (var file in Directory.EnumerateFiles(iconsDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(file);
            if (!IconExtensions.Contains(ext))
                continue;

            scanned++;
            var fileName = Path.GetFileName(file);
            if (referencedFiles.Contains(fileName))
                continue;

            try
            {
                var len = new FileInfo(file).Length;
                File.Delete(file);
                removed++;
                reclaimedBytes += len;
            }
            catch
            {
            }
        }

        return new OrphanIconCleanupResult(scanned, removed, reclaimedBytes);
    }

    private static long GetDatabaseFootprintBytes(string dbPath)
    {
        static long SafeLength(string path)
        {
            try
            {
                return File.Exists(path) ? new FileInfo(path).Length : 0L;
            }
            catch
            {
                return 0L;
            }
        }

        return SafeLength(dbPath) + SafeLength(dbPath + "-wal") + SafeLength(dbPath + "-shm");
    }

    public static string FormatCompactBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes.ToString(CultureInfo.InvariantCulture)} B";
        if (bytes < 1024 * 1024)
            return $"{(bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)} KB";
        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture)} MB";
    }
}

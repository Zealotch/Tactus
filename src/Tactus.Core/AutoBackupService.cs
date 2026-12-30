using System.Globalization;

namespace Tactus.Core;

public static class AutoBackupService
{
    public const string BackupFilePrefix = "auto-backup-";
    public const string BackupSearchPattern = "auto-backup-*.json";

    private sealed class FixedClock(DateTimeOffset utcNow) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow.ToUniversalTime();
    }

    public static AutoBackupResult GetStatus(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var backupsDir = Path.Combine(Path.GetFullPath(dataDirectory), DataPaths.BackupsFolderName);
        var snapshots = ListSnapshotsOrderedNewestFirst(backupsDir);
        if (snapshots.Count == 0)
        {
            return new AutoBackupResult
            {
                CreatedNew = false,
                SnapshotCount = 0,
                LatestBackupPath = null,
                LatestBackupAtUtc = null
            };
        }

        return new AutoBackupResult
        {
            CreatedNew = false,
            SnapshotCount = snapshots.Count,
            LatestBackupPath = snapshots[0].Path,
            LatestBackupAtUtc = snapshots[0].TimestampUtc
        };
    }

    public static AutoBackupResult EnsurePeriodicBackupIfDue(
        TactusDb db,
        string dataDirectory,
        int intervalDays = 7,
        int maxSnapshots = 5,
        DateTimeOffset? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (intervalDays < 1)
            throw new ArgumentOutOfRangeException(nameof(intervalDays), "Interval must be at least 1 day.");
        if (maxSnapshots < 1)
            throw new ArgumentOutOfRangeException(nameof(maxSnapshots), "Max snapshots must be at least 1.");

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var backupsDir = Path.Combine(Path.GetFullPath(dataDirectory), DataPaths.BackupsFolderName);
        var existing = ListSnapshotsOrderedNewestFirst(backupsDir);

        var diag = db.GetDatabaseDiagnostics();
        if (diag.TotalGames == 0 && diag.TotalSessions == 0)
        {
            return new AutoBackupResult
            {
                CreatedNew = false,
                SnapshotCount = existing.Count,
                LatestBackupPath = existing.Count > 0 ? existing[0].Path : null,
                LatestBackupAtUtc = existing.Count > 0 ? existing[0].TimestampUtc : null
            };
        }

        var isDue = existing.Count == 0 || (nowUtc - existing[0].TimestampUtc) >= TimeSpan.FromDays(intervalDays);
        if (!isDue)
        {
            return new AutoBackupResult
            {
                CreatedNew = false,
                SnapshotCount = existing.Count,
                LatestBackupPath = existing[0].Path,
                LatestBackupAtUtc = existing[0].TimestampUtc
            };
        }

        Directory.CreateDirectory(backupsDir);
        var fileName = $"{BackupFilePrefix}{nowUtc.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.json";
        var targetPath = Path.Combine(backupsDir, fileName);

        var backupService = new BackupService(db, new FixedClock(nowUtc));
        backupService.Export(targetPath);

        try
        {
            File.SetLastWriteTimeUtc(targetPath, nowUtc.UtcDateTime);
        }
        catch
        {
        }

        var updated = ListSnapshotsOrderedNewestFirst(backupsDir);
        for (int i = maxSnapshots; i < updated.Count; i++)
        {
            try
            {
                File.Delete(updated[i].Path);
            }
            catch
            {
            }
        }

        var remaining = ListSnapshotsOrderedNewestFirst(backupsDir);
        return new AutoBackupResult
        {
            CreatedNew = true,
            SnapshotCount = remaining.Count,
            LatestBackupPath = remaining.Count > 0 ? remaining[0].Path : targetPath,
            LatestBackupAtUtc = remaining.Count > 0 ? remaining[0].TimestampUtc : nowUtc
        };
    }

    private static List<(string Path, DateTimeOffset TimestampUtc, DateOnly? NameDate)> ListSnapshotsOrderedNewestFirst(string backupsDir)
    {
        if (!Directory.Exists(backupsDir))
            return [];

        var list = new List<(string Path, DateTimeOffset TimestampUtc, DateOnly? NameDate)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(backupsDir, BackupSearchPattern, SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                DateOnly? parsedDate = null;
                if (name.Length == BackupFilePrefix.Length + 8 &&
                    name.StartsWith(BackupFilePrefix, StringComparison.OrdinalIgnoreCase) &&
                    DateOnly.TryParseExact(name.AsSpan(BackupFilePrefix.Length), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                {
                    parsedDate = d;
                }

                DateTimeOffset tsUtc;
                try
                {
                    tsUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
                }
                catch
                {
                    tsUtc = parsedDate.HasValue
                        ? new DateTimeOffset(parsedDate.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
                        : DateTimeOffset.MinValue;
                }

                list.Add((file, tsUtc, parsedDate));
            }
        }
        catch
        {
            return [];
        }

        list.Sort(static (a, b) =>
        {
            var cmpTs = b.TimestampUtc.CompareTo(a.TimestampUtc);
            if (cmpTs != 0)
                return cmpTs;

            var cmpDate = (b.NameDate ?? DateOnly.MinValue).CompareTo(a.NameDate ?? DateOnly.MinValue);
            if (cmpDate != 0)
                return cmpDate;

            return StringComparer.OrdinalIgnoreCase.Compare(b.Path, a.Path);
        });

        return list;
    }
}

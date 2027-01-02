using System.Globalization;

namespace Tactus.Core;

public static class AutoBackupService
{
    public const string BackupFilePrefix = "auto-backup-";
    public const string BackupSearchPattern = "auto-backup-*.json";
    public const string AutoBackupZipPrefix = "Tactus-AutoBackup-";
    public const string AutoBackupZipSearchPattern = "Tactus-AutoBackup-*.zip";

    private sealed class FixedClock(DateTimeOffset utcNow) : ISystemClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow.ToUniversalTime();
    }

    public static int GetIntervalDays(AutoBackupConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.Schedule switch
        {
            AutoBackupSchedule.Weekly => 7,
            AutoBackupSchedule.Monthly => 30,
            AutoBackupSchedule.Custom => Math.Clamp(config.CustomIntervalDays, 1, 365),
            _ => 0
        };
    }

    public static bool IsBackupDue(AutoBackupConfig config, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(config);
        var intervalDays = GetIntervalDays(config);
        if (intervalDays <= 0)
            return false;

        if (!config.LastBackupUtc.HasValue)
            return true;

        var elapsed = utcNow.ToUniversalTime() - config.LastBackupUtc.Value.ToUniversalTime();
        return elapsed.TotalDays >= intervalDays;
    }

    public static string ResolveDestinationFolder(AutoBackupConfig config, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        if (!string.IsNullOrWhiteSpace(config.DestinationFolder))
            return config.DestinationFolder.Trim();

        return Path.Combine(Path.GetFullPath(dataDirectory), DataPaths.BackupsFolderName);
    }

    public static IReadOnlyList<string> ListAutoBackupArchivesNewestFirst(string destinationFolder)
    {
        if (string.IsNullOrWhiteSpace(destinationFolder) || !Directory.Exists(destinationFolder))
            return [];

        var items = new List<(string Path, DateTime LastWriteUtc)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(destinationFolder, AutoBackupZipSearchPattern, SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.StartsWith(AutoBackupZipPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                DateTime mtime;
                try
                {
                    mtime = File.GetLastWriteTimeUtc(file);
                }
                catch
                {
                    mtime = DateTime.MinValue;
                }

                items.Add((file, mtime));
            }
        }
        catch
        {
            return [];
        }

        items.Sort(static (a, b) =>
        {
            var cmpTime = b.LastWriteUtc.CompareTo(a.LastWriteUtc);
            return cmpTime != 0 ? cmpTime : StringComparer.OrdinalIgnoreCase.Compare(b.Path, a.Path);
        });

        return items.Select(static x => x.Path).ToList();
    }

    public static AutoBackupRunResult RunAutoBackup(
        TactusDb db,
        string dataDirectory,
        AutoBackupConfig config,
        DateTimeOffset? utcNow = null,
        string appVersion = TactusAppVersion.Fallback)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(config);

        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var normalized = TactusDb.NormalizeAutoBackupConfig(config);
        var retention = Math.Clamp(normalized.RetentionCount, 1, 30);

        try
        {
            var rawDest = ResolveDestinationFolder(normalized, dataDirectory);
            var fullDestDir = Path.GetFullPath(rawDest);

            var root = Path.GetPathRoot(fullDestDir);
            if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
                throw new DirectoryNotFoundException($"Backup destination drive or root '{root}' is unavailable.");

            Directory.CreateDirectory(fullDestDir);

            var stamp = nowUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var baseName = $"{AutoBackupZipPrefix}{stamp}";
            var targetZipPath = Path.Combine(fullDestDir, $"{baseName}.zip");
            int suffix = 1;
            while (File.Exists(targetZipPath))
            {
                targetZipPath = Path.Combine(fullDestDir, $"{baseName}-{suffix}.zip");
                suffix++;
            }

            var backupService = new BackupService(db, new FixedClock(nowUtc));
            backupService.ExportCompleteBackupZip(targetZipPath, dataDirectory, appVersion);

            try
            {
                File.SetLastWriteTimeUtc(targetZipPath, nowUtc.UtcDateTime);
            }
            catch
            {
            }

            var allAutoBackups = ListAutoBackupArchivesNewestFirst(fullDestDir);
            int deleted = 0;
            for (int i = retention; i < allAutoBackups.Count; i++)
            {
                try
                {
                    File.Delete(allAutoBackups[i]);
                    deleted++;
                }
                catch
                {
                }
            }

            var remaining = ListAutoBackupArchivesNewestFirst(fullDestDir).Count;
            var updatedConfig = normalized with
            {
                LastBackupUtc = nowUtc,
                LastError = null
            };
            db.SetAutoBackupConfig(updatedConfig, nowUtc);

            return new AutoBackupRunResult
            {
                Success = true,
                BackupFilePath = targetZipPath,
                RotatedDeletedCount = deleted,
                RemainingAutoBackups = remaining,
                UpdatedConfig = updatedConfig
            };
        }
        catch (Exception ex)
        {
            var failedConfig = normalized with
            {
                LastError = ex.Message
            };

            try
            {
                db.SetAutoBackupConfig(failedConfig, nowUtc);
            }
            catch
            {
            }

            return new AutoBackupRunResult
            {
                Success = false,
                ErrorMessage = ex.Message,
                UpdatedConfig = failedConfig
            };
        }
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

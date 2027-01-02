using System.IO.Compression;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V08BackupAndMaintenanceTests
{
    private static long AddSampleGame(TactusDb db, string name, string exeName, string? iconCachePath = null) =>
        db.InsertGame(new Game
        {
            DisplayName = name,
            ExePath = $@"D:\Games\{Path.GetFileNameWithoutExtension(exeName)}\{exeName}",
            ExeName = exeName,
            IconCachePath = iconCachePath,
            CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)
        });

    [Fact]
    public void AutoBackupConfig_RoundTripsInAppSettings_WithoutChangingSchemaVersion()
    {
        using var scope = new TempDbScope();
        Assert.Equal(TactusDb.CurrentSchemaVersion, scope.Db.GetSchemaVersion());

        var lastUtc = new DateTimeOffset(2026, 12, 20, 14, 30, 0, TimeSpan.Zero);
        var cfg = new AutoBackupConfig
        {
            Schedule = AutoBackupSchedule.Custom,
            CustomIntervalDays = 14,
            RetentionCount = 8,
            DestinationFolder = @"D:\Backups\Tactus",
            LastBackupUtc = lastUtc,
            LastError = null
        };

        scope.Db.SetAutoBackupConfig(cfg);
        var loaded = scope.Db.GetAutoBackupConfig();

        Assert.Equal(AutoBackupSchedule.Custom, loaded.Schedule);
        Assert.Equal(14, loaded.CustomIntervalDays);
        Assert.Equal(8, loaded.RetentionCount);
        Assert.Equal(@"D:\Backups\Tactus", loaded.DestinationFolder);
        Assert.Equal(lastUtc, loaded.LastBackupUtc);
        Assert.Null(loaded.LastError);
        Assert.Equal(TactusDb.CurrentSchemaVersion, scope.Db.GetSchemaVersion());
    }

    [Fact]
    public void IsBackupDue_RespectsOff_Weekly_Monthly_AndCustomSchedules()
    {
        var baseUtc = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        var offCfg = new AutoBackupConfig { Schedule = AutoBackupSchedule.Off, LastBackupUtc = null };
        Assert.False(AutoBackupService.IsBackupDue(offCfg, baseUtc));

        var weeklyNever = new AutoBackupConfig { Schedule = AutoBackupSchedule.Weekly, LastBackupUtc = null };
        Assert.True(AutoBackupService.IsBackupDue(weeklyNever, baseUtc));

        var weeklyRecent = new AutoBackupConfig { Schedule = AutoBackupSchedule.Weekly, LastBackupUtc = baseUtc };
        Assert.False(AutoBackupService.IsBackupDue(weeklyRecent, baseUtc.AddDays(6.9)));
        Assert.True(AutoBackupService.IsBackupDue(weeklyRecent, baseUtc.AddDays(7.0)));

        var monthlyRecent = new AutoBackupConfig { Schedule = AutoBackupSchedule.Monthly, LastBackupUtc = baseUtc };
        Assert.False(AutoBackupService.IsBackupDue(monthlyRecent, baseUtc.AddDays(29)));
        Assert.True(AutoBackupService.IsBackupDue(monthlyRecent, baseUtc.AddDays(30)));

        var customRecent = new AutoBackupConfig { Schedule = AutoBackupSchedule.Custom, CustomIntervalDays = 3, LastBackupUtc = baseUtc };
        Assert.False(AutoBackupService.IsBackupDue(customRecent, baseUtc.AddDays(2.5)));
        Assert.True(AutoBackupService.IsBackupDue(customRecent, baseUtc.AddDays(3.0)));
    }

    [Fact]
    public void RunAutoBackup_ProducesValidZipWithDbAndIcons_AndUpdatesLastBackupUtc()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var iconsDir = Path.Combine(dataDir, DataPaths.IconsFolderName);
        Directory.CreateDirectory(iconsDir);
        File.WriteAllBytes(Path.Combine(iconsDir, "sample.png"), [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllText(Path.Combine(dataDir, "ui-state.json"), "{}");

        var gameId = AddSampleGame(scope.Db, "Elden Ring", "eldenring.exe", "sample.png");
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero), 3600, utcNow: new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));

        var runUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var cfg = new AutoBackupConfig { Schedule = AutoBackupSchedule.Weekly, RetentionCount = 5 };
        var result = AutoBackupService.RunAutoBackup(scope.Db, dataDir, cfg, runUtc, appVersion: "0.8.0");

        Assert.True(result.Success);
        Assert.NotNull(result.BackupFilePath);
        Assert.True(File.Exists(result.BackupFilePath));
        Assert.StartsWith("Tactus-AutoBackup-", Path.GetFileName(result.BackupFilePath));
        Assert.EndsWith(".zip", Path.GetFileName(result.BackupFilePath));

        using (var zip = ZipFile.OpenRead(result.BackupFilePath!))
        {
            Assert.NotNull(zip.GetEntry("tactus.db"));
            Assert.NotNull(zip.GetEntry("icons/sample.png"));
            Assert.NotNull(zip.GetEntry("ui-state.json"));
            Assert.NotNull(zip.GetEntry("bundle-manifest.json"));
        }

        var reloaded = scope.Db.GetAutoBackupConfig();
        Assert.Equal(runUtc, reloaded.LastBackupUtc);
        Assert.Null(reloaded.LastError);
    }

    [Fact]
    public void RunAutoBackup_RotatesOnlyAutoBackupPattern_AndPreservesManualFiles()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var destDir = Path.Combine(dataDir, "custom-backups");
        Directory.CreateDirectory(destDir);

        var manualZip = Path.Combine(destDir, "manual-backup-2026.zip");
        var userTxt = Path.Combine(destDir, "readme.txt");
        File.WriteAllText(manualZip, "manual");
        File.WriteAllText(userTxt, "keep me");

        AddSampleGame(scope.Db, "Balatro", "balatro.exe");

        var cfg = new AutoBackupConfig
        {
            Schedule = AutoBackupSchedule.Weekly,
            RetentionCount = 2,
            DestinationFolder = destDir
        };

        var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var r1 = AutoBackupService.RunAutoBackup(scope.Db, dataDir, cfg, t0);
        var r2 = AutoBackupService.RunAutoBackup(scope.Db, dataDir, r1.UpdatedConfig, t0.AddDays(7));
        var r3 = AutoBackupService.RunAutoBackup(scope.Db, dataDir, r2.UpdatedConfig, t0.AddDays(14));

        Assert.True(r1.Success && r2.Success && r3.Success);
        Assert.Equal(1, r3.RotatedDeletedCount);
        Assert.Equal(2, r3.RemainingAutoBackups);

        Assert.False(File.Exists(r1.BackupFilePath));
        Assert.True(File.Exists(r2.BackupFilePath));
        Assert.True(File.Exists(r3.BackupFilePath));
        Assert.True(File.Exists(manualZip));
        Assert.True(File.Exists(userTxt));
    }

    [Fact]
    public void RunAutoBackup_HandlesInvalidDestinationGracefully_AndRecordsLastError()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var invalidDest = Path.Combine(dataDir, "bad\0path");

        var cfg = new AutoBackupConfig
        {
            Schedule = AutoBackupSchedule.Weekly,
            DestinationFolder = invalidDest
        };

        var result = AutoBackupService.RunAutoBackup(scope.Db, dataDir, cfg, new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero));

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.False(string.IsNullOrWhiteSpace(scope.Db.GetAutoBackupConfig().LastError));
    }

    [Fact]
    public void VerifyIntegrity_ReturnsHealthyOnValidDatabase()
    {
        using var scope = new TempDbScope();
        AddSampleGame(scope.Db, "Hades", "hades.exe");

        var result = DatabaseMaintenanceService.VerifyIntegrity(scope.Db);

        Assert.True(result.IsHealthy);
        Assert.Contains("ok", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompactDatabase_SucceedsWhenNoOpenSessionsExist()
    {
        using var scope = new TempDbScope();
        var gameId = AddSampleGame(scope.Db, "Celeste", "celeste.exe");
        var start = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(gameId, start, 1800, utcNow: start.AddHours(2));

        var result = DatabaseMaintenanceService.CompactDatabase(scope.Db);

        Assert.True(result.Success);
        Assert.True(result.BeforeBytes > 0);
        Assert.True(result.AfterBytes > 0);
        Assert.True(result.ReclaimedBytes >= 0);
    }

    [Fact]
    public void CompactDatabase_RefusesSafelyWhenOpenSessionIsActive()
    {
        using var scope = new TempDbScope();
        var gameId = AddSampleGame(scope.Db, "Sekiro", "sekiro.exe");
        scope.Db.InsertOpenSession(gameId, new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));

        var result = DatabaseMaintenanceService.CompactDatabase(scope.Db);

        Assert.False(result.Success);
        Assert.Contains("active", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.ReclaimedBytes);
    }

    [Fact]
    public void CleanOrphanIcons_DeletesOrphans_AndPreservesActiveCustomAndCachedIcons()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var iconsDir = Path.Combine(dataDir, DataPaths.IconsFolderName);
        Directory.CreateDirectory(iconsDir);

        var cachedName = "a1b2c3d4e5f60708090a0b0c0d0e0f10.png";
        var activeGameId = AddSampleGame(scope.Db, "Hollow Knight", "hk.exe", cachedName);
        var activeCustomName = DataPaths.GetCustomIconFileName(activeGameId);

        var activeCachedPath = Path.Combine(iconsDir, cachedName);
        var activeCustomPath = Path.Combine(iconsDir, activeCustomName);
        var orphanCachedPath = Path.Combine(iconsDir, "deadbeef000000000000000000000000.png");
        var orphanCustomPath = Path.Combine(iconsDir, "custom-9999.png");
        var tempWritePath = Path.Combine(iconsDir, "in-progress.tmp");

        File.WriteAllBytes(activeCachedPath, new byte[256]);
        File.WriteAllBytes(activeCustomPath, new byte[512]);
        File.WriteAllBytes(orphanCachedPath, new byte[1024]);
        File.WriteAllBytes(orphanCustomPath, new byte[2048]);
        File.WriteAllBytes(tempWritePath, new byte[128]);

        var result = DatabaseMaintenanceService.CleanOrphanIcons(scope.Db, iconsDir);

        Assert.Equal(4, result.ScannedFiles);
        Assert.Equal(2, result.RemovedFiles);
        Assert.Equal(3072, result.ReclaimedBytes);

        Assert.True(File.Exists(activeCachedPath));
        Assert.True(File.Exists(activeCustomPath));
        Assert.True(File.Exists(tempWritePath));
        Assert.False(File.Exists(orphanCachedPath));
        Assert.False(File.Exists(orphanCustomPath));
    }

    [Fact]
    public void CleanOrphanIcons_IsSafeOnEmptyOrMissingDirectory()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var missingDir = Path.Combine(dataDir, "does-not-exist-icons");

        var missingRes = DatabaseMaintenanceService.CleanOrphanIcons(scope.Db, missingDir);
        Assert.Equal(0, missingRes.ScannedFiles);
        Assert.Equal(0, missingRes.RemovedFiles);
        Assert.Equal(0, missingRes.ReclaimedBytes);

        Directory.CreateDirectory(missingDir);
        var emptyRes = DatabaseMaintenanceService.CleanOrphanIcons(scope.Db, missingDir);
        Assert.Equal(0, emptyRes.ScannedFiles);
        Assert.Equal(0, emptyRes.RemovedFiles);
    }

    [Fact]
    public void GetIconCacheStats_CountsOnlyIconFiles()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var iconsDir = Path.Combine(dataDir, DataPaths.IconsFolderName);
        Directory.CreateDirectory(iconsDir);

        File.WriteAllBytes(Path.Combine(iconsDir, "a.png"), new byte[300]);
        File.WriteAllBytes(Path.Combine(iconsDir, "b.ico"), new byte[700]);
        File.WriteAllBytes(Path.Combine(iconsDir, "skip.tmp"), new byte[500]);

        var stats = DatabaseMaintenanceService.GetIconCacheStats(iconsDir);
        Assert.Equal(2, stats.FileCount);
        Assert.Equal(1000, stats.TotalBytes);
    }
}

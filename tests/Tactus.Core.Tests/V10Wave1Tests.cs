using System.Text;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10Wave1Tests
{
    private static readonly IReadOnlySet<long> EmptyGames = new HashSet<long>();
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;

    private static long AddGame(
        TactusDb db,
        string name,
        string exePath,
        GameStatus status = GameStatus.Playing,
        int? rating = null,
        string? developer = null)
    {
        return db.InsertGame(new Game
        {
            DisplayName = name,
            Developer = developer,
            ExePath = exePath,
            ExeName = Path.GetFileName(exePath),
            Status = status,
            PersonalRating = rating,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
    }

    [Fact]
    public void SuspendGapDetector_NormalPollingPasses_AndSleepGapTriggersSplitClamp()
    {
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(100));
        var system = new FakeSystemClock(new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero));
        var detector = new SuspendGapDetector(unbiased, system);

        var first = detector.EvaluateTick();
        Assert.False(first.IsSleepGapDetected);

        // Normal 5s poll ticks should never trigger
        for (int i = 0; i < 6; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(5));
            system.Advance(TimeSpan.FromSeconds(5));
            var tick = detector.EvaluateTick();
            Assert.False(tick.IsSleepGapDetected);
        }

        var preSleepUtc = system.UtcNow;

        // Laptop enters Sleep/Hibernate for 8 hours: wall clock advances 8h, unbiased clock pauses (+1s)
        system.Advance(TimeSpan.FromHours(8));
        unbiased.Advance(TimeSpan.FromSeconds(1));

        var afterWake = detector.EvaluateTick();
        Assert.True(afterWake.IsSleepGapDetected);
        Assert.Equal(preSleepUtc, afterWake.LastActivePollUtc);
        Assert.Equal(system.UtcNow, afterWake.CurrentUtc);
    }

    [Fact]
    public void SessionTracker_SleepGap_FinalizesAtLastActivePollUtc_AndStartsFreshPostWakeSession()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(50));
        var system = new FakeSystemClock(new DateTimeOffset(2027, 1, 2, 20, 0, 0, TimeSpan.Zero));
        var gameId = AddGame(scope.Db, "Stellar Blade", @"D:\Games\Stellar Blade\SB.exe");

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);
        for (int i = 0; i < 4; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(5));
            system.Advance(TimeSpan.FromSeconds(5));
            tracker.ProcessTick(active);
        }

        var preSleepPollUtc = system.UtcNow;

        // 2-minute Modern Standby sleep (wall +120s, unbiased +2s -> sleepGap 118s >= 45s)
        system.Advance(TimeSpan.FromMinutes(2));
        unbiased.Advance(TimeSpan.FromSeconds(2));
        var postWakeUtc = system.UtcNow;
        tracker.ProcessTick(active);

        // Continue playing 15s post-wake, then exit
        system.Advance(TimeSpan.FromSeconds(15));
        unbiased.Advance(TimeSpan.FromSeconds(15));
        tracker.ProcessTick(active);
        tracker.ProcessTick(EmptyGames);

        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(2, sessions.Count);

        // Pre-sleep session clamped strictly at preSleepPollUtc with zero sleep inflation
        Assert.Equal(20, sessions[0].DurationSeconds);
        Assert.Equal(preSleepPollUtc, sessions[0].EndedAtUtc);
        Assert.Equal(SessionEndReason.SystemSuspend, sessions[0].EndReason);

        // Post-wake session cleanly anchored at postWakeUtc
        Assert.Equal(postWakeUtc, sessions[1].StartedAtUtc);
        Assert.Equal(15, sessions[1].DurationSeconds);
        Assert.Equal(SessionEndReason.Normal, sessions[1].EndReason);
    }

    [Fact]
    public void DriveLetterFallback_DisabledByDefault_ExactWins_AndOnlyMatchesIdenticalRelativePathWhenEnabled()
    {
        using var scope = new TempDbScope();
        var gameC = AddGame(scope.Db, "Stellar Blade", @"C:\Games\Stellar Blade\SB.exe");
        var gameDExact = AddGame(scope.Db, "Stellar Blade Copy", @"E:\Games\Stellar Blade\SB.exe");

        // Default setting is false
        Assert.False(scope.Db.IsDriveLetterFallbackEnabled());
        var matcher = new RuleMatcher(scope.Db);
        Assert.False(matcher.IsDriveLetterFallbackEnabled);

        // Exact matches work
        Assert.Equal(gameC, matcher.Match("SB.exe", @"C:\Games\Stellar Blade\SB.exe", null));
        Assert.Equal(gameDExact, matcher.Match("SB.exe", @"E:\Games\Stellar Blade\SB.exe", null));
        // Unregistered drive letter fails when disabled
        Assert.Null(matcher.Match("SB.exe", @"D:\Games\Stellar Blade\SB.exe", null));

        // Enable drive_letter_fallback and reload
        scope.Db.SetDriveLetterFallbackEnabled(true);
        Assert.True(scope.Db.IsDriveLetterFallbackEnabled());
        matcher.Reload();
        Assert.True(matcher.IsDriveLetterFallbackEnabled);

        // Exact match ALWAYS wins over fallback
        Assert.Equal(gameDExact, matcher.Match("SB.exe", @"E:\Games\Stellar Blade\SB.exe", null));
        // Identical relative folder hierarchy on another drive letter matches
        Assert.Equal(gameC, matcher.Match("SB.exe", @"D:\Games\Stellar Blade\SB.exe", null));
        // Different folder with same exe filename MUST NEVER match
        Assert.Null(matcher.Match("SB.exe", @"D:\Other\SB.exe", null));
    }

    [Fact]
    public void DuplicateGuard_DetectsNormalizedAndDriveFallbackDuplicates()
    {
        using var scope = new TempDbScope();
        AddGame(scope.Db, "Hades", @"C:\Games\Hades\Hades.exe");
        var rules = scope.Db.GetAllRules();

        // Exact & case/separator variants are detected
        Assert.True(LibraryFilter.IsExecutableTrackedByRules(@"c:/games/hades/hades.exe", rules, driveLetterFallback: false));
        Assert.False(LibraryFilter.IsExecutableTrackedByRules(@"D:\Games\Hades\Hades.exe", rules, driveLetterFallback: false));

        // With drive-letter fallback enabled, same relative path on another drive is flagged as duplicate
        Assert.True(LibraryFilter.IsExecutableTrackedByRules(@"D:\Games\Hades\Hades.exe", rules, driveLetterFallback: true));
        // Different folder with same filename is NOT a duplicate
        Assert.False(LibraryFilter.IsExecutableTrackedByRules(@"D:\Other\Hades.exe", rules, driveLetterFallback: true));
    }

    [Fact]
    public void BackupService_ValidateBackupFile_ValidatesSchemaCountsAndRejectsCorruptFilesWithoutThrowing()
    {
        using var scope = new TempDbScope();
        var gameId = AddGame(scope.Db, "Elden Ring", @"D:\Games\EldenRing\eldenring.exe");
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 5, 1, 18, 0, 0, TimeSpan.Zero), 3600, utcNow: new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero));

        // Valid DB
        var valid = BackupService.ValidateBackupFile(scope.Db.DatabasePath);
        Assert.True(valid.IsValid);
        Assert.Equal(TactusDb.CurrentSchemaVersion, valid.SchemaVersion);
        Assert.Equal(1, valid.GameCount);
        Assert.Equal(1, valid.SessionCount);
        Assert.Null(valid.ErrorMessage);

        var rootDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;

        // Missing file
        var missing = BackupService.ValidateBackupFile(Path.Combine(rootDir, "does-not-exist.db"));
        Assert.False(missing.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(missing.ErrorMessage));

        // Corrupt / non-SQLite file
        var corruptPath = Path.Combine(rootDir, "corrupt.db");
        File.WriteAllText(corruptPath, "not a real sqlite database file");
        var corrupt = BackupService.ValidateBackupFile(corruptPath);
        Assert.False(corrupt.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(corrupt.ErrorMessage));

        // Valid SQLite file missing required tables
        var foreignDbPath = Path.Combine(rootDir, "foreign.db");
        var connStr = new SqliteConnectionStringBuilder { DataSource = foreignDbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
        using (var conn = new SqliteConnection(connStr))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE Notes (Id INTEGER PRIMARY KEY); PRAGMA user_version = 9;";
            cmd.ExecuteNonQuery();
        }
        var foreign = BackupService.ValidateBackupFile(foreignDbPath);
        Assert.False(foreign.IsValid);
        Assert.Contains("missing required", foreign.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpenDataExporter_JsonArchiveIncludesTierLists_AndCsvUsesV1SchemaWithRfc4180Escaping()
    {
        using var scope = new TempDbScope();
        var g1 = AddGame(scope.Db, "Game, \"One\"", @"D:\Games\G1\g1.exe", GameStatus.Completed, rating: 10, developer: "Studio A");
        var nowUtc = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.Zero), 4200, utcNow: nowUtc, note: "Line 1,\n\"Quoted\"");

        var tierList = scope.Db.CreateTierList("2027 Favorites", utcNow: nowUtc);
        scope.Db.SaveTierListEntries(tierList.Id, [(g1, "S", 0)], utcNow: nowUtc);

        var rootDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var jsonPath = Path.Combine(rootDir, "open-archive.json");
        OpenDataExporter.ExportFullArchiveJson(scope.Db, jsonPath, appVersion: "0.9.0", exportedAtUtc: nowUtc);

        var payload = OpenDataExporter.DeserializeArchiveJson(File.ReadAllText(jsonPath));
        Assert.NotNull(payload);
        Assert.Equal(9, payload!.SchemaVersion);
        Assert.Single(payload.Games);
        Assert.Single(payload.Sessions);
        Assert.Single(payload.TierLists);
        Assert.Equal("2027 Favorites", payload.TierLists[0].Name);
        Assert.Single(payload.TierLists[0].Entries);
        Assert.Equal("S", payload.TierLists[0].Entries[0].TierKey);
        Assert.Equal("Game, \"One\"", payload.TierLists[0].Entries[0].GameName);

        var csvPath = Path.Combine(rootDir, "open-sessions.csv");
        OpenDataExporter.ExportSessionsCsv(scope.Db, csvPath, includeHidden: true, localTimeZone: UtcTz);

        var rawBytes = File.ReadAllBytes(csvPath);
        Assert.Equal(0xEF, rawBytes[0]);
        Assert.Equal(0xBB, rawBytes[1]);
        Assert.Equal(0xBF, rawBytes[2]);

        var csvText = Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
        Assert.StartsWith("SessionId,GameName,StartedAtUtc,EndedAtUtc,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,Status,Note", csvText);
        Assert.Contains("\"Game, \"\"One\"\"\"", csvText);
        Assert.Contains("\"Line 1,\n\"\"Quoted\"\"\"", csvText);
    }

    [Fact]
    public void AnnualRecap_FixesDefaultYear_UnroundedTimeOfDayArchetype_SparseGuard_AndYtdYoY()
    {
        using var scope = new TempDbScope();
        var gameId = AddGame(scope.Db, "Metaphor", @"D:\Games\Metaphor\metaphor.exe");
        var nowUtc = new DateTimeOffset(2027, 1, 2, 23, 0, 0, TimeSpan.Zero);

        // Prior year 2026: only played in August (AFTER Jan 2 YTD cutoff)
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 8, 10, 20, 0, 0, TimeSpan.Zero), 36000, utcNow: nowUtc);

        // Current in-progress year 2027 (only 1 active day!):
        // Afternoon (14:00) = 1h 53m (6780s = 50.4%), Evening (19:00) = 1h 51m (6660s = 49.6%)
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero), 6780, utcNow: nowUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2027, 1, 1, 19, 0, 0, TimeSpan.Zero), 6660, utcNow: nowUtc);

        // Default year automatically selects 2027
        Assert.Equal(2027, scope.Db.GetDefaultAnnualRecapYear(includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz));

        var report = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz);
        Assert.Equal("Afternoon", report.TimeOfDay.PeakBucketLabel);

        // Unrounded peak bucket parity: Peak Afternoon MUST emit afternoon-regular, NEVER evening-regular
        var archetypeIds = report.Archetypes.Select(static a => a.Id).ToHashSet();
        Assert.Contains("afternoon-regular", archetypeIds);
        Assert.DoesNotContain("evening-regular", archetypeIds);

        // Sparse-data guard (< 5 active days): emits opening-chapter, NEVER steady-grinder/marathoner
        Assert.Contains("opening-chapter", archetypeIds);
        Assert.DoesNotContain("steady-grinder", archetypeIds);
        Assert.DoesNotContain("marathoner", archetypeIds);

        // Favorite day duration populated
        Assert.Equal("Friday", report.FavoriteDayOfWeek);
        Assert.Equal(6780 + 6660, report.FavoriteDaySeconds);

        // Fair YTD YoY: prior year had 0m in Jan 1..2 YTD -> YearOverYear auto-collapses to null
        Assert.Null(report.YearOverYear);

        // Now add a prior-year YTD session on Jan 1, 2026 (6720s) -> YoY compares YTD-to-YTD fairly (+100%)
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 1, 1, 15, 0, 0, TimeSpan.Zero), 6720, utcNow: nowUtc);
        var reportWithYtd = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz);
        Assert.NotNull(reportWithYtd.YearOverYear);
        Assert.True(reportWithYtd.YearOverYear!.IsYtdComparison);
        Assert.Equal(2026, reportWithYtd.YearOverYear.PreviousYear);
        Assert.Equal(6720, reportWithYtd.YearOverYear.PreviousTotalSeconds);
        Assert.Equal(100.0, reportWithYtd.YearOverYear.DeltaPercent, precision: 1);
    }

    [Fact]
    public void RuleHealthChecker_DoesInstallFolderExist_HandlesMissingAndExistingPaths()
    {
        using var scope = new TempDbScope();
        var rootDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var existingExe = Path.Combine(rootDir, "game.exe");
        var missingExe = Path.Combine(rootDir, "nonexistent-folder", "game.exe");

        Assert.True(RuleHealthChecker.DoesInstallFolderExist(existingExe));
        Assert.True(RuleHealthChecker.DoesInstallFolderExist(rootDir));
        Assert.False(RuleHealthChecker.DoesInstallFolderExist(missingExe));
        Assert.False(RuleHealthChecker.DoesInstallFolderExist(null));
    }
}

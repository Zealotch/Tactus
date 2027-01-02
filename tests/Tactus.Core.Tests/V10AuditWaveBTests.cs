using System.Globalization;
using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Tactus.Core;
using Tactus.Core.Steam;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10AuditWaveBTests
{
    private static readonly IReadOnlySet<long> EmptyGames = new HashSet<long>();
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;

    private static long InsertSampleGame(
        TactusDb db,
        string name,
        string exePath,
        GameStatus status = GameStatus.Playing,
        double? rating = null,
        DateTimeOffset? completedAtUtc = null,
        long manualOffsetSeconds = 0)
    {
        return db.InsertGame(new Game
        {
            DisplayName = name,
            ExePath = exePath,
            ExeName = Path.GetFileName(exePath),
            Status = status,
            PersonalRating = rating,
            CompletedAtUtc = completedAtUtc,
            ManualOffsetSeconds = manualOffsetSeconds,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
    }

    [Fact]
    public void NonUsLocale_IdId_UsesInvariantDecimalsAcrossCoreExportsAndBackups()
    {
        var prevCulture = CultureInfo.CurrentCulture;
        var prevUiCulture = CultureInfo.CurrentUICulture;
        var idCulture = CultureInfo.GetCultureInfo("id-ID");

        try
        {
            CultureInfo.CurrentCulture = idCulture;
            CultureInfo.CurrentUICulture = idCulture;

            Assert.Equal("2.38 MB", DatabaseMaintenanceService.FormatCompactBytes(2_500_000));
            Assert.Equal("1.5 KB", DatabaseMaintenanceService.FormatCompactBytes(1536));
            Assert.Equal("9.5", DossierDisplayHelpers.FormatRating(9.5));
            Assert.Equal("2.4 MB", DossierDisplayHelpers.FormatBytesCompact(2_500_000));

            using var scope = new TempDbScope();
            var nowUtc = new DateTimeOffset(2027, 1, 20, 20, 0, 0, TimeSpan.Zero);
            var g1 = InsertSampleGame(
                scope.Db,
                "Metaphor",
                @"D:\Games\Metaphor\metaphor.exe",
                GameStatus.Completed,
                rating: 9.5,
                completedAtUtc: new DateTimeOffset(2027, 1, 15, 12, 0, 0, TimeSpan.Zero));

            // 6 active days in 2027 so habit/tempo archetypes are emitted
            for (int day = 1; day <= 6; day++)
            {
                scope.Db.AddManualSession(
                    g1,
                    new DateTimeOffset(2027, 1, day, 20, 0, 0, TimeSpan.Zero),
                    3600,
                    utcNow: nowUtc);
            }

            var annual = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz);
            Assert.NotEmpty(annual.Archetypes);
            foreach (var arch in annual.Archetypes)
                Assert.DoesNotContain(",", arch.Reason);

            var rootDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
            var csvPath = Path.Combine(rootDir, "sessions.csv");
            var jsonPath = Path.Combine(rootDir, "archive.json");
            var mdPath = Path.Combine(rootDir, "playlog.md");
            var backupJsonPath = Path.Combine(rootDir, "backup.json");

            OpenDataExporter.ExportSessionsCsv(scope.Db, csvPath, includeHidden: true, localTimeZone: UtcTz);
            OpenDataExporter.ExportFullArchiveJson(scope.Db, jsonPath, appVersion: "0.9.0", exportedAtUtc: nowUtc);
            OpenDataExporter.ExportPlayLogMarkdown(scope.Db, mdPath, includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz);

            var mdText = File.ReadAllText(mdPath);
            Assert.Contains("9.5/10", mdText);
            Assert.DoesNotContain("9,5", mdText);

            var archiveJson = File.ReadAllText(jsonPath);
            Assert.Contains("9.5", archiveJson);
            var parsedArchive = OpenDataExporter.DeserializeArchiveJson(archiveJson);
            Assert.NotNull(parsedArchive);
            Assert.Equal(9.5, parsedArchive!.Games[0].PersonalRating);

            // BackupService JSON round-trip with half-step PersonalRating = 8.5
            scope.Db.UpdateGame(scope.Db.GetGameById(g1)! with { PersonalRating = 8.5 });
            var backup = new BackupService(scope.Db, new FakeSystemClock(nowUtc));
            backup.Export(backupJsonPath);
            Assert.Contains("8.5", File.ReadAllText(backupJsonPath));

            using var restoreScope = new TempDbScope();
            new BackupService(restoreScope.Db, new FakeSystemClock(nowUtc)).Import(backupJsonPath);
            Assert.Equal(8.5, restoreScope.Db.GetGameById(g1)!.PersonalRating);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUiCulture;
        }
    }

    [Fact]
    public void MergeGames_PreservesScreenshotsDedupsTierListsAndEnforcesCompletedAtInvariant()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);

        var targetId = InsertSampleGame(
            scope.Db,
            "Target Game",
            @"D:\Games\Target\target.exe",
            GameStatus.Playing,
            completedAtUtc: null);
        var sourceId = InsertSampleGame(
            scope.Db,
            "Source Game",
            @"D:\Games\Source\source.exe",
            GameStatus.Completed,
            completedAtUtc: new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

        var sourceSessionId = scope.Db.AddManualSession(
            sourceId,
            new DateTimeOffset(2026, 12, 19, 18, 0, 0, TimeSpan.Zero),
            1800,
            utcNow: nowUtc);

        // Seed ScreenshotCache linked to source game/session
        scope.Db.ApplyScreenshotCacheSync(
            [
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\src1.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 1024,
                    LastWriteUtc = nowUtc,
                    CapturedUtc = new DateTimeOffset(2026, 12, 19, 18, 10, 0, TimeSpan.Zero),
                    MatchedGameId = sourceId,
                    MatchedSessionId = sourceSessionId
                }
            ],
            [],
            [],
            nowUtc);

        // TierList A has BOTH target and source (dedup test); TierList B has ONLY source (transfer test)
        var listA = scope.Db.CreateTierList("Shared List", utcNow: nowUtc);
        scope.Db.SaveTierListEntries(listA.Id, [(targetId, "S", 0), (sourceId, "A", 0)], utcNow: nowUtc);

        var listB = scope.Db.CreateTierList("Source Only List", utcNow: nowUtc);
        scope.Db.SaveTierListEntries(listB.Id, [(sourceId, "B", 0)], utcNow: nowUtc);

        scope.Db.MergeGames(sourceId, targetId);

        // Source deleted, target kept with Playing status and NULL CompletedAtUtc
        Assert.Null(scope.Db.GetGameById(sourceId));
        var mergedTarget = scope.Db.GetGameById(targetId)!;
        Assert.Equal(GameStatus.Playing, mergedTarget.Status);
        Assert.Null(mergedTarget.CompletedAtUtc);

        // ScreenshotCache repointed to targetId
        var targetShots = scope.Db.GetScreenshotsForGame(targetId);
        Assert.Single(targetShots);
        Assert.Equal(targetId, targetShots[0].MatchedGameId);

        // TierList A deduplicated (target entry kept); TierList B repointed to targetId
        var detailA = scope.Db.GetTierListDetail(listA.Id)!;
        Assert.Single(detailA.Entries);
        Assert.Equal(targetId, detailA.Entries[0].GameId);
        Assert.Equal("S", detailA.Entries[0].TierKey);

        var detailB = scope.Db.GetTierListDetail(listB.Id)!;
        Assert.Single(detailB.Entries);
        Assert.Equal(targetId, detailB.Entries[0].GameId);
        Assert.Equal("B", detailB.Entries[0].TierKey);
    }

    [Fact]
    public void MergeClosedSessionsAndSplitSession_RepointScreenshotCacheAccurately()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2027, 1, 10, 22, 0, 0, TimeSpan.Zero);
        var gameId = InsertSampleGame(scope.Db, "Chrono", @"D:\Games\Chrono\chrono.exe");

        var s1Start = new DateTimeOffset(2027, 1, 10, 14, 0, 0, TimeSpan.Zero);
        var s2Start = new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero);
        var s1 = scope.Db.AddManualSession(gameId, s1Start, 1800, utcNow: nowUtc);
        var s2 = scope.Db.AddManualSession(gameId, s2Start, 1800, utcNow: nowUtc);

        scope.Db.ApplyScreenshotCacheSync(
            [
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\m1.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 500,
                    LastWriteUtc = s1Start.AddMinutes(10),
                    CapturedUtc = s1Start.AddMinutes(10),
                    MatchedGameId = gameId,
                    MatchedSessionId = s1
                },
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\m2.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 500,
                    LastWriteUtc = s2Start.AddMinutes(10),
                    CapturedUtc = s2Start.AddMinutes(10),
                    MatchedGameId = gameId,
                    MatchedSessionId = s2
                }
            ],
            [],
            [],
            nowUtc);

        // Merge s1 + s2 -> both screenshots must point to merged session
        var merged = scope.Db.MergeClosedSessions(s1, s2);
        var mergedShots = scope.Db.GetScreenshotsForSession(merged.Id);
        Assert.Equal(2, mergedShots.Count);

        // Now split a 1-hour session at 30 minutes
        var splitStart = new DateTimeOffset(2027, 1, 10, 18, 0, 0, TimeSpan.Zero);
        var splitOrigId = scope.Db.AddManualSession(gameId, splitStart, 3600, utcNow: nowUtc);
        scope.Db.ApplyScreenshotCacheSync(
            [
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\sp1.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 500,
                    LastWriteUtc = splitStart.AddMinutes(10),
                    CapturedUtc = splitStart.AddMinutes(10),
                    MatchedGameId = gameId,
                    MatchedSessionId = splitOrigId
                },
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\sp2.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 500,
                    LastWriteUtc = splitStart.AddMinutes(45),
                    CapturedUtc = splitStart.AddMinutes(45),
                    MatchedGameId = gameId,
                    MatchedSessionId = splitOrigId
                }
            ],
            [],
            [],
            nowUtc);

        var part2Id = scope.Db.SplitSession(splitOrigId, 1800);
        var part1Shots = scope.Db.GetScreenshotsForSession(splitOrigId);
        var part2Shots = scope.Db.GetScreenshotsForSession(part2Id);

        Assert.Single(part1Shots);
        Assert.Equal(@"D:\Shots\sp1.png", part1Shots[0].FilePath);
        Assert.Single(part2Shots);
        Assert.Equal(@"D:\Shots\sp2.png", part2Shots[0].FilePath);
    }

    [Fact]
    public void BackupSnapshot_UsesDeleteJournalMode_ValidatesReadOnlyAndRejectsMissingV9Tables()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        InsertSampleGame(scope.Db, "Elden Ring", @"D:\Games\ER\er.exe");

        var zipPath = Path.Combine(dataDir, "complete.zip");
        var backupService = new BackupService(scope.Db);
        backupService.ExportCompleteBackupZip(zipPath, dataDir, "0.9.0");

        var extractedDb = Path.Combine(dataDir, "extracted-readonly.db");
        using (var zip = ZipFile.OpenRead(zipPath))
            zip.GetEntry(DataPaths.DatabaseFileName)!.ExtractToFile(extractedDb, overwrite: true);

        // Verify journal_mode is DELETE (not WAL)
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = extractedDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode;";
            var mode = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            Assert.Equal("delete", mode, ignoreCase: true);
        }

        // Mark ReadOnly and validate
        File.SetAttributes(extractedDb, FileAttributes.ReadOnly);
        try
        {
            var roResult = BackupService.ValidateBackupFile(extractedDb);
            Assert.True(roResult.IsValid, roResult.ErrorMessage);
            Assert.Equal(1, roResult.GameCount);
        }
        finally
        {
            File.SetAttributes(extractedDb, FileAttributes.Normal);
        }

        // Reject v9 DB missing GameRules
        var missingRulesDb = Path.Combine(dataDir, "missing-rules.db");
        CreateRawSqliteDb(missingRulesDb, """
            CREATE TABLE Games (Id INTEGER PRIMARY KEY);
            CREATE TABLE Sessions (Id INTEGER PRIMARY KEY);
            CREATE TABLE AppSettings (Key TEXT PRIMARY KEY);
            CREATE TABLE ScreenshotCache (Id INTEGER PRIMARY KEY);
            CREATE TABLE TierLists (Id INTEGER PRIMARY KEY);
            CREATE TABLE TierListEntries (Id INTEGER PRIMARY KEY);
            PRAGMA user_version = 9;
            """);
        var missingRulesRes = BackupService.ValidateBackupFile(missingRulesDb);
        Assert.False(missingRulesRes.IsValid);
        Assert.Contains("GameRules", missingRulesRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Reject v9 DB missing ScreenshotCache
        var missingShotsDb = Path.Combine(dataDir, "missing-shots.db");
        CreateRawSqliteDb(missingShotsDb, """
            CREATE TABLE Games (Id INTEGER PRIMARY KEY);
            CREATE TABLE Sessions (Id INTEGER PRIMARY KEY);
            CREATE TABLE GameRules (Id INTEGER PRIMARY KEY);
            CREATE TABLE AppSettings (Key TEXT PRIMARY KEY);
            CREATE TABLE TierLists (Id INTEGER PRIMARY KEY);
            CREATE TABLE TierListEntries (Id INTEGER PRIMARY KEY);
            PRAGMA user_version = 9;
            """);
        var missingShotsRes = BackupService.ValidateBackupFile(missingShotsDb);
        Assert.False(missingShotsRes.IsValid);
        Assert.Contains("ScreenshotCache", missingShotsRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BackupRestore_RollsBackOnFailureAndAbortsWhenWalIsLocked()
    {
        using var liveScope = new TempDbScope();
        using var srcScope = new TempDbScope();

        var liveDir = Path.GetDirectoryName(liveScope.Db.DatabasePath)!;
        var srcDir = Path.GetDirectoryName(srcScope.Db.DatabasePath)!;

        InsertSampleGame(liveScope.Db, "Original Live Game", @"D:\Games\Live\live.exe");
        InsertSampleGame(srcScope.Db, "Incoming Backup Game", @"D:\Games\Incoming\inc.exe");

        var zipPath = Path.Combine(srcDir, "incoming.zip");
        new BackupService(srcScope.Db).ExportCompleteBackupZip(zipPath, srcDir, "0.9.0");

        // 1. Simulated post-swap failure during ZIP restore MUST roll back live DB cleanly
        var failingRestoreService = new BackupService(liveScope.Db)
        {
            AfterSwapBeforeInitializeForTesting = () => throw new IOException("Simulated post-swap disk error")
        };

        Assert.Throws<InvalidDataException>(() => failingRestoreService.RestoreCompleteBackupZip(zipPath, liveDir));

        var liveGamesAfterRollback = liveScope.Db.GetAllGames(includeHidden: true);
        Assert.Single(liveGamesAfterRollback);
        Assert.Equal("Original Live Game", liveGamesAfterRollback[0].DisplayName);

        // 2. Locked -wal file MUST abort BOTH safety-backup phase AND direct sidecar cleanup before modifying live DB
        var walPath = $"{liveScope.Db.DatabasePath}-wal";
        var rawBackupDb = Path.Combine(srcDir, "raw-snapshot.db");
        using (var zip = ZipFile.OpenRead(zipPath))
            zip.GetEntry(DataPaths.DatabaseFileName)!.ExtractToFile(rawBackupDb, overwrite: true);

        SqliteConnection.ClearAllPools();
        using (var walLock = new FileStream(walPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var restoreSvc = new BackupService(liveScope.Db);
            // Mandatory pre-restore safety backup cannot proceed when DB/WAL is locked -> aborts cleanly
            Assert.Throws<InvalidOperationException>(() => restoreSvc.RestoreRawDatabaseFile(rawBackupDb, liveDir));
            // Direct replace step MUST fail strictly with IOException if -wal cannot be deleted
            Assert.Throws<IOException>(() => restoreSvc.ReplaceLiveDatabaseFromFileWithRollback(rawBackupDb, safetyBackupPath: null));
        }

        // Live DB remains untouched
        var liveGamesAfterLock = liveScope.Db.GetAllGames(includeHidden: true);
        Assert.Single(liveGamesAfterLock);
        Assert.Equal("Original Live Game", liveGamesAfterLock[0].DisplayName);
    }

    [Fact]
    public void ScreenshotCacheSync_HandlesDeletedGameOrSessionWithoutFkViolation_AndChunksOver500Ids()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
        var aliveGameId = InsertSampleGame(scope.Db, "Alive", @"D:\Games\Alive\alive.exe");

        // Reference non-existent game 9999 and non-existent session 8888 (simulating concurrent delete)
        scope.Db.ApplyScreenshotCacheSync(
            [
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\stale-game.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 100,
                    LastWriteUtc = nowUtc,
                    CapturedUtc = nowUtc,
                    MatchedGameId = 9999,
                    MatchedSessionId = 8888
                },
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\stale-session.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 100,
                    LastWriteUtc = nowUtc,
                    CapturedUtc = nowUtc,
                    MatchedGameId = aliveGameId,
                    MatchedSessionId = 7777
                }
            ],
            [],
            [],
            nowUtc);

        var stats = scope.Db.GetScreenshotCacheStats();
        Assert.Equal(2, stats.TotalIndexed);
        Assert.Equal(0, stats.MatchedCount);

        // Verify chunked parameterized query with >500 session IDs
        var liveSessionId = scope.Db.AddManualSession(aliveGameId, nowUtc.AddHours(-1), 600, utcNow: nowUtc);
        scope.Db.ApplyScreenshotCacheSync(
            [
                new CachedScreenshot
                {
                    FilePath = @"D:\Shots\valid-chunk.png",
                    RootFolder = @"D:\Shots",
                    FileSizeBytes = 100,
                    LastWriteUtc = nowUtc,
                    CapturedUtc = nowUtc.AddMinutes(-30),
                    MatchedGameId = aliveGameId,
                    MatchedSessionId = liveSessionId
                }
            ],
            [],
            [],
            nowUtc);

        var bigIdList = Enumerable.Range(10000, 620).Select(static i => (long)i).Append(liveSessionId).ToList();
        var map = scope.Db.GetScreenshotsForSessions(bigIdList);
        Assert.True(map.TryGetValue(liveSessionId, out var matched));
        Assert.Single(matched);
    }

    [Fact]
    public void SteamImport_PreservesOffsetOnZeroPlaytime_SubtractsRecorded_AndAllowsObserverExe()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-steam-waveb-{Guid.NewGuid():N}");
        try
        {
            var gameDir = Path.Combine(tempRoot, "steamapps", "common", "Observer System Redux");
            var win64Dir = Path.Combine(gameDir, "ObserverSystemRedux", "Binaries", "Win64");
            Directory.CreateDirectory(win64Dir);

            var observerExe = Path.Combine(gameDir, "Observer.exe");
            var observerShipping = Path.Combine(win64Dir, "ObserverSystemRedux-Win64-Shipping.exe");
            File.WriteAllBytes(observerExe, new byte[64]);
            File.WriteAllBytes(observerShipping, new byte[128]);

            // ObserverSystemRedux-Win64-Shipping.exe must NOT be blacklisted by "server" substring
            var detected = SteamLocalImportService.DetectMainExecutable(gameDir, "Observer: System Redux");
            Assert.Equal(observerShipping, detected);

            var plainObserverDir = Path.Combine(tempRoot, "steamapps", "common", "Observer");
            Directory.CreateDirectory(plainObserverDir);
            var plainExe = Path.Combine(plainObserverDir, "Observer.exe");
            File.WriteAllBytes(plainExe, new byte[64]);
            Assert.Equal(plainExe, SteamLocalImportService.DetectMainExecutable(plainObserverDir, "Observer"));

            // Re-import offset safety
            using var scope = new TempDbScope();
            var nowUtc = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
            var gameId = InsertSampleGame(
                scope.Db,
                "Observer",
                plainExe,
                manualOffsetSeconds: 7200); // 2h existing offset
            scope.Db.AddManualSession(gameId, nowUtc.AddHours(-2), 3600, utcNow: nowUtc); // 1h recorded

            // Re-import with 0 Steam playtime MUST NOT overwrite existing 7200s offset with 0
            var zeroCandidate = new SteamInstalledGameCandidate
            {
                AppId = "514900",
                DisplayName = "Observer",
                InstallDirectory = plainObserverDir,
                LibraryPath = tempRoot,
                DetectedExePath = plainExe,
                SteamPlaytimeMinutes = 0,
                AlreadyInTactus = true,
                ExistingGameId = gameId
            };
            var resZero = SteamLocalImportService.ImportSelectedGames(
                scope.Db,
                [new SteamGameImportRequest { Candidate = zeroCandidate, UpdateExistingOffsetIfPresent = true }],
                importPlaytimeAsOffset: true,
                addSteamTag: false);
            Assert.Equal(0, resZero.UpdatedCount);
            Assert.Equal(7200, scope.Db.GetGameById(gameId)!.ManualOffsetSeconds);

            // Re-import with 5h (300m = 18000s) Steam playtime MUST subtract 1h (3600s) recorded -> 14400s offset
            var fiveHourCandidate = new SteamInstalledGameCandidate
            {
                AppId = "514900",
                DisplayName = "Observer",
                InstallDirectory = plainObserverDir,
                LibraryPath = tempRoot,
                DetectedExePath = plainExe,
                SteamPlaytimeMinutes = 300,
                AlreadyInTactus = true,
                ExistingGameId = gameId
            };
            var resFive = SteamLocalImportService.ImportSelectedGames(
                scope.Db,
                [new SteamGameImportRequest { Candidate = fiveHourCandidate, UpdateExistingOffsetIfPresent = true }],
                importPlaytimeAsOffset: true,
                addSteamTag: false);
            Assert.Equal(1, resFive.UpdatedCount);
            Assert.Equal(14400, scope.Db.GetGameById(gameId)!.ManualOffsetSeconds);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void GameInstallPathHelper_PenalizesEngineBinariesAndRefusesUnsafeSizeWalkRoots()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-ue-waveb-{Guid.NewGuid():N}");
        try
        {
            var gameRoot = Path.Combine(tempRoot, "ChronoUE");
            var engineBin = Path.Combine(gameRoot, "Engine", "Binaries", "Win64");
            var gameBin = Path.Combine(gameRoot, "ChronoUE", "Binaries", "Win64");
            Directory.CreateDirectory(engineBin);
            Directory.CreateDirectory(gameBin);

            var engineShipping = Path.Combine(engineBin, "UnrealGame-Win64-Shipping.exe");
            var gameShipping = Path.Combine(gameBin, "ChronoUE-Win64-Shipping.exe");
            File.WriteAllBytes(engineShipping, new byte[4096]);
            File.WriteAllBytes(gameShipping, new byte[512]);

            var best = GameInstallPathHelper.SelectBestExecutable(
                gameRoot,
                [engineShipping, gameShipping],
                "ChronoUE");
            Assert.Equal(gameShipping, best);

            // Unsafe root guards: drive root & Downloads generic folder must refuse traversal
            var driveSize = GameInstallPathHelper.CalculateDirectorySize(@"C:\game.exe");
            Assert.Equal(0L, driveSize.TotalBytes);

            var downloadsDir = Path.Combine(tempRoot, "Downloads");
            Directory.CreateDirectory(downloadsDir);
            File.WriteAllBytes(Path.Combine(downloadsDir, "payload.bin"), new byte[2048]);
            var dlSize = GameInstallPathHelper.CalculateDirectorySize(Path.Combine(downloadsDir, "game.exe"));
            Assert.Equal(0L, dlSize.TotalBytes);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void SessionTracker_ClampsBackwardClockJumpAndIgnoresDuplicateOnSystemResume()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(100));
        var system = new FakeSystemClock(new DateTimeOffset(2027, 1, 2, 18, 0, 0, TimeSpan.Zero));
        var gameId = InsertSampleGame(scope.Db, "TimeTest", @"D:\Games\Time\time.exe");

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        // Start session at 18:00:00
        tracker.ProcessTick(active);
        var startedUtc = system.UtcNow;

        // Advance unbiased +10s, but move wall clock BACKWARD by 10 minutes (NTP backward jump)
        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Set(startedUtc.AddMinutes(-10));
        tracker.ProcessTick(active);
        tracker.ProcessTick(EmptyGames);

        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessions);
        Assert.True(sessions[0].EndedAtUtc >= sessions[0].StartedAtUtc);
        Assert.Equal(10, sessions[0].DurationSeconds);

        // Consecutive OnSystemResume() guard: second call while already active must NOT discard delta
        system.Set(new DateTimeOffset(2027, 1, 2, 19, 0, 0, TimeSpan.Zero));
        tracker.OnSystemSuspend();
        tracker.OnSystemResume();
        tracker.ProcessTick(active);

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(active);

        // Duplicate PBT_APMRESUMESUSPEND while IsSuspended == false
        tracker.OnSystemResume();

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(active);
        tracker.ProcessTick(EmptyGames);

        var allSessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(2, allSessions.Count);
        Assert.Equal(10, allSessions[1].DurationSeconds);
    }

    [Fact]
    public async Task TactusDb_ConcurrentCleanMachineInitialize_SucceedsAtV9()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus-init-race-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "tactus.db");

        try
        {
            var gate = new ManualResetEventSlim(false);
            var t1 = Task.Run(() =>
            {
                gate.Wait();
                using var db = new TactusDb(dbPath);
                db.Initialize();
            });
            var t2 = Task.Run(() =>
            {
                gate.Wait();
                using var db = new TactusDb(dbPath);
                db.Initialize();
            });

            gate.Set();
            await Task.WhenAll(t1, t2);

            using var verifyDb = new TactusDb(dbPath);
            Assert.Equal(TactusDb.CurrentSchemaVersion, verifyDb.GetSchemaVersion());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TryDeleteDir(tempDir);
        }
    }

    private static void CreateRawSqliteDb(string path, string sql)
    {
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
        using var conn = new SqliteConnection(connStr);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}

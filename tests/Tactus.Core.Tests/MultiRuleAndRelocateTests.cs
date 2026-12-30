using Microsoft.Data.Sqlite;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class MultiRuleAndRelocateTests
{
    [Fact]
    public void MultiRule_SingleGameWithTwoExecutables_MatchesAndTracksBothToSameGameId()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Cyber Engine",
            ExePath = @"C:\Games\Cyber\game-dx11.exe",
            ExeName = "game-dx11.exe"
        });

        var rule2Id = scope.Db.AddRuleForGame(
            gameId,
            @"C:\Games\Cyber\game-dx12.exe",
            "game-dx12.exe",
            titleRegex: null);

        Assert.True(rule2Id > 0);
        var rules = scope.Db.GetRulesForGame(gameId);
        Assert.Equal(2, rules.Count);

        var matcher = new RuleMatcher(scope.Db);
        Assert.Contains("game-dx11.exe", matcher.TrackedExeNames);
        Assert.Contains("game-dx12.exe", matcher.TrackedExeNames);
        Assert.Equal(gameId, matcher.Match("game-dx11.exe", @"C:\Games\Cyber\game-dx11.exe", null));
        Assert.Equal(gameId, matcher.Match("game-dx12.exe", @"C:\Games\Cyber\game-dx12.exe", null));

        Assert.Throws<InvalidOperationException>(() =>
            scope.Db.AddRuleForGame(gameId, @"C:\Games\Cyber\game-dx12.exe", "game-dx12.exe", null));
    }

    [Fact]
    public void MultiRule_BothExecutablesRunningSimultaneously_ZeroDoubleCountingAndClosesOnlyWhenBothExit()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Dual Binary Game",
            ExePath = @"C:\Games\Dual\launcher.exe",
            ExeName = "launcher.exe"
        });
        scope.Db.AddRuleForGame(gameId, @"C:\Games\Dual\Binaries\Win64\game-shipping.exe", "game-shipping.exe", null);

        var matcher = new RuleMatcher(scope.Db);
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var tracker = new SessionTracker(scope.Db, unbiased, system);

        HashSet<long> ScanProcesses(params (string ExeName, string ExePath)[] running)
        {
            var ids = new HashSet<long>();
            foreach (var proc in running)
            {
                var matched = matcher.Match(proc.ExeName, proc.ExePath, null);
                if (matched.HasValue)
                    ids.Add(matched.Value);
            }
            return ids;
        }

        // Tick 0: both launcher.exe and game-shipping.exe are running simultaneously
        var active0 = ScanProcesses(
            ("launcher.exe", @"C:\Games\Dual\launcher.exe"),
            ("game-shipping.exe", @"C:\Games\Dual\Binaries\Win64\game-shipping.exe"));
        Assert.Single(active0);
        tracker.ProcessTick(active0);
        Assert.Equal(1, tracker.ActiveSessionCount);
        Assert.Single(scope.Db.GetOpenSessions());

        // Tick 1 (+10s): both still running -> delta must be 10s, NOT 20s
        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(ScanProcesses(
            ("launcher.exe", @"C:\Games\Dual\launcher.exe"),
            ("game-shipping.exe", @"C:\Games\Dual\Binaries\Win64\game-shipping.exe")));
        Assert.Equal(1, tracker.ActiveSessionCount);

        // Tick 2 (+10s): launcher exits, only game-shipping.exe remains -> session stays open
        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(ScanProcesses(
            ("game-shipping.exe", @"C:\Games\Dual\Binaries\Win64\game-shipping.exe")));
        Assert.Equal(1, tracker.ActiveSessionCount);
        Assert.Single(scope.Db.GetOpenSessions());

        // Tick 3 (+5s): both exited -> session closes cleanly with exactly 20s accumulated
        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(ScanProcesses());
        Assert.Equal(0, tracker.ActiveSessionCount);

        var session = Assert.Single(scope.Db.GetSessionsByGameId(gameId));
        Assert.False(session.IsOpen);
        Assert.Equal(SessionEndReason.Normal, session.EndReason);
        Assert.Equal(20, session.DurationSeconds);
    }

    [Fact]
    public void DeleteRule_AllowsDeletingSecondaryRuleAndRejectsLastRemainingRule()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Rule Lifecycle",
            ExePath = @"C:\Games\Life\primary.exe",
            ExeName = "primary.exe"
        });
        var secondRuleId = scope.Db.AddRuleForGame(gameId, @"C:\Games\Life\secondary.exe", "secondary.exe", null);

        var rulesBefore = scope.Db.GetRulesForGame(gameId);
        Assert.Equal(2, rulesBefore.Count);
        var primaryRuleId = rulesBefore[0].Id;

        // Deleting primary rule promotes secondary rule to primary on Games table
        Assert.True(scope.Db.DeleteRule(primaryRuleId));
        var remaining = Assert.Single(scope.Db.GetRulesForGame(gameId));
        Assert.Equal(secondRuleId, remaining.Id);
        Assert.Equal(@"c:\games\life\secondary.exe", scope.Db.GetGameById(gameId)!.ExePath);

        // Deleting the last remaining rule is rejected
        Assert.False(scope.Db.DeleteRule(secondRuleId));
        Assert.Single(scope.Db.GetRulesForGame(gameId));
    }

    [Fact]
    public void RelocateGameFolder_RebasesRelativeSubpathsPreservesHistoryResetsInstallSizeAndUsesFallbackSearch()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var newRoot = Path.Combine(scope.Paths.DataDirectory, "MovedGames", "MotoGP 26");
        var shippingDir = Path.Combine(newRoot, "motogp26", "Binaries", "Win64");
        var shiftedDir = Path.Combine(newRoot, "x64");
        Directory.CreateDirectory(shippingDir);
        Directory.CreateDirectory(shiftedDir);

        var expectedShippingPath = Path.Combine(shippingDir, "motogp26-Win64-Shipping.exe");
        var expectedShiftedPath = Path.Combine(shiftedDir, "helper-tool.exe");
        File.WriteAllBytes(expectedShippingPath, [0x4D, 0x5A]);
        File.WriteAllBytes(expectedShiftedPath, [0x4D, 0x5A]);

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "MotoGP 26",
            ExePath = @"D:\OldDrive\MotoGP 26\motogp26\Binaries\Win64\motogp26-Win64-Shipping.exe",
            ExeName = "motogp26-win64-shipping.exe",
            ManualOffsetSeconds = 1800,
            Status = GameStatus.Playing,
            TagsCsv = "racing,sim",
            Notes = "Keep notes"
        });
        scope.Db.AddRuleForGame(gameId, @"D:\OldDrive\MotoGP 26\oldbin\helper-tool.exe", "helper-tool.exe", null);
        scope.Db.AddRuleForGame(gameId, @"D:\OldDrive\MotoGP 26\missing-extra.exe", "missing-extra.exe", null);

        scope.Db.UpdateGameInstallSize(gameId, 50_000_000_000L, now);
        scope.Db.AddManualSession(gameId, now.AddHours(-3), 3600, now);

        var result = scope.Db.RelocateGameFolder(gameId, newRoot);

        Assert.Equal(3, result.UpdatedRuleCount);
        Assert.Equal(PathNormalizer.NormalizeExePath(expectedShippingPath), result.NewPrimaryPath);
        Assert.Single(result.MissingExecutablePaths);
        Assert.EndsWith("missing-extra.exe", result.MissingExecutablePaths[0], StringComparison.OrdinalIgnoreCase);

        var rules = scope.Db.GetRulesForGame(gameId);
        Assert.Equal(PathNormalizer.NormalizeExePath(expectedShippingPath), rules[0].ExePath);
        Assert.Equal(PathNormalizer.NormalizeExePath(expectedShiftedPath), rules[1].ExePath);
        Assert.Equal(PathNormalizer.NormalizeExePath(Path.Combine(newRoot, "missing-extra.exe")), rules[2].ExePath);

        var updatedGame = scope.Db.GetGameById(gameId)!;
        Assert.Equal(PathNormalizer.NormalizeExePath(expectedShippingPath), updatedGame.ExePath);
        Assert.Null(updatedGame.InstallSizeBytes);
        Assert.Null(updatedGame.InstallSizeUpdatedAtUtc);
        Assert.Equal(1800, updatedGame.ManualOffsetSeconds);
        Assert.Equal("Keep notes", updatedGame.Notes);

        var stats = scope.Db.GetGameDetailStats(gameId, now);
        Assert.Equal(3600, stats.RecordedSeconds);
        Assert.Equal(1, stats.SessionCount);
    }

    [Fact]
    public void BackupService_ExportsAndRestoresMultiRuleGameIntact_AndBackwardCompatV3Backup()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Multi Backup Game",
            ExePath = @"C:\Games\MB\mb-dx11.exe",
            ExeName = "mb-dx11.exe"
        });
        scope.Db.AddRuleForGame(gameId, @"C:\Games\MB\mb-dx12.exe", "mb-dx12.exe", null);
        scope.Db.AddRuleForGame(gameId, null, "emu.exe", "Multi Backup.*");

        var backupFile = Path.Combine(scope.Paths.DataDirectory, "v4-backup.json");
        var backup = new BackupService(scope.Db);
        backup.Export(backupFile);

        // Import into a brand new DB and verify all 3 rules survive
        var secondDbPath = Path.Combine(scope.Paths.DataDirectory, "restored.db");
        using (var restoredDb = new TactusDb(secondDbPath))
        {
            restoredDb.Initialize();
            new BackupService(restoredDb).Import(backupFile);

            var restoredRules = restoredDb.GetRulesForGame(gameId);
            Assert.Equal(3, restoredRules.Count);
            Assert.Equal(@"c:\games\mb\mb-dx11.exe", restoredRules[0].ExePath);
            Assert.Equal(@"c:\games\mb\mb-dx12.exe", restoredRules[1].ExePath);
            Assert.Equal("Multi Backup.*", restoredRules[2].TitleRegex);

            // Backward-compatible v3 backup (no gameRules array)
            var v3BackupFile = Path.Combine(scope.Paths.DataDirectory, "v3-backup.json");
            File.WriteAllText(
                v3BackupFile,
                """
                {
                  "schemaVersion": 3,
                  "exportedAtUtc": "2026-12-30T10:00:00+00:00",
                  "games": [
                    {
                      "id": 1,
                      "displayName": "Legacy V3 Game",
                      "exePath": "c:\\games\\v3\\legacy.exe",
                      "exeName": "legacy.exe",
                      "manualOffsetSeconds": 0,
                      "status": "Playing",
                      "tagsCsv": "",
                      "notes": "",
                      "isHidden": false,
                      "isTrackingPaused": false,
                      "createdAtUtc": "2026-12-20T09:00:00+00:00"
                    }
                  ],
                  "sessions": []
                }
                """);

            new BackupService(restoredDb).Import(v3BackupFile);
            var synthesizedRule = Assert.Single(restoredDb.GetRulesForGame(1));
            Assert.Equal(@"c:\games\v3\legacy.exe", synthesizedRule.ExePath);
        }
    }

    [Fact]
    public void GetLibrarySummary_ExcludesHiddenGamesByDefaultMatchingOverview()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var visibleId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Visible Game",
            ExePath = @"C:\Games\Vis\vis.exe",
            ExeName = "vis.exe",
            ManualOffsetSeconds = 600,
            IsHidden = false
        });
        var hiddenId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Secret Game",
            ExePath = @"C:\Games\Sec\sec.exe",
            ExeName = "sec.exe",
            ManualOffsetSeconds = 3600,
            IsHidden = true
        });

        scope.Db.AddManualSession(visibleId, now.AddHours(-2), 1800, now);
        scope.Db.AddManualSession(hiddenId, now.AddHours(-1), 7200, now);

        var visibleSummary = scope.Db.GetLibrarySummary(includeHidden: false);
        var visibleOverview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: now);
        Assert.Equal(1, visibleSummary.GameCount);
        Assert.Equal(2400, visibleSummary.TotalSeconds);
        Assert.Equal(visibleOverview.TotalPlaytimeSeconds, visibleSummary.TotalSeconds);

        var fullSummary = scope.Db.GetLibrarySummary(includeHidden: true);
        var fullOverview = scope.Db.GetGlobalOverviewStats(includeHidden: true, utcNow: now);
        Assert.Equal(2, fullSummary.GameCount);
        Assert.Equal(13200, fullSummary.TotalSeconds);
        Assert.Equal(fullOverview.TotalPlaytimeSeconds, fullSummary.TotalSeconds);
    }

    [Fact]
    public void Migration_V3ToV4_IsIdempotentAndBackfillsGameRulesForExistingGames()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "TactusMigrationV4_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "tactus.db");

        try
        {
            SQLitePCL.Batteries_V2.Init();
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false
            }.ToString();

            using (var conn = new SqliteConnection(connStr))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    PRAGMA journal_mode=WAL;
                    CREATE TABLE Games (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        DisplayName TEXT NOT NULL,
                        ExePath TEXT NULL,
                        ExeName TEXT NOT NULL,
                        TitleRegex TEXT NULL,
                        Developer TEXT NULL,
                        ManualOffsetSeconds INTEGER NOT NULL DEFAULT 0,
                        Status TEXT NOT NULL DEFAULT 'None',
                        TagsCsv TEXT NOT NULL DEFAULT '',
                        Notes TEXT NOT NULL DEFAULT '',
                        IconCachePath TEXT NULL,
                        IsHidden INTEGER NOT NULL DEFAULT 0,
                        CreatedAtUtc TEXT NOT NULL,
                        InstallSizeBytes INTEGER NULL,
                        InstallSizeUpdatedAtUtc TEXT NULL,
                        IsTrackingPaused INTEGER NOT NULL DEFAULT 0
                    );
                    CREATE TABLE Sessions (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                        StartedAtUtc TEXT NOT NULL,
                        EndedAtUtc TEXT NOT NULL,
                        DurationSeconds INTEGER NOT NULL DEFAULT 0,
                        IsOpen INTEGER NOT NULL DEFAULT 1,
                        EndReason TEXT NULL
                    );
                    INSERT INTO Games (DisplayName, ExePath, ExeName, CreatedAtUtc)
                    VALUES ('V3 Game', 'c:\games\v3\g.exe', 'g.exe', '2026-12-01T10:00:00.0000000Z');
                    PRAGMA user_version = 3;
                    """;
                cmd.ExecuteNonQuery();
            }

            using var db = new TactusDb(dbPath);
            db.Initialize();
            db.Initialize();

            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());
            var rule = Assert.Single(db.GetRulesForGame(1));
            Assert.Equal(@"c:\games\v3\g.exe", rule.ExePath);
            Assert.Equal("g.exe", rule.ExeName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}

using Microsoft.Data.Sqlite;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class ResilienceV02Tests
{
    [Fact]
    public void Migration_V2ToV3_IsIdempotentPreservesDataAndV2BackupDefaultsPausedFalse()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "TactusMigrationV3_" + Guid.NewGuid().ToString("N"));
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
                        InstallSizeUpdatedAtUtc TEXT NULL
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
                    INSERT INTO Games (DisplayName, ExePath, ExeName, Developer, ManualOffsetSeconds, Status, TagsCsv, Notes, IsHidden, CreatedAtUtc, InstallSizeBytes, InstallSizeUpdatedAtUtc)
                    VALUES ('V2 Game', 'c:\games\v2\game.exe', 'game.exe', 'Studio V2', 120, 'Playing', 'action', 'keep me', 0, '2026-12-01T10:00:00.0000000Z', 12345678, '2026-12-20T10:00:00.0000000Z');
                    INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason)
                    VALUES (1, '2026-12-10T10:00:00.0000000Z', '2026-12-10T11:00:00.0000000Z', 3600, 0, 'Normal');
                    PRAGMA user_version = 2;
                    """;
                cmd.ExecuteNonQuery();
            }

            using var db = new TactusDb(dbPath);
            db.Initialize();
            db.Initialize();

            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());

            var migrated = db.GetGameById(1);
            Assert.NotNull(migrated);
            Assert.Equal("V2 Game", migrated!.DisplayName);
            Assert.Equal(12345678L, migrated.InstallSizeBytes);
            Assert.False(migrated.IsTrackingPaused);

            var v2BackupPath = Path.Combine(tempDir, "v2-backup.json");
            File.WriteAllText(
                v2BackupPath,
                """
                {
                  "schemaVersion": 2,
                  "exportedAtUtc": "2026-12-30T10:00:00+00:00",
                  "games": [
                    {
                      "id": 1,
                      "displayName": "Restored V2",
                      "exePath": "c:\\games\\restored\\r.exe",
                      "exeName": "r.exe",
                      "manualOffsetSeconds": 300,
                      "status": "Playing",
                      "tagsCsv": "rpg",
                      "notes": "from v2",
                      "isHidden": false,
                      "createdAtUtc": "2026-12-20T09:00:00+00:00",
                      "installSizeBytes": 987654,
                      "installSizeUpdatedAtUtc": "2026-12-25T09:00:00+00:00"
                    }
                  ],
                  "sessions": [
                    {
                      "id": 1,
                      "gameId": 1,
                      "startedAtUtc": "2026-12-26T10:00:00+00:00",
                      "endedAtUtc": "2026-12-26T11:00:00+00:00",
                      "durationSeconds": 3600,
                      "isOpen": false,
                      "endReason": "Normal"
                    }
                  ]
                }
                """);

            var backup = new BackupService(db);
            backup.Import(v2BackupPath);

            var restored = db.GetGameById(1);
            Assert.NotNull(restored);
            Assert.Equal("Restored V2", restored!.DisplayName);
            Assert.Equal(987654L, restored.InstallSizeBytes);
            Assert.False(restored.IsTrackingPaused);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SetGameTrackingPaused_PersistsAndExcludesGameFromRuleMatcher()
    {
        using var scope = new TempDbScope();
        var activeId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Active Game",
            ExePath = @"C:\Games\Active\active.exe",
            ExeName = "active.exe"
        });
        var pausedId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Paused Game",
            ExePath = @"C:\Games\Paused\paused.exe",
            ExeName = "paused.exe"
        });

        Assert.True(scope.Db.SetGameTrackingPaused(pausedId, true));
        Assert.True(scope.Db.GetGameById(pausedId)!.IsTrackingPaused);
        Assert.False(scope.Db.GetGameById(activeId)!.IsTrackingPaused);

        var matcher = new RuleMatcher(scope.Db);
        Assert.Contains("active.exe", matcher.TrackedExeNames);
        Assert.DoesNotContain("paused.exe", matcher.TrackedExeNames);
        Assert.Equal(activeId, matcher.Match("active.exe", @"C:\Games\Active\active.exe", null));
        Assert.Null(matcher.Match("paused.exe", @"C:\Games\Paused\paused.exe", null));

        Assert.True(scope.Db.SetGameTrackingPaused(pausedId, false));
        matcher.Reload();
        Assert.Contains("paused.exe", matcher.TrackedExeNames);
        Assert.Equal(pausedId, matcher.Match("paused.exe", @"C:\Games\Paused\paused.exe", null));
    }

    [Fact]
    public void PausedGame_PreservesOpenSessionUntilExitThenDropsRule()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "MidSession Game",
            ExePath = @"C:\Games\Mid\mid.exe",
            ExeName = "mid.exe"
        });

        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var matcher = new RuleMatcher(scope.Db);

        tracker.ProcessTick(new HashSet<long> { gameId });
        Assert.Equal(1, tracker.ActiveSessionCount);

        Assert.True(scope.Db.SetGameTrackingPaused(gameId, true));
        matcher.Reload(tracker.GetActiveGameIds());
        Assert.True(matcher.HasPreservedPausedRules);
        Assert.Equal(gameId, matcher.Match("mid.exe", @"C:\Games\Mid\mid.exe", null));

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(new HashSet<long> { gameId });
        Assert.Equal(1, tracker.ActiveSessionCount);

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(new HashSet<long>());
        Assert.Equal(0, tracker.ActiveSessionCount);

        matcher.Reload(tracker.GetActiveGameIds());
        Assert.False(matcher.HasPreservedPausedRules);
        Assert.Null(matcher.Match("mid.exe", @"C:\Games\Mid\mid.exe", null));

        var session = Assert.Single(scope.Db.GetSessionsByGameId(gameId));
        Assert.False(session.IsOpen);
        Assert.Equal(SessionEndReason.Normal, session.EndReason);
        Assert.Equal(10, session.DurationSeconds);
    }

    [Fact]
    public void PausedGame_KeepsPlaytimeHistoryInGameStatsAndGlobalOverview()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Completed Paused",
            ExePath = @"C:\Games\Done\done.exe",
            ExeName = "done.exe",
            ManualOffsetSeconds = 1800
        });

        scope.Db.AddManualSession(gameId, now.AddDays(-2), 3600, now);
        Assert.True(scope.Db.SetGameTrackingPaused(gameId, true));

        var detail = scope.Db.GetGameDetailStats(gameId, now);
        Assert.Equal(3600, detail.RecordedSeconds);
        Assert.Equal(1, detail.SessionCount);
        Assert.Equal(3600, detail.Last7DaysSeconds);

        var overview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: now);
        Assert.Equal(3600, overview.TotalRecordedSeconds);
        Assert.Equal(1800, overview.TotalManualOffsetSeconds);
        Assert.Equal(5400, overview.TotalPlaytimeSeconds);
        Assert.Equal(3600, overview.Last7DaysSeconds);
        Assert.Equal(1, overview.PlayedGamesCount);
    }

    [Fact]
    public void UpdateClosedSessionDuration_UpdatesDurationEndedAtAndRecalculatesStats()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Trim Test",
            ExePath = @"C:\Games\Trim\trim.exe",
            ExeName = "trim.exe"
        });

        var start1 = now.AddHours(-5);
        var s1 = scope.Db.AddManualSession(gameId, start1, 7200, now);
        var s2 = scope.Db.AddManualSession(gameId, now.AddHours(-2), 1800, now);

        Assert.True(scope.Db.UpdateClosedSessionDuration(s1, 3600));

        var updated = scope.Db.GetSessionById(s1);
        Assert.NotNull(updated);
        Assert.Equal(3600, updated!.DurationSeconds);
        Assert.Equal(start1.AddSeconds(3600), updated.EndedAtUtc);
        Assert.False(updated.IsOpen);

        var stats = scope.Db.GetGameDetailStats(gameId, now);
        Assert.Equal(5400, stats.RecordedSeconds);
        Assert.Equal(2, stats.SessionCount);
        Assert.Equal(2700, stats.AverageSessionSeconds);
        Assert.Equal(3600, stats.LongestSessionSeconds);

        var untouched = scope.Db.GetSessionById(s2)!;
        Assert.Equal(1800, untouched.DurationSeconds);
    }

    [Fact]
    public void UpdateClosedSessionDuration_RejectsOpenSessionAndInvalidDurations()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Guard Test",
            ExePath = @"C:\Games\Guard\guard.exe",
            ExeName = "guard.exe"
        });

        var openId = scope.Db.InsertOpenSession(gameId, now.AddMinutes(-10));
        var closedId = scope.Db.AddManualSession(gameId, now.AddHours(-2), 1800, now);

        Assert.False(scope.Db.UpdateClosedSessionDuration(openId, 600));
        Assert.True(scope.Db.GetSessionById(openId)!.IsOpen);
        Assert.Equal(0, scope.Db.GetSessionById(openId)!.DurationSeconds);

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateClosedSessionDuration(closedId, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateClosedSessionDuration(closedId, -60));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateClosedSessionDuration(closedId, 86401));

        Assert.Equal(1800, scope.Db.GetSessionById(closedId)!.DurationSeconds);
        Assert.False(scope.Db.UpdateClosedSessionDuration(999999, 600));
    }

    [Fact]
    public void GetDatabaseDiagnostics_ReturnsAccurateSchemaJournalAndCounts()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game 1",
            ExePath = @"C:\Games\G1\g1.exe",
            ExeName = "g1.exe"
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game 2 Paused",
            ExePath = @"C:\Games\G2\g2.exe",
            ExeName = "g2.exe",
            IsTrackingPaused = true
        });
        scope.Db.InsertGame(new Game
        {
            DisplayName = "Game 3 Hidden",
            ExePath = @"C:\Games\G3\g3.exe",
            ExeName = "g3.exe",
            IsHidden = true
        });

        scope.Db.AddManualSession(g1, now.AddHours(-3), 1200, now);
        scope.Db.AddManualSession(g2, now.AddHours(-2), 600, now);
        scope.Db.InsertOpenSession(g1, now.AddMinutes(-5));

        var diag = scope.Db.GetDatabaseDiagnostics();

        Assert.Equal(scope.Db.DatabasePath, diag.DatabasePath);
        Assert.Equal(TactusDb.CurrentSchemaVersion, diag.SchemaVersion);
        Assert.Equal("wal", diag.JournalMode, ignoreCase: true);
        Assert.True(diag.DatabaseSizeBytes > 0);
        Assert.Equal(3, diag.TotalGames);
        Assert.Equal(2, diag.ActiveTrackedGames);
        Assert.Equal(1, diag.PausedGames);
        Assert.Equal(1, diag.HiddenGames);
        Assert.Equal(3, diag.TotalSessions);
        Assert.Equal(1, diag.OpenSessions);
    }
}

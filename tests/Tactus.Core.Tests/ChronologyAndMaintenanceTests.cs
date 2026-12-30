using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class ChronologyAndMaintenanceTests
{
    [Fact]
    public void Migration_V5ToV6_IsIdempotentPreservesData_AndV5BackupRestoresNullNoteAndCompletedAt()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus_mig_v6_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "tactus.db");
            using var db = new TactusDb(dbPath);
            using (var conn = db.OpenConnection())
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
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
                        IsTrackingPaused INTEGER NOT NULL DEFAULT 0,
                        MatchMode TEXT NOT NULL DEFAULT 'Executable'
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
                    CREATE TABLE GameRules (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                        ExePath TEXT NULL,
                        ExeName TEXT NOT NULL,
                        TitleRegex TEXT NULL,
                        MatchMode TEXT NOT NULL DEFAULT 'Executable'
                    );
                    INSERT INTO Games (DisplayName, ExePath, ExeName, Status, CreatedAtUtc, MatchMode)
                    VALUES ('Legacy Game', 'c:\games\legacy.exe', 'legacy.exe', 'Completed', '2026-11-01T00:00:00.0000000Z', 'Executable');
                    INSERT INTO GameRules (GameId, ExePath, ExeName, MatchMode)
                    VALUES (1, 'c:\games\legacy.exe', 'legacy.exe', 'Executable');
                    INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason)
                    VALUES (1, '2026-11-02T10:00:00.0000000Z', '2026-11-02T11:00:00.0000000Z', 3600, 0, 'Normal');
                    PRAGMA user_version = 5;
                    """;
                cmd.ExecuteNonQuery();
            }

            db.Initialize();
            db.Initialize();

            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());

            var migratedGame = db.GetGameById(1)!;
            Assert.Equal("Legacy Game", migratedGame.DisplayName);
            Assert.Equal(GameStatus.Completed, migratedGame.Status);
            Assert.Null(migratedGame.CompletedAtUtc);

            var migratedSessions = db.GetSessionsByGameId(1);
            Assert.Single(migratedSessions);
            Assert.Null(migratedSessions[0].Note);

            var v5BackupPath = Path.Combine(tempDir, "v5-backup.json");
            File.WriteAllText(v5BackupPath, """
                {
                  "schemaVersion": 5,
                  "exportedAtUtc": "2026-11-10T00:00:00Z",
                  "games": [
                    {
                      "id": 1,
                      "displayName": "Restored V5",
                      "exePath": "c:\\games\\v5.exe",
                      "exeName": "v5.exe",
                      "matchMode": "Executable",
                      "manualOffsetSeconds": 0,
                      "status": "Completed",
                      "tagsCsv": "",
                      "notes": "",
                      "isHidden": false,
                      "isTrackingPaused": false,
                      "createdAtUtc": "2026-11-01T00:00:00Z"
                    }
                  ],
                  "gameRules": [
                    {
                      "id": 1,
                      "gameId": 1,
                      "exePath": "c:\\games\\v5.exe",
                      "exeName": "v5.exe",
                      "matchMode": "Executable"
                    }
                  ],
                  "sessions": [
                    {
                      "id": 1,
                      "gameId": 1,
                      "startedAtUtc": "2026-11-05T12:00:00Z",
                      "endedAtUtc": "2026-11-05T13:00:00Z",
                      "durationSeconds": 3600,
                      "isOpen": false,
                      "endReason": "Normal"
                    }
                  ]
                }
                """);

            new BackupService(db).Import(v5BackupPath);
            var restoredGame = db.GetGameById(1)!;
            Assert.Equal("Restored V5", restoredGame.DisplayName);
            Assert.Null(restoredGame.CompletedAtUtc);

            var restoredSession = db.GetSessionById(1)!;
            Assert.Null(restoredSession.Note);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ManualAndClosedSession_NotesSavedEditedNormalized_AndOpenSessionRejected()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades II",
            ExePath = @"C:\Games\Hades2\Hades2.exe",
            ExeName = "hades2.exe"
        });

        var now = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        var manualId = scope.Db.AddManualSession(gameId, now.AddHours(-2), 1800, now, "  Beat Chronos first try!  ");
        var manual = scope.Db.GetSessionById(manualId)!;
        Assert.Equal("Beat Chronos first try!", manual.Note);

        Assert.True(scope.Db.UpdateClosedSession(manualId, 1500, "  Updated note  "));
        var edited = scope.Db.GetSessionById(manualId)!;
        Assert.Equal(1500, edited.DurationSeconds);
        Assert.Equal("Updated note", edited.Note);

        Assert.True(scope.Db.UpdateClosedSession(manualId, 1500, "   "));
        Assert.Null(scope.Db.GetSessionById(manualId)!.Note);

        var openId = scope.Db.InsertOpenSession(gameId, now);
        Assert.False(scope.Db.UpdateClosedSession(openId, 600, "Should fail"));
        Assert.Null(scope.Db.GetSessionById(openId)!.Note);

        var tooLong = new string('x', TactusDb.MaxSessionNoteLength + 1);
        Assert.Throws<ArgumentException>(() => scope.Db.AddManualSession(gameId, now.AddHours(-3), 600, now, tooLong));
    }

    [Fact]
    public void CompletedStatus_AutoSetsCompletedAtUtc_AndResetsWhenChangedAway()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hollow Knight",
            ExePath = @"C:\Games\HK\hollow_knight.exe",
            ExeName = "hollow_knight.exe",
            Status = GameStatus.Playing
        });

        var initial = scope.Db.GetGameById(gameId)!;
        Assert.Null(initial.CompletedAtUtc);

        scope.Db.UpdateGame(initial with { Status = GameStatus.Completed });
        var completed = scope.Db.GetGameById(gameId)!;
        Assert.Equal(GameStatus.Completed, completed.Status);
        Assert.NotNull(completed.CompletedAtUtc);
        var stampedAt = completed.CompletedAtUtc!.Value;

        scope.Db.UpdateGame(completed with { Notes = "112% done" });
        var stillCompleted = scope.Db.GetGameById(gameId)!;
        Assert.Equal(stampedAt, stillCompleted.CompletedAtUtc);

        scope.Db.UpdateGame(stillCompleted with { Status = GameStatus.Playing });
        var reopened = scope.Db.GetGameById(gameId)!;
        Assert.Equal(GameStatus.Playing, reopened.Status);
        Assert.Null(reopened.CompletedAtUtc);
    }

    [Fact]
    public void PeriodRecap_HourlyBreakdown_Returns24SlotsAndAccuratePeakHour()
    {
        using var scope = new TempDbScope();
        var tz = TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Factorio",
            ExePath = @"C:\Games\Factorio\factorio.exe",
            ExeName = "factorio.exe"
        });

        var referenceNow = new DateTimeOffset(2026, 12, 30, 23, 0, 0, TimeSpan.FromHours(7));
        // Local 09:15 (30m)
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 10, 9, 15, 0, TimeSpan.FromHours(7)), 1800, referenceNow);
        // Local 21:00 (1h) + Local 21:30 (1h) => Hour 21 = 7200s (2 sessions)
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 11, 21, 0, 0, TimeSpan.FromHours(7)), 3600, referenceNow);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 12, 21, 30, 0, TimeSpan.FromHours(7)), 3600, referenceNow);

        var recap = scope.Db.GetPeriodRecap(
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 31),
            includeHidden: false,
            localTimeZone: tz);

        Assert.Equal(24, recap.HourlyBreakdown.Count);
        Assert.Equal(21, recap.PeakHour);
        Assert.Equal(1800, recap.HourlyBreakdown[9].TotalSeconds);
        Assert.Equal(1, recap.HourlyBreakdown[9].SessionCount);
        Assert.Equal(0.25, recap.HourlyBreakdown[9].RelativeBarRatio, 3);
        Assert.Equal(7200, recap.HourlyBreakdown[21].TotalSeconds);
        Assert.Equal(2, recap.HourlyBreakdown[21].SessionCount);
        Assert.Equal(1.0, recap.HourlyBreakdown[21].RelativeBarRatio, 3);
        Assert.Equal(0, recap.HourlyBreakdown[3].TotalSeconds);

        var emptyRecap = scope.Db.GetPeriodRecap(
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31),
            includeHidden: false,
            localTimeZone: tz);
        Assert.Equal(24, emptyRecap.HourlyBreakdown.Count);
        Assert.Null(emptyRecap.PeakHour);
    }

    [Fact]
    public void Exports_SessionsCsvIncludesEscapedNote_AndRecapMarkdownIncludesPeakHourAndBlocks()
    {
        using var scope = new TempDbScope();
        var tz = TimeZoneInfo.Utc;
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Elden Ring",
            Developer = "FromSoftware",
            ExePath = @"C:\Games\ER\eldenring.exe",
            ExeName = "eldenring.exe"
        });

        var now = new DateTimeOffset(2026, 12, 25, 22, 0, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 20, 21, 0, 0, TimeSpan.Zero), 5400, now, "Defeated \"Malenia\", Blade of Miquella");
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero), 1800, now, "Quick morning farm");

        var exportService = new ExportService(scope.Db, localTimeZone: tz);
        var csv = exportService.ExportSessionsCsv(includeHidden: false);
        Assert.StartsWith("GameName,Developer,Status,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,SessionStatus,EndReason,Note\r\n", csv);
        Assert.Contains("\"Defeated \"\"Malenia\"\", Blade of Miquella\"", csv);
        Assert.Contains(",Quick morning farm\r\n", csv);

        var recap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), includeHidden: false, localTimeZone: tz);
        var md = exportService.ExportPeriodRecapMarkdown(recap, "2026-12");
        Assert.Contains("- **Peak Hour:** 21:00–21:59", md);
        Assert.Contains("## Time of Day", md);
        Assert.Contains("| Night (00–05) |", md);
        Assert.Contains("| Morning (06–11) | 30m | 1 | 25% |", md);
        Assert.Contains("| Afternoon (12–17) |", md);
        Assert.Contains("| Evening (18–23) | 1h 30m | 1 | 75% |", md);
    }

    [Fact]
    public void AutoBackupService_CreatesWhenDue_SkipsWhenNotDueOrEmpty_AndPrunesOldestSnapshots()
    {
        using var scope = new TempDbScope();
        var dataDir = Path.GetDirectoryName(scope.Db.DatabasePath)!;
        var day1 = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

        // Empty DB should skip creating backup
        var emptyResult = AutoBackupService.EnsurePeriodicBackupIfDue(scope.Db, dataDir, intervalDays: 7, maxSnapshots: 3, utcNow: day1);
        Assert.False(emptyResult.CreatedNew);
        Assert.Equal(0, emptyResult.SnapshotCount);
        Assert.Null(emptyResult.LatestBackupPath);

        // Seed 1 game
        scope.Db.InsertGame(new Game
        {
            DisplayName = "Balatro",
            ExePath = @"C:\Games\Balatro\Balatro.exe",
            ExeName = "balatro.exe"
        });

        // First backup created
        var r1 = AutoBackupService.EnsurePeriodicBackupIfDue(scope.Db, dataDir, intervalDays: 7, maxSnapshots: 3, utcNow: day1);
        Assert.True(r1.CreatedNew);
        Assert.Equal(1, r1.SnapshotCount);
        Assert.NotNull(r1.LatestBackupPath);
        Assert.True(File.Exists(r1.LatestBackupPath));

        // 3 days later -> not due yet
        var rSkip = AutoBackupService.EnsurePeriodicBackupIfDue(scope.Db, dataDir, intervalDays: 7, maxSnapshots: 3, utcNow: day1.AddDays(3));
        Assert.False(rSkip.CreatedNew);
        Assert.Equal(1, rSkip.SnapshotCount);

        // Create 3 more snapshots spaced 8 days apart -> maxSnapshots = 3 prunes oldest
        var r2 = AutoBackupService.EnsurePeriodicBackupIfDue(scope.Db, dataDir, intervalDays: 7, maxSnapshots: 3, utcNow: day1.AddDays(8));
        var r3 = AutoBackupService.EnsurePeriodicBackupIfDue(scope.Db, dataDir, intervalDays: 7, maxSnapshots: 3, utcNow: day1.AddDays(16));
        var r4 = AutoBackupService.EnsurePeriodicBackupIfDue(scope.Db, dataDir, intervalDays: 7, maxSnapshots: 3, utcNow: day1.AddDays(24));

        Assert.True(r2.CreatedNew);
        Assert.True(r3.CreatedNew);
        Assert.True(r4.CreatedNew);
        Assert.Equal(3, r4.SnapshotCount);
        Assert.False(File.Exists(r1.LatestBackupPath));
        Assert.True(File.Exists(r4.LatestBackupPath));

        var status = AutoBackupService.GetStatus(dataDir);
        Assert.Equal(3, status.SnapshotCount);
        Assert.Equal(r4.LatestBackupPath, status.LatestBackupPath);
    }

    [Fact]
    public void OptimizeDatabase_CheckpointsAndVacuumsWalDb_WhilePreservingAllRows()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Celeste",
            ExePath = @"C:\Games\Celeste\Celeste.exe",
            ExeName = "celeste.exe",
            Notes = new string('A', 2048)
        });

        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 20; i++)
        {
            var sid = scope.Db.AddManualSession(gameId, now.AddHours(-(i + 1)), 900, now, $"Run #{i}");
            if (i >= 5)
                scope.Db.DeleteClosedSession(sid);
        }

        var result = scope.Db.OptimizeDatabase();
        Assert.True(result.Success);
        Assert.True(result.BytesBefore > 0);
        Assert.True(result.BytesAfter > 0);

        var game = scope.Db.GetGameById(gameId)!;
        Assert.Equal("Celeste", game.DisplayName);
        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(5, sessions.Count);
        Assert.Equal("Run #0", sessions[0].Note);
    }
}

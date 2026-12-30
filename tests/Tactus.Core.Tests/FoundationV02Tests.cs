using Microsoft.Data.Sqlite;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class FoundationV02Tests
{
    [Fact]
    public void Migration_V1ToV2_PreservesExistingDataIsIdempotentAndPersistsInstallSize()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "TactusMigrationV2_" + Guid.NewGuid().ToString("N"));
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
                        CreatedAtUtc TEXT NOT NULL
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
                    INSERT INTO Games (DisplayName, ExePath, ExeName, Developer, ManualOffsetSeconds, Status, TagsCsv, Notes, IsHidden, CreatedAtUtc)
                    VALUES ('Legacy Game', 'c:\games\legacy\legacy.exe', 'legacy.exe', 'Old Studio', 300, 'Completed', 'rpg', 'v1 note', 0, '2026-12-01T10:00:00.0000000Z');
                    INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason)
                    VALUES (1, '2026-12-10T10:00:00.0000000Z', '2026-12-10T11:00:00.0000000Z', 3600, 0, 'Normal');
                    PRAGMA user_version = 1;
                    """;
                cmd.ExecuteNonQuery();
            }

            using var db = new TactusDb(dbPath);
            db.Initialize();
            db.Initialize(); // Idempotent re-run check

            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());

            var legacyGame = db.GetGameById(1);
            Assert.NotNull(legacyGame);
            Assert.Equal("Legacy Game", legacyGame!.DisplayName);
            Assert.Equal(GameStatus.Completed, legacyGame.Status);
            Assert.Null(legacyGame.InstallSizeBytes);
            Assert.Null(legacyGame.InstallSizeUpdatedAtUtc);

            var sessions = db.GetSessionsByGameId(1);
            var singleSession = Assert.Single(sessions);
            Assert.Equal(3600, singleSession.DurationSeconds);

            var updatedAt = new DateTimeOffset(2026, 12, 30, 8, 30, 0, TimeSpan.Zero);
            Assert.True(db.UpdateGameInstallSize(1, 45_000_000_000L, updatedAt));

            var reloaded = db.GetGameById(1)!;
            Assert.Equal(45_000_000_000L, reloaded.InstallSizeBytes);
            Assert.Equal(updatedAt, reloaded.InstallSizeUpdatedAtUtc);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BackupService_ImportsV1BackupWithoutInstallSizeFields()
    {
        using var scope = new TempDbScope();
        var v1Path = Path.Combine(scope.Paths.DataDirectory, "v1-backup.json");
        File.WriteAllText(
            v1Path,
            """
            {
              "schemaVersion": 1,
              "exportedAtUtc": "2026-12-29T10:00:00+00:00",
              "games": [
                {
                  "id": 1,
                  "displayName": "V1 Classic",
                  "exePath": "c:\\games\\v1\\classic.exe",
                  "exeName": "classic.exe",
                  "manualOffsetSeconds": 600,
                  "status": "Playing",
                  "tagsCsv": "retro",
                  "notes": "from v0.1",
                  "isHidden": false,
                  "createdAtUtc": "2026-12-20T09:00:00+00:00"
                }
              ],
              "sessions": [
                {
                  "id": 1,
                  "gameId": 1,
                  "startedAtUtc": "2026-12-25T10:00:00+00:00",
                  "endedAtUtc": "2026-12-25T11:00:00+00:00",
                  "durationSeconds": 3600,
                  "isOpen": false,
                  "endReason": "Normal"
                }
              ]
            }
            """);

        new BackupService(scope.Db).Import(v1Path);

        var game = Assert.Single(scope.Db.GetAllGames());
        Assert.Equal("V1 Classic", game.DisplayName);
        Assert.Null(game.InstallSizeBytes);
        Assert.Null(game.InstallSizeUpdatedAtUtc);
        Assert.Single(scope.Db.GetAllSessions());
    }

    [Fact]
    public void AutoStatus_PromotesNoneToPlaying_NeverOverwritesCompletedOnHoldOrEndless()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

        var gNoneOpen = scope.Db.InsertGame(new Game { DisplayName = "None Open", ExePath = @"C:\G\1.exe", ExeName = "1.exe", Status = GameStatus.None });
        var gNoneManual = scope.Db.InsertGame(new Game { DisplayName = "None Manual", ExePath = @"C:\G\2.exe", ExeName = "2.exe", Status = GameStatus.None });
        var gCompleted = scope.Db.InsertGame(new Game { DisplayName = "Completed", ExePath = @"C:\G\3.exe", ExeName = "3.exe", Status = GameStatus.Completed });
        var gOnHold = scope.Db.InsertGame(new Game { DisplayName = "OnHold", ExePath = @"C:\G\4.exe", ExeName = "4.exe", Status = GameStatus.OnHold });
        var gEndless = scope.Db.InsertGame(new Game { DisplayName = "Endless", ExePath = @"C:\G\5.exe", ExeName = "5.exe", Status = GameStatus.Endless });

        _ = scope.Db.InsertOpenSession(gNoneOpen, now);
        _ = scope.Db.AddManualSession(gNoneManual, now.AddHours(-1), 600, utcNow: now);
        _ = scope.Db.InsertOpenSession(gCompleted, now);
        _ = scope.Db.AddManualSession(gOnHold, now.AddHours(-1), 600, utcNow: now);
        _ = scope.Db.InsertOpenSession(gEndless, now);

        Assert.Equal(GameStatus.Playing, scope.Db.GetGameById(gNoneOpen)!.Status);
        Assert.Equal(GameStatus.Playing, scope.Db.GetGameById(gNoneManual)!.Status);
        Assert.Equal(GameStatus.Completed, scope.Db.GetGameById(gCompleted)!.Status);
        Assert.Equal(GameStatus.OnHold, scope.Db.GetGameById(gOnHold)!.Status);
        Assert.Equal(GameStatus.Endless, scope.Db.GetGameById(gEndless)!.Status);
    }

    [Fact]
    public void IsPossibleBootstrapper_TrueOnlyForThreeShortNormalSessionsWithoutAnyLongNormalSession()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

        var gTwoShort = scope.Db.InsertGame(new Game { DisplayName = "Two Short", ExePath = @"C:\G\a.exe", ExeName = "a.exe" });
        for (int i = 0; i < 2; i++)
        {
            var sid = scope.Db.InsertOpenSession(gTwoShort, now.AddHours(-(i + 1)));
            Assert.True(scope.Db.CloseSession(sid, gTwoShort, 10, now.AddHours(-(i + 1)).AddSeconds(10), SessionEndReason.Normal));
        }
        Assert.False(scope.Db.GetGameDetailStats(gTwoShort, now).IsPossibleBootstrapper);

        var gBootstrapper = scope.Db.InsertGame(new Game { DisplayName = "Launcher Exe", ExePath = @"C:\G\b.exe", ExeName = "b.exe" });
        foreach (var sec in new[] { 5L, 12L, 19L })
        {
            var st = now.AddMinutes(-sec);
            var sid = scope.Db.InsertOpenSession(gBootstrapper, st);
            Assert.True(scope.Db.CloseSession(sid, gBootstrapper, sec, st.AddSeconds(sec), SessionEndReason.Normal));
        }
        Assert.True(scope.Db.GetGameDetailStats(gBootstrapper, now).IsPossibleBootstrapper);

        var gNormalWithShortTail = scope.Db.InsertGame(new Game { DisplayName = "Real Game", ExePath = @"C:\G\c.exe", ExeName = "c.exe" });
        var longId = scope.Db.InsertOpenSession(gNormalWithShortTail, now.AddDays(-2));
        Assert.True(scope.Db.CloseSession(longId, gNormalWithShortTail, 120, now.AddDays(-2).AddSeconds(120), SessionEndReason.Normal));
        for (int i = 0; i < 3; i++)
        {
            var st = now.AddMinutes(-(i + 1) * 5);
            var sid = scope.Db.InsertOpenSession(gNormalWithShortTail, st);
            Assert.True(scope.Db.CloseSession(sid, gNormalWithShortTail, 8, st.AddSeconds(8), SessionEndReason.Normal));
        }
        Assert.False(scope.Db.GetGameDetailStats(gNormalWithShortTail, now).IsPossibleBootstrapper);
    }

    [Fact]
    public void ExportSessionsCsv_EscapesQuotesAndCommasAndRespectsIncludeHidden()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var gVisible = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game, \"Special\" Edition",
            ExePath = @"C:\Games\Sp\sp.exe",
            ExeName = "sp.exe",
            Developer = "Studio, Inc.",
            Status = GameStatus.Playing
        });
        var gHidden = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hidden Title",
            ExePath = @"C:\Games\Hid\hid.exe",
            ExeName = "hid.exe",
            IsHidden = true
        });

        _ = scope.Db.AddManualSession(gVisible, now.AddHours(-2), 3660, utcNow: now);
        _ = scope.Db.AddManualSession(gHidden, now.AddHours(-1), 600, utcNow: now);

        var exporter = new ExportService(scope.Db, new FakeSystemClock(now), TimeZoneInfo.Utc);

        var csvVisible = exporter.ExportSessionsCsv(includeHidden: false);
        var lines = csvVisible.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("GameName,Developer,Status,StartedAtLocal,EndedAtLocal,DurationSeconds,DurationFormatted,SessionStatus,EndReason,Note", lines[0]);
        Assert.Contains("\"Game, \"\"Special\"\" Edition\"", lines[1]);
        Assert.Contains("\"Studio, Inc.\"", lines[1]);
        Assert.Contains(",3660,1h 1m,Closed,Manual", lines[1]);
        Assert.DoesNotContain("Hidden Title", csvVisible);

        var csvAll = exporter.ExportSessionsCsv(includeHidden: true);
        Assert.Contains("Hidden Title", csvAll);
    }

    [Fact]
    public void ExportSummaryMarkdown_ProducesAccurateTotalsAndSortedTable()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var gLow = scope.Db.InsertGame(new Game
        {
            DisplayName = "Short Game",
            ExePath = @"C:\Games\Low\low.exe",
            ExeName = "low.exe",
            Developer = "Indie"
        });
        var gHigh = scope.Db.InsertGame(new Game
        {
            DisplayName = "Main RPG",
            ExePath = @"C:\Games\High\high.exe",
            ExeName = "high.exe",
            Developer = "Studio A",
            ManualOffsetSeconds = 3600
        });

        _ = scope.Db.AddManualSession(gLow, now.AddDays(-1), 1800, utcNow: now);
        _ = scope.Db.AddManualSession(gHigh, now.AddDays(-2), 7200, utcNow: now);

        var exporter = new ExportService(scope.Db, new FakeSystemClock(now), TimeZoneInfo.Utc);
        var md = exporter.ExportSummaryMarkdown(includeHidden: false);

        Assert.Contains("# Tactus Playtime Summary", md);
        Assert.Contains("**Total Playtime:** 3h 30m (Recorded: 2h 30m, Manual Offset: 1h 0m)", md);
        Assert.Contains("**Last 7 Days:** 2h 30m", md);
        Assert.Contains("| Main RPG | Studio A | Playing | 3h 0m | 2h 0m | 1h 0m |", md);
        Assert.Contains("| Short Game | Indie | Playing | 30m | 30m | 0m |", md);
        Assert.True(md.IndexOf("Main RPG", StringComparison.Ordinal) < md.IndexOf("Short Game", StringComparison.Ordinal));
    }
}

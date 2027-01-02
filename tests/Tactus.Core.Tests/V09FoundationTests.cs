using System.Globalization;
using Microsoft.Data.Sqlite;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V09FoundationTests
{
    private static void SeedV8Database(TactusDb db)
    {
        using var conn = db.OpenConnection();
        using var cmd = conn.CreateCommand();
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
                MatchMode TEXT NOT NULL DEFAULT 'Executable',
                CompletedAtUtc TEXT NULL,
                PersonalRating INTEGER NULL
            );

            CREATE TABLE GameRules (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                ExePath TEXT NULL,
                ExeName TEXT NOT NULL,
                TitleRegex TEXT NULL,
                MatchMode TEXT NOT NULL DEFAULT 'Executable'
            );

            CREATE TABLE Sessions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                StartedAtUtc TEXT NOT NULL,
                EndedAtUtc TEXT NOT NULL,
                DurationSeconds INTEGER NOT NULL DEFAULT 0,
                IsOpen INTEGER NOT NULL DEFAULT 1,
                EndReason TEXT NULL,
                Note TEXT NULL
            );

            CREATE TABLE AppSettings (
                Key TEXT PRIMARY KEY NOT NULL,
                Value TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );

            INSERT INTO Games (
                Id, DisplayName, ExePath, ExeName, Status, CreatedAtUtc, PersonalRating
            )
            VALUES (
                1, 'V8 Legacy Game', 'd:\games\legacy\legacy.exe', 'legacy.exe', 'Playing', '2026-12-01T10:00:00.0000000Z', 9
            );

            INSERT INTO GameRules (GameId, ExePath, ExeName, MatchMode)
            VALUES (1, 'd:\games\legacy\legacy.exe', 'legacy.exe', 'Executable');

            INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note)
            VALUES (1, '2026-12-05T10:00:00.0000000Z', '2026-12-05T11:00:00.0000000Z', 3600, 0, 'Normal', 'Legacy session');

            PRAGMA user_version = 8;
            """;
        cmd.ExecuteNonQuery();
    }

    private static HashSet<string> ReadSqliteObjects(SqliteConnection conn, string type)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = @type;";
        cmd.Parameters.AddWithValue("@type", type);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(reader.GetString(0));
        return result;
    }

    private static HashSet<string> ReadColumns(SqliteConnection conn, string table)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            cols.Add(reader.GetString(1));
        return cols;
    }

    [Fact]
    public void Migration_V8ToV9_CreatesPreV9Backup_UpgradesSchema_AndIsIdempotent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus-v9-mig-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, DataPaths.DatabaseFileName);
            using var db = new TactusDb(dbPath);
            SeedV8Database(db);

            Assert.Equal(8, db.GetSchemaVersion());

            db.Initialize();
            db.Initialize();

            Assert.Equal(9, db.GetSchemaVersion());
            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());

            var backupsDir = Path.Combine(tempDir, DataPaths.BackupsFolderName);
            Assert.True(Directory.Exists(backupsDir));
            var preV9Backups = Directory.GetFiles(backupsDir, "*pre-v9*.db");
            Assert.Single(preV9Backups);

            var backupConnStr = new SqliteConnectionStringBuilder
            {
                DataSource = preV9Backups[0],
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();
            using (var backupConn = new SqliteConnection(backupConnStr))
            {
                backupConn.Open();
                using var verCmd = backupConn.CreateCommand();
                verCmd.CommandText = "PRAGMA user_version;";
                var backupVersion = Convert.ToInt32(verCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                Assert.Equal(8, backupVersion);
            }

            using (var conn = db.OpenConnection())
            {
                var gameCols = ReadColumns(conn, "Games");
                Assert.Contains("FirstPlayedOverrideUtc", gameCols);

                var tables = ReadSqliteObjects(conn, "table");
                Assert.Contains("ScreenshotCache", tables);
                Assert.Contains("TierLists", tables);
                Assert.Contains("TierListEntries", tables);

                var indexes = ReadSqliteObjects(conn, "index");
                Assert.Contains("IX_ScreenshotCache_CapturedUtc", indexes);
                Assert.Contains("IX_ScreenshotCache_MatchedSessionId", indexes);
                Assert.Contains("IX_TierListEntries_TierListId", indexes);
            }

            var migratedGame = db.GetGameById(1);
            Assert.NotNull(migratedGame);
            Assert.Equal("V8 Legacy Game", migratedGame!.DisplayName);
            Assert.Equal(9, migratedGame.PersonalRating);
            Assert.Null(migratedGame.FirstPlayedOverrideUtc);
            Assert.Single(db.GetSessionsByGameId(1));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Migration_V8ToV9_AbortsCleanly_WhenPreMigrationBackupFails()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus-v9-abort-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, DataPaths.DatabaseFileName);
            using var db = new TactusDb(dbPath);
            SeedV8Database(db);

            var blockedBackupsPath = Path.Combine(tempDir, DataPaths.BackupsFolderName);
            File.WriteAllText(blockedBackupsPath, "block-directory-creation");

            Assert.ThrowsAny<IOException>(() => db.Initialize());

            Assert.Equal(8, db.GetSchemaVersion());
            using var conn = db.OpenConnection();
            var tables = ReadSqliteObjects(conn, "table");
            Assert.DoesNotContain("ScreenshotCache", tables);
            Assert.DoesNotContain("TierLists", tables);
            Assert.DoesNotContain("TierListEntries", tables);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FreshV9Init_HasAllSchemaObjects_CascadesTierLists_AndRoundTripsFirstPlayedOverride()
    {
        using var scope = new TempDbScope();
        Assert.Equal(9, scope.Db.GetSchemaVersion());

        var backupsDir = Path.Combine(Path.GetDirectoryName(scope.Db.DatabasePath)!, DataPaths.BackupsFolderName);
        Assert.False(Directory.Exists(backupsDir));

        var overrideUtc = new DateTimeOffset(2024, 5, 18, 9, 15, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Chrono Trigger",
            ExePath = @"D:\Games\Chrono\chrono.exe",
            ExeName = "chrono.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            FirstPlayedOverrideUtc = overrideUtc
        });

        var loaded = scope.Db.GetGameById(gameId)!;
        Assert.Equal(overrideUtc, loaded.FirstPlayedOverrideUtc);

        var updatedOverride = new DateTimeOffset(2023, 1, 2, 12, 0, 0, TimeSpan.Zero);
        Assert.True(scope.Db.UpdateGame(loaded with { FirstPlayedOverrideUtc = updatedOverride }));
        Assert.Equal(updatedOverride, scope.Db.GetGameById(gameId)!.FirstPlayedOverrideUtc);

        using var conn = scope.Db.OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO TierLists (Name, CreatedAtUtc, UpdatedAtUtc, TiersMetadataJson)
                VALUES ('Favorites', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z', '[]');
                INSERT INTO TierListEntries (TierListId, GameId, TierKey, SortOrder)
                VALUES (last_insert_rowid(), @gameId, 'S', 0);
                """;
            cmd.Parameters.AddWithValue("@gameId", gameId);
            cmd.ExecuteNonQuery();
        }

        using (var del = conn.CreateCommand())
        {
            del.CommandText = "DELETE FROM TierLists;";
            del.ExecuteNonQuery();
        }

        using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = "SELECT COUNT(*) FROM TierListEntries;";
            Assert.Equal(0L, (long)countCmd.ExecuteScalar()!);
        }
    }

    [Fact]
    public void V9AppSettings_RoundTripOverlayPositionDurationHallOfFameAndScreenshotFolders()
    {
        using var scope = new TempDbScope();

        Assert.Equal(OverlayCorner.TopRight, scope.Db.GetOverlayCorner());
        Assert.Equal(5, scope.Db.GetOverlayDurationSeconds());
        Assert.False(scope.Db.GetHallOfFameIncludeHidden());
        Assert.Empty(scope.Db.GetScreenshotFolders());

        scope.Db.SetOverlayCorner(OverlayCorner.TopCenter);
        Assert.Equal(OverlayCorner.TopCenter, scope.Db.GetOverlayCorner());
        scope.Db.SetOverlayCorner(OverlayCorner.BottomCenter);
        Assert.Equal(OverlayCorner.BottomCenter, scope.Db.GetOverlayCorner());

        scope.Db.SetOverlayDurationSeconds(3);
        Assert.Equal(3, scope.Db.GetOverlayDurationSeconds());
        scope.Db.SetOverlayDurationSeconds(8);
        Assert.Equal(8, scope.Db.GetOverlayDurationSeconds());
        scope.Db.SetOverlayDurationSeconds(99);
        Assert.Equal(8, scope.Db.GetOverlayDurationSeconds());
        scope.Db.SetOverlayDurationSeconds(1);
        Assert.Equal(3, scope.Db.GetOverlayDurationSeconds());
        scope.Db.SetOverlayDurationSeconds(6);
        Assert.Equal(5, scope.Db.GetOverlayDurationSeconds());

        scope.Db.SetHallOfFameIncludeHidden(true);
        Assert.True(scope.Db.GetHallOfFameIncludeHidden());

        Assert.True(scope.Db.AddScreenshotFolder(@"D:\Pictures\Screenshots\"));
        Assert.False(scope.Db.AddScreenshotFolder(@"d:\pictures\screenshots"));
        Assert.True(scope.Db.AddScreenshotFolder(@"E:\Captures"));
        Assert.Equal(2, scope.Db.GetScreenshotFolders().Count);

        Assert.True(scope.Db.RemoveScreenshotFolder(@"d:\pictures\screenshots"));
        Assert.Single(scope.Db.GetScreenshotFolders());
        Assert.Equal(@"E:\Captures", scope.Db.GetScreenshotFolders()[0]);
    }

    [Theory]
    [InlineData(OverlayCorner.TopLeft, 20, 20)]
    [InlineData(OverlayCorner.TopCenter, 810, 20)]
    [InlineData(OverlayCorner.TopRight, 1600, 20)]
    [InlineData(OverlayCorner.BottomLeft, 20, 972)]
    [InlineData(OverlayCorner.BottomCenter, 810, 972)]
    [InlineData(OverlayCorner.BottomRight, 1600, 972)]
    public void OverlayPositionCalculator_ComputesAllSixPositions_OnStandard1080pWorkArea(
        OverlayCorner corner,
        int expectedX,
        int expectedY)
    {
        var (x, y) = OverlayPositionCalculator.Compute(
            workLeft: 0,
            workTop: 0,
            workRight: 1920,
            workBottom: 1040,
            pillWidth: 300,
            pillHeight: 48,
            margin: 20,
            corner: corner);

        Assert.Equal(expectedX, x);
        Assert.Equal(expectedY, y);
    }

    [Fact]
    public void OverlayPositionCalculator_CentersCorrectly_OnMultiMonitorOffsetsAndDpiScaledBounds()
    {
        // Left secondary monitor with negative X coordinates at 150% DPI (margin=30, pill=450x72)
        var (topCenterX, topCenterY) = OverlayPositionCalculator.Compute(
            workLeft: -1920,
            workTop: 0,
            workRight: 0,
            workBottom: 1040,
            pillWidth: 450,
            pillHeight: 72,
            margin: 30,
            corner: OverlayCorner.TopCenter);

        Assert.Equal(-1920 + ((1920 - 450) / 2), topCenterX);
        Assert.Equal(30, topCenterY);

        // Right secondary monitor with positive X and negative Y offset at 125% DPI (margin=25, pill=375x60)
        var (bottomCenterX, bottomCenterY) = OverlayPositionCalculator.Compute(
            workLeft: 1920,
            workTop: -120,
            workRight: 4480,
            workBottom: 1320,
            pillWidth: 375,
            pillHeight: 60,
            margin: 25,
            corner: OverlayCorner.BottomCenter);

        Assert.Equal(1920 + ((2560 - 375) / 2), bottomCenterX);
        Assert.Equal(1320 - 60 - 25, bottomCenterY);
    }

    [Fact]
    public void SessionLedger_InlineNoteSaveEditClear_AndNotesFilterAutoReset()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades",
            ExePath = @"D:\Games\Hades\Hades.exe",
            ExeName = "Hades.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)
        });

        var s1 = scope.Db.AddManualSession(
            gameId,
            new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero),
            1800,
            utcNow: new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero),
            note: null);

        var openSessionId = scope.Db.InsertOpenSession(gameId, new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));

        Assert.Equal(0, scope.Db.CountSessionsWithNotesForGame(gameId));
        Assert.False(SessionLedgerFilter.ShouldShowHasNotesFilter(0));

        // Open sessions cannot be edited inline
        Assert.False(scope.Db.UpdateClosedSessionNote(openSessionId, "Blocked"));

        // Add note inline to closed session
        Assert.True(scope.Db.UpdateClosedSessionNote(s1, "  Beat Meg on first try  "));
        Assert.Equal("Beat Meg on first try", scope.Db.GetSessionById(s1)!.Note);
        var countAfterAdd = scope.Db.CountSessionsWithNotesForGame(gameId);
        Assert.Equal(1, countAfterAdd);
        Assert.True(SessionLedgerFilter.ShouldShowHasNotesFilter(countAfterAdd));
        Assert.Equal("Notes (1)", SessionLedgerFilter.FormatNotesFilterLabel(countAfterAdd));

        // Edit note inline
        Assert.True(scope.Db.UpdateClosedSessionNote(s1, "Cleared Tartarus & Asphodel"));
        Assert.Equal("Cleared Tartarus & Asphodel", scope.Db.GetSessionById(s1)!.Note);
        Assert.Equal(1, scope.Db.CountSessionsWithNotesForGame(gameId));

        // Clear last remaining note while HasNotes filter is active -> auto-reset triggers
        bool hasNotesFilterActive = true;
        Assert.True(scope.Db.UpdateClosedSessionNote(s1, "   "));
        Assert.Null(scope.Db.GetSessionById(s1)!.Note);

        var remainingNotes = scope.Db.CountSessionsWithNotesForGame(gameId);
        Assert.Equal(0, remainingNotes);
        Assert.False(SessionLedgerFilter.ShouldShowHasNotesFilter(remainingNotes));
        Assert.True(SessionLedgerFilter.ShouldAutoResetHasNotesFilter(hasNotesFilterActive, remainingNotes));
        Assert.False(SessionLedgerFilter.ShouldAutoResetHasNotesFilter(isHasNotesFilterActive: false, remainingNotes));
    }

    [Fact]
    public void SessionLedger_FormatSessionStartedRange_HandlesSameDayOvernightAndOpen()
    {
        var utcZone = TimeZoneInfo.Utc;

        var (sameDate, sameRange) = SessionLedgerFilter.FormatSessionStartedRange(
            new DateTimeOffset(2026, 12, 31, 14, 36, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 31, 15, 17, 0, TimeSpan.Zero),
            isOpen: false,
            localTimeZone: utcZone);
        Assert.Equal("2026-12-31", sameDate);
        Assert.Equal("14:36\u201315:17", sameRange);

        var (overnightDate, overnightRange) = SessionLedgerFilter.FormatSessionStartedRange(
            new DateTimeOffset(2026, 12, 31, 23, 40, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 1, 10, 0, TimeSpan.Zero),
            isOpen: false,
            localTimeZone: utcZone);
        Assert.Equal("2026-12-31", overnightDate);
        Assert.Equal("23:40\u201301:10 (+1d)", overnightRange);

        var (openDate, openRange) = SessionLedgerFilter.FormatSessionStartedRange(
            new DateTimeOffset(2026, 12, 31, 18, 5, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 31, 18, 5, 0, TimeSpan.Zero),
            isOpen: true,
            localTimeZone: utcZone);
        Assert.Equal("2026-12-31", openDate);
        Assert.Equal("18:05\u2013now", openRange);
    }
}

using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V07AnalyticsAndLogTests
{
    [Fact]
    public void Migration_V7ToV8_IsIdempotent_PreservesExistingData_AndRestoresV7Backup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus_mig_v8_{Guid.NewGuid():N}");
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
                        MatchMode TEXT NOT NULL DEFAULT 'Executable',
                        CompletedAtUtc TEXT NULL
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
                    CREATE TABLE GameRules (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                        ExePath TEXT NULL,
                        ExeName TEXT NOT NULL,
                        TitleRegex TEXT NULL,
                        MatchMode TEXT NOT NULL DEFAULT 'Executable'
                    );
                    CREATE TABLE AppSettings (
                        Key TEXT PRIMARY KEY NOT NULL,
                        Value TEXT NOT NULL,
                        UpdatedAtUtc TEXT NOT NULL
                    );
                    INSERT INTO Games (DisplayName, ExePath, ExeName, Status, CreatedAtUtc, MatchMode)
                    VALUES ('Legacy V7 Game', 'c:\games\v7.exe', 'v7.exe', 'Playing', '2026-12-01T00:00:00.0000000Z', 'Executable');
                    INSERT INTO GameRules (GameId, ExePath, ExeName, MatchMode)
                    VALUES (1, 'c:\games\v7.exe', 'v7.exe', 'Executable');
                    INSERT INTO Sessions (GameId, StartedAtUtc, EndedAtUtc, DurationSeconds, IsOpen, EndReason, Note)
                    VALUES (1, '2026-12-02T10:00:00.0000000Z', '2026-12-02T11:00:00.0000000Z', 3600, 0, 'Normal', 'First run');
                    INSERT INTO AppSettings (Key, Value, UpdatedAtUtc)
                    VALUES ('GlobalTrackingPaused', '0', '2026-12-02T10:00:00.0000000Z');
                    PRAGMA user_version = 7;
                    """;
                cmd.ExecuteNonQuery();
            }

            Assert.Equal(7, db.GetSchemaVersion());
            db.Initialize();
            db.Initialize();

            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());
            Assert.True(db.GetSchemaVersion() >= 8);

            var migrated = db.GetGameById(1)!;
            Assert.Equal("Legacy V7 Game", migrated.DisplayName);
            Assert.Null(migrated.PersonalRating);
            Assert.Single(db.GetSessionsByGameId(1));

            var v7BackupPath = Path.Combine(tempDir, "v7-backup.json");
            File.WriteAllText(v7BackupPath, """
                {
                  "schemaVersion": 7,
                  "exportedAtUtc": "2026-12-20T00:00:00Z",
                  "globalTrackingPaused": false,
                  "games": [
                    {
                      "id": 1,
                      "displayName": "Restored V7",
                      "exePath": "c:\\games\\restored.exe",
                      "exeName": "restored.exe",
                      "matchMode": "Executable",
                      "manualOffsetSeconds": 0,
                      "status": "Playing",
                      "tagsCsv": "RPG",
                      "notes": "",
                      "isHidden": false,
                      "isTrackingPaused": false,
                      "createdAtUtc": "2026-12-01T00:00:00Z"
                    }
                  ],
                  "gameRules": [
                    {
                      "id": 1,
                      "gameId": 1,
                      "exePath": "c:\\games\\restored.exe",
                      "exeName": "restored.exe",
                      "matchMode": "Executable"
                    }
                  ],
                  "sessions": [
                    {
                      "id": 1,
                      "gameId": 1,
                      "startedAtUtc": "2026-12-05T12:00:00Z",
                      "endedAtUtc": "2026-12-05T13:00:00Z",
                      "durationSeconds": 3600,
                      "isOpen": false,
                      "endReason": "Normal",
                      "note": "Boss fight"
                    }
                  ]
                }
                """);

            new BackupService(db).Import(v7BackupPath);
            var restored = db.GetGameById(1)!;
            Assert.Equal("Restored V7", restored.DisplayName);
            Assert.Null(restored.PersonalRating);
            Assert.Equal("Boss fight", db.GetSessionById(1)!.Note);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PersonalRating_PersistsValidRange1To10_AndRejectsOutOfRange()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Elden Ring",
            ExePath = @"C:\Games\EldenRing\eldenring.exe",
            ExeName = "eldenring.exe",
            PersonalRating = 10
        });

        Assert.Equal(10, scope.Db.GetGameById(gameId)!.PersonalRating);

        var game = scope.Db.GetGameById(gameId)!;
        Assert.True(scope.Db.UpdateGame(game with { PersonalRating = 1 }));
        Assert.Equal(1, scope.Db.GetGameById(gameId)!.PersonalRating);

        Assert.True(scope.Db.UpdateGame(game with { PersonalRating = null }));
        Assert.Null(scope.Db.GetGameById(gameId)!.PersonalRating);

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateGame(game with { PersonalRating = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateGame(game with { PersonalRating = -2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.UpdateGame(game with { PersonalRating = 11 }));

        var invalidBackupPath = Path.Combine(Path.GetDirectoryName(scope.Db.DatabasePath)!, "invalid-rating.json");
        File.WriteAllText(invalidBackupPath, """
            {
              "schemaVersion": 8,
              "exportedAtUtc": "2026-12-30T00:00:00Z",
              "games": [
                {
                  "id": 1,
                  "displayName": "Bad Rating",
                  "exePath": "c:\\games\\bad.exe",
                  "exeName": "bad.exe",
                  "matchMode": "Executable",
                  "manualOffsetSeconds": 0,
                  "status": "None",
                  "tagsCsv": "",
                  "notes": "",
                  "isHidden": false,
                  "isTrackingPaused": false,
                  "createdAtUtc": "2026-12-01T00:00:00Z",
                  "personalRating": 11
                }
              ],
              "sessions": []
            }
            """);

        Assert.Throws<InvalidDataException>(() => new BackupService(scope.Db).Import(invalidBackupPath));
    }

    [Fact]
    public void CompletedAtAndPersonalRating_RoundTripThroughJsonBackup()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Sekiro",
            ExePath = @"C:\Games\Sekiro\sekiro.exe",
            ExeName = "sekiro.exe",
            Status = GameStatus.Playing
        });

        var current = scope.Db.GetGameById(gameId)!;
        Assert.True(scope.Db.UpdateGame(current with { Status = GameStatus.Completed, PersonalRating = 9 }));

        var completed = scope.Db.GetGameById(gameId)!;
        Assert.Equal(GameStatus.Completed, completed.Status);
        Assert.Equal(9, completed.PersonalRating);
        Assert.NotNull(completed.CompletedAtUtc);
        var originalStamp = completed.CompletedAtUtc!.Value;

        Assert.True(scope.Db.UpdateGame(completed with { PersonalRating = 10, Notes = "Immortal Severance" }));
        var edited = scope.Db.GetGameById(gameId)!;
        Assert.Equal(10, edited.PersonalRating);
        Assert.Equal(originalStamp, edited.CompletedAtUtc);

        var backupPath = Path.Combine(Path.GetDirectoryName(scope.Db.DatabasePath)!, "v8-roundtrip.json");
        var backup = new BackupService(scope.Db);
        backup.Export(backupPath);

        using var scope2 = new TempDbScope();
        new BackupService(scope2.Db).Import(backupPath);
        var imported = scope2.Db.GetGameById(gameId)!;
        Assert.Equal(10, imported.PersonalRating);
        Assert.Equal(originalStamp, imported.CompletedAtUtc);
    }

    [Fact]
    public void GetLibraryBreakdowns_ByStatus_SumsTo100Percent_IncludesOffsetAndLiveOpen_AndRespectsHidden()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var playingId = scope.Db.InsertGame(new Game
        {
            DisplayName = "PES 2018",
            ExePath = @"C:\Games\PES\pes2018.exe",
            ExeName = "pes2018.exe",
            Status = GameStatus.Playing,
            ManualOffsetSeconds = 1800,
            TagsCsv = "Sports"
        });
        var completedId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades",
            ExePath = @"C:\Games\Hades\hades.exe",
            ExeName = "hades.exe",
            Status = GameStatus.Completed,
            ManualOffsetSeconds = 3600,
            TagsCsv = "Roguelike"
        });
        var hiddenId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Secret Game",
            ExePath = @"C:\Games\Secret\secret.exe",
            ExeName = "secret.exe",
            Status = GameStatus.OnHold,
            ManualOffsetSeconds = 7200,
            IsHidden = true,
            TagsCsv = "Secret"
        });

        scope.Db.AddManualSession(playingId, nowUtc.AddHours(-3), 1200, nowUtc);
        scope.Db.InsertOpenSession(playingId, nowUtc.AddMinutes(-10)); // +600s live => Playing total = 1800 + 1200 + 600 = 3600s
        Assert.True(completedId > 0 && hiddenId > 0);

        var visibleBreakdown = scope.Db.GetLibraryBreakdowns(includeHidden: false, utcNow: nowUtc);
        Assert.Equal(7200, visibleBreakdown.TotalPlaytimeSeconds);
        Assert.Equal(2, visibleBreakdown.ByStatus.Count);
        Assert.Equal(100.0, visibleBreakdown.ByStatus.Sum(static s => s.SharePercent), 4);
        Assert.All(visibleBreakdown.ByStatus, s => Assert.Equal(50.0, s.SharePercent, 2));
        Assert.DoesNotContain(visibleBreakdown.ByStatus, s => s.Key == "OnHold");

        var allBreakdown = scope.Db.GetLibraryBreakdowns(includeHidden: true, utcNow: nowUtc);
        Assert.Equal(14400, allBreakdown.TotalPlaytimeSeconds);
        Assert.Equal(3, allBreakdown.ByStatus.Count);
        Assert.Equal(100.0, allBreakdown.ByStatus.Sum(static s => s.SharePercent), 4);
        Assert.Equal("OnHold", allBreakdown.ByStatus[0].Key);
        Assert.Equal(50.0, allBreakdown.ByStatus[0].SharePercent, 2);
    }

    [Fact]
    public void GetLibraryBreakdowns_ByTag_CaseInsensitive_Top8Cap_AndMultiTagOverlap()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        scope.Db.InsertGame(new Game
        {
            DisplayName = "Game A",
            ExePath = @"C:\Games\A\a.exe",
            ExeName = "a.exe",
            ManualOffsetSeconds = 3600,
            TagsCsv = "RPG, Action, Indie"
        });
        scope.Db.InsertGame(new Game
        {
            DisplayName = "Game B",
            ExePath = @"C:\Games\B\b.exe",
            ExeName = "b.exe",
            ManualOffsetSeconds = 1800,
            TagsCsv = "rpg, Co-op"
        });

        for (int i = 1; i <= 8; i++)
        {
            scope.Db.InsertGame(new Game
            {
                DisplayName = $"Extra {i}",
                ExePath = $@"C:\Games\E{i}\e{i}.exe",
                ExeName = $"e{i}.exe",
                ManualOffsetSeconds = i * 60,
                TagsCsv = $"Tag{i}"
            });
        }

        var breakdown = scope.Db.GetLibraryBreakdowns(includeHidden: false, utcNow: nowUtc);
        Assert.Equal(8, breakdown.ByTag.Count);
        Assert.Equal("RPG", breakdown.ByTag[0].Label);
        Assert.Equal(2, breakdown.ByTag[0].GameCount);
        Assert.Equal(5400, breakdown.ByTag[0].TotalSeconds);
        Assert.Equal(1.0, breakdown.ByTag[0].BarRatio, 4);

        var actionTag = breakdown.ByTag.Single(t => t.Label == "Action");
        Assert.Equal(1, actionTag.GameCount);
        Assert.Equal(3600, actionTag.TotalSeconds);
    }

    [Fact]
    public void SessionLedgerFilter_FiltersByYearAndHasNotes_AndExtractsYearsDescending()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
        var sessions = new List<Session>
        {
            new()
            {
                Id = 3, GameId = 1,
                StartedAtUtc = new DateTimeOffset(2026, 5, 10, 10, 0, 0, TimeSpan.Zero),
                EndedAtUtc = new DateTimeOffset(2026, 5, 10, 11, 0, 0, TimeSpan.Zero),
                DurationSeconds = 3600, IsOpen = false, EndReason = SessionEndReason.Normal,
                Note = "Cleared Act 2"
            },
            new()
            {
                Id = 2, GameId = 1,
                StartedAtUtc = new DateTimeOffset(2026, 2, 1, 10, 0, 0, TimeSpan.Zero),
                EndedAtUtc = new DateTimeOffset(2026, 2, 1, 11, 0, 0, TimeSpan.Zero),
                DurationSeconds = 3600, IsOpen = false, EndReason = SessionEndReason.Normal,
                Note = null
            },
            new()
            {
                Id = 1, GameId = 1,
                StartedAtUtc = new DateTimeOffset(2025, 11, 20, 10, 0, 0, TimeSpan.Zero),
                EndedAtUtc = new DateTimeOffset(2025, 11, 20, 11, 0, 0, TimeSpan.Zero),
                DurationSeconds = 3600, IsOpen = false, EndReason = SessionEndReason.Normal,
                Note = "Started campaign"
            }
        };

        var years = SessionLedgerFilter.ExtractAvailableYearsLocal(sessions, tz);
        Assert.Equal([2026, 2025], years);

        var only2026 = SessionLedgerFilter.FilterAndEvaluateMerge(sessions, new SessionLedgerFilterCriteria(YearLocal: 2026), tz);
        Assert.Equal([3L, 2L], only2026.Select(x => x.Session.Id).ToArray());

        var onlyNotes = SessionLedgerFilter.FilterAndEvaluateMerge(sessions, new SessionLedgerFilterCriteria(HasNotesOnly: true), tz);
        Assert.Equal([3L, 1L], onlyNotes.Select(x => x.Session.Id).ToArray());

        var combined = SessionLedgerFilter.FilterAndEvaluateMerge(sessions, new SessionLedgerFilterCriteria(YearLocal: 2026, HasNotesOnly: true), tz);
        Assert.Single(combined);
        Assert.Equal(3L, combined[0].Session.Id);
    }

    [Fact]
    public void SessionLedgerFilter_MergeSafetyGuard_DisablesMergeWheneverFilterIsActive()
    {
        var tz = TimeZoneInfo.Utc;
        var sessions = new List<Session>
        {
            new()
            {
                Id = 3, GameId = 1,
                StartedAtUtc = new DateTimeOffset(2026, 6, 3, 10, 0, 0, TimeSpan.Zero),
                EndedAtUtc = new DateTimeOffset(2026, 6, 3, 11, 0, 0, TimeSpan.Zero),
                DurationSeconds = 3600, IsOpen = false, EndReason = SessionEndReason.Normal,
                Note = "Note A"
            },
            new()
            {
                Id = 2, GameId = 1,
                StartedAtUtc = new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero),
                EndedAtUtc = new DateTimeOffset(2026, 6, 2, 11, 0, 0, TimeSpan.Zero),
                DurationSeconds = 3600, IsOpen = false, EndReason = SessionEndReason.Normal,
                Note = null
            },
            new()
            {
                Id = 1, GameId = 1,
                StartedAtUtc = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero),
                EndedAtUtc = new DateTimeOffset(2026, 6, 1, 11, 0, 0, TimeSpan.Zero),
                DurationSeconds = 3600, IsOpen = false, EndReason = SessionEndReason.Normal,
                Note = "Note B"
            }
        };

        var unfiltered = SessionLedgerFilter.FilterAndEvaluateMerge(sessions, new SessionLedgerFilterCriteria(), tz);
        Assert.True(unfiltered[0].CanMergeWithPrevious);
        Assert.Equal(2L, unfiltered[0].MergeTargetPrevious?.Id);
        Assert.True(unfiltered[1].CanMergeWithPrevious);
        Assert.False(unfiltered[2].CanMergeWithPrevious);

        var filteredByNotes = SessionLedgerFilter.FilterAndEvaluateMerge(sessions, new SessionLedgerFilterCriteria(HasNotesOnly: true), tz);
        Assert.Equal(2, filteredByNotes.Count);
        Assert.All(filteredByNotes, entry =>
        {
            Assert.False(entry.CanMergeWithPrevious);
            Assert.Null(entry.MergeTargetPrevious);
        });

        var filteredByYear = SessionLedgerFilter.FilterAndEvaluateMerge(sessions, new SessionLedgerFilterCriteria(YearLocal: 2026), tz);
        Assert.Equal(3, filteredByYear.Count);
        Assert.All(filteredByYear, entry =>
        {
            Assert.False(entry.CanMergeWithPrevious);
            Assert.Null(entry.MergeTargetPrevious);
        });
    }

    [Fact]
    public void ResolveLaunchExecutablePath_PicksFirstValidExe_AndReturnsNullForMissingFolderOrTitleRegex()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\Games\Cyberpunk\bin\Cyberpunk2077.exe"
        };

        var mixedRules = new List<GameRule>
        {
            new() { Id = 1, GameId = 1, MatchMode = RuleMatchMode.Executable, ExePath = @"C:\Missing\old.exe", ExeName = "old.exe" },
            new() { Id = 2, GameId = 1, MatchMode = RuleMatchMode.Folder, ExePath = @"D:\Games\Cyberpunk", ExeName = "Cyberpunk" },
            new() { Id = 3, GameId = 1, MatchMode = RuleMatchMode.Executable, ExePath = @"D:\Games\Cyberpunk\bin\Cyberpunk2077.exe", ExeName = "cyberpunk2077.exe" }
        };

        var resolved = RuleHealthChecker.ResolveLaunchExecutablePath(mixedRules, p => existing.Contains(p));
        Assert.Equal(@"D:\Games\Cyberpunk\bin\Cyberpunk2077.exe", resolved);

        var folderOnly = new List<GameRule>
        {
            new() { Id = 1, GameId = 2, MatchMode = RuleMatchMode.Folder, ExePath = @"D:\Games\SomeFolder", ExeName = "SomeFolder" }
        };
        Assert.Null(RuleHealthChecker.ResolveLaunchExecutablePath(folderOnly, _ => true));

        var regexOnly = new List<GameRule>
        {
            new() { Id = 1, GameId = 3, MatchMode = RuleMatchMode.TitleRegex, ExePath = @"D:\Emus\pcsx2.exe", ExeName = "pcsx2.exe", TitleRegex = "Persona" }
        };
        Assert.Null(RuleHealthChecker.ResolveLaunchExecutablePath(regexOnly, _ => true));

        var missingOnly = new List<GameRule>
        {
            new() { Id = 1, GameId = 4, MatchMode = RuleMatchMode.Executable, ExePath = @"Z:\Gone\game.exe", ExeName = "game.exe" }
        };
        Assert.Null(RuleHealthChecker.ResolveLaunchExecutablePath(missingOnly, _ => false));
    }

    [Fact]
    public void GetSessionYearsForGame_ReturnsDistinctLocalYearsDescending()
    {
        using var scope = new TempDbScope();
        var tz = TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
        var nowUtc = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Factorio",
            ExePath = @"C:\Games\Factorio\factorio.exe",
            ExeName = "factorio.exe"
        });

        scope.Db.AddManualSession(gameId, new DateTimeOffset(2024, 12, 31, 18, 0, 0, TimeSpan.Zero), 600, nowUtc); // 2025-01-01 01:00 UTC+7
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero), 600, nowUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2024, 5, 1, 10, 0, 0, TimeSpan.Zero), 600, nowUtc);

        var years = scope.Db.GetSessionYearsForGame(gameId, tz);
        Assert.Equal([2026, 2025, 2024], years);
    }
}

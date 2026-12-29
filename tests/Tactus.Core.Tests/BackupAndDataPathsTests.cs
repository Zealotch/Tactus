using Xunit;

namespace Tactus.Core.Tests;

public sealed class BackupAndDataPathsTests
{
    [Fact]
    public void BackupService_AtomicExportAndTransactionalImport_RoundTripsIdentically_WithZeroTmpLeftovers()
    {
        using var sourceScope = new TempDbScope();
        var clock = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero));

        var g1 = sourceScope.Db.InsertGame(new Game
        {
            DisplayName = "Hades",
            ExePath = @"C:\Games\Hades\x64\Hades.exe",
            ExeName = "Hades.exe",
            Developer = "Supergiant Games",
            ManualOffsetSeconds = 3600,
            Status = GameStatus.Completed,
            TagsCsv = "roguelike,action",
            Notes = "100% achievements",
            IconCachePath = "hades.png",
            IsHidden = false,
            CreatedAtUtc = clock.UtcNow
        });

        var g2 = sourceScope.Db.InsertGame(new Game
        {
            DisplayName = "Persona 5",
            ExePath = @"C:\Emulators\RPCS3\rpcs3.exe",
            ExeName = "rpcs3.exe",
            TitleRegex = @"Persona\s+5",
            Developer = "Atlus",
            ManualOffsetSeconds = 0,
            Status = GameStatus.Playing,
            TagsCsv = "jrpg",
            Notes = string.Empty,
            IsHidden = true,
            CreatedAtUtc = clock.UtcNow.AddMinutes(5)
        });

        var s1 = sourceScope.Db.InsertOpenSession(g1, clock.UtcNow.AddHours(1));
        Assert.True(sourceScope.Db.CloseSession(s1, g1, 1800, clock.UtcNow.AddHours(1).AddMinutes(30), SessionEndReason.Normal));

        var s2 = sourceScope.Db.InsertOpenSession(g2, clock.UtcNow.AddHours(2));
        Assert.True(sourceScope.Db.CloseSession(s2, g2, 2400, clock.UtcNow.AddHours(2).AddMinutes(40), SessionEndReason.SystemSuspend));

        var backupPath = Path.Combine(sourceScope.TempDirectory, "backups", "tactus_backup.json");
        var exporter = new BackupService(sourceScope.Db, clock);

        exporter.Export(backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.False(File.Exists(backupPath + ".tmp"));

        clock.Advance(TimeSpan.FromMinutes(10));
        exporter.Export(backupPath);
        Assert.True(File.Exists(backupPath));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(backupPath)!, "*.tmp"));

        var expectedGames = sourceScope.Db.GetAllGames(includeHidden: true);
        var expectedSessions = sourceScope.Db.GetAllSessions();

        using var targetScope = new TempDbScope();
        var importer = new BackupService(targetScope.Db, clock);
        importer.Import(backupPath);

        var restoredGames = targetScope.Db.GetAllGames(includeHidden: true);
        var restoredSessions = targetScope.Db.GetAllSessions();

        Assert.Equal(expectedGames, restoredGames);
        Assert.Equal(expectedSessions, restoredSessions);
    }

    [Fact]
    public void BackupService_ImportFailureMidTransaction_RollsBackCompletely()
    {
        using var scope = new TempDbScope();
        var t0 = new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

        var sentinelGameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Sentinel Game",
            ExePath = @"C:\Games\Sentinel\sentinel.exe",
            ExeName = "sentinel.exe",
            CreatedAtUtc = t0
        });
        var sentinelSessionId = scope.Db.InsertOpenSession(sentinelGameId, t0);
        Assert.True(scope.Db.CloseSession(sentinelSessionId, sentinelGameId, 500, t0.AddSeconds(500), SessionEndReason.Normal));

        var corruptBackupPath = Path.Combine(scope.TempDirectory, "corrupt_fk.json");
        File.WriteAllText(
            corruptBackupPath,
            """
            {
              "schemaVersion": 1,
              "exportedAtUtc": "2026-12-29T10:00:00+00:00",
              "games": [
                {
                  "id": 10,
                  "displayName": "Partial Imported Game",
                  "exePath": "c:\\games\\partial\\partial.exe",
                  "exeName": "partial.exe",
                  "manualOffsetSeconds": 0,
                  "status": "Playing",
                  "tagsCsv": "",
                  "notes": "",
                  "isHidden": false,
                  "createdAtUtc": "2026-12-29T10:00:00+00:00"
                }
              ],
              "sessions": [
                {
                  "id": 1,
                  "gameId": 10,
                  "startedAtUtc": "2026-12-29T10:00:00+00:00",
                  "endedAtUtc": "2026-12-29T10:05:00+00:00",
                  "durationSeconds": 300,
                  "isOpen": false,
                  "endReason": "Normal"
                },
                {
                  "id": 2,
                  "gameId": 9999,
                  "startedAtUtc": "2026-12-29T10:10:00+00:00",
                  "endedAtUtc": "2026-12-29T10:15:00+00:00",
                  "durationSeconds": 300,
                  "isOpen": false,
                  "endReason": "Normal"
                }
              ]
            }
            """);

        var service = new BackupService(scope.Db);
        Assert.Throws<InvalidDataException>(() => service.Import(corruptBackupPath));

        var remainingGames = scope.Db.GetAllGames();
        var singleGame = Assert.Single(remainingGames);
        Assert.Equal("Sentinel Game", singleGame.DisplayName);

        var remainingSessions = scope.Db.GetAllSessions();
        var singleSession = Assert.Single(remainingSessions);
        Assert.Equal(500, singleSession.DurationSeconds);
    }

    [Fact]
    public void DataPaths_ResolvesPortableFlagLocalAppDataOverrideAndIpcConstants()
    {
        Assert.Equal(@"Local\Tactus_DaemonMutex", DataPaths.DaemonMutexName);
        Assert.Equal(@"Local\Tactus_ConfigReload", DataPaths.ConfigReloadEventName);

        var root = Path.Combine(Path.GetTempPath(), "TactusDataPathsTest", Guid.NewGuid().ToString("N"));
        var fakeBase = Path.Combine(root, "AppBase");
        var fakeLocalAppData = Path.Combine(root, "LocalAppData");
        var fakeOverride = Path.Combine(root, "CustomOverride");
        Directory.CreateDirectory(fakeBase);
        Directory.CreateDirectory(fakeLocalAppData);

        try
        {
            var standardPaths = new DataPaths(null, fakeBase, fakeLocalAppData);
            Assert.False(standardPaths.IsPortable);
            Assert.Equal(Path.Combine(fakeLocalAppData, "Tactus"), standardPaths.DataDirectory);
            Assert.Equal(Path.Combine(fakeLocalAppData, "Tactus", "tactus.db"), standardPaths.DatabasePath);
            Assert.Equal(Path.Combine(fakeLocalAppData, "Tactus", "icons"), standardPaths.IconsDirectory);

            File.WriteAllText(Path.Combine(fakeBase, "portable.flag"), string.Empty);
            var portablePaths = new DataPaths(null, fakeBase, fakeLocalAppData);
            Assert.True(portablePaths.IsPortable);
            Assert.Equal(fakeBase, portablePaths.DataDirectory);
            Assert.Equal(Path.Combine(fakeBase, "tactus.db"), portablePaths.DatabasePath);
            Assert.Equal(Path.Combine(fakeBase, "icons"), portablePaths.IconsDirectory);

            var overridePaths = new DataPaths(fakeOverride, fakeBase, fakeLocalAppData);
            Assert.False(overridePaths.IsPortable);
            Assert.Equal(fakeOverride, overridePaths.DataDirectory);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void BackupService_ImportNormalizesOpenSessionsToClosedCrashRecovery()
    {
        using var sourceScope = new TempDbScope();
        var clock = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 13, 0, 0, TimeSpan.Zero));

        var gameId = sourceScope.Db.InsertGame(new Game
        {
            DisplayName = "Factorio",
            ExePath = @"C:\Games\Factorio\bin\x64\factorio.exe",
            ExeName = "factorio.exe",
            CreatedAtUtc = clock.UtcNow
        });

        var openSessionId = sourceScope.Db.InsertOpenSession(gameId, clock.UtcNow);
        Assert.True(sourceScope.Db.CheckpointSession(openSessionId, gameId, 120, clock.UtcNow.AddMinutes(2)));

        var backupPath = Path.Combine(sourceScope.TempDirectory, "open_session_backup.json");
        new BackupService(sourceScope.Db, clock).Export(backupPath);
        Assert.Empty(Directory.GetFiles(sourceScope.TempDirectory, "*.tmp"));

        using var targetScope = new TempDbScope();
        new BackupService(targetScope.Db, clock).Import(backupPath);

        var imported = Assert.Single(targetScope.Db.GetAllSessions());
        Assert.False(imported.IsOpen);
        Assert.Equal(SessionEndReason.CrashRecovery, imported.EndReason);
        Assert.Equal(120, imported.DurationSeconds);
        Assert.Empty(targetScope.Db.GetOpenSessions());
    }

    [Theory]
    [InlineData("""{"id":1,"displayName":"BadRegex","exePath":"c:\\g\\a.exe","exeName":"a.exe","titleRegex":"[bad","manualOffsetSeconds":0,"status":"None","tagsCsv":"","notes":"","isHidden":false,"createdAtUtc":"2026-12-29T10:00:00+00:00"}""")]
    [InlineData("""{"id":1,"displayName":"Orphan","exePath":null,"exeName":"a.exe","titleRegex":null,"manualOffsetSeconds":0,"status":"None","tagsCsv":"","notes":"","isHidden":false,"createdAtUtc":"2026-12-29T10:00:00+00:00"}""")]
    [InlineData("""{"id":1,"displayName":"NegOffset","exePath":"c:\\g\\a.exe","exeName":"a.exe","manualOffsetSeconds":-5,"status":"None","tagsCsv":"","notes":"","isHidden":false,"createdAtUtc":"2026-12-29T10:00:00+00:00"}""")]
    [InlineData("""{"id":1,"displayName":"AbsIcon","exePath":"c:\\g\\a.exe","exeName":"a.exe","manualOffsetSeconds":0,"status":"None","tagsCsv":"","notes":"","iconCachePath":"C:\\icons\\1.png","isHidden":false,"createdAtUtc":"2026-12-29T10:00:00+00:00"}""")]
    [InlineData("""{"id":1,"displayName":"TraversalIcon","exePath":"c:\\g\\a.exe","exeName":"a.exe","manualOffsetSeconds":0,"status":"None","tagsCsv":"","notes":"","iconCachePath":"..\\1.png","isHidden":false,"createdAtUtc":"2026-12-29T10:00:00+00:00"}""")]
    [InlineData("""{"id":1,"displayName":"SubdirIcon","exePath":"c:\\g\\a.exe","exeName":"a.exe","manualOffsetSeconds":0,"status":"None","tagsCsv":"","notes":"","iconCachePath":"icons\\1.png","isHidden":false,"createdAtUtc":"2026-12-29T10:00:00+00:00"}""")]
    public void BackupService_ImportRejectsInvalidGameIntegrity(string invalidGameJson)
    {
        using var scope = new TempDbScope();
        var backupPath = Path.Combine(scope.TempDirectory, "invalid.json");
        var json = $$"""
            {
              "schemaVersion": 1,
              "exportedAtUtc": "2026-12-29T10:00:00+00:00",
              "games": [{{invalidGameJson}}],
              "sessions": []
            }
            """;
        File.WriteAllText(backupPath, json);

        var service = new BackupService(scope.Db);
        Assert.Throws<InvalidDataException>(() => service.Import(backupPath));
    }
}

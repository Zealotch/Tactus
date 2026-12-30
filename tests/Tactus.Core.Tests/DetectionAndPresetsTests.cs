using System.Text.RegularExpressions;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class DetectionAndPresetsTests
{
    [Fact]
    public void FolderRule_MatchesRootAndSubfolders_CaseInsensitive_AndRejectsSiblingPrefix()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "MotoGP",
            ExePath = @"D:\Games\MotoGP",
            ExeName = "motogp",
            MatchMode = RuleMatchMode.Folder
        });

        var matcher = new RuleMatcher(scope.Db);
        Assert.True(matcher.HasFolderRules);

        Assert.Equal(gameId, matcher.Match("MotoGP.exe", @"D:\GAMES\MOTOGP\MotoGP.exe", null));
        Assert.Equal(gameId, matcher.Match("MotoGP-Win64-Shipping.exe", @"d:\games\motogp\Binaries\Win64\MotoGP-Win64-Shipping.exe", null));
        Assert.Null(matcher.Match("MotoGP26.exe", @"D:\Games\MotoGP 26\MotoGP26.exe", null));
        Assert.Null(matcher.Match("Other.exe", @"D:\Games\MotoGP2\Other.exe", null));
    }

    [Fact]
    public void FolderRule_IgnoresBuiltInHelperBinaries()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Unreal Title",
            ExePath = @"D:\Games\UnrealTitle",
            ExeName = "unrealtitle",
            MatchMode = RuleMatchMode.Folder
        });

        var matcher = new RuleMatcher(scope.Db);

        Assert.Null(matcher.Match("CrashReportClient.exe", @"D:\Games\UnrealTitle\Engine\Binaries\Win64\CrashReportClient.exe", null));
        Assert.Null(matcher.Match("UnityCrashHandler64.exe", @"D:\Games\UnrealTitle\UnityCrashHandler64.exe", null));
        Assert.Null(matcher.Match("unins000.exe", @"D:\Games\UnrealTitle\unins000.exe", null));
        Assert.Null(matcher.Match("UE4PrereqSetup_x64.exe", @"D:\Games\UnrealTitle\Redist\UE4PrereqSetup_x64.exe", null));
        Assert.Null(matcher.Match("msedgewebview2.exe", @"D:\Games\UnrealTitle\WebView\msedgewebview2.exe", null));
        Assert.Null(matcher.Match("launcher_updater.exe", @"D:\Games\UnrealTitle\launcher_updater.exe", null));
        Assert.Equal(gameId, matcher.Match("UnrealTitle.exe", @"D:\Games\UnrealTitle\Binaries\Win64\UnrealTitle.exe", null));
    }

    [Fact]
    public void FolderRule_TwoSimultaneousValidProcesses_OpenOnlyOneSession()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Dual Binary Game",
            ExePath = @"D:\Games\DualGame",
            ExeName = "dualgame",
            MatchMode = RuleMatchMode.Folder
        });

        var matcher = new RuleMatcher(scope.Db);
        var clock = new FakeUnbiasedClock();
        var sysClock = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var tracker = new SessionTracker(scope.Db, clock, sysClock);

        var activeIds = new HashSet<long>();
        var m1 = matcher.Match("Launcher.exe", @"D:\Games\DualGame\Launcher.exe", null);
        var m2 = matcher.Match("GameClient.exe", @"D:\Games\DualGame\Binaries\Win64\GameClient.exe", null);
        if (m1.HasValue) activeIds.Add(m1.Value);
        if (m2.HasValue) activeIds.Add(m2.Value);

        Assert.Single(activeIds);
        Assert.Contains(gameId, activeIds);

        tracker.ProcessTick(activeIds);
        clock.Advance(TimeSpan.FromSeconds(15));
        sysClock.Advance(TimeSpan.FromSeconds(15));
        tracker.ProcessTick(activeIds);

        Assert.Equal(1, tracker.ActiveSessionCount);
        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessions);
        Assert.True(sessions[0].IsOpen);

        clock.Advance(TimeSpan.FromSeconds(10));
        sysClock.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(new HashSet<long>());

        sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessions);
        Assert.False(sessions[0].IsOpen);
        Assert.Equal(15, sessions[0].DurationSeconds);
    }

    [Fact]
    public void RelocateGameFolder_UpdatesFolderRuleAndPreservesAllSessions()
    {
        using var scope = new TempDbScope();
        var oldDir = Path.Combine(scope.TempDirectory, "OldDrive", "MotoGP");
        var newDir = Path.Combine(scope.TempDirectory, "NewDrive", "MotoGP");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(newDir);

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "MotoGP",
            ExePath = oldDir,
            ExeName = "motogp",
            MatchMode = RuleMatchMode.Folder
        });

        var started = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var sid = scope.Db.InsertOpenSession(gameId, started);
        scope.Db.CloseSession(sid, gameId, 1800, started.AddSeconds(1800), SessionEndReason.Normal);

        var result = scope.Db.RelocateGameFolder(gameId, newDir);
        Assert.Equal(1, result.UpdatedRuleCount);
        Assert.Empty(result.MissingExecutablePaths);

        var rules = scope.Db.GetRulesForGame(gameId);
        Assert.Single(rules);
        Assert.Equal(RuleMatchMode.Folder, rules[0].MatchMode);
        Assert.Equal(PathNormalizer.NormalizeFolderPath(newDir), rules[0].ExePath);

        var updatedGame = scope.Db.GetGameById(gameId)!;
        Assert.Equal(RuleMatchMode.Folder, updatedGame.MatchMode);
        Assert.Equal(PathNormalizer.NormalizeFolderPath(newDir), updatedGame.ExePath);

        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessions);
        Assert.Equal(1800, sessions[0].DurationSeconds);
    }

    [Fact]
    public void BackupService_ExportsAndRestoresFolderRulesLosslessly()
    {
        using var srcScope = new TempDbScope();
        var gameId = srcScope.Db.InsertGame(new Game
        {
            DisplayName = "Folder Tracked RPG",
            ExePath = @"E:\Games\FolderRPG",
            ExeName = "folderrpg",
            MatchMode = RuleMatchMode.Folder
        });
        srcScope.Db.AddRuleForGame(gameId, @"E:\Games\FolderRPG\Tools\ModLauncher.exe", "modlauncher.exe", null, RuleMatchMode.Executable);

        var backupPath = Path.Combine(srcScope.TempDirectory, "folder-backup.json");
        new BackupService(srcScope.Db).Export(backupPath);

        using var dstScope = new TempDbScope();
        new BackupService(dstScope.Db).Import(backupPath);

        var restoredGame = dstScope.Db.GetGameById(gameId)!;
        Assert.Equal(RuleMatchMode.Folder, restoredGame.MatchMode);
        Assert.Equal(PathNormalizer.NormalizeFolderPath(@"E:\Games\FolderRPG"), restoredGame.ExePath);

        var restoredRules = dstScope.Db.GetRulesForGame(gameId);
        Assert.Equal(2, restoredRules.Count);
        Assert.Equal(RuleMatchMode.Folder, restoredRules[0].MatchMode);
        Assert.Equal(PathNormalizer.NormalizeFolderPath(@"E:\Games\FolderRPG"), restoredRules[0].ExePath);
        Assert.Equal(RuleMatchMode.Executable, restoredRules[1].MatchMode);
        Assert.Equal(PathNormalizer.NormalizeExePath(@"E:\Games\FolderRPG\Tools\ModLauncher.exe"), restoredRules[1].ExePath);
    }

    [Fact]
    public void EmulatorPresets_BuildSafeTitleRegex_EscapesSpecialCharsAndStripsTelemetry()
    {
        Assert.Equal(8, EmulatorPresets.All.Count);
        Assert.Contains(EmulatorPresets.All, p => p.Name == "Eden" && p.ExeName == "eden.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "PCSX2" && p.ExeName == "pcsx2-qt.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "RPCS3" && p.ExeName == "rpcs3.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "PPSSPP" && p.ExeName == "PPSSPPWindows64.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "Dolphin" && p.ExeName == "Dolphin.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "RetroArch" && p.ExeName == "retroarch.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "Cemu" && p.ExeName == "Cemu.exe");
        Assert.Contains(EmulatorPresets.All, p => p.Name == "Ryujinx" && p.ExeName == "Ryujinx.exe");

        var title1 = "Eden 0.0.2 | Nier:Automata (v1.0) + DLC | Vulkan | 60.0 FPS";
        var regex1 = EmulatorPresets.BuildSafeTitleRegex(title1, "eden.exe");
        RegexValidator.Validate(regex1);
        var compiled1 = new Regex(regex1, RegexValidator.RuleOptions, RegexValidator.DefaultTimeout);
        Assert.Matches(compiled1, title1);
        Assert.Matches(compiled1, "Eden 0.0.3 | Nier:Automata (v1.0) + DLC | OpenGL | 30.0 FPS");
        Assert.DoesNotContain("Vulkan", regex1, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FPS", regex1, StringComparison.OrdinalIgnoreCase);

        var title2 = "PPSSPP v1.17.1 - Trails in the Sky [1st] [Vulkan 60 FPS]";
        var regex2 = EmulatorPresets.BuildSafeTitleRegex(title2, "PPSSPPWindows64.exe");
        RegexValidator.Validate(regex2);
        var compiled2 = new Regex(regex2, RegexValidator.RuleOptions, RegexValidator.DefaultTimeout);
        Assert.Matches(compiled2, title2);
        Assert.Matches(compiled2, "PPSSPP v1.18.0 - Trails in the Sky [1st] [OpenGL 59 FPS]");
        Assert.DoesNotContain("Vulkan", regex2, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Migration_V4ToV5_IsIdempotentAndPreservesExistingData()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus_mig_v5_{Guid.NewGuid():N}");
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
                    CREATE TABLE GameRules (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        GameId INTEGER NOT NULL REFERENCES Games(Id) ON DELETE CASCADE,
                        ExePath TEXT NULL,
                        ExeName TEXT NOT NULL,
                        TitleRegex TEXT NULL
                    );
                    INSERT INTO Games (DisplayName, ExePath, ExeName, TitleRegex, CreatedAtUtc)
                    VALUES ('Direct Game', 'c:\games\direct.exe', 'direct.exe', NULL, '2026-12-01T00:00:00.0000000Z');
                    INSERT INTO Games (DisplayName, ExePath, ExeName, TitleRegex, CreatedAtUtc)
                    VALUES ('Emulator Game', NULL, 'rpcs3.exe', 'Persona 5', '2026-12-01T00:00:00.0000000Z');
                    INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex)
                    VALUES (1, 'c:\games\direct.exe', 'direct.exe', NULL);
                    INSERT INTO GameRules (GameId, ExePath, ExeName, TitleRegex)
                    VALUES (2, NULL, 'rpcs3.exe', 'Persona 5');
                    PRAGMA user_version = 4;
                    """;
                cmd.ExecuteNonQuery();
            }

            db.Initialize();
            db.Initialize();

            Assert.Equal(TactusDb.CurrentSchemaVersion, db.GetSchemaVersion());
            var g1 = db.GetGameById(1)!;
            var g2 = db.GetGameById(2)!;
            Assert.Equal(RuleMatchMode.Executable, g1.MatchMode);
            Assert.Equal(RuleMatchMode.TitleRegex, g2.MatchMode);

            var r1 = db.GetRulesForGame(1);
            var r2 = db.GetRulesForGame(2);
            Assert.Equal(RuleMatchMode.Executable, r1[0].MatchMode);
            Assert.Equal(RuleMatchMode.TitleRegex, r2[0].MatchMode);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}

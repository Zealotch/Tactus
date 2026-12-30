using System.IO.Compression;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V06FeaturesTests
{
    [Fact]
    public void MultiRule_AddListUpdateDelete_RejectsDuplicateAndProtectsLastRule()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Cyberpunk 2077",
            ExePath = @"D:\Games\Cyberpunk\bin\x64\Cyberpunk2077.exe",
            ExeName = "Cyberpunk2077.exe",
            CreatedAtUtc = now
        });

        var secondaryId = scope.Db.AddRuleForGame(
            gameId,
            @"D:\Games\Cyberpunk\bin\x64\Cyberpunk2077_dx12.exe",
            "Cyberpunk2077_dx12.exe",
            null,
            RuleMatchMode.Executable);

        Assert.Throws<InvalidOperationException>(() =>
            scope.Db.AddRuleForGame(
                gameId,
                @"d:\games\cyberpunk\bin\x64\CYBERPUNK2077_DX12.EXE",
                "CYBERPUNK2077_DX12.EXE",
                null,
                RuleMatchMode.Executable));

        var rules = scope.Db.GetRulesForGame(gameId);
        Assert.Equal(2, rules.Count);

        var updatedRule = rules[1] with
        {
            ExePath = @"D:\Games\Cyberpunk\bin\x64\Cyberpunk2077_vulkan.exe",
            ExeName = "Cyberpunk2077_vulkan.exe"
        };
        Assert.True(scope.Db.UpdateRule(updatedRule));

        var afterUpdate = scope.Db.GetRulesForGame(gameId);
        Assert.Contains(afterUpdate, r => r.Id == secondaryId && r.ExeName == "cyberpunk2077_vulkan.exe");

        Assert.True(scope.Db.DeleteRule(secondaryId));
        var remaining = scope.Db.GetRulesForGame(gameId);
        Assert.Single(remaining);

        Assert.False(scope.Db.DeleteRule(remaining[0].Id));
        Assert.Single(scope.Db.GetRulesForGame(gameId));
    }

    [Fact]
    public void SessionTracker_MultiRuleSameGame_DeduplicatesAndContinuesWhenOneExeExits()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 11, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "MultiExe Game",
            ExePath = @"D:\Games\Multi\game_dx11.exe",
            ExeName = "game_dx11.exe",
            CreatedAtUtc = system.UtcNow
        });
        scope.Db.AddRuleForGame(gameId, @"D:\Games\Multi\game_dx12.exe", "game_dx12.exe", null);

        var matcher = new RuleMatcher(scope.Db);
        var tracker = new SessionTracker(scope.Db, unbiased, system);

        var activeTick1 = new HashSet<long>();
        var m1 = matcher.Match("game_dx11.exe", @"D:\Games\Multi\game_dx11.exe", null);
        var m2 = matcher.Match("game_dx12.exe", @"D:\Games\Multi\game_dx12.exe", null);
        Assert.Equal(gameId, m1);
        Assert.Equal(gameId, m2);
        activeTick1.Add(m1!.Value);
        activeTick1.Add(m2!.Value);

        tracker.ProcessTick(activeTick1);
        Assert.Equal(1, tracker.ActiveSessionCount);
        Assert.Single(scope.Db.GetOpenSessions());

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        var activeTick2 = new HashSet<long> { matcher.Match("game_dx12.exe", @"D:\Games\Multi\game_dx12.exe", null)!.Value };
        tracker.ProcessTick(activeTick2);

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(activeTick2);

        Assert.Equal(1, tracker.ActiveSessionCount);
        Assert.Single(scope.Db.GetOpenSessions());

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(new HashSet<long>());

        Assert.Equal(0, tracker.ActiveSessionCount);
        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessions);
        Assert.False(sessions[0].IsOpen);
        Assert.Equal(20, sessions[0].DurationSeconds);
    }

    [Fact]
    public void CompleteBackupZip_ExportAndRestore_RoundTripsDbIconsAndUiState()
    {
        var clock = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-zip-rt-{Guid.NewGuid():N}");
        var sourceDataDir = Path.Combine(tempRoot, "source");
        var targetDataDir = Path.Combine(tempRoot, "target");
        var zipPath = Path.Combine(tempRoot, "complete-backup.zip");

        try
        {
            var sourcePaths = new DataPaths(sourceDataDir);
            sourcePaths.EnsureDirectoriesExist();
            using (var sourceDb = new TactusDb(sourcePaths.DatabasePath))
            {
                sourceDb.Initialize();
                var gid = sourceDb.InsertGame(new Game
                {
                    DisplayName = "Stellar Blade",
                    ExePath = @"D:\Games\StellarBlade\SB.exe",
                    ExeName = "SB.exe",
                    IconCachePath = "sb.png",
                    CreatedAtUtc = clock.UtcNow
                });
                sourceDb.AddManualSession(gid, clock.UtcNow.AddHours(-1), 1800, utcNow: clock.UtcNow, note: "Boss clear");

                File.WriteAllBytes(Path.Combine(sourcePaths.IconsDirectory, "sb.png"), [0x89, 0x50, 0x4E, 0x47, 0x01]);
                File.WriteAllText(Path.Combine(sourcePaths.DataDirectory, "ui-state.json"), """{"left":100,"top":120,"width":1180,"height":760,"isMaximized":false}""");

                var backupSvc = new BackupService(sourceDb, clock);
                backupSvc.ExportCompleteBackupZip(zipPath, sourcePaths.DataDirectory, "0.6.0-dev");
            }

            Assert.True(File.Exists(zipPath));
            using (var verifyZip = ZipFile.OpenRead(zipPath))
            {
                Assert.NotNull(verifyZip.GetEntry("tactus.db"));
                Assert.NotNull(verifyZip.GetEntry("icons/sb.png"));
                Assert.NotNull(verifyZip.GetEntry("ui-state.json"));
                Assert.NotNull(verifyZip.GetEntry("bundle-manifest.json"));
            }

            var targetPaths = new DataPaths(targetDataDir);
            targetPaths.EnsureDirectoriesExist();
            using var targetDb = new TactusDb(targetPaths.DatabasePath);
            targetDb.Initialize();
            targetDb.InsertGame(new Game
            {
                DisplayName = "Old Game To Replace",
                ExePath = @"C:\Old\old.exe",
                ExeName = "old.exe",
                CreatedAtUtc = clock.UtcNow
            });

            var targetBackupSvc = new BackupService(targetDb, clock);
            var restored = targetBackupSvc.RestoreCompleteBackupZip(zipPath, targetPaths.DataDirectory);

            Assert.Equal(1, restored.GamesCount);
            Assert.Equal(1, restored.SessionsCount);
            Assert.Equal(1, restored.RestoredIconCount);
            Assert.True(restored.RestoredUiState);
            Assert.False(string.IsNullOrWhiteSpace(restored.SafetyBackupPath));
            Assert.True(File.Exists(restored.SafetyBackupPath!));

            var games = targetDb.GetAllGames(includeHidden: true);
            Assert.Single(games);
            Assert.Equal("Stellar Blade", games[0].DisplayName);

            var restoredIconPath = Path.Combine(targetPaths.IconsDirectory, "sb.png");
            Assert.True(File.Exists(restoredIconPath));
            Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x01], File.ReadAllBytes(restoredIconPath));
            Assert.True(File.Exists(Path.Combine(targetPaths.DataDirectory, "ui-state.json")));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CompleteBackupZip_Restore_RejectsZipSlipTraversalWithoutWritingOutsideTarget()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-zipslip-{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempRoot, "data");
        var zipPath = Path.Combine(tempRoot, "evil.zip");
        var escapedPath = Path.Combine(tempRoot, "evil.txt");

        try
        {
            var paths = new DataPaths(dataDir);
            paths.EnsureDirectoriesExist();
            using var db = new TactusDb(paths.DatabasePath);
            db.Initialize();
            db.InsertGame(new Game
            {
                DisplayName = "Safe Game",
                ExePath = @"C:\Safe\safe.exe",
                ExeName = "safe.exe",
                CreatedAtUtc = DateTimeOffset.UtcNow
            });

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var evilEntry = zip.CreateEntry("../../evil.txt");
                using var writer = new StreamWriter(evilEntry.Open());
                writer.Write("pwned");
            }

            var svc = new BackupService(db);
            Assert.Throws<InvalidDataException>(() => svc.RestoreCompleteBackupZip(zipPath, paths.DataDirectory));
            Assert.False(File.Exists(escapedPath));
            Assert.Single(db.GetAllGames(includeHidden: true));
            Assert.Equal("Safe Game", db.GetAllGames(includeHidden: true)[0].DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CompleteBackupZip_Restore_RejectsArchiveMissingOrCorruptDbWithoutTouchingLiveDb()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-badzip-{Guid.NewGuid():N}");
        var dataDir = Path.Combine(tempRoot, "data");
        var missingDbZip = Path.Combine(tempRoot, "missing-db.zip");
        var corruptDbZip = Path.Combine(tempRoot, "corrupt-db.zip");

        try
        {
            var paths = new DataPaths(dataDir);
            paths.EnsureDirectoriesExist();
            using var db = new TactusDb(paths.DatabasePath);
            db.Initialize();
            db.InsertGame(new Game
            {
                DisplayName = "Intact Game",
                ExePath = @"C:\Games\Intact\intact.exe",
                ExeName = "intact.exe",
                CreatedAtUtc = DateTimeOffset.UtcNow
            });

            using (var zip = ZipFile.Open(missingDbZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("notes.txt");
                using var w = new StreamWriter(entry.Open());
                w.Write("not a db");
            }

            using (var zip = ZipFile.Open(corruptDbZip, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("tactus.db");
                using var s = entry.Open();
                var garbage = System.Text.Encoding.UTF8.GetBytes("NOT A VALID SQLITE DATABASE HEADER");
                s.Write(garbage, 0, garbage.Length);
            }

            var svc = new BackupService(db);
            Assert.Throws<InvalidDataException>(() => svc.RestoreCompleteBackupZip(missingDbZip, paths.DataDirectory));
            Assert.Throws<InvalidDataException>(() => svc.RestoreCompleteBackupZip(corruptDbZip, paths.DataDirectory));

            var games = db.GetAllGames(includeHidden: true);
            Assert.Single(games);
            Assert.Equal("Intact Game", games[0].DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void RuleHealthChecker_EvaluatesHealthyPartialMissingAndAllMissing()
    {
        var rules = new[]
        {
            new GameRule { Id = 1, GameId = 1, ExePath = @"D:\Games\A\dx11.exe", ExeName = "dx11.exe", MatchMode = RuleMatchMode.Executable },
            new GameRule { Id = 2, GameId = 1, ExePath = @"D:\Games\A\dx12.exe", ExeName = "dx12.exe", MatchMode = RuleMatchMode.Executable }
        };

        var healthy = RuleHealthChecker.EvaluateGameRuleHealth(rules, fileExists: _ => true);
        Assert.Equal(RuleHealthStatus.Healthy, healthy.Status);
        Assert.False(healthy.IsBroken);
        Assert.Equal(2, healthy.CheckedPathCount);
        Assert.Equal(0, healthy.MissingPathCount);

        var partial = RuleHealthChecker.EvaluateGameRuleHealth(
            rules,
            fileExists: p => p.EndsWith("dx11.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(RuleHealthStatus.PartialMissing, partial.Status);
        Assert.True(partial.IsBroken);
        Assert.Equal(1, partial.MissingPathCount);
        Assert.Single(partial.MissingPaths);

        var allMissing = RuleHealthChecker.EvaluateGameRuleHealth(rules, fileExists: _ => false);
        Assert.Equal(RuleHealthStatus.AllMissing, allMissing.Status);
        Assert.True(allMissing.IsBroken);
        Assert.Equal(2, allMissing.MissingPathCount);
    }

    [Fact]
    public void RuleHealthChecker_IgnoresTitleRegexAndRelativeRules_ZeroFalsePositives()
    {
        var rules = new[]
        {
            new GameRule
            {
                Id = 1,
                GameId = 1,
                ExePath = null,
                ExeName = "pcsx2-qt.exe",
                TitleRegex = "Gran Turismo 4",
                MatchMode = RuleMatchMode.TitleRegex
            },
            new GameRule
            {
                Id = 2,
                GameId = 1,
                ExePath = @"C:\Emulators\rpcs3.exe",
                ExeName = "rpcs3.exe",
                TitleRegex = "Demon's Souls",
                MatchMode = RuleMatchMode.TitleRegex
            },
            new GameRule
            {
                Id = 3,
                GameId = 1,
                ExePath = "relative-only.exe",
                ExeName = "relative-only.exe",
                MatchMode = RuleMatchMode.Executable
            }
        };

        var report = RuleHealthChecker.EvaluateGameRuleHealth(rules, fileExists: _ => false, directoryExists: _ => false);
        Assert.Equal(RuleHealthStatus.Healthy, report.Status);
        Assert.False(report.IsBroken);
        Assert.Equal(0, report.CheckedPathCount);
    }

    [Fact]
    public void RuleHealthChecker_EvaluatesFolderRulesAgainstDirectoryExistence()
    {
        var folderRules = new[]
        {
            new GameRule
            {
                Id = 1,
                GameId = 1,
                ExePath = @"D:\Games\MovedFolder",
                ExeName = "movedfolder",
                MatchMode = RuleMatchMode.Folder
            }
        };

        var missing = RuleHealthChecker.EvaluateGameRuleHealth(folderRules, directoryExists: _ => false);
        Assert.Equal(RuleHealthStatus.AllMissing, missing.Status);
        Assert.Single(missing.MissingPaths);

        var ok = RuleHealthChecker.EvaluateGameRuleHealth(folderRules, directoryExists: _ => true);
        Assert.Equal(RuleHealthStatus.Healthy, ok.Status);
        Assert.Empty(ok.MissingPaths);
    }

    [Fact]
    public void OverlayPositionCalculator_DynamicWidthClampingAndNegativeMonitorWorkArea()
    {
        Assert.Equal(215, OverlayPositionCalculator.ComputeDynamicWidth(80, leftOffset: 24, rightPadding: 18, minWidth: 215, maxWidth: 370));
        Assert.Equal(292, OverlayPositionCalculator.ComputeDynamicWidth(250, leftOffset: 24, rightPadding: 18, minWidth: 215, maxWidth: 370));
        Assert.Equal(370, OverlayPositionCalculator.ComputeDynamicWidth(500, leftOffset: 24, rightPadding: 18, minWidth: 215, maxWidth: 370));

        var (xLeftMonitor, yLeftMonitor) = OverlayPositionCalculator.Compute(
            workLeft: -1920,
            workTop: 0,
            workRight: 0,
            workBottom: 1040,
            pillWidth: 320,
            pillHeight: 54,
            margin: 20,
            OverlayCorner.TopRight);

        Assert.Equal(-340, xLeftMonitor);
        Assert.Equal(20, yLeftMonitor);

        var (xClamped, yClamped) = OverlayPositionCalculator.Compute(
            workLeft: -300,
            workTop: -100,
            workRight: -100,
            workBottom: -60,
            pillWidth: 370,
            pillHeight: 54,
            margin: 20,
            OverlayCorner.BottomRight);

        Assert.Equal(-300, xClamped);
        Assert.Equal(-100, yClamped);
    }
}

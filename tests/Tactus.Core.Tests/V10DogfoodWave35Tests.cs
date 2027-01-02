using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10DogfoodWave35Tests
{
    [Fact]
    public void GroupDaySessionsByGame_MergesPerGame_SumsDuration_AndOrdersByTotalDurationDescending()
    {
        var baseDate = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(7));
        var sessions = new List<CalendarDaySessionEntry>
        {
            new()
            {
                SessionId = 10,
                GameId = 1,
                GameDisplayName = "Metaphor: ReFantazio",
                IconCachePath = "metaphor.png",
                StartedAtLocal = baseDate.AddHours(10),
                EndedAtLocal = baseDate.AddHours(11).AddMinutes(6),
                DurationSeconds = 3960, // 1h 06m
                EndReason = SessionEndReason.Normal,
                IsOpen = false
            },
            new()
            {
                SessionId = 22,
                GameId = 2,
                GameDisplayName = "Wuthering Waves",
                IconCachePath = "wuwa.png",
                StartedAtLocal = baseDate.AddHours(22).AddMinutes(53),
                EndedAtLocal = baseDate.AddHours(23).AddMinutes(53),
                DurationSeconds = 3575, // 59m 35s
                EndReason = SessionEndReason.Normal,
                IsOpen = false,
                Note = "Late night clear"
            },
            new()
            {
                SessionId = 15,
                GameId = 3,
                GameDisplayName = "Stellar Blade",
                IconCachePath = "sb.png",
                StartedAtLocal = baseDate.AddHours(18).AddMinutes(38),
                EndedAtLocal = baseDate.AddHours(20).AddMinutes(30),
                DurationSeconds = 6720, // 1h 52m
                EndReason = SessionEndReason.Normal,
                IsOpen = false
            },
            new()
            {
                SessionId = 12,
                GameId = 2,
                GameDisplayName = "Wuthering Waves",
                IconCachePath = null,
                StartedAtLocal = baseDate.AddHours(17),
                EndedAtLocal = baseDate.AddHours(17).AddMinutes(42),
                DurationSeconds = 2515, // 41m 55s -> total WuWa = 6090s (1h 41m 30s)
                EndReason = SessionEndReason.Normal,
                IsOpen = false,
                Note = "Daily farm"
            }
        };

        var groups = CalendarChronicleHelper.GroupDaySessionsByGame(sessions);

        Assert.Equal(3, groups.Count);

        // #1: Stellar Blade (6720s, 1 session)
        Assert.Equal(3, groups[0].GameId);
        Assert.Equal(6720, groups[0].TotalDurationSeconds);
        Assert.Equal(1, groups[0].SessionCount);

        // #2: Wuthering Waves (2515 + 3575 = 6090s, 2 merged sessions sorted chronologically)
        Assert.Equal(2, groups[1].GameId);
        Assert.Equal(6090, groups[1].TotalDurationSeconds);
        Assert.Equal(2, groups[1].SessionCount);
        Assert.Equal("wuwa.png", groups[1].IconCachePath);
        Assert.Equal(12, groups[1].Sessions[0].SessionId);
        Assert.Equal(22, groups[1].Sessions[1].SessionId);
        Assert.Equal("Daily farm", groups[1].Sessions[0].Note);
        Assert.Equal("Late night clear", groups[1].Sessions[1].Note);

        // #3: Metaphor: ReFantazio (3960s, 1 session)
        Assert.Equal(1, groups[2].GameId);
        Assert.Equal(3960, groups[2].TotalDurationSeconds);
        Assert.Equal(1, groups[2].SessionCount);
    }

    [Fact]
    public void SelectBestExecutable_UnrealEngineFolder_PrioritizesWin64ShippingOverRootBootstrapperAndHelpers()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-ue-scan-{Guid.NewGuid():N}");
        var gameRoot = Path.Combine(tempRoot, "Games", "Wuthering Waves Game");
        var shippingDir = Path.Combine(gameRoot, "Client", "Binaries", "Win64");
        Directory.CreateDirectory(shippingDir);

        try
        {
            var rootBootstrapper = Path.Combine(gameRoot, "wuthering waves.exe");
            var launcherExe = Path.Combine(gameRoot, "launcher.exe");
            var uninstallerExe = Path.Combine(gameRoot, "unins000.exe");
            var prereqExe = Path.Combine(gameRoot, "UE4PrereqSetup_x64.exe");
            var crashReporterExe = Path.Combine(shippingDir, "CrashReportClient.exe");
            var shippingExe = Path.Combine(shippingDir, "Client-Win64-Shipping.exe");

            File.WriteAllBytes(rootBootstrapper, new byte[256 * 1024]);
            File.WriteAllBytes(launcherExe, new byte[512 * 1024]);
            File.WriteAllBytes(uninstallerExe, new byte[128 * 1024]);
            File.WriteAllBytes(prereqExe, new byte[128 * 1024]);
            File.WriteAllBytes(crashReporterExe, new byte[128 * 1024]);
            File.WriteAllBytes(shippingExe, new byte[3 * 1024 * 1024]);

            var best = GameInstallPathHelper.SelectBestExecutable(
                gameRoot,
                [rootBootstrapper, launcherExe, uninstallerExe, prereqExe, crashReporterExe, shippingExe],
                gameNameHint: "Wuthering Waves");

            Assert.Equal(shippingExe, best);
            Assert.True(GameInstallPathHelper.IsIgnoredExecutableName("CrashReportClient.exe"));
            Assert.True(GameInstallPathHelper.IsIgnoredExecutableName("UE4PrereqSetup_x64.exe"));
            Assert.True(GameInstallPathHelper.IsIgnoredExecutableName("unins000.exe"));
            Assert.True(GameInstallPathHelper.IsIgnoredExecutableName("EasyAntiCheat_EOS_Setup.exe"));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SelectBestExecutable_NonUnrealFolder_PrefersMainExeOverLauncher()
    {
        var gameRoot = @"D:\Games\Cool Indie Game";
        var launcher = Path.Combine(gameRoot, "launcher.exe");
        var mainExe = Path.Combine(gameRoot, "CoolIndieGame.exe");

        var best = GameInstallPathHelper.SelectBestExecutable(
            gameRoot,
            [launcher, mainExe],
            gameNameHint: "Cool Indie Game");

        Assert.Equal(mainExe, best);
    }

    [Fact]
    public void ResolveGameInstallRoot_NestedUnrealBinary_WalksUpToGameRootWithoutEscapingLibraryRoot()
    {
        var wuwaExe = @"D:\Games\Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe";
        var resolvedWuwa = GameInstallPathHelper.ResolveGameInstallRoot(wuwaExe);
        Assert.Equal(@"D:\Games\Wuthering Waves Game", resolvedWuwa);

        var steamExe = @"D:\SteamLibrary\steamapps\common\Expedition 33\Binaries\Win64\Sandfall-Win64-Shipping.exe";
        var resolvedSteam = GameInstallPathHelper.ResolveGameInstallRoot(steamExe);
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Expedition 33", resolvedSteam);

        var binX64Exe = @"E:\GOG Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe";
        var resolvedCp = GameInstallPathHelper.ResolveGameInstallRoot(binX64Exe);
        Assert.Equal(@"E:\GOG Games\Cyberpunk 2077", resolvedCp);

        // Must never climb into generic library root "Games" or drive root "D:\"
        var directUnderLibrary = @"D:\Games\Binaries\Win64\DirectGame-Win64-Shipping.exe";
        var resolvedDirect = GameInstallPathHelper.ResolveGameInstallRoot(directUnderLibrary);
        Assert.NotEqual(@"D:\Games", resolvedDirect);
        Assert.NotEqual(@"D:\", resolvedDirect);
    }

    [Fact]
    public void CalculateDirectorySize_NestedUnrealExecutable_IncludesRootPaksAndEngineAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-size-{Guid.NewGuid():N}");
        var gameRoot = Path.Combine(tempRoot, "Games", "Wuthering Waves Game");
        var shippingDir = Path.Combine(gameRoot, "Client", "Binaries", "Win64");
        var paksDir = Path.Combine(gameRoot, "Client", "Content", "Paks");
        var engineDir = Path.Combine(gameRoot, "Engine", "Binaries");
        var siblingGameDir = Path.Combine(tempRoot, "Games", "Other Game");

        Directory.CreateDirectory(shippingDir);
        Directory.CreateDirectory(paksDir);
        Directory.CreateDirectory(engineDir);
        Directory.CreateDirectory(siblingGameDir);

        try
        {
            var shippingExe = Path.Combine(shippingDir, "Client-Win64-Shipping.exe");
            File.WriteAllBytes(shippingExe, new byte[4096]);
            File.WriteAllBytes(Path.Combine(paksDir, "pakchunk0.pak"), new byte[12_345]);
            File.WriteAllBytes(Path.Combine(engineDir, "engine.bin"), new byte[2_000]);
            File.WriteAllBytes(Path.Combine(gameRoot, "manifest.json"), new byte[500]);
            // Sibling game must NOT be counted
            File.WriteAllBytes(Path.Combine(siblingGameDir, "huge.pak"), new byte[99_999]);

            var result = GameInstallPathHelper.CalculateDirectorySize(shippingExe);

            Assert.Equal(gameRoot, result.RootDirectory);
            Assert.Equal("Wuthering Waves Game", result.FolderName);
            Assert.Equal(4096 + 12_345 + 2_000 + 500, result.TotalBytes);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ResolveGameInstallRoot_CustomUnrealProjectSubfolderWithSiblingEngine_ResolvesTrueGameRoot()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-ue-custom-{Guid.NewGuid():N}");
        var gameRoot = Path.Combine(tempRoot, "Games", "StellarBlade");
        var shippingDir = Path.Combine(gameRoot, "SB", "Binaries", "Win64");
        Directory.CreateDirectory(shippingDir);
        Directory.CreateDirectory(Path.Combine(gameRoot, "Engine"));

        try
        {
            var exePath = Path.Combine(shippingDir, "SB-Win64-Shipping.exe");
            File.WriteAllBytes(exePath, new byte[1024]);

            var resolved = GameInstallPathHelper.ResolveGameInstallRoot(exePath);
            Assert.Equal(gameRoot, resolved);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}

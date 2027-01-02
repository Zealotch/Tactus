using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10AuditWaveATests
{
    [Theory]
    [InlineData(@"\\?\Volume{1234}\game.exe")]
    [InlineData(@"\Device\HarddiskVolume3\foo.exe")]
    [InlineData("C:\\Games\\bad\0path\\game.exe")]
    [InlineData("   ")]
    [InlineData(null)]
    public void NormalizeExePath_ReturnsNullForMalformedOrDevicePaths(string? input)
    {
        var normalized = PathNormalizer.NormalizeExePath(input);
        Assert.Null(normalized);
    }

    [Fact]
    public void NormalizeExePath_NormalizesStandardWindowsPath()
    {
        var normalized = PathNormalizer.NormalizeExePath(@"D:\Games\Stellar Blade\SB\Binaries\Win64\SB-Win64-Shipping.exe");
        Assert.Equal(@"d:\games\stellar blade\sb\binaries\win64\sb-win64-shipping.exe", normalized);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RuleMatcher_MalformedAndDevicePaths_NeverThrowAndReturnNull(bool driveFallback)
    {
        var matcher = new RuleMatcher();
        var game = new Game
        {
            Id = 42,
            DisplayName = "Stellar Blade",
            ExeName = "game.exe",
            ExePath = @"D:\Games\Stellar Blade\game.exe",
            MatchMode = RuleMatchMode.Executable
        };
        var folderGame = new Game
        {
            Id = 43,
            DisplayName = "Folder Title",
            ExeName = "Folder Title",
            ExePath = @"D:\Games\FolderTitle",
            MatchMode = RuleMatchMode.Folder
        };

        matcher.LoadRules([game, folderGame], driveLetterFallbackEnabled: driveFallback);

        Assert.Null(matcher.Match("game.exe", @"\\?\Volume{1234}\game.exe", null));
        Assert.Null(matcher.Match("foo.exe", @"\Device\HarddiskVolume3\foo.exe", null));
        Assert.Null(matcher.Match("game.exe", "C:\\Games\\bad\0path\\game.exe", null));
        Assert.Equal(42L, matcher.Match("game.exe", @"D:\Games\Stellar Blade\game.exe", null));
    }

    [Fact]
    public void RuleMatcher_IgnoresUe5PrereqInFolderRule()
    {
        Assert.True(RuleMatcher.IsIgnoredFolderHelper("UE5PrereqSetup_x64.exe"));
        Assert.True(RuleMatcher.IsIgnoredFolderHelper(@"D:\Games\UE5Game\Engine\Extras\Redist\en-us\UE5PrereqSetup_x64.exe"));

        var matcher = new RuleMatcher();
        var folderGame = new Game
        {
            Id = 77,
            DisplayName = "UE5 Sample",
            ExeName = "UE5 Sample",
            ExePath = @"D:\Games\UE5Sample",
            MatchMode = RuleMatchMode.Folder
        };
        matcher.LoadRules([folderGame]);

        Assert.Null(matcher.Match(
            "UE5PrereqSetup_x64.exe",
            @"D:\Games\UE5Sample\Engine\Extras\Redist\en-us\UE5PrereqSetup_x64.exe",
            null));
        Assert.Equal(
            77L,
            matcher.Match(
                "Sample-Win64-Shipping.exe",
                @"D:\Games\UE5Sample\Sample\Binaries\Win64\Sample-Win64-Shipping.exe",
                null));
    }

    [Fact]
    public void SessionScreenshotCounter_EmptyOrMissingFolders_ReturnsZero()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(0, SessionScreenshotCounter.CountSessionScreenshotsBounded(null, now.AddMinutes(-10), now));
        Assert.Equal(0, SessionScreenshotCounter.CountSessionScreenshotsBounded([], now.AddMinutes(-10), now));

        var missing = Path.Combine(Path.GetTempPath(), $"tactus-missing-{Guid.NewGuid():N}");
        Assert.Equal(0, SessionScreenshotCounter.CountSessionScreenshotsBounded([missing], now.AddMinutes(-10), now));
    }

    [Fact]
    public void SessionScreenshotCounter_MatchesInWindowAndTolerance_ExcludesNonImagesAndOutOfWindow()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-shots-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var thumbDir = Path.Combine(tempRoot, "thumbnails");
        Directory.CreateDirectory(thumbDir);

        try
        {
            var startUtc = new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero);
            var endUtc = new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.Zero);

            CreateStampedFile(Path.Combine(tempRoot, "shot1.png"), startUtc.AddMinutes(10));
            CreateStampedFile(Path.Combine(tempRoot, "shot2.jpg"), startUtc.AddSeconds(-45)); // within 60s pre-tolerance
            CreateStampedFile(Path.Combine(tempRoot, "shot3.webp"), endUtc.AddSeconds(90));  // within 120s post-tolerance
            CreateStampedFile(Path.Combine(tempRoot, "shot_too_early.png"), startUtc.AddSeconds(-90));
            CreateStampedFile(Path.Combine(tempRoot, "shot_too_late.jpeg"), endUtc.AddSeconds(180));
            CreateStampedFile(Path.Combine(tempRoot, "clip.mp4"), startUtc.AddMinutes(15));
            CreateStampedFile(Path.Combine(tempRoot, "notes.txt"), startUtc.AddMinutes(15));
            CreateStampedFile(Path.Combine(thumbDir, "thumb.png"), startUtc.AddMinutes(20)); // skipped dir

            int count = SessionScreenshotCounter.CountSessionScreenshotsBounded(
                [tempRoot, tempRoot], // duplicate root must not double count
                startUtc,
                endUtc,
                "Stellar Blade",
                "SB-Win64-Shipping.exe");

            Assert.Equal(3, count);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    [Fact]
    public void SessionScreenshotCounter_EnforcesMaxDepthAndMaxEntriesAbort()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-depth-{Guid.NewGuid():N}");
        var depth1 = Path.Combine(tempRoot, "L1");
        var depth2 = Path.Combine(depth1, "L2");
        Directory.CreateDirectory(depth2);

        try
        {
            var startUtc = new DateTimeOffset(2027, 1, 1, 18, 0, 0, TimeSpan.Zero);
            var endUtc = new DateTimeOffset(2027, 1, 1, 19, 0, 0, TimeSpan.Zero);

            CreateStampedFile(Path.Combine(tempRoot, "d0.png"), startUtc.AddMinutes(5));
            CreateStampedFile(Path.Combine(depth1, "d1.png"), startUtc.AddMinutes(10));
            CreateStampedFile(Path.Combine(depth2, "d2.png"), startUtc.AddMinutes(15));

            // maxDepth = 1 scans root (0) and L1 (1), excludes L2 (2)
            int depth1Count = SessionScreenshotCounter.CountSessionScreenshotsBounded(
                [tempRoot],
                startUtc,
                endUtc,
                maxDepth: 1);
            Assert.Equal(2, depth1Count);

            // maxDepth = 2 scans all 3
            int depth2Count = SessionScreenshotCounter.CountSessionScreenshotsBounded(
                [tempRoot],
                startUtc,
                endUtc,
                maxDepth: 2);
            Assert.Equal(3, depth2Count);

            // maxEntries cap exceeded -> aborts and returns 0 (never partial count)
            int abortedCount = SessionScreenshotCounter.CountSessionScreenshotsBounded(
                [tempRoot],
                startUtc,
                endUtc,
                maxEntries: 2,
                maxDepth: 2);
            Assert.Equal(0, abortedCount);
        }
        finally
        {
            TryDeleteDir(tempRoot);
        }
    }

    private static void CreateStampedFile(string path, DateTimeOffset utcTime)
    {
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        File.SetCreationTimeUtc(path, utcTime.UtcDateTime);
        File.SetLastWriteTimeUtc(path, utcTime.UtcDateTime);
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}

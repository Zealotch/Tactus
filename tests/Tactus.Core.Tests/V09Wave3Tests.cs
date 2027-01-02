using System.Buffers.Binary;
using System.Text;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V09Wave3Tests
{
    private static readonly byte[] MinimalPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82
    ];

    private static byte[] BuildMinimalJpegWithExifDateTimeOriginal(string exifTimestampAscii)
    {
        // Build little-endian TIFF with IFD0 -> ExifIFD (0x8769) -> DateTimeOriginal (0x9003)
        var tsBytes = Encoding.ASCII.GetBytes(exifTimestampAscii + "\0");
        using var tiff = new MemoryStream();
        using var bw = new BinaryWriter(tiff);

        // TIFF header (8 bytes)
        bw.Write((byte)'I');
        bw.Write((byte)'I');
        bw.Write((ushort)42);
        bw.Write((uint)8); // IFD0 offset = 8

        // IFD0 at offset 8: 1 entry (2 + 12 + 4 = 18 bytes -> ends at 26)
        bw.Write((ushort)1);
        bw.Write((ushort)0x8769); // ExifIFDPointer
        bw.Write((ushort)4);      // LONG
        bw.Write((uint)1);
        bw.Write((uint)26);       // ExifIFD offset = 26
        bw.Write((uint)0);        // Next IFD = 0

        // ExifIFD at offset 26: 1 entry (2 + 12 + 4 = 18 bytes -> ends at 44)
        bw.Write((ushort)1);
        bw.Write((ushort)0x9003); // DateTimeOriginal
        bw.Write((ushort)2);      // ASCII
        bw.Write((uint)tsBytes.Length);
        bw.Write((uint)44);       // String offset = 44
        bw.Write((uint)0);

        // ASCII string at offset 44
        bw.Write(tsBytes);

        var tiffBytes = tiff.ToArray();
        var app1PayloadLen = 6 + tiffBytes.Length; // "Exif\0\0" + tiff
        var segLen = (ushort)(app1PayloadLen + 2);

        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]); // SOI
        jpeg.Write([0xFF, 0xE1]); // APP1
        Span<byte> lenBe = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lenBe, segLen);
        jpeg.Write(lenBe);
        jpeg.Write("Exif\0\0"u8);
        jpeg.Write(tiffBytes);
        jpeg.Write([0xFF, 0xD9]); // EOI
        return jpeg.ToArray();
    }

    private static string CreateTempImageFile(string path, byte[] bytes, DateTime utcTimestamp)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetCreationTimeUtc(path, utcTimestamp);
        File.SetLastWriteTimeUtc(path, utcTimestamp);
        return path;
    }

    [Fact]
    public void ScreenshotScanner_IncrementalSync_SkipsThumbnails_IsReadOnly_AndPrunesRemoved()
    {
        using var scope = new TempDbScope();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-shots-{Guid.NewGuid():N}");
        var missingRoot = Path.Combine(Path.GetTempPath(), $"tactus-missing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var gameId = scope.Db.InsertGame(new Game
            {
                DisplayName = "Stellar Blade",
                ExePath = @"D:\Games\StellarBlade\SB.exe",
                ExeName = "SB.exe",
                CreatedAtUtc = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero)
            });

            var sStart = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
            var sessionId = scope.Db.AddManualSession(gameId, sStart, 3600);

            var shot1 = CreateTempImageFile(
                Path.Combine(tempRoot, "shot1.png"),
                MinimalPngBytes,
                new DateTime(2026, 5, 10, 12, 15, 0, DateTimeKind.Utc));

            var thumbShot = CreateTempImageFile(
                Path.Combine(tempRoot, "thumbnails", "shot1_thumb.png"),
                MinimalPngBytes,
                new DateTime(2026, 5, 10, 12, 15, 0, DateTimeKind.Utc));

            var gitShot = CreateTempImageFile(
                Path.Combine(tempRoot, ".git", "ignored.png"),
                MinimalPngBytes,
                new DateTime(2026, 5, 10, 12, 15, 0, DateTimeKind.Utc));

            var originalBytes = File.ReadAllBytes(shot1);
            var originalWriteUtc = File.GetLastWriteTimeUtc(shot1);

            scope.Db.AddScreenshotFolder(tempRoot);
            scope.Db.AddScreenshotFolder(missingRoot);

            var matcher = new ScreenshotMatcherService(scope.Db, TimeZoneInfo.Utc);
            var scan1 = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 5, 10, 14, 0, 0, TimeSpan.Zero));

            Assert.Equal(1, scan1.TotalIndexed);
            Assert.Equal(1, scan1.AddedOrUpdatedCount);
            Assert.Equal(0, scan1.RemovedCount);
            Assert.Equal(1, scan1.MatchedCount);
            Assert.Equal(1, scan1.SkippedFoldersCount);

            // Verify strictly read-only
            Assert.Equal(originalBytes, File.ReadAllBytes(shot1));
            Assert.Equal(originalWriteUtc, File.GetLastWriteTimeUtc(shot1));
            Assert.True(File.Exists(thumbShot));
            Assert.True(File.Exists(gitShot));

            var counts = scope.Db.GetScreenshotCountsBySessionForGame(gameId);
            Assert.Equal(1, counts[sessionId]);

            // Incremental scan with no changes: 0 added/updated, 0 removed
            var scan2 = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 5, 10, 14, 5, 0, TimeSpan.Zero));
            Assert.Equal(1, scan2.TotalIndexed);
            Assert.Equal(0, scan2.AddedOrUpdatedCount);
            Assert.Equal(0, scan2.RemovedCount);

            // Add a second screenshot + modify first
            var shot2 = CreateTempImageFile(
                Path.Combine(tempRoot, "sub", "shot2.png"),
                MinimalPngBytes,
                new DateTime(2026, 5, 10, 12, 30, 0, DateTimeKind.Utc));

            var modifiedBytes = MinimalPngBytes.Concat(new byte[] { 0x00, 0x01 }).ToArray();
            CreateTempImageFile(shot1, modifiedBytes, new DateTime(2026, 5, 10, 12, 16, 0, DateTimeKind.Utc));

            var scan3 = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 5, 10, 14, 10, 0, TimeSpan.Zero));
            Assert.Equal(2, scan3.TotalIndexed);
            Assert.Equal(2, scan3.AddedOrUpdatedCount);
            Assert.Equal(2, scan3.MatchedCount);

            var forSession = scope.Db.GetScreenshotsForSession(sessionId);
            Assert.Equal(2, forSession.Count);
            Assert.Equal(Path.GetFullPath(shot1), forSession[0].FilePath);
            Assert.Equal(Path.GetFullPath(shot2), forSession[1].FilePath);

            var forGame = scope.Db.GetScreenshotsForGame(gameId);
            Assert.Equal(2, forGame.Count);
            Assert.Equal(Path.GetFullPath(shot2), forGame[0].FilePath); // DESC order

            // Delete shot2 from disk -> pruned cleanly
            File.Delete(shot2);
            var scan4 = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 5, 10, 14, 15, 0, TimeSpan.Zero));
            Assert.Equal(1, scan4.TotalIndexed);
            Assert.Equal(1, scan4.RemovedCount);

            // Remove folder from settings -> all rows under that root pruned
            Assert.True(scope.Db.RemoveScreenshotFolder(tempRoot));
            var scan5 = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 5, 10, 14, 20, 0, TimeSpan.Zero));
            Assert.Equal(0, scan5.TotalIndexed);
            Assert.Equal(1, scan5.RemovedCount);
            Assert.Equal(0, scope.Db.GetScreenshotCacheStats().TotalIndexed);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ScreenshotMatcher_ExifLocalTimeConversion_WindowTolerance_AndTieBreaking()
    {
        using var scope = new TempDbScope();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-match-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var tzPlus7 = TimeZoneInfo.CreateCustomTimeZone("TestPlus7", TimeSpan.FromHours(7), "Test+7", "Test+7");

            var gameA = scope.Db.InsertGame(new Game
            {
                DisplayName = "Metaphor ReFantazio",
                ExePath = @"D:\Games\Metaphor\metaphor.exe",
                ExeName = "metaphor.exe",
                CreatedAtUtc = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)
            });

            var gameB = scope.Db.InsertGame(new Game
            {
                DisplayName = "Wuthering Waves",
                ExePath = @"D:\Games\WutheringWaves\Client-Win64-Shipping.exe",
                ExeName = "Client-Win64-Shipping.exe",
                CreatedAtUtc = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)
            });

            // Session A: 13:00Z - 14:00Z (which is 20:00 - 21:00 in UTC+7)
            var sessA = scope.Db.AddManualSession(gameA, new DateTimeOffset(2026, 6, 15, 13, 0, 0, TimeSpan.Zero), 3600);
            // Session B overlaps Session A at 13:30Z - 14:30Z
            var sessB = scope.Db.AddManualSession(gameB, new DateTimeOffset(2026, 6, 15, 13, 30, 0, TimeSpan.Zero), 3600);
            // Wrong-timezone decoy session at 20:00Z - 21:00Z (should NOT match EXIF 20:15 local UTC+7!)
            var sessDecoy = scope.Db.AddManualSession(gameB, new DateTimeOffset(2026, 6, 15, 20, 0, 0, TimeSpan.Zero), 3600);

            // 1. EXIF DateTimeOriginal in local UTC+7 = 2026:06:15 20:15:00 -> 13:15:00Z (matches sessA, NOT sessDecoy)
            var exifJpeg = BuildMinimalJpegWithExifDateTimeOriginal("2026:06:15 20:15:00");
            var exifShot = CreateTempImageFile(
                Path.Combine(tempRoot, "exif_capture.jpg"),
                exifJpeg,
                new DateTime(2026, 6, 16, 1, 0, 0, DateTimeKind.Utc)); // Intentionally different file mtime

            // 2. Buffer match: 45s before sessA start (12:59:15Z) -> within -60s tolerance
            var preBufferShot = CreateTempImageFile(
                Path.Combine(tempRoot, "pre_buffer.png"),
                MinimalPngBytes,
                new DateTime(2026, 6, 15, 12, 59, 15, DateTimeKind.Utc));

            // 3. Post-buffer match: 90s after sessB end (14:31:30Z) -> within +120s tolerance
            var postBufferShot = CreateTempImageFile(
                Path.Combine(tempRoot, "post_buffer.png"),
                MinimalPngBytes,
                new DateTime(2026, 6, 15, 14, 31, 30, DateTimeKind.Utc));

            // 4. Overlap tie-breaker: 13:45Z is inside BOTH sessA and sessB, filename hints "Metaphor" -> picks sessA
            var overlapShot = CreateTempImageFile(
                Path.Combine(tempRoot, "Metaphor_boss_fight.png"),
                MinimalPngBytes,
                new DateTime(2026, 6, 15, 13, 45, 0, DateTimeKind.Utc));

            // 5. Out-of-window screenshot -> unmatched
            var unmatchedShot = CreateTempImageFile(
                Path.Combine(tempRoot, "unmatched.png"),
                MinimalPngBytes,
                new DateTime(2026, 6, 15, 16, 0, 0, DateTimeKind.Utc));

            scope.Db.AddScreenshotFolder(tempRoot);
            var matcher = new ScreenshotMatcherService(scope.Db, tzPlus7);
            var result = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.Zero));

            Assert.Equal(5, result.TotalIndexed);
            Assert.Equal(4, result.MatchedCount);

            var stats = scope.Db.GetScreenshotCacheStats();
            Assert.Equal(5, stats.TotalIndexed);
            Assert.Equal(4, stats.MatchedCount);
            Assert.Equal(1, stats.UnmatchedCount);
            Assert.NotNull(stats.LastScanUtc);

            var shotsA = scope.Db.GetScreenshotsForSession(sessA);
            Assert.Equal(3, shotsA.Count);
            Assert.Contains(shotsA, s => s.FilePath.Equals(Path.GetFullPath(exifShot), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(shotsA, s => s.FilePath.Equals(Path.GetFullPath(preBufferShot), StringComparison.OrdinalIgnoreCase));
            Assert.Contains(shotsA, s => s.FilePath.Equals(Path.GetFullPath(overlapShot), StringComparison.OrdinalIgnoreCase));

            var exifRow = shotsA.Single(s => s.FilePath.Equals(Path.GetFullPath(exifShot), StringComparison.OrdinalIgnoreCase));
            Assert.Equal(new DateTimeOffset(2026, 6, 15, 13, 15, 0, TimeSpan.Zero), exifRow.CapturedUtc);

            var shotsB = scope.Db.GetScreenshotsForSession(sessB);
            Assert.Single(shotsB);
            Assert.Equal(Path.GetFullPath(postBufferShot), shotsB[0].FilePath);

            Assert.Empty(scope.Db.GetScreenshotsForSession(sessDecoy));
            Assert.True(File.Exists(unmatchedShot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void OnThisDayMemories_GroupsPastYears_ExcludesCurrentYear_RespectsHidden_AndHandlesEmpty()
    {
        using var scope = new TempDbScope();
        var tempRoot = Path.Combine(Path.GetTempPath(), $"tactus-otd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var visibleGame = scope.Db.InsertGame(new Game
            {
                DisplayName = "Elden Ring",
                ExePath = @"D:\Games\ER\eldenring.exe",
                ExeName = "eldenring.exe",
                CreatedAtUtc = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)
            });

            var hiddenGame = scope.Db.InsertGame(new Game
            {
                DisplayName = "Secret Game",
                ExePath = @"D:\Games\Secret\secret.exe",
                ExeName = "secret.exe",
                IsHidden = true,
                CreatedAtUtc = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)
            });

            // Empty date check first
            var emptyReport = scope.Db.GetOnThisDayMemories(
                includeHidden: false,
                todayLocal: new DateOnly(2027, 1, 2),
                localTimeZone: TimeZoneInfo.Utc);
            Assert.False(emptyReport.HasMemories);
            Assert.Empty(emptyReport.Years);

            // Seed sessions on Jan 2 across 2025, 2026, and 2027 (current year -> excluded)
            var testNowUtc = new DateTimeOffset(2027, 1, 2, 18, 0, 0, TimeSpan.Zero);
            scope.Db.AddManualSession(visibleGame, new DateTimeOffset(2025, 1, 2, 10, 0, 0, TimeSpan.Zero), 1800, utcNow: testNowUtc);
            scope.Db.AddManualSession(visibleGame, new DateTimeOffset(2026, 1, 2, 15, 0, 0, TimeSpan.Zero), 3600, utcNow: testNowUtc);
            scope.Db.AddManualSession(hiddenGame, new DateTimeOffset(2026, 1, 2, 17, 0, 0, TimeSpan.Zero), 1200, utcNow: testNowUtc);
            scope.Db.AddManualSession(visibleGame, new DateTimeOffset(2027, 1, 2, 11, 0, 0, TimeSpan.Zero), 2400, utcNow: testNowUtc);
            // Different date -> excluded
            scope.Db.AddManualSession(visibleGame, new DateTimeOffset(2026, 1, 3, 15, 0, 0, TimeSpan.Zero), 900, utcNow: testNowUtc);

            // Attach a screenshot to the 2026 Jan 2 session
            CreateTempImageFile(
                Path.Combine(tempRoot, "er_2026.png"),
                MinimalPngBytes,
                new DateTime(2026, 1, 2, 15, 30, 0, DateTimeKind.Utc));
            scope.Db.AddScreenshotFolder(tempRoot);
            new ScreenshotMatcherService(scope.Db, TimeZoneInfo.Utc).ScanAndSync();

            var reportNoHidden = scope.Db.GetOnThisDayMemories(
                includeHidden: false,
                todayLocal: new DateOnly(2027, 1, 2),
                localTimeZone: TimeZoneInfo.Utc);

            Assert.True(reportNoHidden.HasMemories);
            Assert.Equal(2, reportNoHidden.Years.Count);
            Assert.Equal(2026, reportNoHidden.Years[0].Year);
            Assert.Equal(1, reportNoHidden.Years[0].YearsAgo);
            Assert.Single(reportNoHidden.Years[0].Games);
            Assert.Equal(3600, reportNoHidden.Years[0].Games[0].TotalSeconds);
            Assert.Single(reportNoHidden.Years[0].Games[0].Screenshots);

            Assert.Equal(2025, reportNoHidden.Years[1].Year);
            Assert.Equal(2, reportNoHidden.Years[1].YearsAgo);

            var reportWithHidden = scope.Db.GetOnThisDayMemories(
                includeHidden: true,
                todayLocal: new DateOnly(2027, 1, 2),
                localTimeZone: TimeZoneInfo.Utc);

            Assert.Equal(2, reportWithHidden.Years[0].Games.Count);
            Assert.Contains(reportWithHidden.Years[0].Games, g => g.GameId == hiddenGame);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void TierLists_Crud_MetadataRoundTrip_Reorder_AndCascadeDelete()
    {
        using var scope = new TempDbScope();

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game Alpha",
            ExePath = @"D:\Games\Alpha\alpha.exe",
            ExeName = "alpha.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game Beta",
            ExePath = @"D:\Games\Beta\beta.exe",
            ExeName = "beta.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

        var list = scope.Db.CreateTierList("All-Time RPGs");
        Assert.Equal("All-Time RPGs", list.Name);
        Assert.Equal(5, list.Tiers.Count);
        Assert.Equal("S", list.Tiers[0].Key);

        Assert.True(scope.Db.RenameTierList(list.Id, "Top RPGs"));
        Assert.Equal("Top RPGs", scope.Db.GetAllTierLists().Single().Name);

        var customTiers = list.Tiers
            .Select(t => t.Key == "S" ? t with { Label = "GOAT" } : t)
            .ToList();
        Assert.True(scope.Db.UpdateTierListMetadata(list.Id, customTiers));

        var detailAfterMeta = scope.Db.GetTierListDetail(list.Id)!;
        Assert.Equal("GOAT", detailAfterMeta.List.Tiers.Single(t => t.Key == "S").Label);
        Assert.Equal("S", detailAfterMeta.List.Tiers.Single(t => t.Key == "S").Key);

        // Assign & reorder
        scope.Db.SaveTierListEntries(list.Id, [(g1, "S", 0), (g2, "S", 1)]);
        var detail1 = scope.Db.GetTierListDetail(list.Id)!;
        Assert.Equal(2, detail1.Entries.Count);
        Assert.Equal(g1, detail1.Entries[0].GameId);
        Assert.Equal(g2, detail1.Entries[1].GameId);

        // Swap order & move g1 to A
        scope.Db.SaveTierListEntries(list.Id, [(g2, "S", 0), (g1, "A", 0)]);
        var detail2 = scope.Db.GetTierListDetail(list.Id)!;
        Assert.Equal("A", detail2.Entries.Single(e => e.GameId == g1).TierKey);
        Assert.Equal("S", detail2.Entries.Single(e => e.GameId == g2).TierKey);

        // Deleting a game cascades out of TierListEntries
        scope.Db.DeleteGame(g1);
        var detailAfterGameDelete = scope.Db.GetTierListDetail(list.Id)!;
        Assert.Single(detailAfterGameDelete.Entries);
        Assert.Equal(g2, detailAfterGameDelete.Entries[0].GameId);

        // Deleting the tier list cascades all entries
        Assert.True(scope.Db.DeleteTierList(list.Id));
        Assert.Empty(scope.Db.GetAllTierLists());
        Assert.Null(scope.Db.GetTierListDetail(list.Id));

        using var conn = scope.Db.OpenConnection();
        using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM TierListEntries;";
        Assert.Equal(0L, Convert.ToInt64(countCmd.ExecuteScalar()));
    }

    [Fact]
    public void ScreenshotFolderRemoval_CaseInsensitive_AndImmediateCachePrune()
    {
        using var scope = new TempDbScope();
        var rootA = Path.Combine(Path.GetTempPath(), $"tactus-pruneA-{Guid.NewGuid():N}");
        var rootB = Path.Combine(Path.GetTempPath(), $"tactus-pruneB-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootA);
        Directory.CreateDirectory(rootB);

        try
        {
            CreateTempImageFile(Path.Combine(rootA, "a1.png"), MinimalPngBytes, new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc));
            CreateTempImageFile(Path.Combine(rootA, "a2.png"), MinimalPngBytes, new DateTime(2026, 7, 1, 11, 0, 0, DateTimeKind.Utc));
            CreateTempImageFile(Path.Combine(rootB, "b1.png"), MinimalPngBytes, new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc));

            scope.Db.AddScreenshotFolder(rootA);
            scope.Db.AddScreenshotFolder(rootB);

            var matcher = new ScreenshotMatcherService(scope.Db, TimeZoneInfo.Utc);
            var scan = matcher.ScanAndSync();
            Assert.Equal(3, scan.TotalIndexed);

            // Remove rootA using different casing and trailing separator
            var weirdCasePath = rootA.ToUpperInvariant() + Path.DirectorySeparatorChar;
            Assert.True(scope.Db.RemoveScreenshotFolder(weirdCasePath));
            var pruned = scope.Db.PruneScreenshotsForRootFolder(weirdCasePath);

            Assert.Equal(2, pruned);
            Assert.Single(scope.Db.GetScreenshotFolders());
            Assert.Equal(1, scope.Db.GetScreenshotCacheStats().TotalIndexed);
        }
        finally
        {
            if (Directory.Exists(rootA)) Directory.Delete(rootA, recursive: true);
            if (Directory.Exists(rootB)) Directory.Delete(rootB, recursive: true);
        }
    }

    [Fact]
    public void ScreenshotScanner_Cancellation_AbortsCleanlyWithoutCorruptingCache()
    {
        using var scope = new TempDbScope();
        var root = Path.Combine(Path.GetTempPath(), $"tactus-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            // Pre-seed 1 cached file first
            CreateTempImageFile(Path.Combine(root, "seed.png"), MinimalPngBytes, new DateTime(2026, 7, 2, 10, 0, 0, DateTimeKind.Utc));
            scope.Db.AddScreenshotFolder(root);
            var matcher = new ScreenshotMatcherService(scope.Db, TimeZoneInfo.Utc);
            Assert.Equal(1, matcher.ScanAndSync().TotalIndexed);

            // Add 60 more files and cancel on first progress report
            for (int i = 0; i < 60; i++)
            {
                CreateTempImageFile(
                    Path.Combine(root, $"extra_{i:D3}.png"),
                    MinimalPngBytes,
                    new DateTime(2026, 7, 2, 11, 0, i, DateTimeKind.Utc));
            }

            using var cts = new CancellationTokenSource();
            var progress = new SyncProgress<ScreenshotScanProgress>(_ => cts.Cancel());

            Assert.ThrowsAny<OperationCanceledException>(() =>
                matcher.ScanAndSync(cts.Token, progress: progress));

            // Cache remains intact at prior committed state (1 row, not partially written)
            Assert.Equal(1, scope.Db.GetScreenshotCacheStats().TotalIndexed);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ScreenshotScanner_FastPath_SkipsUnnecessaryExifReads_WhilePreservingAccurateMatching()
    {
        using var scope = new TempDbScope();
        var root = Path.Combine(Path.GetTempPath(), $"tactus-fast-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var exifBytes = BuildMinimalJpegWithExifDateTimeOriginal("2026:08:10 14:30:00");
            // Far away photo (30 days before session)
            CreateTempImageFile(Path.Combine(root, "old_vacation.jpg"), exifBytes, new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc));
            // PNG near session (should never trigger EXIF file open)
            CreateTempImageFile(Path.Combine(root, "near_shot.png"), MinimalPngBytes, new DateTime(2026, 8, 10, 14, 20, 0, DateTimeKind.Utc));

            scope.Db.AddScreenshotFolder(root);
            var matcher = new ScreenshotMatcherService(scope.Db, TimeZoneInfo.Utc);

            // 1) Zero sessions in DB -> 0 EXIF reads attempted
            var emptySessionScan = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 8, 11, 0, 0, 0, TimeSpan.Zero));
            Assert.Equal(2, emptySessionScan.TotalIndexed);
            Assert.Equal(0, emptySessionScan.ExifReadsAttempted);
            Assert.Equal(0, emptySessionScan.MatchedCount);

            // 2) Add a session on 2026-08-10 14:00Z - 15:00Z + a nearby JPEG whose mtime is +10h (within ±48h)
            var gameId = scope.Db.InsertGame(new Game
            {
                DisplayName = "Chrono Test",
                ExePath = @"D:\Games\Chrono\chrono.exe",
                ExeName = "chrono.exe",
                CreatedAtUtc = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero)
            });
            var sessionId = scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 8, 10, 14, 0, 0, TimeSpan.Zero), 3600);

            var nearJpg = CreateTempImageFile(
                Path.Combine(root, "near_exif.jpg"),
                exifBytes,
                new DateTime(2026, 8, 11, 0, 0, 0, DateTimeKind.Utc)); // +10h from session, inside ±48h

            var farJpg = CreateTempImageFile(
                Path.Combine(root, "far_other.jpg"),
                exifBytes,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)); // >48h away, skipped EXIF

            var scan2 = matcher.ScanAndSync(utcNow: new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.Zero));
            Assert.Equal(4, scan2.TotalIndexed);
            // Only near_exif.jpg is both new and within ±48h -> exactly 1 EXIF read!
            Assert.Equal(1, scan2.ExifReadsAttempted);
            // Both near_shot.png and near_exif.jpg match the session
            Assert.Equal(2, scan2.MatchedCount);

            var matched = scope.Db.GetScreenshotsForSession(sessionId);
            Assert.Contains(matched, s => s.FilePath.Equals(Path.GetFullPath(nearJpg), StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(matched, s => s.FilePath.Equals(Path.GetFullPath(farJpg), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TierListDefaults_UpgradesLegacyHexesToMatteChronographPalette()
    {
        var legacy = new List<TierDefinition>
        {
            new() { Key = "S", Label = "GOAT", ColorHex = "#D4A048" },
            new() { Key = "A", Label = "A", ColorHex = "#C46D5E" },
            new() { Key = "B", Label = "B", ColorHex = "#5B9A8B" },
            new() { Key = "C", Label = "C", ColorHex = "#6A8CAF" },
            new() { Key = "D", Label = "D", ColorHex = "#7A7A7A" }
        };

        var normalized = TierListDefaults.NormalizeTiers(legacy);
        Assert.Equal("GOAT", normalized[0].Label);
        Assert.Equal("#E0A84B", normalized[0].ColorHex);
        Assert.Equal("#CF7262", normalized[1].ColorHex);
        Assert.Equal("#5FA696", normalized[2].ColorHex);
        Assert.Equal("#6D92B8", normalized[3].ColorHex);
        Assert.Equal("#8E8E93", normalized[4].ColorHex);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}

using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V09Wave4Tests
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

    [Fact]
    public void SeasonRangeHelper_ComputesExactBoundaries_IncludingLeapYearAndDecRollover()
    {
        var winter2027 = SeasonRangeHelper.GetSeasonRange(MeteorologicalSeason.Winter, 2027);
        Assert.Equal(new DateOnly(2026, 12, 1), winter2027.StartDateLocal);
        Assert.Equal(new DateOnly(2027, 2, 28), winter2027.EndDateLocal);
        Assert.Equal("Winter 2027", winter2027.Label);
        Assert.Equal("Dec 1, 2026 – Feb 28, 2027", winter2027.DateSpanLabel);
        Assert.Equal("winter-2027", winter2027.FileSlug);

        var winter2028Leap = SeasonRangeHelper.GetSeasonRange(MeteorologicalSeason.Winter, 2028);
        Assert.Equal(new DateOnly(2027, 12, 1), winter2028Leap.StartDateLocal);
        Assert.Equal(new DateOnly(2028, 2, 29), winter2028Leap.EndDateLocal);
        Assert.Equal("Dec 1, 2027 – Feb 29, 2028", winter2028Leap.DateSpanLabel);

        var spring2027 = SeasonRangeHelper.GetSeasonRange(MeteorologicalSeason.Spring, 2027);
        Assert.Equal(new DateOnly(2027, 3, 1), spring2027.StartDateLocal);
        Assert.Equal(new DateOnly(2027, 5, 31), spring2027.EndDateLocal);
        Assert.Equal("Mar 1 – May 31, 2027", spring2027.DateSpanLabel);

        var summer2027 = SeasonRangeHelper.GetSeasonRange(MeteorologicalSeason.Summer, 2027);
        Assert.Equal(new DateOnly(2027, 6, 1), summer2027.StartDateLocal);
        Assert.Equal(new DateOnly(2027, 8, 31), summer2027.EndDateLocal);

        var fall2027 = SeasonRangeHelper.GetSeasonRange(MeteorologicalSeason.Fall, 2027);
        Assert.Equal(new DateOnly(2027, 9, 1), fall2027.StartDateLocal);
        Assert.Equal(new DateOnly(2027, 11, 30), fall2027.EndDateLocal);

        Assert.Equal((MeteorologicalSeason.Winter, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2026, 12, 1)));
        Assert.Equal((MeteorologicalSeason.Winter, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2026, 12, 31)));
        Assert.Equal((MeteorologicalSeason.Winter, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2027, 1, 2)));
        Assert.Equal((MeteorologicalSeason.Winter, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2027, 2, 28)));
        Assert.Equal((MeteorologicalSeason.Spring, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2027, 3, 1)));
        Assert.Equal((MeteorologicalSeason.Summer, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2027, 6, 15)));
        Assert.Equal((MeteorologicalSeason.Fall, 2027), SeasonRangeHelper.GetCurrentSeason(new DateOnly(2027, 11, 30)));
    }

    [Fact]
    public void SeasonalRecap_RespectsDecJanRolloverBoundaries_CompletedGames_AndHiddenPrivacy()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero);

        var visibleId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Metaphor: ReFantazio",
            ExePath = @"D:\Games\Metaphor\metaphor.exe",
            ExeName = "metaphor.exe",
            Status = GameStatus.Completed,
            PersonalRating = 10,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 10, 18, 0, 0, TimeSpan.Zero),
            CreatedAtUtc = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)
        });

        var hiddenId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Secret Game",
            ExePath = @"D:\Games\Secret\secret.exe",
            ExeName = "secret.exe",
            IsHidden = true,
            CreatedAtUtc = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)
        });

        // Outside before Winter 2027 (Nov 30, 2026)
        scope.Db.AddManualSession(visibleId, new DateTimeOffset(2026, 11, 30, 22, 0, 0, TimeSpan.Zero), 1800, utcNow: nowUtc);
        // Inside Winter 2027 — Dec 2026
        scope.Db.AddManualSession(visibleId, new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero), 3600, utcNow: nowUtc);
        // Inside Winter 2027 — Jan 2027
        scope.Db.AddManualSession(visibleId, new DateTimeOffset(2027, 1, 2, 14, 0, 0, TimeSpan.Zero), 5400, utcNow: nowUtc);
        // Inside Winter 2027 — Hidden game
        scope.Db.AddManualSession(hiddenId, new DateTimeOffset(2027, 2, 14, 21, 0, 0, TimeSpan.Zero), 7200, utcNow: nowUtc);
        // Outside after Winter 2027 (Mar 1, 2027)
        scope.Db.AddManualSession(visibleId, new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.Zero), 2400, utcNow: nowUtc);

        var winterRange = SeasonRangeHelper.GetSeasonRange(MeteorologicalSeason.Winter, 2027);
        var recapVisible = scope.Db.GetPeriodRecap(winterRange.StartDateLocal, winterRange.EndDateLocal, includeHidden: false, localTimeZone: utc, utcNow: nowUtc);

        Assert.Equal(9000, recapVisible.TotalSeconds);
        Assert.Equal(2, recapVisible.SessionCount);
        Assert.Equal(2, recapVisible.ActiveDays);
        Assert.Single(recapVisible.TopGames);
        Assert.Equal("Metaphor: ReFantazio", recapVisible.TopGames[0].DisplayName);
        Assert.Single(recapVisible.CompletedGames);
        Assert.Equal(10, recapVisible.CompletedGames[0].PersonalRating);
        Assert.Equal(9000, recapVisible.CompletedGames[0].YearPlaytimeSeconds);

        var recapWithHidden = scope.Db.GetPeriodRecap(winterRange.StartDateLocal, winterRange.EndDateLocal, includeHidden: true, localTimeZone: utc, utcNow: nowUtc);
        Assert.Equal(16200, recapWithHidden.TotalSeconds);
        Assert.Equal(3, recapWithHidden.SessionCount);
        Assert.Equal(2, recapWithHidden.TopGames.Count);
    }

    [Fact]
    public void ReplayDeck_SkipsEmptySlides_AndAssemblesAccurateSeasonalAndAnnualData()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero);

        // 1. Empty deck returns no slides
        var emptyDeck = scope.Db.GetAnnualReplayDeck(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        Assert.False(emptyDeck.HasData);
        Assert.Empty(emptyDeck.ActiveSlides);

        // 2. Seed two games with sessions across Dec 2026 & Jan 2027, plus completion
        var gameA = scope.Db.InsertGame(new Game
        {
            DisplayName = "Stellar Blade",
            Developer = "SHIFT UP",
            ExePath = @"D:\Games\SB\SB.exe",
            ExeName = "SB.exe",
            Status = GameStatus.Completed,
            PersonalRating = 9,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 2, 20, 0, 0, TimeSpan.Zero),
            CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var gameB = scope.Db.InsertGame(new Game
        {
            DisplayName = "Wuthering Waves",
            Developer = "KURO GAMES",
            ExePath = @"D:\Games\WuWa\WuWa.exe",
            ExeName = "WuWa.exe",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)
        });

        // Consecutive 3-day streak in Winter 2027 (Dec 30, Dec 31, Jan 1)
        scope.Db.AddManualSession(gameA, new DateTimeOffset(2026, 12, 30, 20, 0, 0, TimeSpan.Zero), 3600, utcNow: nowUtc); // Evening
        scope.Db.AddManualSession(gameA, new DateTimeOffset(2026, 12, 31, 21, 0, 0, TimeSpan.Zero), 7200, utcNow: nowUtc); // Evening (longest)
        scope.Db.AddManualSession(gameB, new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero), 1800, utcNow: nowUtc);  // Afternoon

        // Without screenshots -> Memories slide must be auto-skipped
        var deckNoShots = scope.Db.GetSeasonalReplayDeck(MeteorologicalSeason.Winter, 2027, includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        Assert.True(deckNoShots.HasData);
        Assert.Equal("SEASONAL REPLAY • WINTER 2027", deckNoShots.Kicker);
        Assert.Equal("Winter 2027", deckNoShots.PeriodTitle);
        Assert.Equal(12600, deckNoShots.TotalSeconds);
        Assert.Equal(3, deckNoShots.TotalSessions);
        Assert.Equal(3, deckNoShots.ActiveDays);
        Assert.Equal(3, deckNoShots.LongestStreakDays);
        Assert.Equal(2, deckNoShots.PlayedGamesCount);
        Assert.Equal(new DateOnly(2026, 12, 31), deckNoShots.MostActiveDayDateLocal);
        Assert.Equal(7200, deckNoShots.MostActiveDaySeconds);
        Assert.Equal("Evening", deckNoShots.TimeOfDay.PeakBucketLabel);
        Assert.NotNull(deckNoShots.LongestSession);
        Assert.Equal("Stellar Blade", deckNoShots.LongestSession!.GameDisplayName);
        Assert.Equal(7200, deckNoShots.LongestSession.DurationSeconds);
        Assert.Single(deckNoShots.CompletedGames);
        Assert.Equal(2, deckNoShots.TopGames.Count);
        Assert.Equal("Stellar Blade", deckNoShots.TopGames[0].DisplayName);
        Assert.Equal(
            [
                ReplayDeckSlideKind.Cover,
                ReplayDeckSlideKind.Headliner,
                ReplayDeckSlideKind.Rhythm,
                ReplayDeckSlideKind.Highlights,
                ReplayDeckSlideKind.Summary
            ],
            deckNoShots.ActiveSlides);

        // 3. Index matched screenshots for both games and verify Memories slide activates & diversifies
        var tempDir = Path.Combine(Path.GetTempPath(), $"tactus-replay-shots-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            void WriteShot(string name, DateTime utcTime)
            {
                var p = Path.Combine(tempDir, name);
                File.WriteAllBytes(p, MinimalPngBytes);
                File.SetCreationTimeUtc(p, utcTime);
                File.SetLastWriteTimeUtc(p, utcTime);
            }

            WriteShot("sb_1.png", new DateTime(2026, 12, 30, 20, 15, 0, DateTimeKind.Utc));
            WriteShot("sb_2.png", new DateTime(2026, 12, 31, 21, 10, 0, DateTimeKind.Utc));
            WriteShot("sb_3.png", new DateTime(2026, 12, 31, 21, 45, 0, DateTimeKind.Utc));
            WriteShot("wuwa_1.png", new DateTime(2027, 1, 1, 14, 10, 0, DateTimeKind.Utc));
            WriteShot("wuwa_2.png", new DateTime(2027, 1, 1, 14, 20, 0, DateTimeKind.Utc));

            scope.Db.AddScreenshotFolder(tempDir);
            var matcher = new ScreenshotMatcherService(scope.Db, utc);
            var scan = matcher.ScanAndSync(utcNow: nowUtc);
            Assert.Equal(5, scan.MatchedCount);

            var deckWithShots = scope.Db.GetSeasonalReplayDeck(MeteorologicalSeason.Winter, 2027, includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
            Assert.Contains(ReplayDeckSlideKind.Memories, deckWithShots.ActiveSlides);
            Assert.Equal(4, deckWithShots.CapturedMoments.Count);
            // Diversified across both games
            Assert.Contains(deckWithShots.CapturedMoments, static m => m.GameDisplayName == "Stellar Blade");
            Assert.Contains(deckWithShots.CapturedMoments, static m => m.GameDisplayName == "Wuthering Waves");
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void ReplayDeck_CompletedOnlyPeriod_SkipsHeadlinerRhythmAndMemories()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2027, 5, 1, 12, 0, 0, TimeSpan.Zero);

        scope.Db.InsertGame(new Game
        {
            DisplayName = "Finished Classic",
            ExePath = @"D:\Games\Classic\classic.exe",
            ExeName = "classic.exe",
            Status = GameStatus.Completed,
            PersonalRating = 8,
            CompletedAtUtc = new DateTimeOffset(2027, 4, 10, 12, 0, 0, TimeSpan.Zero),
            CreatedAtUtc = new DateTimeOffset(2027, 4, 1, 0, 0, 0, TimeSpan.Zero)
        });

        var deck = scope.Db.GetSeasonalReplayDeck(MeteorologicalSeason.Spring, 2027, includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        Assert.True(deck.HasData);
        Assert.Equal(
            [
                ReplayDeckSlideKind.Cover,
                ReplayDeckSlideKind.Highlights,
                ReplayDeckSlideKind.Summary
            ],
            deck.ActiveSlides);
    }
}

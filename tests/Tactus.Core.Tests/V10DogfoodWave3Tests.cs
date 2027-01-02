using Microsoft.Data.Sqlite;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10DogfoodWave3Tests
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;

    [Fact]
    public void DayChronicle_OrdersPlaytimeFirst_KeepsSameGameContiguous_AndMatchesCalendarTopGame()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2027, 1, 2, 23, 0, 0, TimeSpan.Zero);

        var gameA = scope.Db.InsertGame(new Game
        {
            DisplayName = "Stellar Blade",
            ExePath = @"C:\Games\SB\sb.exe",
            ExeName = "sb.exe",
            IconCachePath = "sb.png"
        });
        var gameB = scope.Db.InsertGame(new Game
        {
            DisplayName = "Metaphor: ReFantazio",
            ExePath = @"C:\Games\Metaphor\metaphor.exe",
            ExeName = "metaphor.exe",
            IconCachePath = "metaphor.png"
        });
        var gameC = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades II",
            ExePath = @"C:\Games\Hades2\hades2.exe",
            ExeName = "hades2.exe"
        });

        // Interleaved chronologically:
        // 09:00 Hades II (10m)
        // 10:00 Stellar Blade (40m)
        // 12:00 Metaphor (55m)
        // 15:00 Stellar Blade (35m)  -> Stellar Blade total = 75m (top game!)
        // 18:00 Hades II (15m)       -> Hades II total = 25m
        scope.Db.AddManualSession(gameC, new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero), 600, utcNow: nowUtc);
        scope.Db.AddManualSession(gameA, new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), 2400, utcNow: nowUtc);
        scope.Db.AddManualSession(gameB, new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero), 3300, utcNow: nowUtc);
        scope.Db.AddManualSession(gameA, new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.Zero), 2100, utcNow: nowUtc);
        scope.Db.AddManualSession(gameC, new DateTimeOffset(2027, 1, 1, 18, 0, 0, TimeSpan.Zero), 900, utcNow: nowUtc);

        var calendar = scope.Db.GetMonthlyCalendar(2027, 1, includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz);
        var jan1 = Assert.Single(calendar.Days, static d => d.Date == new DateOnly(2027, 1, 1));
        var ordered = CalendarChronicleHelper.OrderDaySessionsPlaytimeFirst(jan1.Sessions);

        // Tile's top game MUST appear first in DAY CHRONICLE
        Assert.Equal(gameA, jan1.TopGameId);
        Assert.Equal(5, ordered.Count);
        Assert.Equal(
            [gameA, gameA, gameB, gameC, gameC],
            ordered.Select(static s => s.GameId).ToArray());

        // Within each game's contiguous block, sessions are ordered chronologically
        Assert.True(ordered[0].StartedAtLocal < ordered[1].StartedAtLocal);
        Assert.True(ordered[3].StartedAtLocal < ordered[4].StartedAtLocal);

        // IconCachePath flows through to DAY CHRONICLE entries
        Assert.Equal("sb.png", ordered[0].IconCachePath);
        Assert.Equal("metaphor.png", ordered[2].IconCachePath);
        Assert.Null(ordered[3].IconCachePath);

        // Deterministic representative screenshot index selection
        Assert.Equal(-1, CalendarChronicleHelper.SelectRepresentativeScreenshotIndex([]));
        var oneShot = new List<CachedScreenshot>
        {
            new() { Id = 1, FilePath = @"C:\Shots\1.png", RootFolder = @"C:\Shots", CapturedUtc = nowUtc }
        };
        Assert.Equal(0, CalendarChronicleHelper.SelectRepresentativeScreenshotIndex(oneShot));
        var threeShots = new List<CachedScreenshot>
        {
            new() { Id = 1, FilePath = @"C:\Shots\1.png", RootFolder = @"C:\Shots", CapturedUtc = nowUtc.AddMinutes(-20) },
            new() { Id = 2, FilePath = @"C:\Shots\2.png", RootFolder = @"C:\Shots", CapturedUtc = nowUtc.AddMinutes(-10) },
            new() { Id = 3, FilePath = @"C:\Shots\3.png", RootFolder = @"C:\Shots", CapturedUtc = nowUtc }
        };
        Assert.Equal(1, CalendarChronicleHelper.SelectRepresentativeScreenshotIndex(threeShots));
    }

    [Fact]
    public void RatingTiersBuilder_FiveBandPalette_PinnacleFlag_AndShelfTelemetry()
    {
        var summaries = new List<GameSummary>
        {
            new() { Game = new Game { Id = 1, DisplayName = "Elden Ring", ExeName = "er.exe", PersonalRating = 10.0, Status = GameStatus.Completed }, RecordedSeconds = 72000 },
            new() { Game = new Game { Id = 2, DisplayName = "Wuthering Waves", ExeName = "ww.exe", PersonalRating = 10.0, Status = GameStatus.Endless }, RecordedSeconds = 18000 },
            new() { Game = new Game { Id = 3, DisplayName = "Stellar Blade", ExeName = "sb.exe", PersonalRating = 9.5, Status = GameStatus.Completed }, RecordedSeconds = 5000 },
            new() { Game = new Game { Id = 4, DisplayName = "Metaphor", ExeName = "m.exe", PersonalRating = 8.0, Status = GameStatus.Playing }, RecordedSeconds = 3000 },
            new() { Game = new Game { Id = 5, DisplayName = "Hades II", ExeName = "h2.exe", PersonalRating = 7.0, Status = GameStatus.OnHold }, RecordedSeconds = 1500 },
            new() { Game = new Game { Id = 6, DisplayName = "Filler", ExeName = "f.exe", PersonalRating = 6.5, Status = GameStatus.None }, RecordedSeconds = 500 },
            new() { Game = new Game { Id = 7, DisplayName = "Hidden 9", ExeName = "h9.exe", PersonalRating = 9.0, IsHidden = true }, RecordedSeconds = 100000 }
        };

        var shelves = RatingTiersBuilder.BuildShelves(summaries, includeHidden: false);
        Assert.Equal(["10", "9.5", "8", "7", "6.5"], shelves.Select(static s => s.BadgeLabel).ToArray());

        // 5-band palette
        Assert.Equal("#F5C451", shelves[0].AccentHex);
        Assert.True(shelves[0].IsPinnacleTier);
        Assert.Equal("#D4844A", shelves[1].AccentHex);
        Assert.False(shelves[1].IsPinnacleTier);
        Assert.Equal("#4FA389", shelves[2].AccentHex);
        Assert.Equal("#6488B2", shelves[3].AccentHex);
        Assert.Equal("#6E717C", shelves[4].AccentHex);

        // Total visible library = 100,000s (hidden 100,000s excluded!)
        Assert.Equal(90000, shelves[0].TotalPlaytimeSeconds);
        Assert.Equal(90.0, shelves[0].SharePercent, precision: 3);
        Assert.Equal("90.0%", RatingTiersBuilder.FormatSharePercent(shelves[0].SharePercent));

        Assert.Equal(5000, shelves[1].TotalPlaytimeSeconds);
        Assert.Equal(5.0, shelves[1].SharePercent, precision: 3);

        Assert.Equal("0%", RatingTiersBuilder.FormatSharePercent(0.0));
        Assert.Equal("<0.1%", RatingTiersBuilder.FormatSharePercent(0.04));

        // Including hidden recalculates share denominators cleanly
        var withHidden = RatingTiersBuilder.BuildShelves(summaries, includeHidden: true);
        var tier10All = Assert.Single(withHidden, static s => s.IsPinnacleTier);
        Assert.Equal(45.0, tier10All.SharePercent, precision: 3);
        var tier9All = Assert.Single(withHidden, static s => s.BadgeLabel == "9");
        Assert.Equal("#D4844A", tier9All.AccentHex);
        Assert.Equal(50.0, tier9All.SharePercent, precision: 3);
    }

    [Fact]
    public void RatingScrubber_RatioSnapping_AndWheelDeltaClamping()
    {
        // Pointer ratio -> 0.5..10.0 half-step snapping
        Assert.Equal(0.5, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(-0.5));
        Assert.Equal(0.5, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(0.0));
        Assert.Equal(0.5, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(0.05));
        Assert.Equal(1.0, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(0.10));
        Assert.Equal(5.0, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(0.50));
        Assert.Equal(8.5, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(0.85));
        Assert.Equal(9.5, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(0.95));
        Assert.Equal(10.0, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(1.0));
        Assert.Equal(10.0, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(1.4));
        Assert.Equal(0.5, DossierDisplayHelpers.ResolveScrubberScoreFromRatio(double.NaN));

        // Score -> ratio
        Assert.Equal(0.0, DossierDisplayHelpers.ScoreToScrubberRatio(null), precision: 5);
        Assert.Equal(0.85, DossierDisplayHelpers.ScoreToScrubberRatio(8.5), precision: 5);
        Assert.Equal(1.0, DossierDisplayHelpers.ScoreToScrubberRatio(10.0), precision: 5);

        // Wheel delta stepping + clamping
        Assert.Equal(0.5, DossierDisplayHelpers.StepRatingByHalf(null, +1));
        Assert.Null(DossierDisplayHelpers.StepRatingByHalf(null, -1));
        Assert.Equal(9.0, DossierDisplayHelpers.StepRatingByHalf(8.5, +1));
        Assert.Equal(8.0, DossierDisplayHelpers.StepRatingByHalf(8.5, -1));
        Assert.Equal(10.0, DossierDisplayHelpers.StepRatingByHalf(10.0, +1));
        Assert.Equal(0.5, DossierDisplayHelpers.StepRatingByHalf(0.5, -1));
        Assert.Equal(7.5, DossierDisplayHelpers.StepRatingByHalf(7.5, 0));
    }

    [Fact]
    public void FirstPlayedDate_LeapYearClamping_LocalConversion_AndResetToAuto_SchemaV9Unchanged()
    {
        // Leap-year clamping
        Assert.Equal(new DateOnly(2024, 2, 29), DossierDisplayHelpers.ClampCompletionDate(2024, 2, 31));
        Assert.Equal(new DateOnly(2025, 2, 28), DossierDisplayHelpers.ClampCompletionDate(2025, 2, 29));
        Assert.Equal(new DateOnly(2026, 4, 30), DossierDisplayHelpers.ClampCompletionDate(2026, 4, 31));

        // Local date -> UTC noon -> local date round-trip across +/- timezones
        var plus7 = TimeZoneInfo.CreateCustomTimeZone("UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
        var minus8 = TimeZoneInfo.CreateCustomTimeZone("UTC-8", TimeSpan.FromHours(-8), "UTC-8", "UTC-8");
        var targetDate = new DateOnly(2024, 2, 29);

        var utcFromPlus7 = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(targetDate, plus7);
        Assert.Equal("2024-02-29", DossierDisplayHelpers.FormatCompletedDateIso(utcFromPlus7, plus7));

        var utcFromMinus8 = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(targetDate, minus8);
        Assert.Equal("2024-02-29", DossierDisplayHelpers.FormatCompletedDateIso(utcFromMinus8, minus8));

        // DB persistence of override and reset back to auto
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Chrono Trigger",
            ExePath = @"C:\Games\CT\ct.exe",
            ExeName = "ct.exe"
        });
        var firstSessionUtc = new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(gameId, firstSessionUtc, 1800, utcNow: firstSessionUtc.AddHours(2));

        // Set custom override
        scope.Db.SetGameFirstPlayedOverride(gameId, utcFromPlus7);
        var statsOverridden = scope.Db.GetGameDetailStats(gameId, firstSessionUtc.AddHours(2));
        Assert.True(statsOverridden.IsFirstPlayedOverridden);
        Assert.Equal(utcFromPlus7, statsOverridden.FirstPlayedUtc);
        Assert.Equal(firstSessionUtc, statsOverridden.EarliestSessionUtc);

        // Reset override -> falls back to auto earliest session
        scope.Db.SetGameFirstPlayedOverride(gameId, null);
        var statsReset = scope.Db.GetGameDetailStats(gameId, firstSessionUtc.AddHours(2));
        Assert.False(statsReset.IsFirstPlayedOverridden);
        Assert.Equal(firstSessionUtc, statsReset.FirstPlayedUtc);

        // Schema stays strictly frozen at v9
        using var conn = new SqliteConnection($"Data Source={scope.Db.DatabasePath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(9L, Convert.ToInt64(cmd.ExecuteScalar()));
    }
}

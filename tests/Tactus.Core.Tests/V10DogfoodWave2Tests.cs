using Microsoft.Data.Sqlite;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10DogfoodWave2Tests
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;

    [Fact]
    public void HalfStepRatings_NormalizeFormatAndPersistWithoutSchemaMigration()
    {
        // Snapping & clamping to 0.5 increments in [0.5, 10.0]
        Assert.Null(DossierDisplayHelpers.NormalizeRating(null));
        Assert.Null(DossierDisplayHelpers.NormalizeRating(double.NaN));
        Assert.Equal(0.5, DossierDisplayHelpers.NormalizeRating(0.1));
        Assert.Equal(0.5, DossierDisplayHelpers.NormalizeRating(0.5));
        Assert.Equal(8.5, DossierDisplayHelpers.NormalizeRating(8.4));
        Assert.Equal(9.5, DossierDisplayHelpers.NormalizeRating(9.5));
        Assert.Equal(10.0, DossierDisplayHelpers.NormalizeRating(12.3));

        // Tick half-step helper
        Assert.Equal(9.5, DossierDisplayHelpers.ResolveTickHalfStepScore(10, isLeftHalf: true));
        Assert.Equal(10.0, DossierDisplayHelpers.ResolveTickHalfStepScore(10, isLeftHalf: false));
        Assert.Equal(0.5, DossierDisplayHelpers.ResolveTickHalfStepScore(1, isLeftHalf: true));
        Assert.Equal(1.0, DossierDisplayHelpers.ResolveTickHalfStepScore(1, isLeftHalf: false));

        // Clean formatting: whole numbers omit .0, half-steps keep .5
        Assert.Equal("10", DossierDisplayHelpers.FormatRating(10.0));
        Assert.Equal("9", DossierDisplayHelpers.FormatRating(9.0));
        Assert.Equal("9.5", DossierDisplayHelpers.FormatRating(9.5));
        Assert.Equal("0.5", DossierDisplayHelpers.FormatRating(0.5));
        Assert.Equal("9.5/10", DossierDisplayHelpers.FormatRatingOutOfTen(9.5));
        Assert.Equal("10/10", DossierDisplayHelpers.FormatRatingOutOfTen(10.0));
        Assert.Equal("—", DossierDisplayHelpers.FormatRatingScore(null));

        // Toggle active .5 clears to null
        Assert.Null(DossierDisplayHelpers.ToggleRating(9.5, 9.5));
        Assert.Equal(9.5, DossierDisplayHelpers.ToggleRating(10.0, 9.5));

        // SQLite round-trip persistence on frozen schema v9
        using var scope = new TempDbScope();
        var gHalf = scope.Db.InsertGame(new Game
        {
            DisplayName = "Stellar Blade",
            ExePath = @"C:\Games\SB\sb.exe",
            ExeName = "sb.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero),
            PersonalRating = 9.5
        });
        var gWhole = scope.Db.InsertGame(new Game
        {
            DisplayName = "Metaphor",
            ExePath = @"C:\Games\Metaphor\metaphor.exe",
            ExeName = "metaphor.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero),
            PersonalRating = 10.0
        });

        Assert.Equal(9.5, scope.Db.GetGameById(gHalf)!.PersonalRating);
        Assert.Equal(10.0, scope.Db.GetGameById(gWhole)!.PersonalRating);

        // Analytics queries read half-step REAL ratings cleanly alongside INTEGER/whole ratings
        var hof = scope.Db.GetHallOfFame(includeHidden: false, utcNow: new DateTimeOffset(2027, 1, 2, 15, 0, 0, TimeSpan.Zero));
        Assert.Equal(2, hof.TopRatedClassics.Count);
        Assert.Equal(10.0, hof.TopRatedClassics[0].PersonalRating);
        Assert.Equal(9.5, hof.TopRatedClassics[1].PersonalRating);

        var annual = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: new DateTimeOffset(2027, 1, 2, 15, 0, 0, TimeSpan.Zero), localTimeZone: UtcTz);
        Assert.Contains(annual.CompletedGames, c => c.GameId == gHalf && c.PersonalRating == 9.5);

        using var conn = new SqliteConnection($"Data Source={scope.Db.DatabasePath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(9L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void RatingTiersBuilder_GroupsDescendingWithNoEmptyShelves_UnratedBottom_AndRespectsIncludeHidden()
    {
        var summaries = new List<GameSummary>
        {
            new()
            {
                Game = new Game { Id = 1, DisplayName = "Elden Ring", ExeName = "er.exe", PersonalRating = 10.0, Status = GameStatus.Completed },
                RecordedSeconds = 50000
            },
            new()
            {
                Game = new Game { Id = 2, DisplayName = "Stellar Blade", ExeName = "sb.exe", PersonalRating = 9.5, Status = GameStatus.Completed },
                RecordedSeconds = 12000
            },
            new()
            {
                Game = new Game { Id = 3, DisplayName = "Hidden Gem", ExeName = "hg.exe", PersonalRating = 8.5, IsHidden = true, Status = GameStatus.Playing },
                RecordedSeconds = 3600
            },
            new()
            {
                Game = new Game { Id = 4, DisplayName = "Hades II", ExeName = "h2.exe", PersonalRating = 7.5, Status = GameStatus.Playing },
                RecordedSeconds = 9000
            },
            new()
            {
                Game = new Game { Id = 5, DisplayName = "Backlog Title", ExeName = "bl.exe", PersonalRating = null, Status = GameStatus.None },
                RecordedSeconds = 0
            }
        };

        // Excluding hidden: shelves strictly 10, 9.5, 7.5, Unrated (zero empty shelves!)
        var visibleShelves = RatingTiersBuilder.BuildShelves(summaries, includeHidden: false);
        Assert.Equal(["10", "9.5", "7.5", "Unrated"], visibleShelves.Select(static s => s.BadgeLabel).ToArray());
        Assert.All(visibleShelves, static s => Assert.NotEmpty(s.Games));
        Assert.Equal(RatingTiersBuilder.PinnacleGoldHex, visibleShelves[0].AccentHex);
        Assert.Equal(RatingTiersBuilder.BurnishedCopperHex, visibleShelves[1].AccentHex);
        Assert.Equal(RatingTiersBuilder.SteelSlateBlueHex, visibleShelves[2].AccentHex);
        Assert.True(visibleShelves[3].IsUnrated);
        Assert.Equal(RatingTiersBuilder.MatteZincHex, visibleShelves[3].AccentHex);

        // Including hidden: 8.5 shelf appears in exact descending position with muted sage teal accent
        var allShelves = RatingTiersBuilder.BuildShelves(summaries, includeHidden: true);
        Assert.Equal(["10", "9.5", "8.5", "7.5", "Unrated"], allShelves.Select(static s => s.BadgeLabel).ToArray());
        Assert.Equal(RatingTiersBuilder.MutedSageTealHex, allShelves[2].AccentHex);
        Assert.True(allShelves[2].Games[0].IsHidden);

        // When all games are rated, no Unrated shelf is emitted
        var ratedOnly = RatingTiersBuilder.BuildShelves(summaries.Where(static s => s.Game.PersonalRating.HasValue), includeHidden: false);
        Assert.DoesNotContain(ratedOnly, static s => s.IsUnrated);
    }

    [Fact]
    public void AnnualRecap_TraitCards_FinisherUnroundedPeakAndActiveDayGuards()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2027, 1, 2, 22, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Stellar Blade",
            ExePath = @"C:\Games\SB\sb.exe",
            ExeName = "sb.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.Zero),
            PersonalRating = 9.5
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Metaphor",
            ExePath = @"C:\Games\Metaphor\metaphor.exe",
            ExeName = "metaphor.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero),
            PersonalRating = 10.0
        });

        // 2 active days (< 5): Afternoon (6780s = 50.4%) slightly ahead of Evening (6660s = 49.6%) on Sat+Sun
        // Sat Jan 2 & Fri Jan 1
        scope.Db.AddManualSession(g1, new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero), 6780, utcNow: nowUtc);
        scope.Db.AddManualSession(g2, new DateTimeOffset(2027, 1, 2, 19, 0, 0, TimeSpan.Zero), 6660, utcNow: nowUtc);

        var sparseRecap = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: UtcTz);
        var sparseIds = sparseRecap.Archetypes.Select(static a => a.Id).ToHashSet();

        // Unrounded peak bucket -> Afternoon Regular
        Assert.Contains("afternoon-regular", sparseIds);
        Assert.DoesNotContain("evening-specialist", sparseIds);

        // Finisher triggers at >= 2 completions with accurate proof text
        var finisher = Assert.Single(sparseRecap.Archetypes, static a => a.Id == "finisher");
        Assert.Equal("Finisher", finisher.Title);
        Assert.Contains("2 titles completed in 2027", finisher.Reason);

        // < 5 active days guard: Opening Chapter present; Steady Grinder & Weekend Warrior blocked
        Assert.Contains("opening-chapter", sparseIds);
        Assert.DoesNotContain("steady-grinder", sparseIds);
        Assert.DoesNotContain("weekend-warrior", sparseIds);
        Assert.True(sparseRecap.Archetypes.Count <= 4);

        // Add 3 more active days (>= 5 total) with morning sessions to unlock Steady Grinder
        var matureNowUtc = new DateTimeOffset(2027, 1, 6, 12, 0, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2027, 1, 3, 8, 0, 0, TimeSpan.Zero), 3600, utcNow: matureNowUtc);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.Zero), 3600, utcNow: matureNowUtc);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero), 3600, utcNow: matureNowUtc);

        var matureRecap = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: matureNowUtc, localTimeZone: UtcTz);
        var matureIds = matureRecap.Archetypes.Select(static a => a.Id).ToHashSet();
        Assert.Contains("dawn-chaser", matureIds);
        Assert.Contains("finisher", matureIds);
        Assert.Contains("focused-tactician", matureIds);
        Assert.Contains("steady-grinder", matureIds);
        Assert.DoesNotContain("opening-chapter", matureIds);
        Assert.True(matureRecap.Archetypes.Count <= 4);
    }

    [Fact]
    public void ActivityHeatmap_ClickNavigationTargetAndTopGameSummary_AndHofStreakStats()
    {
        using var scope = new TempDbScope();
        var today = new DateOnly(2027, 1, 2);

        // Click target resolution: active past/today -> date; inactive or future -> null
        Assert.Equal(
            new DateOnly(2026, 12, 31),
            DossierDisplayHelpers.ResolveHeatmapClickDate(
                new DailyActivityPoint { Date = new DateOnly(2026, 12, 31), TotalSeconds = 3600, SessionCount = 2, TopGameName = "Stellar Blade" },
                today));
        Assert.Null(
            DossierDisplayHelpers.ResolveHeatmapClickDate(
                new DailyActivityPoint { Date = new DateOnly(2026, 12, 30), TotalSeconds = 0, SessionCount = 0 },
                today));
        Assert.Null(
            DossierDisplayHelpers.ResolveHeatmapClickDate(
                new DailyActivityPoint { Date = new DateOnly(2027, 1, 3), TotalSeconds = 3600, SessionCount = 1 },
                today));

        // Verify GetDailyActivity populates TopGameName & HallOfFameLongestStreak populates TotalSessions/TotalSeconds
        var g1 = scope.Db.InsertGame(new Game { DisplayName = "Stellar Blade", ExePath = @"C:\Games\SB\sb.exe", ExeName = "sb.exe", IconCachePath = "sb.png" });
        var g2 = scope.Db.InsertGame(new Game { DisplayName = "MotoGP 26", ExePath = @"C:\Games\MGP\mgp.exe", ExeName = "mgp.exe" });

        scope.Db.AddManualSession(g2, new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero), 1200);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2026, 12, 31, 14, 0, 0, TimeSpan.Zero), 5400);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero), 3600);

        var daily = scope.Db.GetDailyActivity(new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 2), includeHidden: false, localTimeZone: UtcTz);
        var dec31 = Assert.Single(daily, static d => d.Date == new DateOnly(2026, 12, 31));
        Assert.Equal(6600, dec31.TotalSeconds);
        Assert.Equal(2, dec31.SessionCount);
        Assert.Equal("Stellar Blade", dec31.TopGameName);

        var recent = scope.Db.GetRecentSessionsAcrossGames(limit: 5, includeHidden: false);
        Assert.Equal("sb.png", recent[0].IconCachePath);

        var hof = scope.Db.GetHallOfFame(includeHidden: false, utcNow: new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero), localTimeZone: UtcTz);
        Assert.NotNull(hof.LongestStreak);
        Assert.Equal(2, hof.LongestStreak!.Days);
        Assert.Equal(3, hof.LongestStreak.TotalSessions);
        Assert.Equal(10200, hof.LongestStreak.TotalSeconds);
    }
}

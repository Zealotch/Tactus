using Microsoft.Data.Sqlite;
using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V10Wave2Tests
{
    [Fact]
    public void RatingGauge_ToggleRating_SetsClampsAndClearsActiveScore()
    {
        Assert.Equal(8.0, DossierDisplayHelpers.ToggleRating(null, 8));
        Assert.Equal(9.5, DossierDisplayHelpers.ToggleRating(8, 9.5));
        Assert.Null(DossierDisplayHelpers.ToggleRating(9.5, 9.5));
        Assert.Equal(0.5, DossierDisplayHelpers.ToggleRating(null, -3));
        Assert.Equal(10.0, DossierDisplayHelpers.ToggleRating(null, 42));
        Assert.Equal("—", DossierDisplayHelpers.FormatRatingScore(null));
        Assert.Equal("9", DossierDisplayHelpers.FormatRatingScore(9));
        Assert.Equal("9.5", DossierDisplayHelpers.FormatRatingScore(9.5));
    }

    [Fact]
    public void DossierDisplayHelpers_FormatsWordCountPathAndInstallSizeHonestly()
    {
        Assert.Equal("0 words", DossierDisplayHelpers.FormatWordCount(null));
        Assert.Equal("0 words", DossierDisplayHelpers.FormatWordCount("   \r\n\t "));
        Assert.Equal("1 word", DossierDisplayHelpers.FormatWordCount("Masterpiece"));
        Assert.Equal("5 words", DossierDisplayHelpers.FormatWordCount("Great combat,  memorable\nfinal boss."));

        var split = DossierDisplayHelpers.FormatMiddleTruncatedPath(
            @"C:\Games\Stellar Blade\SB\Binaries\Win64\SB-Win64-Shipping.exe",
            maxParentLength: 30);
        Assert.Equal("SB-Win64-Shipping.exe", split.FileName);
        Assert.Contains("...", split.ParentPrefix);
        Assert.EndsWith("\\", split.ParentPrefix);
        Assert.True(split.ParentPrefix.Length <= 30);

        var shortSplit = DossierDisplayHelpers.FormatMiddleTruncatedPath(@"D:\Games\game.exe", maxParentLength: 30);
        Assert.Equal(@"D:\Games\", shortSplit.ParentPrefix);
        Assert.Equal("game.exe", shortSplit.FileName);

        Assert.Equal("Not calculated", DossierDisplayHelpers.FormatInstallSize(null, isInstalledOnDisk: true));
        Assert.Equal("Not calculated", DossierDisplayHelpers.FormatInstallSize(null, isInstalledOnDisk: false));
        Assert.Equal("2.0 GB", DossierDisplayHelpers.FormatInstallSize(2L * 1024 * 1024 * 1024, isInstalledOnDisk: true));
        Assert.Equal("2.0 GB (last recorded)", DossierDisplayHelpers.FormatInstallSize(2L * 1024 * 1024 * 1024, isInstalledOnDisk: false));
    }

    [Fact]
    public void SidebarPrestigeStatusIcons_MapDeterministically()
    {
        Assert.Equal(PrestigeStatusIconKind.CompletedStar, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.Completed));
        Assert.Equal("Completed", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.Completed));

        Assert.Equal(PrestigeStatusIconKind.EndlessInfinity, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.Endless));
        Assert.Equal("Endless", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.Endless));

        Assert.Equal(PrestigeStatusIconKind.OnHoldPause, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.OnHold));
        Assert.Equal("On Hold", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.OnHold));

        Assert.Equal(PrestigeStatusIconKind.PlayingTriangle, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.Playing));
        Assert.Equal("Playing", DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.Playing));

        Assert.Equal(PrestigeStatusIconKind.None, DossierDisplayHelpers.ResolvePrestigeStatusIcon(GameStatus.None));
        Assert.Null(DossierDisplayHelpers.GetPrestigeStatusToolTip(GameStatus.None));
    }

    [Fact]
    public void CompletedAtUtc_CanBeEditedDirectlyAndPersistsWithoutSchemaMigration()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Stellar Blade",
            ExePath = @"C:\Games\Stellar Blade\sb-win64-shipping.exe",
            ExeName = "sb-win64-shipping.exe",
            Status = GameStatus.Completed,
            CompletedAtUtc = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero),
            PersonalRating = 9
        });

        var inserted = scope.Db.GetGameById(gameId)!;
        var editedDateUtc = new DateTimeOffset(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
        scope.Db.UpdateGame(inserted with { CompletedAtUtc = editedDateUtc });

        var reloaded = scope.Db.GetGameById(gameId);
        Assert.NotNull(reloaded);
        Assert.Equal(GameStatus.Completed, reloaded.Status);
        Assert.Equal(editedDateUtc, reloaded.CompletedAtUtc);
        Assert.Equal(9, reloaded.PersonalRating);

        using var conn = new SqliteConnection($"Data Source={scope.Db.DatabasePath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(9L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void VsComparisonCalculator_ComputesWinnersRatiosAndHidesZeroPrior()
    {
        var nowLocal = new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);
        var gameA = new Game
        {
            Id = 1,
            DisplayName = "Wuthering Waves",
            ExeName = "ww.exe",
            Developer = "KURO GAMES",
            ManualOffsetSeconds = 10 * 3600,
            Status = GameStatus.Playing,
            PersonalRating = 9
        };
        var gameB = new Game
        {
            Id = 2,
            DisplayName = "Hollow Knight",
            ExeName = "hk.exe",
            Developer = "Team Cherry",
            ManualOffsetSeconds = 0,
            Status = GameStatus.Completed,
            PersonalRating = 10
        };
        var statsA = new GameDetailStats
        {
            RecordedSeconds = 5 * 3600,
            SessionCount = 5,
            AverageSessionSeconds = 3600,
            LongestSessionSeconds = 7200,
            FirstPlayedUtc = nowLocal.AddDays(-20),
            LastPlayedUtc = nowLocal.AddDays(-1)
        };
        var statsB = new GameDetailStats
        {
            RecordedSeconds = 5 * 3600,
            SessionCount = 2,
            AverageSessionSeconds = 9000,
            LongestSessionSeconds = 10800,
            FirstPlayedUtc = nowLocal.AddDays(-10),
            LastPlayedUtc = nowLocal
        };

        var summary = VsComparisonCalculator.Build(gameA, statsA, gameB, statsB, nowLocal);

        Assert.Equal(15 * 3600, summary.TotalSecondsA);
        Assert.Equal(5 * 3600, summary.TotalSecondsB);
        Assert.Equal(VsMetricWinner.GameA, summary.TotalWinner);
        Assert.True(summary.ShowPriorA);
        Assert.False(summary.ShowPriorB);
        Assert.Contains("PRIOR", summary.SubPlaytimeTextA);
        Assert.DoesNotContain("PRIOR", summary.SubPlaytimeTextB);
        Assert.Equal(0.75, summary.BarRatioA, precision: 3);
        Assert.Equal(0.25, summary.BarRatioB, precision: 3);
        Assert.Equal(6, summary.Rows.Count);
        Assert.Equal(VsMetricWinner.GameA, summary.Rows[0].Winner); // Sessions: 5 vs 2
        Assert.Equal(VsMetricWinner.GameB, summary.Rows[1].Winner); // Avg Session: 1h vs 2h 30m
        Assert.Equal(VsMetricWinner.GameB, summary.Rows[2].Winner); // Longest: 2h vs 3h
        Assert.Equal(VsMetricWinner.GameB, summary.Rows[3].Winner); // Rating: 9 vs 10
    }

    [Fact]
    public void VsComparisonCalculator_HandlesZeroPlaytimeZeroSessionsWithoutNaN()
    {
        var gameA = new Game { Id = 1, DisplayName = "Alpha", ExeName = "a.exe" };
        var gameB = new Game { Id = 2, DisplayName = "Beta", ExeName = "b.exe" };
        var emptyStats = new GameDetailStats();

        var summary = VsComparisonCalculator.Build(gameA, emptyStats, gameB, emptyStats);

        Assert.Equal(VsMetricWinner.None, summary.TotalWinner);
        Assert.False(double.IsNaN(summary.BarRatioA) || double.IsInfinity(summary.BarRatioA));
        Assert.False(double.IsNaN(summary.BarRatioB) || double.IsInfinity(summary.BarRatioB));
        Assert.Equal(0.5, summary.BarRatioA);
        Assert.Equal(0.5, summary.BarRatioB);
        Assert.Equal("0", summary.Rows[0].ValueA);
        Assert.Equal("—", summary.Rows[1].ValueA);
        Assert.Equal("—", summary.Rows[2].ValueA);
        Assert.Equal("—", summary.Rows[4].ValueA);
        Assert.Equal("Never", summary.Rows[5].ValueA);
    }

    [Fact]
    public void EmptyDatabaseAudit_ZeroGamesZeroSessions_AllAnalyticsQueriesSafeAndZeroNaN()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var today = DateOnly.FromDateTime(nowUtc.ToLocalTime().DateTime);

        var libSummary = scope.Db.GetLibrarySummary(includeHidden: false, utcNow: nowUtc);
        Assert.Equal(0, libSummary.GameCount);
        Assert.Equal(0, libSummary.TotalSeconds);

        var overview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: nowUtc);
        Assert.Equal(0, overview.TotalPlaytimeSeconds);
        Assert.Equal(0, overview.TotalSessionCount);
        Assert.Equal(0, overview.PlayedGamesCount);

        var daily = scope.Db.GetDailyActivity(today.AddDays(-364), today, includeHidden: false, utcNow: nowUtc);
        Assert.Equal(365, daily.Count);
        Assert.All(daily, d =>
        {
            Assert.Equal(0, d.TotalSeconds);
            Assert.Equal(0, d.SessionCount);
        });

        Assert.Empty(scope.Db.GetTopGamesByPeriod(TimeframePeriod.Last7Days, 10, false, nowUtc));
        Assert.Empty(scope.Db.GetTopGamesByPeriod(TimeframePeriod.Last30Days, 10, false, nowUtc));
        Assert.Empty(scope.Db.GetTopGamesByPeriod(TimeframePeriod.AllTime, 10, false, nowUtc));
        Assert.Empty(scope.Db.GetRecentSessionsAcrossGames(15, false));

        var periodRecap = scope.Db.GetPeriodRecap(today.AddDays(-29), today, includeHidden: false, utcNow: nowUtc);
        Assert.Equal(0, periodRecap.TotalSeconds);
        Assert.Equal(0, periodRecap.SessionCount);
        Assert.Empty(periodRecap.TopGames);
        Assert.All(periodRecap.TimeOfDay.Buckets, b =>
        {
            Assert.False(double.IsNaN(b.SharePercent) || double.IsInfinity(b.SharePercent));
            Assert.False(double.IsNaN(b.BarRatio) || double.IsInfinity(b.BarRatio));
        });

        var years = scope.Db.GetAvailableRecapYears(includeHidden: false, utcNow: nowUtc);
        Assert.NotEmpty(years);
        var defaultYear = scope.Db.GetDefaultAnnualRecapYear(includeHidden: false, utcNow: nowUtc);
        Assert.Equal(today.Year, defaultYear);

        var annual = scope.Db.GetAnnualRecap(defaultYear, includeHidden: false, utcNow: nowUtc);
        Assert.Equal(0, annual.TotalSeconds);
        Assert.Equal(0, annual.TotalSessions);
        Assert.Empty(annual.TopGames);
        Assert.Empty(annual.CompletedGames);
        Assert.Empty(annual.Archetypes);
        Assert.Null(annual.YearOverYear);
        Assert.Null(annual.LongestSession);
        Assert.All(annual.MonthlyActivity, m =>
            Assert.False(double.IsNaN(m.RelativeBarRatio) || double.IsInfinity(m.RelativeBarRatio)));

        var calendar = scope.Db.GetMonthlyCalendar(today.Year, today.Month, includeHidden: false, utcNow: nowUtc);
        Assert.Equal(0, calendar.TotalSeconds);
        Assert.Equal(0, calendar.TotalSessions);
        Assert.Equal(0, calendar.ActiveDays);
        Assert.Equal(42, calendar.Days.Count);

        var hof = scope.Db.GetHallOfFame(includeHidden: false, utcNow: nowUtc);
        Assert.Empty(hof.Leaderboard);
        Assert.Empty(hof.TopRatedClassics);
        Assert.Null(hof.LongestSession);
        Assert.Null(hof.MostActiveDay);
        Assert.Null(hof.LongestStreak);

        var onThisDay = scope.Db.GetOnThisDayMemories(includeHidden: false, utcNow: nowUtc);
        Assert.Empty(onThisDay.Years);

        var annualDeck = scope.Db.GetAnnualReplayDeck(defaultYear, includeHidden: false, utcNow: nowUtc);
        Assert.False(annualDeck.HasData);
        Assert.Equal(0, annualDeck.TotalSeconds);

        var seasonalDeck = scope.Db.GetSeasonalReplayDeck(MeteorologicalSeason.Winter, defaultYear, includeHidden: false, utcNow: nowUtc);
        Assert.False(seasonalDeck.HasData);
        Assert.Equal(0, seasonalDeck.TotalSeconds);

        var tierLists = scope.Db.GetAllTierLists();
        Assert.Empty(tierLists);
    }

    [Fact]
    public void SingleGameZeroSessions_DetailAndOverviewQueriesStayClean()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Unplayed Title",
            ExePath = @"C:\Games\Unplayed\unplayed.exe",
            ExeName = "unplayed.exe",
            Status = GameStatus.None
        });

        var stats = scope.Db.GetGameDetailStats(gameId, nowUtc);
        Assert.Equal(0, stats.RecordedSeconds);
        Assert.Equal(0, stats.SessionCount);
        Assert.Equal(0, stats.AverageSessionSeconds);
        Assert.Equal(0, stats.LongestSessionSeconds);
        Assert.Null(stats.FirstPlayedUtc);
        Assert.Null(stats.LastPlayedUtc);

        var weekly = scope.Db.GetGameWeeklyActivity(gameId, weeks: 12, utcNow: nowUtc);
        Assert.Equal(12, weekly.Count);
        Assert.All(weekly, w =>
        {
            Assert.Equal(0, w.TotalSeconds);
            Assert.False(double.IsNaN(w.RelativeBarRatio) || double.IsInfinity(w.RelativeBarRatio));
        });

        var hof = scope.Db.GetHallOfFame(includeHidden: false, utcNow: nowUtc);
        Assert.Empty(hof.Leaderboard);
        Assert.Null(hof.LongestSession);
    }
}

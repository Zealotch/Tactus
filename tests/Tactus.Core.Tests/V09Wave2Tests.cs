using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class V09Wave2Tests
{
    private static long AddGame(
        TactusDb db,
        string name,
        string exeName,
        long manualOffsetSeconds = 0,
        bool isHidden = false,
        GameStatus status = GameStatus.None,
        int? rating = null,
        DateTimeOffset? completedAtUtc = null,
        DateTimeOffset? firstPlayedOverrideUtc = null) =>
        db.InsertGame(new Game
        {
            DisplayName = name,
            ExePath = $@"D:\Games\{Path.GetFileNameWithoutExtension(exeName)}\{exeName}",
            ExeName = exeName,
            ManualOffsetSeconds = manualOffsetSeconds,
            IsHidden = isHidden,
            Status = status,
            PersonalRating = rating,
            CompletedAtUtc = completedAtUtc,
            FirstPlayedOverrideUtc = firstPlayedOverrideUtc,
            CreatedAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });

    [Fact]
    public void Calendar_DailyTopPlayedGame_ResolvesTieBreaking_AndRespectsHiddenFilter()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        var alphaId = AddGame(scope.Db, "Alpha Quest", "alpha.exe");
        var betaId = AddGame(scope.Db, "Beta Runner", "beta.exe");
        var hiddenId = AddGame(scope.Db, "Hidden Secret", "secret.exe", isHidden: true);

        // Dec 10: Beta has 2 sessions totaling 3000s, Alpha has 1 session of 2400s, Hidden has 5000s
        scope.Db.AddManualSession(alphaId, new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero), 2400, utcNow: nowUtc);
        scope.Db.AddManualSession(betaId, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero), 1500, utcNow: nowUtc);
        scope.Db.AddManualSession(betaId, new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero), 1500, utcNow: nowUtc);
        scope.Db.AddManualSession(hiddenId, new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero), 5000, utcNow: nowUtc);

        // Dec 11: Exact duration tie (1800s each) -> Beta has 2 sessions vs Alpha 1 session -> Beta wins
        scope.Db.AddManualSession(alphaId, new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero), 1800, utcNow: nowUtc);
        scope.Db.AddManualSession(betaId, new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero), 900, utcNow: nowUtc);
        scope.Db.AddManualSession(betaId, new DateTimeOffset(2026, 12, 11, 13, 0, 0, TimeSpan.Zero), 900, utcNow: nowUtc);

        // Dec 12: Exact duration & session count tie -> Alpha wins alphabetically
        scope.Db.AddManualSession(betaId, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero), 1200, utcNow: nowUtc);
        scope.Db.AddManualSession(alphaId, new DateTimeOffset(2026, 12, 12, 11, 0, 0, TimeSpan.Zero), 1200, utcNow: nowUtc);

        var calVisible = scope.Db.GetMonthlyCalendar(2026, 12, includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        var dec10Visible = calVisible.Days.Single(d => d.Date == new DateOnly(2026, 12, 10));
        Assert.Equal(betaId, dec10Visible.TopGameId);
        Assert.Equal("Beta Runner", dec10Visible.TopGameName);
        Assert.Equal(2, dec10Visible.DistinctGameCount);

        var dec11 = calVisible.Days.Single(d => d.Date == new DateOnly(2026, 12, 11));
        Assert.Equal(betaId, dec11.TopGameId);
        Assert.Equal(2, dec11.DistinctGameCount);

        var dec12 = calVisible.Days.Single(d => d.Date == new DateOnly(2026, 12, 12));
        Assert.Equal(alphaId, dec12.TopGameId);
        Assert.Equal(2, dec12.DistinctGameCount);

        var calWithHidden = scope.Db.GetMonthlyCalendar(2026, 12, includeHidden: true, utcNow: nowUtc, localTimeZone: utc);
        var dec10All = calWithHidden.Days.Single(d => d.Date == new DateOnly(2026, 12, 10));
        Assert.Equal(hiddenId, dec10All.TopGameId);
        Assert.Equal("Hidden Secret", dec10All.TopGameName);
        Assert.Equal(3, dec10All.DistinctGameCount);
    }

    [Fact]
    public void PlaytimeOffsetCalculator_SetTotal_AndAddPrior_EnforceGuards()
    {
        // Recorded = 1h 30m (5400s), Target Total = 10h 45m (38700s) -> Offset = 33300s
        var setOk = PlaytimeOffsetCalculator.ComputeSetTotal(recordedSeconds: 5400, targetHours: 10, targetMinutes: 45);
        Assert.True(setOk.IsValid);
        Assert.Equal(33300, setOk.NewManualOffsetSeconds);
        Assert.Null(setOk.ErrorMessage);

        // Exact equal to recorded -> 0 offset
        var setEqual = PlaytimeOffsetCalculator.ComputeSetTotal(recordedSeconds: 3600, targetHours: 1, targetMinutes: 0);
        Assert.True(setEqual.IsValid);
        Assert.Equal(0, setEqual.NewManualOffsetSeconds);

        // Guard: Target < Recorded must be rejected cleanly (never negative offset)
        var setLower = PlaytimeOffsetCalculator.ComputeSetTotal(recordedSeconds: 5400, targetHours: 1, targetMinutes: 0);
        Assert.False(setLower.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(setLower.ErrorMessage));

        // Guard: Minutes > 59 rejected
        var badMin = PlaytimeOffsetCalculator.ComputeSetTotal(recordedSeconds: 0, targetHours: 2, targetMinutes: 75);
        Assert.False(badMin.IsValid);

        // Add Prior accumulates on existing offset
        var addOk = PlaytimeOffsetCalculator.ComputeAddPrior(currentManualOffsetSeconds: 7200, addHours: 3, addMinutes: 15);
        Assert.True(addOk.IsValid);
        Assert.Equal(7200 + 3 * 3600 + 15 * 60, addOk.NewManualOffsetSeconds);

        // Guard: Negative hours rejected in Add Prior
        var addNeg = PlaytimeOffsetCalculator.ComputeAddPrior(currentManualOffsetSeconds: 7200, addHours: -1, addMinutes: 0);
        Assert.False(addNeg.IsValid);
    }

    [Fact]
    public void FirstPlayedOverride_Precedence_AndResetToAuto()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var gameId = AddGame(scope.Db, "Elden Ring", "eldenring.exe");

        var sessionUtc = new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);
        scope.Db.AddManualSession(gameId, sessionUtc, 3600, utcNow: nowUtc);

        var autoStats = scope.Db.GetGameDetailStats(gameId, nowUtc);
        Assert.Equal(sessionUtc, autoStats.FirstPlayedUtc);
        Assert.Equal(sessionUtc, autoStats.EarliestSessionUtc);
        Assert.False(autoStats.IsFirstPlayedOverridden);

        var customFirstUtc = new DateTimeOffset(2022, 2, 25, 0, 0, 0, TimeSpan.Zero);
        Assert.True(scope.Db.SetGameFirstPlayedOverride(gameId, customFirstUtc));

        var overriddenStats = scope.Db.GetGameDetailStats(gameId, nowUtc);
        Assert.Equal(customFirstUtc, overriddenStats.FirstPlayedUtc);
        Assert.Equal(sessionUtc, overriddenStats.EarliestSessionUtc);
        Assert.True(overriddenStats.IsFirstPlayedOverridden);

        // Reset to auto
        Assert.True(scope.Db.SetGameFirstPlayedOverride(gameId, null));
        var resetStats = scope.Db.GetGameDetailStats(gameId, nowUtc);
        Assert.Equal(sessionUtc, resetStats.FirstPlayedUtc);
        Assert.False(resetStats.IsFirstPlayedOverridden);
    }

    [Fact]
    public void HallOfFame_RespectsIncludeHidden_AndComputesRecordsAccurately()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        var g1 = AddGame(scope.Db, "Baldur's Gate 3", "bg3.exe", manualOffsetSeconds: 7200, status: GameStatus.Completed, rating: 10, completedAtUtc: new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
        var g2 = AddGame(scope.Db, "Hollow Knight", "hk.exe", status: GameStatus.Playing, rating: 9);
        var hiddenG = AddGame(scope.Db, "Secret Backlog", "secret.exe", manualOffsetSeconds: 36000, isHidden: true, status: GameStatus.Completed, rating: 10);

        // 3-day streak Dec 10, 11, 12 for visible games
        scope.Db.AddManualSession(g1, new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero), 3600, utcNow: nowUtc);
        scope.Db.AddManualSession(g2, new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero), 5400, utcNow: nowUtc);
        scope.Db.AddManualSession(g1, new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero), 1800, utcNow: nowUtc);

        // Hidden game has a 9000s single session on Dec 13 (extending streak to 4 days when included)
        scope.Db.AddManualSession(hiddenG, new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero), 9000, utcNow: nowUtc);

        var hofVisible = scope.Db.GetHallOfFame(includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        Assert.Equal(2, hofVisible.TotalGames);
        Assert.Equal(2, hofVisible.Leaderboard.Count);
        Assert.Equal(g1, hofVisible.Leaderboard[0].GameId);
        Assert.Equal(1, hofVisible.Leaderboard[0].Rank);
        Assert.Equal(g2, hofVisible.LongestSession!.GameId);
        Assert.Equal(5400, hofVisible.LongestSession.DurationSeconds);
        Assert.Equal(new DateOnly(2026, 12, 11), hofVisible.MostActiveDay!.DateLocal);
        Assert.Equal(3, hofVisible.LongestStreak!.Days);
        Assert.Equal(new DateOnly(2026, 12, 10), hofVisible.LongestStreak.StartDateLocal);
        Assert.Equal(new DateOnly(2026, 12, 12), hofVisible.LongestStreak.EndDateLocal);
        Assert.DoesNotContain(hofVisible.TopRatedClassics, c => c.GameId == hiddenG);

        var hofAll = scope.Db.GetHallOfFame(includeHidden: true, utcNow: nowUtc, localTimeZone: utc);
        Assert.Equal(3, hofAll.TotalGames);
        Assert.Equal(hiddenG, hofAll.Leaderboard[0].GameId);
        Assert.Equal(hiddenG, hofAll.LongestSession!.GameId);
        Assert.Equal(9000, hofAll.LongestSession.DurationSeconds);
        Assert.Equal(4, hofAll.LongestStreak!.Days);
        Assert.Contains(hofAll.TopRatedClassics, c => c.GameId == hiddenG);
    }

    [Fact]
    public void PeriodRecap_CustomDateRange_EnforcesInclusiveBoundaries()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var gameId = AddGame(scope.Db, "Celeste", "celeste.exe");

        // Dec 4 (before), Dec 5 (start inclusive), Dec 10 (inside), Dec 12 (end inclusive), Dec 13 (after)
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 4, 23, 30, 0, TimeSpan.Zero), 600, utcNow: nowUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 5, 0, 15, 0, TimeSpan.Zero), 1200, utcNow: nowUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero), 1800, utcNow: nowUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 12, 23, 0, 0, TimeSpan.Zero), 2400, utcNow: nowUtc);
        scope.Db.AddManualSession(gameId, new DateTimeOffset(2026, 12, 13, 0, 5, 0, TimeSpan.Zero), 3000, utcNow: nowUtc);

        var recap = scope.Db.GetPeriodRecap(
            new DateOnly(2026, 12, 5),
            new DateOnly(2026, 12, 12),
            includeHidden: false,
            utcNow: nowUtc,
            localTimeZone: utc);

        Assert.Equal(3, recap.SessionCount);
        Assert.Equal(1200 + 1800 + 2400, recap.TotalSeconds);
        Assert.Equal(3, recap.ActiveDays);
        Assert.Equal(8, recap.TotalDaysInPeriod);
    }

    [Theory]
    [InlineData(true, true, false, true, true)]   // Sidebar hides open game while Hidden unchecked -> navigate to Overview
    [InlineData(true, true, true, true, false)]   // Sidebar hides open game while Hidden checked -> stay
    [InlineData(false, true, false, true, false)] // Sidebar hides OTHER game -> stay on current game
    [InlineData(true, false, false, true, false)] // Sidebar unhides -> stay
    [InlineData(true, true, false, false, false)] // Dossier checkbox hides open game -> NEVER kick out
    public void SidebarAntiGhostSelectionGuard_EvaluatesAllCasesAccurately(
        bool isCurrentlyOpen,
        bool isNowHidden,
        bool showHiddenChecked,
        bool fromSidebarContextMenu,
        bool expectedNavigateToOverview)
    {
        var result = PlaytimeOffsetCalculator.ShouldNavigateToOverviewAfterHide(
            isCurrentlyOpen,
            isNowHidden,
            showHiddenChecked,
            fromSidebarContextMenu);

        Assert.Equal(expectedNavigateToOverview, result);
    }

    [Fact]
    public void TimeOfDayProfile_PopulatesPerBucketGameBreakdown_SessionCount_AndAverageSession()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);

        var stellarId = AddGame(scope.Db, "Stellar Blade", "stellar.exe");
        var metaphorId = AddGame(scope.Db, "Metaphor: ReFantazio", "metaphor.exe");

        // Afternoon (12:00-17:59): Stellar 2 sessions (1800s + 1200s = 3000s), Metaphor 1 session (2400s) -> Total 5400s, 3 sessions, Avg 1800s
        scope.Db.AddManualSession(stellarId, new DateTimeOffset(2027, 1, 1, 13, 0, 0, TimeSpan.Zero), 1800, utcNow: nowUtc);
        scope.Db.AddManualSession(stellarId, new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.Zero), 1200, utcNow: nowUtc);
        scope.Db.AddManualSession(metaphorId, new DateTimeOffset(2027, 1, 2, 16, 0, 0, TimeSpan.Zero), 2400, utcNow: nowUtc);

        // Evening (18:00-23:59): Metaphor 1 session (3600s)
        scope.Db.AddManualSession(metaphorId, new DateTimeOffset(2027, 1, 2, 20, 0, 0, TimeSpan.Zero), 3600, utcNow: nowUtc);

        var annual = scope.Db.GetAnnualRecap(2027, includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        var afternoon = annual.TimeOfDay.Buckets.Single(b => b.Label == "Afternoon");
        Assert.Equal(5400, afternoon.TotalSeconds);
        Assert.Equal(3, afternoon.SessionCount);
        Assert.Equal(1800, afternoon.AverageSessionSeconds);
        Assert.Equal(2, afternoon.TopGames.Count);
        Assert.Equal(stellarId, afternoon.TopGames[0].GameId);
        Assert.Equal(3000, afternoon.TopGames[0].DurationSeconds);
        Assert.Equal(2, afternoon.TopGames[0].SessionCount);
        Assert.Equal(metaphorId, afternoon.TopGames[1].GameId);
        Assert.Equal(2400, afternoon.TopGames[1].DurationSeconds);

        var morning = annual.TimeOfDay.Buckets.Single(b => b.Label == "Morning");
        Assert.Equal(0, morning.SessionCount);
        Assert.Empty(morning.TopGames);

        var period = scope.Db.GetPeriodRecap(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 3), includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        var evening = period.TimeOfDay.Buckets.Single(b => b.Label == "Evening");
        Assert.Equal(3600, evening.TotalSeconds);
        Assert.Equal(1, evening.SessionCount);
        Assert.Single(evening.TopGames);
        Assert.Equal(metaphorId, evening.TopGames[0].GameId);
    }

    [Fact]
    public void HallOfFameIncludeHidden_PersistsSingleToggle_AndPopulatesTopDayGameId()
    {
        using var scope = new TempDbScope();
        var utc = TimeZoneInfo.Utc;
        var nowUtc = new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);

        var visibleId = AddGame(scope.Db, "Visible Game", "vis.exe");
        var hiddenId = AddGame(scope.Db, "Hidden Giant", "hid.exe", isHidden: true);

        scope.Db.AddManualSession(visibleId, new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), 1200, utcNow: nowUtc);
        scope.Db.AddManualSession(hiddenId, new DateTimeOffset(2027, 1, 1, 14, 0, 0, TimeSpan.Zero), 7200, utcNow: nowUtc);

        Assert.False(scope.Db.GetHallOfFameIncludeHidden());
        var before = scope.Db.GetHallOfFame(includeHidden: false, utcNow: nowUtc, localTimeZone: utc);
        Assert.Equal(visibleId, before.MostActiveDay!.TopGameId);

        scope.Db.SetHallOfFameIncludeHidden(true);
        Assert.True(scope.Db.GetHallOfFameIncludeHidden());

        var after = scope.Db.GetHallOfFame(includeHidden: scope.Db.GetHallOfFameIncludeHidden(), utcNow: nowUtc, localTimeZone: utc);
        Assert.Equal(hiddenId, after.MostActiveDay!.TopGameId);
        Assert.Equal(2, after.TotalGames);

        scope.Db.SetHallOfFameIncludeHidden(false);
        Assert.False(scope.Db.GetHallOfFameIncludeHidden());
    }
}

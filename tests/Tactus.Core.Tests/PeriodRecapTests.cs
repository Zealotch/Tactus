using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class PeriodRecapTests
{
    private static readonly TimeZoneInfo UtcPlus7 = TimeZoneInfo.CreateCustomTimeZone(
        "UTC+07",
        TimeSpan.FromHours(7),
        "UTC+07",
        "UTC+07");

    private static Game MakeGame(string name, string exePath, long manualOffset = 0, bool isHidden = false) => new()
    {
        DisplayName = name,
        ExePath = exePath,
        ExeName = Path.GetFileName(exePath),
        ManualOffsetSeconds = manualOffset,
        IsHidden = isHidden
    };

    private static void InsertClosedSession(TactusDb db, long gameId, DateTimeOffset startedUtc, long durationSeconds, SessionEndReason reason = SessionEndReason.Normal)
    {
        var sid = db.InsertOpenSession(gameId, startedUtc);
        db.CloseSession(sid, gameId, durationSeconds, startedUtc.AddSeconds(durationSeconds), reason);
    }

    [Fact]
    public void GetPeriodRecap_FiltersByLocalDateRange_AndExcludesManualOffset()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(MakeGame("Chrono", @"C:\Games\Chrono\chrono.exe", manualOffset: 10_000));

        // 2026-11-30 23:30 UTC+7 (16:30 UTC) -> November
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 11, 30, 16, 30, 0, TimeSpan.Zero), 1200);
        // 2026-12-01 00:30 UTC+7 (2026-11-30 17:30 UTC) -> December local!
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 11, 30, 17, 30, 0, TimeSpan.Zero), 1800);
        // 2026-12-31 23:30 UTC+7 (2026-12-31 16:30 UTC) -> December local
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 31, 16, 30, 0, TimeSpan.Zero), 3600);
        // 2027-01-01 00:15 UTC+7 (2026-12-31 17:15 UTC) -> January 2027 local!
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 31, 17, 15, 0, TimeSpan.Zero), 900);

        var decRecap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), includeHidden: false, localTimeZone: UtcPlus7);
        Assert.Equal(5400, decRecap.TotalSeconds);
        Assert.Equal(2, decRecap.SessionCount);
        Assert.Equal(2, decRecap.ActiveDays);
        Assert.Equal(31, decRecap.TotalDaysInPeriod);
        Assert.Equal(2700, decRecap.AverageSessionSeconds);

        var yearRecap = scope.Db.GetPeriodRecap(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), includeHidden: false, localTimeZone: UtcPlus7);
        Assert.Equal(6600, yearRecap.TotalSeconds);
        Assert.Equal(3, yearRecap.SessionCount);
        Assert.Equal(3, yearRecap.ActiveDays);
        Assert.Equal(365, yearRecap.TotalDaysInPeriod);
    }

    [Fact]
    public void GetPeriodRecap_ComputesLongestStreakDays_ConsecutiveBrokenAndEmpty()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(MakeGame("StreakGame", @"C:\Games\Streak\streak.exe"));

        var empty = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(0, empty.TotalSeconds);
        Assert.Equal(0, empty.SessionCount);
        Assert.Equal(0, empty.ActiveDays);
        Assert.Equal(0, empty.AverageSessionSeconds);
        Assert.Equal(0, empty.LongestStreakDays);
        Assert.Null(empty.PeakDayDateLocal);
        Assert.Null(empty.LongestSessionGameId);

        // Streak 1: Dec 1-2 (2 days)
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), 600);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), 600);
        // Gap on Dec 3; Streak 2: Dec 4-7 (4 days, with two sessions on Dec 5)
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero), 600);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), 600);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 5, 18, 0, 0, TimeSpan.Zero), 600);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero), 600);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero), 600);
        // Gap on Dec 8; Streak 3: Dec 9 (1 day)
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), 600);

        var recap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(4, recap.LongestStreakDays);
        Assert.Equal(7, recap.ActiveDays);
        Assert.Equal(8, recap.SessionCount);
    }

    [Fact]
    public void GetPeriodRecap_DayOfWeekBreakdown_ReturnsSevenDaysMonToSunWithAccurateRatios()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(MakeGame("Rhythm", @"C:\Games\Rhythm\rhythm.exe"));

        // 2026-12-07 is Monday, 2026-12-09 is Wednesday, 2026-12-13 is Sunday
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), 3600);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 7, 18, 0, 0, TimeSpan.Zero), 1800);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero), 2700);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.Zero), 900);

        var recap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(7, recap.DayOfWeekBreakdown.Count);
        Assert.Equal(
            [
                DayOfWeek.Monday,
                DayOfWeek.Tuesday,
                DayOfWeek.Wednesday,
                DayOfWeek.Thursday,
                DayOfWeek.Friday,
                DayOfWeek.Saturday,
                DayOfWeek.Sunday
            ],
            recap.DayOfWeekBreakdown.Select(static d => d.DayOfWeek).ToArray());

        var mon = recap.DayOfWeekBreakdown[0];
        Assert.Equal(5400, mon.TotalSeconds);
        Assert.Equal(2, mon.SessionCount);
        Assert.Equal(0.6, mon.ShareRatio, precision: 5);
        Assert.Equal(1.0, mon.RelativeBarRatio, precision: 5);

        var wed = recap.DayOfWeekBreakdown[2];
        Assert.Equal(2700, wed.TotalSeconds);
        Assert.Equal(1, wed.SessionCount);
        Assert.Equal(0.3, wed.ShareRatio, precision: 5);
        Assert.Equal(0.5, wed.RelativeBarRatio, precision: 5);

        var sun = recap.DayOfWeekBreakdown[6];
        Assert.Equal(900, sun.TotalSeconds);
        Assert.Equal(1, sun.SessionCount);
        Assert.Equal(0.1, sun.ShareRatio, precision: 5);
        Assert.Equal(900.0 / 5400.0, sun.RelativeBarRatio, precision: 5);

        Assert.Equal(0, recap.DayOfWeekBreakdown[1].TotalSeconds);
        Assert.Equal(0, recap.DayOfWeekBreakdown[3].TotalSeconds);
        Assert.Equal(0, recap.DayOfWeekBreakdown[4].TotalSeconds);
        Assert.Equal(0, recap.DayOfWeekBreakdown[5].TotalSeconds);
    }

    [Fact]
    public void GetPeriodRecap_PicksPeakDayAndLongestSessionAcrossMultipleGames()
    {
        using var scope = new TempDbScope();
        var gameA = scope.Db.InsertGame(MakeGame("Alpha", @"C:\Games\Alpha\alpha.exe"));
        var gameB = scope.Db.InsertGame(MakeGame("Beta", @"C:\Games\Beta\beta.exe"));

        // Dec 10: two 2000s sessions on Alpha -> Peak Day = 4000s
        InsertClosedSession(scope.Db, gameA, new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero), 2000);
        InsertClosedSession(scope.Db, gameA, new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero), 2000);
        // Dec 11: one 3000s session on Beta -> Longest single session = 3000s
        InsertClosedSession(scope.Db, gameB, new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero), 3000);

        var recap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), localTimeZone: TimeZoneInfo.Utc);

        Assert.Equal(new DateOnly(2026, 12, 10), recap.PeakDayDateLocal);
        Assert.Equal(4000, recap.PeakDaySeconds);

        Assert.Equal(3000, recap.LongestSessionSeconds);
        Assert.Equal(gameB, recap.LongestSessionGameId);
        Assert.Equal("Beta", recap.LongestSessionGameName);
        Assert.Equal(new DateOnly(2026, 12, 11), recap.LongestSessionDateLocal);

        Assert.Equal(2, recap.TopGames.Count);
        Assert.Equal(gameA, recap.TopGames[0].GameId);
        Assert.Equal(4000, recap.TopGames[0].DurationSeconds);
        Assert.Equal(4000.0 / 7000.0, recap.TopGames[0].ShareRatio, precision: 5);
        Assert.Equal(gameB, recap.TopGames[1].GameId);
        Assert.Equal(3000, recap.TopGames[1].DurationSeconds);
    }

    [Fact]
    public void GetPeriodRecap_AndAvailablePeriods_RespectIncludeHiddenFlag()
    {
        using var scope = new TempDbScope();
        var visibleId = scope.Db.InsertGame(MakeGame("Visible", @"C:\Games\Visible\v.exe", isHidden: false));
        var hiddenId = scope.Db.InsertGame(MakeGame("Hidden", @"C:\Games\Hidden\h.exe", isHidden: true));

        InsertClosedSession(scope.Db, visibleId, new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), 1800);
        InsertClosedSession(scope.Db, hiddenId, new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero), 7200);
        InsertClosedSession(scope.Db, hiddenId, new DateTimeOffset(2025, 8, 12, 10, 0, 0, TimeSpan.Zero), 3600);

        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var visibleRecap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), includeHidden: false, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(1800, visibleRecap.TotalSeconds);
        Assert.Equal(1, visibleRecap.SessionCount);
        Assert.Single(visibleRecap.TopGames);
        Assert.Equal("Visible", visibleRecap.TopGames[0].DisplayName);

        var allRecap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), includeHidden: true, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(9000, allRecap.TotalSeconds);
        Assert.Equal(2, allRecap.SessionCount);
        Assert.Equal(2, allRecap.TopGames.Count);
        Assert.Equal("Hidden", allRecap.TopGames[0].DisplayName);

        var visiblePeriods = scope.Db.GetAvailableRecapPeriods(includeHidden: false, utcNow: now, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal([2026], visiblePeriods.Years);
        Assert.Equal([new RecapMonthKey(2026, 12)], visiblePeriods.Months);

        var allPeriods = scope.Db.GetAvailableRecapPeriods(includeHidden: true, utcNow: now, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal([2026, 2025], allPeriods.Years);
        Assert.Equal([new RecapMonthKey(2026, 12), new RecapMonthKey(2025, 8)], allPeriods.Months);
    }

    [Fact]
    public void ExportPeriodRecapMarkdown_ProducesValidStructureWithEscapingAndMetrics()
    {
        using var scope = new TempDbScope();
        var gameId = scope.Db.InsertGame(MakeGame("MotoGP | 26", @"C:\Games\MotoGP\mgp.exe"));

        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero), 5400);
        InsertClosedSession(scope.Db, gameId, new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero), 1800);

        var recap = scope.Db.GetPeriodRecap(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), localTimeZone: TimeZoneInfo.Utc);
        var export = new ExportService(scope.Db, localTimeZone: TimeZoneInfo.Utc);
        var md = export.ExportPeriodRecapMarkdown(recap, "2026-12 • December 2026");

        Assert.Contains("# Tactus Period Recap — 2026-12 • December 2026", md);
        Assert.Contains("Range: 2026-12-01 to 2026-12-31", md);
        Assert.Contains("**Total Playtime:** 2h 0m", md);
        Assert.Contains("**Active Days:** 2 / 31", md);
        Assert.Contains("**Sessions:** 2", md);
        Assert.Contains("**Longest Streak:** 2 days", md);
        Assert.Contains("**Peak Day:** 2026-12-07 (1h 30m)", md);
        Assert.Contains("## Weekly Rhythm (Mon–Sun)", md);
        Assert.Contains("| Mon | 1h 30m | 1 | 75% |", md);
        Assert.Contains("| Tue | 30m | 1 | 25% |", md);
        Assert.Contains("## Top Games", md);
        Assert.Contains(@"| 1 | MotoGP \| 26 | 2h 0m | 2 | 100% |", md);
    }
}

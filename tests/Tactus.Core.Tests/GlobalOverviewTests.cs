using Xunit;

namespace Tactus.Core.Tests;

public sealed class GlobalOverviewTests
{
    [Fact]
    public void GetGlobalOverviewStats_SeparatesManualOffsetFromRollingWindows()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game Alpha",
            ExePath = @"C:\Games\Alpha\alpha.exe",
            ExeName = "alpha.exe",
            ManualOffsetSeconds = 7200
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game Beta",
            ExePath = @"C:\Games\Beta\beta.exe",
            ExeName = "beta.exe",
            ManualOffsetSeconds = 1800
        });
        _ = scope.Db.InsertGame(new Game
        {
            DisplayName = "Unplayed Game",
            ExePath = @"C:\Games\Unplayed\unplayed.exe",
            ExeName = "unplayed.exe"
        });

        _ = scope.Db.AddManualSession(g1, now.AddDays(-2), 3600, utcNow: now);
        _ = scope.Db.AddManualSession(g1, now.AddDays(-15), 1800, utcNow: now);
        _ = scope.Db.AddManualSession(g1, now.AddDays(-45), 900, utcNow: now);

        var stats = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: now, localTimeZone: TimeZoneInfo.Utc);

        Assert.Equal(6300, stats.TotalRecordedSeconds);
        Assert.Equal(9000, stats.TotalManualOffsetSeconds);
        Assert.Equal(15300, stats.TotalPlaytimeSeconds);
        Assert.Equal(3600, stats.Last7DaysSeconds);
        Assert.Equal(5400, stats.Last30DaysSeconds);
        Assert.Equal(3, stats.TotalSessionCount);
        Assert.Equal(2, stats.ActiveDaysLast30Days);
        Assert.Equal(2, stats.PlayedGamesCount);
    }

    [Fact]
    public void GetDailyActivity_AggregatesMultipleSessionsOnSameLocalDateWithExactCount()
    {
        using var scope = new TempDbScope();
        var tz = TimeZoneInfo.CreateCustomTimeZone("TestPlus7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Daily One",
            ExePath = @"C:\Games\D1\d1.exe",
            ExeName = "d1.exe"
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Daily Two",
            ExePath = @"C:\Games\D2\d2.exe",
            ExeName = "d2.exe"
        });

        // Both map to 2026-12-28 in UTC+7:
        // 2026-12-27 18:00 UTC -> 2026-12-28 01:00 UTC+7
        // 2026-12-28 14:00 UTC -> 2026-12-28 21:00 UTC+7
        _ = scope.Db.AddManualSession(g1, new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero), 1200, utcNow: now);
        _ = scope.Db.AddManualSession(g2, new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero), 2400, utcNow: now);
        _ = scope.Db.AddManualSession(g1, new DateTimeOffset(2026, 12, 29, 5, 0, 0, TimeSpan.Zero), 600, utcNow: now);

        var activity = scope.Db.GetDailyActivity(
            new DateOnly(2026, 12, 27),
            new DateOnly(2026, 12, 30),
            includeHidden: false,
            localTimeZone: tz);

        Assert.Equal(4, activity.Count);

        var dec27 = activity.Single(d => d.Date == new DateOnly(2026, 12, 27));
        Assert.Equal(0, dec27.TotalSeconds);
        Assert.Equal(0, dec27.SessionCount);

        var dec28 = activity.Single(d => d.Date == new DateOnly(2026, 12, 28));
        Assert.Equal(3600, dec28.TotalSeconds);
        Assert.Equal(2, dec28.SessionCount);

        var dec29 = activity.Single(d => d.Date == new DateOnly(2026, 12, 29));
        Assert.Equal(600, dec29.TotalSeconds);
        Assert.Equal(1, dec29.SessionCount);
    }

    [Fact]
    public void GetTopGamesByPeriod_RanksAndComputesShareRatioAcrossAllTimeframes()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Sprint Game",
            ExePath = @"C:\Games\Sprint\sprint.exe",
            ExeName = "sprint.exe"
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Monthly Game",
            ExePath = @"C:\Games\Monthly\monthly.exe",
            ExeName = "monthly.exe"
        });
        var g3 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Legacy Offset Game",
            ExePath = @"C:\Games\Legacy\legacy.exe",
            ExeName = "legacy.exe",
            ManualOffsetSeconds = 10000
        });

        _ = scope.Db.AddManualSession(g1, now.AddDays(-1), 3000, utcNow: now);
        _ = scope.Db.AddManualSession(g2, now.AddDays(-2), 1000, utcNow: now);
        _ = scope.Db.AddManualSession(g2, now.AddDays(-12), 5000, utcNow: now);

        var top7 = scope.Db.GetTopGamesByPeriod(TimeframePeriod.Last7Days, limit: 10, includeHidden: false, utcNow: now);
        Assert.Equal(2, top7.Count);
        Assert.Equal(g1, top7[0].GameId);
        Assert.Equal(3000, top7[0].DurationSeconds);
        Assert.Equal(0.75, top7[0].ShareRatio, precision: 4);
        Assert.Equal(g2, top7[1].GameId);
        Assert.Equal(0.25, top7[1].ShareRatio, precision: 4);

        var top30 = scope.Db.GetTopGamesByPeriod(TimeframePeriod.Last30Days, limit: 10, includeHidden: false, utcNow: now);
        Assert.Equal(2, top30.Count);
        Assert.Equal(g2, top30[0].GameId);
        Assert.Equal(6000, top30[0].DurationSeconds);
        Assert.Equal(2, top30[0].SessionCount);
        Assert.Equal(6000.0 / 9000.0, top30[0].ShareRatio, precision: 4);

        var topAll = scope.Db.GetTopGamesByPeriod(TimeframePeriod.AllTime, limit: 2, includeHidden: false, utcNow: now);
        Assert.Equal(2, topAll.Count);
        Assert.Equal(g3, topAll[0].GameId);
        Assert.Equal(10000, topAll[0].DurationSeconds);
        Assert.Equal(10000.0 / 19000.0, topAll[0].ShareRatio, precision: 4);
        Assert.Equal(g2, topAll[1].GameId);
        Assert.Equal(6000.0 / 19000.0, topAll[1].ShareRatio, precision: 4);
    }

    [Fact]
    public void OverviewQueries_RespectIncludeHiddenAcrossStatsHeatmapTopGamesAndRecentFeed()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var visibleId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Visible Game",
            ExePath = @"C:\Games\Vis\vis.exe",
            ExeName = "vis.exe",
            IsHidden = false
        });
        var hiddenId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Secret Game",
            ExePath = @"C:\Games\Secret\secret.exe",
            ExeName = "secret.exe",
            ManualOffsetSeconds = 5000,
            IsHidden = true
        });

        _ = scope.Db.AddManualSession(visibleId, now.AddDays(-1), 1200, utcNow: now);
        _ = scope.Db.AddManualSession(hiddenId, now.AddHours(-4), 3600, utcNow: now);

        var statsExcl = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: now, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(1200, statsExcl.TotalPlaytimeSeconds);
        Assert.Equal(1, statsExcl.TotalSessionCount);
        Assert.Equal(1, statsExcl.PlayedGamesCount);

        var statsIncl = scope.Db.GetGlobalOverviewStats(includeHidden: true, utcNow: now, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(9800, statsIncl.TotalPlaytimeSeconds);
        Assert.Equal(2, statsIncl.TotalSessionCount);
        Assert.Equal(2, statsIncl.PlayedGamesCount);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var heatExcl = scope.Db.GetDailyActivity(today.AddDays(-2), today, includeHidden: false, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(0, heatExcl.Single(d => d.Date == today).TotalSeconds);

        var heatIncl = scope.Db.GetDailyActivity(today.AddDays(-2), today, includeHidden: true, localTimeZone: TimeZoneInfo.Utc);
        Assert.Equal(3600, heatIncl.Single(d => d.Date == today).TotalSeconds);

        var topExcl = scope.Db.GetTopGamesByPeriod(TimeframePeriod.AllTime, 10, includeHidden: false, utcNow: now);
        Assert.Single(topExcl);
        Assert.Equal(visibleId, topExcl[0].GameId);

        var topIncl = scope.Db.GetTopGamesByPeriod(TimeframePeriod.AllTime, 10, includeHidden: true, utcNow: now);
        Assert.Equal(2, topIncl.Count);

        var feedExcl = scope.Db.GetRecentSessionsAcrossGames(15, includeHidden: false);
        Assert.Single(feedExcl);
        Assert.Equal("Visible Game", feedExcl[0].GameName);

        var feedIncl = scope.Db.GetRecentSessionsAcrossGames(15, includeHidden: true);
        Assert.Equal(2, feedIncl.Count);
        Assert.Equal("Secret Game", feedIncl[0].GameName);
    }

    [Fact]
    public void GetRecentSessionsAcrossGames_ReturnsNewestFirstWithAccurateGameNames()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

        var g1 = scope.Db.InsertGame(new Game
        {
            DisplayName = "First Title",
            ExePath = @"C:\Games\T1\t1.exe",
            ExeName = "t1.exe"
        });
        var g2 = scope.Db.InsertGame(new Game
        {
            DisplayName = "Second Title",
            ExePath = @"C:\Games\T2\t2.exe",
            ExeName = "t2.exe"
        });

        var s1 = scope.Db.AddManualSession(g1, now.AddHours(-5), 600, utcNow: now);
        var s2 = scope.Db.AddManualSession(g2, now.AddHours(-2), 1200, utcNow: now);
        var s3 = scope.Db.InsertOpenSession(g1, now.AddMinutes(-20));
        Assert.True(scope.Db.CheckpointSession(s3, g1, 1200, now));

        var feed = scope.Db.GetRecentSessionsAcrossGames(limit: 2, includeHidden: false);
        Assert.Equal(2, feed.Count);

        Assert.Equal(s3, feed[0].SessionId);
        Assert.Equal(g1, feed[0].GameId);
        Assert.Equal("First Title", feed[0].GameName);
        Assert.True(feed[0].IsOpen);
        Assert.Null(feed[0].EndReason);

        Assert.Equal(s2, feed[1].SessionId);
        Assert.Equal(g2, feed[1].GameId);
        Assert.Equal("Second Title", feed[1].GameName);
        Assert.False(feed[1].IsOpen);
        Assert.Equal(SessionEndReason.Manual, feed[1].EndReason);

        var fullFeed = scope.Db.GetRecentSessionsAcrossGames(limit: 15, includeHidden: false);
        Assert.Equal(3, fullFeed.Count);
        Assert.Equal(s1, fullFeed[2].SessionId);
    }
}

using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class LiveTickInvariantTests
{
    [Fact]
    public void OpenSessionWithHeartbeat_NeverDoubleCounts_AndMaintainsParityAcrossAllAggregates()
    {
        using var scope = new TempDbScope();
        var startUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var nowUtc = startUtc.AddMinutes(12);

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Live Chrono Game",
            ExePath = @"C:\Games\Chrono\chrono.exe",
            ExeName = "chrono.exe",
            ManualOffsetSeconds = 1800
        });

        scope.Db.AddManualSession(gameId, startUtc.AddDays(-2), 3600, utcNow: nowUtc);

        var openSessionId = scope.Db.InsertOpenSession(gameId, startUtc);
        Assert.True(scope.Db.CheckpointSession(openSessionId, gameId, durationSeconds: 660, endedAtUtc: startUtc.AddSeconds(660)));

        var overview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: nowUtc, localTimeZone: TimeZoneInfo.Utc);
        var library = scope.Db.GetLibrarySummary(includeHidden: false, utcNow: nowUtc);
        var summaries = scope.Db.GetGameSummaries(includeHidden: false, utcNow: nowUtc);
        var detail = scope.Db.GetGameDetailStats(gameId, nowUtc);
        var recap = scope.Db.GetPeriodRecap(
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 31),
            includeHidden: false,
            localTimeZone: TimeZoneInfo.Utc,
            utcNow: nowUtc);

        const long expectedRecorded = 3600 + 720;
        const long expectedTotal = expectedRecorded + 1800;

        Assert.Equal(expectedRecorded, overview.TotalRecordedSeconds);
        Assert.Equal(expectedTotal, overview.TotalPlaytimeSeconds);
        Assert.Equal(expectedRecorded, overview.Last7DaysSeconds);
        Assert.Equal(expectedRecorded, overview.Last30DaysSeconds);
        Assert.True(overview.Last7DaysSeconds <= overview.TotalPlaytimeSeconds);

        Assert.Equal(overview.TotalPlaytimeSeconds, library.TotalSeconds);
        Assert.Equal(expectedRecorded, Assert.Single(summaries).RecordedSeconds);
        Assert.Equal(expectedTotal, Assert.Single(summaries).TotalSeconds);

        Assert.Equal(expectedRecorded, detail.RecordedSeconds);
        Assert.Equal(expectedRecorded, detail.Last7DaysSeconds);
        Assert.Equal(expectedRecorded, recap.TotalSeconds);
    }

    [Fact]
    public void OpenSessionWhenStoredDurationExceedsWallClock_UsesMaxWithoutDoubleCounting()
    {
        using var scope = new TempDbScope();
        var startUtc = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var nowUtc = startUtc.AddSeconds(120);

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Clock Skew Game",
            ExePath = @"C:\Games\Skew\skew.exe",
            ExeName = "skew.exe"
        });

        var openSessionId = scope.Db.InsertOpenSession(gameId, startUtc);
        Assert.True(scope.Db.CheckpointSession(openSessionId, gameId, durationSeconds: 300, endedAtUtc: startUtc.AddSeconds(300)));

        var effective = TactusDb.GetEffectiveSessionDurationSeconds(300, startUtc, isOpen: true, nowUtc);
        Assert.Equal(300, effective);

        var overview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: nowUtc, localTimeZone: TimeZoneInfo.Utc);
        var library = scope.Db.GetLibrarySummary(includeHidden: false, utcNow: nowUtc);
        var detail = scope.Db.GetGameDetailStats(gameId, nowUtc);
        var recap = scope.Db.GetPeriodRecap(
            new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 31),
            includeHidden: false,
            localTimeZone: TimeZoneInfo.Utc,
            utcNow: nowUtc);

        Assert.Equal(300, overview.TotalRecordedSeconds);
        Assert.Equal(300, overview.Last7DaysSeconds);
        Assert.Equal(300, library.TotalSeconds);
        Assert.Equal(300, detail.RecordedSeconds);
        Assert.Equal(300, recap.TotalSeconds);
        Assert.True(overview.Last7DaysSeconds <= overview.TotalPlaytimeSeconds);
        Assert.Equal(overview.TotalPlaytimeSeconds, library.TotalSeconds);
    }

    [Fact]
    public void OpenSessionHeartbeatAdvances_Overview7DNeverExceedsAllTimeOrLibraryFooter()
    {
        using var scope = new TempDbScope();
        var startUtc = new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Advancing Heartbeat",
            ExePath = @"C:\Games\Advance\advance.exe",
            ExeName = "advance.exe"
        });

        var openSessionId = scope.Db.InsertOpenSession(gameId, startUtc);

        for (int minute = 1; minute <= 5; minute++)
        {
            var heartbeatSec = minute * 60 - 15;
            Assert.True(scope.Db.CheckpointSession(openSessionId, gameId, heartbeatSec, startUtc.AddSeconds(heartbeatSec)));

            var tickUtc = startUtc.AddMinutes(minute);
            var overview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: tickUtc, localTimeZone: TimeZoneInfo.Utc);
            var library = scope.Db.GetLibrarySummary(includeHidden: false, utcNow: tickUtc);

            Assert.Equal(minute * 60L, overview.Last7DaysSeconds);
            Assert.Equal(minute * 60L, overview.TotalPlaytimeSeconds);
            Assert.Equal(overview.TotalPlaytimeSeconds, library.TotalSeconds);
            Assert.True(overview.Last7DaysSeconds <= overview.TotalPlaytimeSeconds);
        }
    }
}

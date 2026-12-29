using Tactus.Core;
using Xunit;

namespace Tactus.Core.Tests;

public sealed class GameStatsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly TactusDb _db;

    public GameStatsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "TactusStatsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _db = new TactusDb(Path.Combine(_tempDir, "tactus.db"));
        _db.Initialize();
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void GetGameSummaries_AggregatesRecordedOffsetPlayingAndHiddenFilter()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var g1 = _db.InsertGame(new Game
        {
            DisplayName = "Game One",
            ExePath = @"C:\Games\One\one.exe",
            ExeName = "one.exe",
            ManualOffsetSeconds = 600,
            CreatedAtUtc = now.AddDays(-10)
        });
        var g2 = _db.InsertGame(new Game
        {
            DisplayName = "Hidden Game",
            ExePath = @"C:\Games\Two\two.exe",
            ExeName = "two.exe",
            IsHidden = true,
            CreatedAtUtc = now.AddDays(-5)
        });

        var s1 = _db.InsertOpenSession(g1, now.AddHours(-3));
        _db.CloseSession(s1, g1, 1800, now.AddHours(-2), SessionEndReason.Normal);

        var s2 = _db.InsertOpenSession(g1, now.AddMinutes(-20));
        _db.CheckpointSession(s2, g1, 1200, now);

        var visibleOnly = _db.GetGameSummaries(includeHidden: false);
        Assert.Single(visibleOnly);
        Assert.Equal(g1, visibleOnly[0].Game.Id);
        Assert.Equal(3000, visibleOnly[0].RecordedSeconds);
        Assert.Equal(3600, visibleOnly[0].TotalSeconds);
        Assert.Equal(now, visibleOnly[0].LastPlayedUtc);
        Assert.True(visibleOnly[0].IsCurrentlyPlaying);

        var all = _db.GetGameSummaries(includeHidden: true);
        Assert.Equal(2, all.Count);
        var hiddenSummary = all.Single(x => x.Game.Id == g2);
        Assert.Equal(0, hiddenSummary.RecordedSeconds);
        Assert.Null(hiddenSummary.LastPlayedUtc);
        Assert.False(hiddenSummary.IsCurrentlyPlaying);
    }

    [Fact]
    public void GetGameDetailStats_And_GetRecentSessions_ComputeWindowsAndOrdering()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var gameId = _db.InsertGame(new Game
        {
            DisplayName = "Chronicles",
            ExePath = @"C:\Games\Chronicles\game.exe",
            ExeName = "game.exe",
            CreatedAtUtc = now.AddDays(-60)
        });

        var oldSession = _db.InsertOpenSession(gameId, now.AddDays(-45));
        _db.CloseSession(oldSession, gameId, 3600, now.AddDays(-45).AddHours(1), SessionEndReason.Normal);

        var monthSession = _db.InsertOpenSession(gameId, now.AddDays(-15));
        _db.CloseSession(monthSession, gameId, 1200, now.AddDays(-15).AddMinutes(20), SessionEndReason.Normal);

        var weekSession = _db.InsertOpenSession(gameId, now.AddDays(-2));
        _db.CloseSession(weekSession, gameId, 600, now.AddDays(-2).AddMinutes(10), SessionEndReason.SystemSuspend);

        var stats = _db.GetGameDetailStats(gameId, now);
        Assert.Equal(5400, stats.RecordedSeconds);
        Assert.Equal(3, stats.SessionCount);
        Assert.Equal(1800, stats.AverageSessionSeconds);
        Assert.Equal(3600, stats.LongestSessionSeconds);
        Assert.Equal(600, stats.Last7DaysSeconds);
        Assert.Equal(1800, stats.Last30DaysSeconds);
        Assert.Equal(now.AddDays(-45), stats.FirstPlayedUtc);
        Assert.Equal(now.AddDays(-2).AddMinutes(10), stats.LastPlayedUtc);
        Assert.False(stats.IsCurrentlyPlaying);

        var recent = _db.GetRecentSessions(gameId, limit: 2);
        Assert.Equal(2, recent.Count);
        Assert.Equal(weekSession, recent[0].Id);
        Assert.Equal(monthSession, recent[1].Id);
    }
}

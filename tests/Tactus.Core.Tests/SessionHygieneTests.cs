using Xunit;

namespace Tactus.Core.Tests;

public sealed class SessionHygieneTests
{
    [Fact]
    public void DeleteClosedSession_RemovesClosedSessionAndUpdatesStatsAccurately()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hygiene Test Game",
            ExePath = @"C:\Games\Hygiene\hygiene.exe",
            ExeName = "hygiene.exe"
        });

        var s1 = scope.Db.InsertOpenSession(gameId, now.AddDays(-10));
        Assert.True(scope.Db.CloseSession(s1, gameId, 1800, now.AddDays(-10).AddSeconds(1800), SessionEndReason.Normal));

        var s2 = scope.Db.InsertOpenSession(gameId, now.AddDays(-2));
        Assert.True(scope.Db.CloseSession(s2, gameId, 7200, now.AddDays(-2).AddSeconds(7200), SessionEndReason.Normal));

        var s3 = scope.Db.InsertOpenSession(gameId, now.AddHours(-3));
        Assert.True(scope.Db.CloseSession(s3, gameId, 600, now.AddHours(-3).AddSeconds(600), SessionEndReason.SystemSuspend));

        Assert.True(scope.Db.DeleteClosedSession(s2));
        Assert.False(scope.Db.DeleteClosedSession(s2));
        Assert.Null(scope.Db.GetSessionById(s2));

        var stats = scope.Db.GetGameDetailStats(gameId, now);
        Assert.Equal(2, stats.SessionCount);
        Assert.Equal(2400, stats.RecordedSeconds);
        Assert.Equal(1200, stats.AverageSessionSeconds);
        Assert.Equal(1800, stats.LongestSessionSeconds);
        Assert.Equal(600, stats.Last7DaysSeconds);
        Assert.Equal(2400, stats.Last30DaysSeconds);
        Assert.Equal(now.AddDays(-10), stats.FirstPlayedUtc);
        Assert.Equal(now.AddHours(-3).AddSeconds(600), stats.LastPlayedUtc);
    }

    [Fact]
    public void DeleteClosedSession_RejectsOpenSessionAndKeepsRowIntact()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Active Game",
            ExePath = @"C:\Games\Active\active.exe",
            ExeName = "active.exe"
        });

        var openSessionId = scope.Db.InsertOpenSession(gameId, now.AddMinutes(-15));
        Assert.True(scope.Db.CheckpointSession(openSessionId, gameId, 900, now));

        Assert.False(scope.Db.DeleteClosedSession(openSessionId));

        var persisted = scope.Db.GetSessionById(openSessionId);
        Assert.NotNull(persisted);
        Assert.True(persisted!.IsOpen);
        Assert.Equal(900, persisted.DurationSeconds);
        Assert.Null(persisted.EndReason);
    }

    [Fact]
    public void AddManualSession_PersistsAsManualAndContributesToStatsWindows()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Manual Log Game",
            ExePath = @"C:\Games\Manual\manual.exe",
            ExeName = "manual.exe",
            ManualOffsetSeconds = 600
        });

        var recentStart = now.AddDays(-3);
        var recentId = scope.Db.AddManualSession(gameId, recentStart, 3600, utcNow: now);

        var olderStart = now.AddDays(-20);
        var olderId = scope.Db.AddManualSession(gameId, olderStart, 1800, utcNow: now);

        var ancientStart = now.AddDays(-45);
        _ = scope.Db.AddManualSession(gameId, ancientStart, 900, utcNow: now);

        var recentSession = scope.Db.GetSessionById(recentId);
        Assert.NotNull(recentSession);
        Assert.False(recentSession!.IsOpen);
        Assert.Equal(SessionEndReason.Manual, recentSession.EndReason);
        Assert.Equal(recentStart, recentSession.StartedAtUtc);
        Assert.Equal(recentStart.AddSeconds(3600), recentSession.EndedAtUtc);
        Assert.Equal(3600, recentSession.DurationSeconds);

        var olderSession = scope.Db.GetSessionById(olderId);
        Assert.NotNull(olderSession);
        Assert.Equal(SessionEndReason.Manual, olderSession!.EndReason);

        var stats = scope.Db.GetGameDetailStats(gameId, now);
        Assert.Equal(3, stats.SessionCount);
        Assert.Equal(6300, stats.RecordedSeconds);
        Assert.Equal(3600, stats.Last7DaysSeconds);
        Assert.Equal(5400, stats.Last30DaysSeconds);

        var summary = Assert.Single(scope.Db.GetGameSummaries());
        Assert.Equal(6300, summary.RecordedSeconds);
        Assert.Equal(6900, summary.TotalSeconds);
    }

    [Fact]
    public void AddManualSession_RejectsInvalidDurationFutureTimestampOrMissingGame()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Validation Game",
            ExePath = @"C:\Games\Valid\valid.exe",
            ExeName = "valid.exe"
        });

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.AddManualSession(gameId, now.AddHours(-1), 0, utcNow: now));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.AddManualSession(gameId, now.AddHours(-1), -60, utcNow: now));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.AddManualSession(gameId, now.AddHours(-1), 86401, utcNow: now));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.AddManualSession(gameId, now.AddMinutes(6), 600, utcNow: now));
        Assert.Throws<KeyNotFoundException>(() => scope.Db.AddManualSession(99999, now.AddHours(-1), 600, utcNow: now));

        var withinToleranceId = scope.Db.AddManualSession(gameId, now.AddMinutes(4), 86400, utcNow: now);
        Assert.True(withinToleranceId > 0);
    }

    [Fact]
    public void GetSessionsForGame_PaginatesNewestFirstWithExactSlices()
    {
        using var scope = new TempDbScope();
        var baseTime = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Paged Game",
            ExePath = @"C:\Games\Paged\paged.exe",
            ExeName = "paged.exe"
        });

        var createdIds = new List<long>();
        for (int i = 0; i < 25; i++)
        {
            var id = scope.Db.AddManualSession(gameId, baseTime.AddHours(i), 600 + i, utcNow: baseTime.AddDays(30));
            createdIds.Add(id);
        }

        var page1 = scope.Db.GetSessionsForGame(gameId, limit: 10, offset: 0);
        var page2 = scope.Db.GetSessionsForGame(gameId, limit: 10, offset: 10);
        var page3 = scope.Db.GetSessionsForGame(gameId, limit: 10, offset: 20);
        var page4 = scope.Db.GetSessionsForGame(gameId, limit: 10, offset: 30);

        Assert.Equal(10, page1.Count);
        Assert.Equal(10, page2.Count);
        Assert.Equal(5, page3.Count);
        Assert.Empty(page4);

        var expectedOrder = createdIds.AsEnumerable().Reverse().ToList();
        var actualOrder = page1.Concat(page2).Concat(page3).Select(s => s.Id).ToList();
        Assert.Equal(expectedOrder, actualOrder);

        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.GetSessionsForGame(gameId, limit: 0, offset: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => scope.Db.GetSessionsForGame(gameId, limit: 10, offset: -1));
    }

    [Fact]
    public void BackupService_RoundTripsManualSessionEndReason()
    {
        using var scope = new TempDbScope();
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Backup Manual Game",
            ExePath = @"C:\Games\BackupManual\bm.exe",
            ExeName = "bm.exe"
        });
        var sessionId = scope.Db.AddManualSession(gameId, now.AddHours(-2), 1200, utcNow: now);

        var backupPath = Path.Combine(scope.Paths.DataDirectory, "manual-backup.json");
        var backup = new BackupService(scope.Db, new FakeSystemClock(now));
        backup.Export(backupPath);

        using var targetScope = new TempDbScope();
        var targetBackup = new BackupService(targetScope.Db, new FakeSystemClock(now));
        targetBackup.Import(backupPath);

        var imported = targetScope.Db.GetSessionById(sessionId);
        Assert.NotNull(imported);
        Assert.False(imported!.IsOpen);
        Assert.Equal(SessionEndReason.Manual, imported.EndReason);
        Assert.Equal(1200, imported.DurationSeconds);
    }
}

using Xunit;

namespace Tactus.Core.Tests;

public sealed class V06DaemonPrecisionTests
{
    private static readonly IReadOnlySet<long> EmptyGames = new HashSet<long>();

    private static long InsertGame(TactusDb db, string name, string exeName, DateTimeOffset createdUtc) =>
        db.InsertGame(new Game
        {
            DisplayName = name,
            ExePath = $@"C:\Games\{name}\{exeName}",
            ExeName = exeName,
            CreatedAtUtc = createdUtc
        });

    [Fact]
    public void SystemSuspend_ClosesAllOpenSessionsWithSystemSuspend_AndBlocksNewSessionsWhileSuspended()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(10));
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var gameA = InsertGame(scope.Db, "PES 2018", "pes2018.exe", system.UtcNow);
        var gameB = InsertGame(scope.Db, "Hades", "hades.exe", system.UtcNow);

        var closedEvents = new List<ClosedSessionInfo>();
        var tracker = new SessionTracker(scope.Db, unbiased, system);
        tracker.SessionClosed += closedEvents.Add;

        tracker.ProcessTick(new HashSet<long> { gameA, gameB });
        unbiased.Advance(TimeSpan.FromSeconds(15));
        system.Advance(TimeSpan.FromSeconds(15));
        tracker.ProcessTick(new HashSet<long> { gameA, gameB });

        tracker.OnSystemSuspend();
        Assert.True(tracker.IsSuspended);
        Assert.Equal(0, tracker.ActiveSessionCount);
        Assert.Equal(2, closedEvents.Count);
        Assert.All(closedEvents, ev => Assert.Equal(SessionEndReason.SystemSuspend, ev.EndReason));

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(new HashSet<long> { gameA, gameB });
        Assert.Equal(0, tracker.ActiveSessionCount);

        var sessionsA = scope.Db.GetSessionsByGameId(gameA);
        var sessionsB = scope.Db.GetSessionsByGameId(gameB);
        Assert.Single(sessionsA);
        Assert.Single(sessionsB);
        Assert.Equal(SessionEndReason.SystemSuspend, sessionsA[0].EndReason);
        Assert.Equal(SessionEndReason.SystemSuspend, sessionsB[0].EndReason);
    }

    [Fact]
    public void SystemResume_RestoresTrackingOnNextPollTick()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var gameId = InsertGame(scope.Db, "Balatro", "balatro.exe", system.UtcNow);

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);
        unbiased.Advance(TimeSpan.FromSeconds(12));
        system.Advance(TimeSpan.FromSeconds(12));
        tracker.ProcessTick(active);

        tracker.OnSystemSuspend();
        system.Advance(TimeSpan.FromHours(6));
        unbiased.Advance(TimeSpan.FromSeconds(5));

        tracker.OnSystemResume();
        Assert.False(tracker.IsSuspended);

        tracker.ProcessTick(active);
        Assert.Equal(1, tracker.ActiveSessionCount);

        unbiased.Advance(TimeSpan.FromSeconds(14));
        system.Advance(TimeSpan.FromSeconds(14));
        tracker.ProcessTick(active);
        tracker.ProcessTick(EmptyGames);

        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(2, sessions.Count);
        Assert.Equal(12, sessions[0].DurationSeconds);
        Assert.Equal(SessionEndReason.SystemSuspend, sessions[0].EndReason);
        Assert.Equal(14, sessions[1].DurationSeconds);
        Assert.Equal(SessionEndReason.Normal, sessions[1].EndReason);
    }

    [Fact]
    public void HeartbeatClockJumpGuard_ModernStandbyOver5Min_ClosesAtLastHealthyTickWithoutInflatingSleep()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(100));
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 30, 22, 0, 0, TimeSpan.Zero));
        var gameId = InsertGame(scope.Db, "Elden Ring", "eldenring.exe", system.UtcNow);

        var closedEvents = new List<ClosedSessionInfo>();
        var tracker = new SessionTracker(scope.Db, unbiased, system);
        tracker.SessionClosed += closedEvents.Add;
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);
        for (int i = 0; i < 4; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(10));
            system.Advance(TimeSpan.FromSeconds(10));
            tracker.ProcessTick(active);
        }

        var lastHealthyUtc = system.UtcNow;

        system.Advance(TimeSpan.FromHours(8));
        unbiased.Advance(TimeSpan.FromMinutes(3));
        tracker.ProcessTick(active);

        Assert.Single(closedEvents);
        Assert.Equal(SessionEndReason.SystemSuspend, closedEvents[0].EndReason);
        Assert.Equal(40, closedEvents[0].DurationSeconds);

        unbiased.Advance(TimeSpan.FromSeconds(15));
        system.Advance(TimeSpan.FromSeconds(15));
        tracker.ProcessTick(active);
        tracker.ProcessTick(EmptyGames);

        var sessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(2, sessions.Count);
        Assert.False(sessions[0].IsOpen);
        Assert.Equal(SessionEndReason.SystemSuspend, sessions[0].EndReason);
        Assert.Equal(40, sessions[0].DurationSeconds);
        Assert.Equal(lastHealthyUtc, sessions[0].EndedAtUtc);

        Assert.False(sessions[1].IsOpen);
        Assert.Equal(SessionEndReason.Normal, sessions[1].EndReason);
        Assert.Equal(15, sessions[1].DurationSeconds);
    }

    [Fact]
    public void OverlayPositionCalculator_ComputesAllFourCornersAccuratelyOnPrimaryMonitor()
    {
        const int left = 0, top = 0, right = 1920, bottom = 1040;
        const int width = 300, height = 44, margin = 20;

        Assert.Equal((1600, 20), OverlayPositionCalculator.Compute(left, top, right, bottom, width, height, margin, OverlayCorner.TopRight));
        Assert.Equal((20, 20), OverlayPositionCalculator.Compute(left, top, right, bottom, width, height, margin, OverlayCorner.TopLeft));
        Assert.Equal((1600, 976), OverlayPositionCalculator.Compute(left, top, right, bottom, width, height, margin, OverlayCorner.BottomRight));
        Assert.Equal((20, 976), OverlayPositionCalculator.Compute(left, top, right, bottom, width, height, margin, OverlayCorner.BottomLeft));
    }

    [Fact]
    public void OverlayPositionCalculator_HandlesNegativeSecondaryMonitor_PositiveOffset_AndOversizedPill()
    {
        Assert.Equal((-320, 20), OverlayPositionCalculator.Compute(-1920, 0, 0, 1040, 300, 44, 20, OverlayCorner.TopRight));
        Assert.Equal((-1900, 976), OverlayPositionCalculator.Compute(-1920, 0, 0, 1040, 300, 44, 20, OverlayCorner.BottomLeft));

        Assert.Equal((3520, 976), OverlayPositionCalculator.Compute(1920, 0, 3840, 1040, 300, 44, 20, OverlayCorner.BottomRight));
        Assert.Equal((1940, 20), OverlayPositionCalculator.Compute(1920, 0, 3840, 1040, 300, 44, 20, OverlayCorner.TopLeft));

        Assert.Equal((100, 50), OverlayPositionCalculator.Compute(100, 50, 300, 120, 500, 200, 20, OverlayCorner.BottomRight));
    }

    [Fact]
    public void OverlayTextFormatter_FormatsStartEndAndPreview_AndTruncatesLongTitles()
    {
        var startShort = OverlayTextFormatter.FormatStartText("PES 2018");
        Assert.Equal("Tracking PES 2018", startShort);

        var longTitle = "The Legend of Super Long Subtitle Collector's Definitive Edition";
        var startLong = OverlayTextFormatter.FormatStartText(longTitle, maxTitleLength: 24);
        Assert.StartsWith("Tracking ", startLong);
        Assert.EndsWith("...", startLong);
        Assert.True(startLong.Length <= "Tracking ".Length + 24);

        var endText = OverlayTextFormatter.FormatEndText("PES 2018", sessionSeconds: 2100, totalGameSeconds: 4320);
        Assert.Equal("PES 2018 \u2022 +35m (Total 1h 12m)", endText);

        var endLong = OverlayTextFormatter.FormatEndText(longTitle, sessionSeconds: 45, totalGameSeconds: 3600, maxTitleLength: 20);
        Assert.Contains("...", endLong);
        Assert.Contains("+45s (Total 1h)", endLong);

        Assert.Equal("Start + End \u2022 Top-Right", OverlayTextFormatter.FormatDiagnosticsSummary(true, true, OverlayCorner.TopRight));
        Assert.Equal("Start Only \u2022 Bottom-Left", OverlayTextFormatter.FormatDiagnosticsSummary(true, false, OverlayCorner.BottomLeft));
        Assert.Equal("Disabled", OverlayTextFormatter.FormatDiagnosticsSummary(false, false, OverlayCorner.TopLeft));
    }

    [Fact]
    public void AppSettings_SessionEndOverlayAndCorner_PersistWithSafeDefaultsAndFallback()
    {
        using var scope = new TempDbScope();

        Assert.Equal(TactusDb.CurrentSchemaVersion, scope.Db.GetSchemaVersion());
        Assert.True(scope.Db.IsSessionEndOverlayEnabled());
        Assert.Equal(OverlayCorner.TopRight, scope.Db.GetOverlayCorner());

        scope.Db.SetSessionEndOverlayEnabled(false);
        scope.Db.SetOverlayCorner(OverlayCorner.BottomLeft);

        using (var reopened = new TactusDb(scope.Db.DatabasePath))
        {
            Assert.False(reopened.IsSessionEndOverlayEnabled());
            Assert.Equal(OverlayCorner.BottomLeft, reopened.GetOverlayCorner());
            reopened.SetSetting(TactusDb.OverlayCornerSettingKey, "InvalidCornerValue");
        }

        Assert.Equal(OverlayCorner.TopRight, scope.Db.GetOverlayCorner());
    }

    [Fact]
    public void SystemSuspendSessions_AreFullyCompatibleWithSchemaV7_Overview_AndDossierStats()
    {
        using var scope = new TempDbScope();
        var nowUtc = new DateTimeOffset(2026, 12, 30, 14, 0, 0, TimeSpan.Zero);
        var gameId = InsertGame(scope.Db, "Celeste", "celeste.exe", nowUtc.AddDays(-1));

        var s1 = scope.Db.InsertOpenSession(gameId, nowUtc.AddHours(-2));
        Assert.True(scope.Db.CloseSession(s1, gameId, 1800, nowUtc.AddHours(-1).AddMinutes(-30), SessionEndReason.SystemSuspend));

        var s2 = scope.Db.InsertOpenSession(gameId, nowUtc.AddMinutes(-45));
        Assert.True(scope.Db.CloseSession(s2, gameId, 900, nowUtc.AddMinutes(-30), SessionEndReason.Normal));

        var detail = scope.Db.GetGameDetailStats(gameId, nowUtc);
        Assert.Equal(2700, detail.RecordedSeconds);
        Assert.Equal(2, detail.SessionCount);
        Assert.Equal(1800, detail.LongestSessionSeconds);

        var overview = scope.Db.GetGlobalOverviewStats(includeHidden: false, utcNow: nowUtc);
        Assert.Equal(2700, overview.TotalRecordedSeconds);
        Assert.Equal(2, overview.TotalSessionCount);

        var recent = scope.Db.GetRecentSessionsAcrossGames(limit: 5, includeHidden: false);
        Assert.Equal(2, recent.Count);
        Assert.Contains(recent, r => r.SessionId == s1 && r.EndReason == SessionEndReason.SystemSuspend);
    }
}

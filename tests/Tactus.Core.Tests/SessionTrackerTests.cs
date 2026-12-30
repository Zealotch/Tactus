using Xunit;

namespace Tactus.Core.Tests;

public sealed class SessionTrackerTests
{
    private static readonly IReadOnlySet<long> EmptyGames = new HashSet<long>();

    [Fact]
    public void NormalLifecycle_CheckpointsAt60Seconds_PreservesSubSecondPrecision_AndClosesNormal()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(100));
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Hades",
            ExePath = @"C:\Games\Hades\x64\Hades.exe",
            ExeName = "hades.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);
        var initialSessions = scope.Db.GetSessionsByGameId(gameId);
        var sessionId = Assert.Single(initialSessions).Id;
        Assert.Equal(0, initialSessions[0].DurationSeconds);
        Assert.True(initialSessions[0].IsOpen);

        var subTick = TimeSpan.FromMilliseconds(400);
        for (int i = 0; i < 149; i++)
        {
            unbiased.Advance(subTick);
            system.Advance(subTick);
            tracker.ProcessTick(active);
        }

        var beforeCheckpoint = scope.Db.GetSessionById(sessionId)!;
        Assert.Equal(0, beforeCheckpoint.DurationSeconds);
        Assert.True(beforeCheckpoint.IsOpen);
        Assert.Null(beforeCheckpoint.EndReason);

        unbiased.Advance(subTick);
        system.Advance(subTick);
        tracker.ProcessTick(active);

        var atCheckpoint = scope.Db.GetSessionById(sessionId)!;
        Assert.Equal(60, atCheckpoint.DurationSeconds);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 1, 0, TimeSpan.Zero), atCheckpoint.EndedAtUtc);
        Assert.True(atCheckpoint.IsOpen);

        for (int i = 0; i < 5; i++)
        {
            unbiased.Advance(TimeSpan.FromMilliseconds(600));
            system.Advance(TimeSpan.FromMilliseconds(600));
            tracker.ProcessTick(active);
        }

        Assert.Equal(60, scope.Db.GetSessionById(sessionId)!.DurationSeconds);

        tracker.ProcessTick(EmptyGames);

        var closed = scope.Db.GetSessionById(sessionId)!;
        Assert.False(closed.IsOpen);
        Assert.Equal(SessionEndReason.Normal, closed.EndReason);
        Assert.Equal(63, closed.DurationSeconds);
    }

    [Fact]
    public void Hibernate_WithSystemSuspendEvent_ClosesSessionWithout8HourSpike_AndResumesFresh()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 22, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Balatro",
            ExePath = @"C:\Games\Balatro\Balatro.exe",
            ExeName = "balatro.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);

        for (int i = 0; i < 3; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(10));
            system.Advance(TimeSpan.FromSeconds(10));
            tracker.ProcessTick(active);
        }

        var suspendTime = system.UtcNow;
        tracker.OnSystemSuspend();
        Assert.True(tracker.IsSuspended);
        Assert.Equal(0, tracker.ActiveSessionCount);

        system.Advance(TimeSpan.FromHours(8));
        unbiased.Advance(TimeSpan.FromSeconds(4));

        var sessionsAfterSuspend = scope.Db.GetSessionsByGameId(gameId);
        Assert.Single(sessionsAfterSuspend);
        Assert.False(sessionsAfterSuspend[0].IsOpen);
        Assert.Equal(SessionEndReason.SystemSuspend, sessionsAfterSuspend[0].EndReason);
        Assert.Equal(30, sessionsAfterSuspend[0].DurationSeconds);
        Assert.Equal(suspendTime, sessionsAfterSuspend[0].EndedAtUtc);

        tracker.OnSystemResume();
        Assert.False(tracker.IsSuspended);

        tracker.ProcessTick(active);
        var postResumeSessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(2, postResumeSessions.Count);
        Assert.True(postResumeSessions[1].IsOpen);
        Assert.Equal(0, postResumeSessions[1].DurationSeconds);

        unbiased.Advance(TimeSpan.FromSeconds(12));
        system.Advance(TimeSpan.FromSeconds(12));
        tracker.ProcessTick(active);
        tracker.ProcessTick(EmptyGames);

        var finalSessions = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(30, finalSessions[0].DurationSeconds);
        Assert.Equal(SessionEndReason.SystemSuspend, finalSessions[0].EndReason);
        Assert.Equal(12, finalSessions[1].DurationSeconds);
        Assert.Equal(SessionEndReason.Normal, finalSessions[1].EndReason);
    }

    [Fact]
    public void Hibernate_MissedSuspendEvent_ClampsSpikeStrictlyTo15Seconds_AndNegativeToZero()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(50));
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Celeste",
            ExePath = @"C:\Games\Celeste\Celeste.exe",
            ExeName = "celeste.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(active);

        unbiased.Advance(TimeSpan.FromHours(8));
        system.Advance(TimeSpan.FromMinutes(2));
        tracker.ProcessTick(active);

        unbiased.Set(unbiased.GetUnbiasedTime() - TimeSpan.FromSeconds(5));
        tracker.ProcessTick(active);

        tracker.ProcessTick(EmptyGames);

        var session = Assert.Single(scope.Db.GetSessionsByGameId(gameId));
        Assert.Equal(25, session.DurationSeconds);
        Assert.False(session.IsOpen);
        Assert.Equal(SessionEndReason.Normal, session.EndReason);
    }

    [Fact]
    public void CrashRecovery_ClosesOpenSessionsWithCrashRecovery_PreservingCheckpointValues()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Factorio",
            ExePath = @"C:\Games\Factorio\bin\x64\factorio.exe",
            ExeName = "factorio.exe",
            CreatedAtUtc = system.UtcNow
        });

        var crashedTracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };
        crashedTracker.ProcessTick(active);

        for (int i = 0; i < 4; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(15));
            system.Advance(TimeSpan.FromSeconds(15));
            crashedTracker.ProcessTick(active);
        }

        var checkpointTimestamp = system.UtcNow;

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        crashedTracker.ProcessTick(active);

        system.Advance(TimeSpan.FromHours(2));
        var freshTracker = new SessionTracker(scope.Db, unbiased, system);
        var recoveredCount = freshTracker.RecoverOpenSessions();

        Assert.Equal(1, recoveredCount);
        var recovered = Assert.Single(scope.Db.GetSessionsByGameId(gameId));
        Assert.False(recovered.IsOpen);
        Assert.Equal(SessionEndReason.CrashRecovery, recovered.EndReason);
        Assert.Equal(60, recovered.DurationSeconds);
        Assert.Equal(checkpointTimestamp, recovered.EndedAtUtc);
    }

    [Fact]
    public void ParallelSessions_TrackIndependently_AndExitingOneDoesNotInterruptOthers()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero));

        var gameA = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game A",
            ExePath = @"C:\Games\GameA\GameA.exe",
            ExeName = "gamea.exe",
            CreatedAtUtc = system.UtcNow
        });

        var gameB = scope.Db.InsertGame(new Game
        {
            DisplayName = "Game B",
            ExePath = @"C:\Games\GameB\GameB.exe",
            ExeName = "gameb.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);

        tracker.ProcessTick(new HashSet<long> { gameA });

        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(new HashSet<long> { gameA, gameB });

        for (int i = 0; i < 2; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(12));
            system.Advance(TimeSpan.FromSeconds(12));
            tracker.ProcessTick(new HashSet<long> { gameA, gameB });
        }

        tracker.ProcessTick(new HashSet<long> { gameA });

        var sessionB = Assert.Single(scope.Db.GetSessionsByGameId(gameB));
        Assert.False(sessionB.IsOpen);
        Assert.Equal(24, sessionB.DurationSeconds);
        Assert.Equal(SessionEndReason.Normal, sessionB.EndReason);

        for (int i = 0; i < 3; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(10));
            system.Advance(TimeSpan.FromSeconds(10));
            tracker.ProcessTick(new HashSet<long> { gameA });
        }

        tracker.OnAppShutdown();

        var sessionA = Assert.Single(scope.Db.GetSessionsByGameId(gameA));
        Assert.False(sessionA.IsOpen);
        Assert.Equal(64, sessionA.DurationSeconds);
        Assert.Equal(SessionEndReason.AppShutdown, sessionA.EndReason);
    }

    [Fact]
    public void SuspendResumeRace_TickWhileSuspendedIsIgnored_DoubleSuspendIsIdempotent_AndResumeStartsFresh()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.FromSeconds(10));
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Slay the Spire",
            ExePath = @"C:\Games\SlayTheSpire\SlayTheSpire.exe",
            ExeName = "slaythespire.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);
        unbiased.Advance(TimeSpan.FromSeconds(10));
        system.Advance(TimeSpan.FromSeconds(10));
        tracker.ProcessTick(active);

        tracker.OnSystemSuspend();
        Assert.True(tracker.IsSuspended);
        Assert.Equal(0, tracker.ActiveSessionCount);

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.OnSystemSuspend();
        Assert.True(tracker.IsSuspended);

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(active);

        Assert.Equal(0, tracker.ActiveSessionCount);
        var sessionsWhileSuspended = scope.Db.GetSessionsByGameId(gameId);
        var closedSession = Assert.Single(sessionsWhileSuspended);
        Assert.False(closedSession.IsOpen);
        Assert.Equal(SessionEndReason.SystemSuspend, closedSession.EndReason);
        Assert.Equal(10, closedSession.DurationSeconds);

        system.Advance(TimeSpan.FromHours(2));
        unbiased.Advance(TimeSpan.FromSeconds(7));
        tracker.OnSystemResume();
        Assert.False(tracker.IsSuspended);

        tracker.ProcessTick(active);
        Assert.Equal(1, tracker.ActiveSessionCount);
        var sessionsAfterResume = scope.Db.GetSessionsByGameId(gameId);
        Assert.Equal(2, sessionsAfterResume.Count);
        Assert.True(sessionsAfterResume[1].IsOpen);
        Assert.Equal(0, sessionsAfterResume[1].DurationSeconds);
    }

    [Fact]
    public void OrphanedSession_ExternallyDeletedInDb_DroppedFromRamOnCheckpoint_AndNextTickOpensFreshSession()
    {
        using var scope = new TempDbScope();
        var unbiased = new FakeUnbiasedClock(TimeSpan.Zero);
        var system = new FakeSystemClock(new DateTimeOffset(2026, 12, 29, 16, 0, 0, TimeSpan.Zero));

        var gameId = scope.Db.InsertGame(new Game
        {
            DisplayName = "Noita",
            ExePath = @"C:\Games\Noita\noita.exe",
            ExeName = "noita.exe",
            CreatedAtUtc = system.UtcNow
        });

        var tracker = new SessionTracker(scope.Db, unbiased, system);
        var active = new HashSet<long> { gameId };

        tracker.ProcessTick(active);
        var originalSessionId = Assert.Single(scope.Db.GetSessionsByGameId(gameId)).Id;

        for (int i = 0; i < 3; i++)
        {
            unbiased.Advance(TimeSpan.FromSeconds(15));
            system.Advance(TimeSpan.FromSeconds(15));
            tracker.ProcessTick(active);
        }

        using (var conn = scope.Db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM Sessions WHERE Id = @id;";
            cmd.Parameters.AddWithValue("@id", originalSessionId);
            cmd.ExecuteNonQuery();
        }

        unbiased.Advance(TimeSpan.FromSeconds(15));
        system.Advance(TimeSpan.FromSeconds(15));
        tracker.ProcessTick(active);

        Assert.Equal(0, tracker.ActiveSessionCount);
        Assert.Empty(scope.Db.GetSessionsByGameId(gameId));

        unbiased.Advance(TimeSpan.FromSeconds(5));
        system.Advance(TimeSpan.FromSeconds(5));
        tracker.ProcessTick(active);

        Assert.Equal(1, tracker.ActiveSessionCount);
        var reopened = Assert.Single(scope.Db.GetSessionsByGameId(gameId));
        Assert.NotEqual(originalSessionId, reopened.Id);
        Assert.True(reopened.IsOpen);
        Assert.Equal(0, reopened.DurationSeconds);
    }
}

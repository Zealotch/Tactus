using System.Runtime.ExceptionServices;

namespace Tactus.Core;

public readonly record struct ActiveSessionSnapshot(long GameId, long DurationSeconds);

/// <summary>
/// Tracks parallel active game sessions and persists checkpoints and session closures to SQLite.
/// </summary>
/// <remarks>
/// This class is not thread-safe. All calls (<see cref="ProcessTick"/>, <see cref="OnSystemSuspend"/>,
/// <see cref="OnSystemResume"/>, and <see cref="OnAppShutdown"/>) must be executed sequentially on a single
/// owner thread (such as the Win32 message loop in the Daemon).
/// </remarks>
public sealed class SessionTracker
{
    public static readonly TimeSpan MaxTickDelta = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(60);

    private readonly TactusDb _db;
    private readonly IUnbiasedClock _unbiasedClock;
    private readonly ISystemClock _systemClock;
    private readonly Dictionary<long, ActiveSession> _activeSessions = [];
    private TimeSpan? _lastUnbiasedTime;

    public SessionTracker(TactusDb db, IUnbiasedClock unbiasedClock, ISystemClock systemClock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _unbiasedClock = unbiasedClock ?? throw new ArgumentNullException(nameof(unbiasedClock));
        _systemClock = systemClock ?? throw new ArgumentNullException(nameof(systemClock));
        _lastUnbiasedTime = _unbiasedClock.GetUnbiasedTime();
    }

    public int ActiveSessionCount => _activeSessions.Count;
    public bool IsSuspended { get; private set; }
    public bool IsGloballyPaused { get; private set; }
    public IReadOnlySet<long> GetActiveGameIds() =>
        _activeSessions.Count == 0 ? EmptyGameIds : new HashSet<long>(_activeSessions.Keys);

    public IReadOnlyList<ActiveSessionSnapshot> GetActiveSessionSnapshots()
    {
        if (_activeSessions.Count == 0)
            return [];

        var list = new List<ActiveSessionSnapshot>(_activeSessions.Count);
        foreach (var (gameId, session) in _activeSessions)
            list.Add(new ActiveSessionSnapshot(gameId, session.WholeSeconds));
        list.Sort(static (a, b) => a.GameId.CompareTo(b.GameId));
        return list;
    }

    public void SetGlobalPause(bool paused)
    {
        if (paused == IsGloballyPaused)
            return;

        if (paused)
        {
            try
            {
                FlushAndCloseAll(SessionEndReason.Normal);
            }
            finally
            {
                IsGloballyPaused = true;
                _lastUnbiasedTime = null;
            }
        }
        else
        {
            IsGloballyPaused = false;
            _lastUnbiasedTime = null;
        }
    }

    private static readonly HashSet<long> EmptyGameIds = [];

    public void ProcessTick(IReadOnlySet<long> activeGameIds)
    {
        ArgumentNullException.ThrowIfNull(activeGameIds);

        if (IsSuspended || IsGloballyPaused)
            return;

        var currentUnbiased = _unbiasedClock.GetUnbiasedTime();
        var delta = ComputeClampedDelta(currentUnbiased);
        _lastUnbiasedTime = currentUnbiased;

        var nowUtc = _systemClock.UtcNow;
        List<long>? orphanedGameIds = null;

        if (_activeSessions.Count > 0)
        {
            List<long>? exitedGameIds = null;

            foreach (var (gameId, session) in _activeSessions)
            {
                if (activeGameIds.Contains(gameId))
                {
                    session.AccumulatedDuration += delta;
                    session.SinceLastCheckpoint += delta;

                    if (session.SinceLastCheckpoint >= CheckpointInterval)
                    {
                        if (_db.CheckpointSession(session.SessionId, gameId, session.WholeSeconds, nowUtc))
                        {
                            session.SinceLastCheckpoint = TimeSpan.Zero;
                        }
                        else
                        {
                            orphanedGameIds ??= [];
                            orphanedGameIds.Add(gameId);
                        }
                    }
                }
                else
                {
                    exitedGameIds ??= [];
                    exitedGameIds.Add(gameId);
                }
            }

            if (exitedGameIds is not null)
            {
                foreach (var exitedId in exitedGameIds)
                {
                    var session = _activeSessions[exitedId];
                    _db.CloseSession(session.SessionId, exitedId, session.WholeSeconds, nowUtc, SessionEndReason.Normal);
                    _activeSessions.Remove(exitedId);
                }
            }
        }

        foreach (var gameId in activeGameIds)
        {
            if (!_activeSessions.ContainsKey(gameId))
            {
                var sessionId = _db.InsertOpenSession(gameId, nowUtc);
                _activeSessions[gameId] = new ActiveSession(sessionId);
            }
        }

        if (orphanedGameIds is not null)
        {
            foreach (var orphanId in orphanedGameIds)
                _activeSessions.Remove(orphanId);
        }
    }

    public void OnSystemSuspend()
    {
        if (IsSuspended)
            return;

        try
        {
            FlushAndCloseAll(SessionEndReason.SystemSuspend);
        }
        finally
        {
            IsSuspended = true;
            _lastUnbiasedTime = null;
        }
    }

    public void OnSystemResume()
    {
        IsSuspended = false;
        _lastUnbiasedTime = null;
    }

    public void OnAppShutdown() => FlushAndCloseAll(SessionEndReason.AppShutdown);

    public int RecoverOpenSessions() => _db.RecoverOpenSessions();

    private void FlushAndCloseAll(SessionEndReason reason)
    {
        try
        {
            if (_activeSessions.Count == 0)
                return;

            var currentUnbiased = _unbiasedClock.GetUnbiasedTime();
            var delta = ComputeClampedDelta(currentUnbiased);
            var nowUtc = _systemClock.UtcNow;

            List<Exception>? errors = null;
            var snapshot = _activeSessions.ToArray();

            foreach (var (gameId, session) in snapshot)
            {
                session.AccumulatedDuration += delta;
                try
                {
                    _db.CloseSession(session.SessionId, gameId, session.WholeSeconds, nowUtc, reason);
                    _activeSessions.Remove(gameId);
                }
                catch (Exception ex)
                {
                    errors ??= [];
                    errors.Add(ex);
                }
            }

            if (errors is { Count: 1 })
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors is { Count: > 1 })
                throw new AggregateException("One or more sessions failed to close.", errors);
        }
        finally
        {
            _lastUnbiasedTime = null;
        }
    }

    private TimeSpan ComputeClampedDelta(TimeSpan currentUnbiased)
    {
        if (!_lastUnbiasedTime.HasValue)
            return TimeSpan.Zero;

        var rawDelta = currentUnbiased - _lastUnbiasedTime.Value;
        if (rawDelta < TimeSpan.Zero)
            return TimeSpan.Zero;
        if (rawDelta > MaxTickDelta)
            return MaxTickDelta;

        return rawDelta;
    }

    private sealed class ActiveSession(long sessionId)
    {
        public long SessionId { get; } = sessionId;
        public TimeSpan AccumulatedDuration { get; set; }
        public TimeSpan SinceLastCheckpoint { get; set; }
        public long WholeSeconds => AccumulatedDuration.Ticks / TimeSpan.TicksPerSecond;
    }
}

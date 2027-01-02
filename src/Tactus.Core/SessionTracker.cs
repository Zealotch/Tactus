using System.Runtime.ExceptionServices;

namespace Tactus.Core;

public readonly record struct ActiveSessionSnapshot(long GameId, long DurationSeconds);
public readonly record struct ClosedSessionInfo(long SessionId, long GameId, long DurationSeconds, SessionEndReason EndReason);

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
    public static readonly TimeSpan ClockJumpThreshold = TimeSpan.FromMinutes(5);

    private readonly TactusDb _db;
    private readonly IUnbiasedClock _unbiasedClock;
    private readonly ISystemClock _systemClock;
    private readonly SuspendGapDetector _suspendGapDetector;
    private readonly Dictionary<long, ActiveSession> _activeSessions = [];
    private readonly Dictionary<int, long> _suppressedPids = [];
    private TimeSpan? _lastUnbiasedTime;

    public event Action<ClosedSessionInfo>? SessionClosed;

    public SessionTracker(TactusDb db, IUnbiasedClock unbiasedClock, ISystemClock systemClock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _unbiasedClock = unbiasedClock ?? throw new ArgumentNullException(nameof(unbiasedClock));
        _systemClock = systemClock ?? throw new ArgumentNullException(nameof(systemClock));
        _suspendGapDetector = new SuspendGapDetector(
            _unbiasedClock,
            _systemClock,
            sleepGapThreshold: SuspendGapDetector.DefaultSleepGapThreshold,
            wallGapThreshold: ClockJumpThreshold);
        var initialUnbiased = _unbiasedClock.GetUnbiasedTime();
        var initialUtc = _systemClock.UtcNow;
        _lastUnbiasedTime = initialUnbiased;
        _suspendGapDetector.Reset(initialUtc, initialUnbiased);
    }

    public int ActiveSessionCount => _activeSessions.Count;
    public int SuppressedPidCount => _suppressedPids.Count;
    public bool IsPidSuppressed(int pid) => _suppressedPids.ContainsKey(pid);
    public bool IsSuspended { get; private set; }
    public bool IsGloballyPaused { get; private set; }
    public DateTimeOffset? LastActivePollUtc => _suspendGapDetector.LastActivePollUtc;
    public IReadOnlySet<long> GetActiveGameIds() =>
        _activeSessions.Count == 0 ? EmptyGameIds : new HashSet<long>(_activeSessions.Keys);

    public bool DiscardActiveSession(long gameId, IReadOnlyCollection<int>? currentMatchedPids = null)
    {
        if (currentMatchedPids is not null)
        {
            foreach (var pid in currentMatchedPids)
            {
                if (pid > 0)
                    _suppressedPids[pid] = gameId;
            }
        }

        if (_activeSessions.TryGetValue(gameId, out var active))
        {
            _activeSessions.Remove(gameId);
            _db.DeleteOpenSession(active.SessionId, gameId);
            return true;
        }

        return _db.DeleteOpenSession(gameId);
    }

    public void ProcessTick<TPidCollection>(
        IReadOnlyDictionary<long, TPidCollection> matchedPidsByGameId,
        IReadOnlySet<int> runningPids)
        where TPidCollection : IEnumerable<int>
    {
        ArgumentNullException.ThrowIfNull(matchedPidsByGameId);
        ArgumentNullException.ThrowIfNull(runningPids);

        if (_suppressedPids.Count > 0)
        {
            List<int>? exitedPids = null;
            foreach (var pid in _suppressedPids.Keys)
            {
                if (!runningPids.Contains(pid))
                {
                    exitedPids ??= [];
                    exitedPids.Add(pid);
                }
            }

            if (exitedPids is not null)
            {
                foreach (var pid in exitedPids)
                    _suppressedPids.Remove(pid);
            }
        }

        if (matchedPidsByGameId.Count == 0)
        {
            ProcessTick(EmptyGameIds);
            return;
        }

        var filteredGameIds = new HashSet<long>();
        foreach (var (gameId, pids) in matchedPidsByGameId)
        {
            foreach (var pid in pids)
            {
                if (!_suppressedPids.ContainsKey(pid))
                {
                    filteredGameIds.Add(gameId);
                    break;
                }
            }
        }

        ProcessTick(filteredGameIds);
    }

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
                FlushAndCloseAll(SessionEndReason.Normal, notifyClosed: false);
            }
            finally
            {
                IsGloballyPaused = true;
                _lastUnbiasedTime = null;
                _suspendGapDetector.Reset();
            }
        }
        else
        {
            IsGloballyPaused = false;
            var currentUnbiased = _unbiasedClock.GetUnbiasedTime();
            _lastUnbiasedTime = null;
            _suspendGapDetector.Reset(_systemClock.UtcNow, currentUnbiased);
        }
    }

    private static readonly HashSet<long> EmptyGameIds = [];

    public void ProcessTick(IReadOnlySet<long> activeGameIds)
    {
        ArgumentNullException.ThrowIfNull(activeGameIds);

        if (IsSuspended || IsGloballyPaused)
            return;

        var gapCheck = _suspendGapDetector.EvaluateTick();
        var currentUnbiased = _suspendGapDetector.LastUnbiasedTime ?? _unbiasedClock.GetUnbiasedTime();
        var nowUtc = gapCheck.CurrentUtc;

        if (_activeSessions.Count > 0 && gapCheck.IsSleepGapDetected)
        {
            CloseAllOnClockJump(gapCheck.LastActivePollUtc);
            _lastUnbiasedTime = currentUnbiased;
        }

        var delta = ComputeClampedDelta(currentUnbiased);
        _lastUnbiasedTime = currentUnbiased;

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
                        var clampedNowUtc = ClampEndedAt(session.StartedAtUtc, nowUtc);
                        if (_db.CheckpointSession(session.SessionId, gameId, session.WholeSeconds, clampedNowUtc))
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
                    var closedSeconds = session.WholeSeconds;
                    var clampedEndUtc = ClampEndedAt(session.StartedAtUtc, nowUtc);
                    var closed = _db.CloseSession(session.SessionId, exitedId, closedSeconds, clampedEndUtc, SessionEndReason.Normal);
                    _activeSessions.Remove(exitedId);
                    if (closed)
                        SessionClosed?.Invoke(new ClosedSessionInfo(session.SessionId, exitedId, closedSeconds, SessionEndReason.Normal));
                }
            }
        }

        foreach (var gameId in activeGameIds)
        {
            if (!_activeSessions.ContainsKey(gameId))
            {
                var sessionId = _db.InsertOpenSession(gameId, nowUtc);
                _activeSessions[gameId] = new ActiveSession(sessionId, nowUtc);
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
            FlushAndCloseAll(SessionEndReason.SystemSuspend, notifyClosed: true);
        }
        finally
        {
            IsSuspended = true;
            _lastUnbiasedTime = null;
            _suspendGapDetector.Reset();
        }
    }

    public void OnSystemResume()
    {
        if (!IsSuspended)
            return;

        IsSuspended = false;
        _lastUnbiasedTime = null;
        _suspendGapDetector.Reset(_systemClock.UtcNow, _unbiasedClock.GetUnbiasedTime());
    }

    public void OnAppShutdown() => FlushAndCloseAll(SessionEndReason.AppShutdown, notifyClosed: false);

    public int RecoverOpenSessions() => _db.RecoverOpenSessions();

    private void CloseAllOnClockJump(DateTimeOffset lastHealthyUtc)
    {
        List<Exception>? errors = null;
        var snapshot = _activeSessions.ToArray();

        foreach (var (gameId, session) in snapshot)
        {
            var closedSeconds = session.WholeSeconds;
            var clampedEndUtc = ClampEndedAt(session.StartedAtUtc, lastHealthyUtc);
            try
            {
                var closed = _db.CloseSession(session.SessionId, gameId, closedSeconds, clampedEndUtc, SessionEndReason.SystemSuspend);
                _activeSessions.Remove(gameId);
                if (closed)
                    SessionClosed?.Invoke(new ClosedSessionInfo(session.SessionId, gameId, closedSeconds, SessionEndReason.SystemSuspend));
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
            throw new AggregateException("One or more sessions failed to close on clock jump.", errors);
    }

    private void FlushAndCloseAll(SessionEndReason reason, bool notifyClosed)
    {
        try
        {
            if (_activeSessions.Count == 0)
                return;

            var nowUtc = _systemClock.UtcNow;
            var lastPollUtc = _suspendGapDetector.LastActivePollUtc;
            var currentUnbiased = _unbiasedClock.GetUnbiasedTime();
            var wallDelta = lastPollUtc.HasValue ? nowUtc - lastPollUtc.Value : TimeSpan.Zero;
            var unbiasedDelta = _suspendGapDetector.LastUnbiasedTime.HasValue
                ? currentUnbiased - _suspendGapDetector.LastUnbiasedTime.Value
                : TimeSpan.Zero;
            if (unbiasedDelta < TimeSpan.Zero)
                unbiasedDelta = TimeSpan.Zero;

            var jumped = reason == SessionEndReason.SystemSuspend &&
                         lastPollUtc.HasValue &&
                         ((wallDelta - unbiasedDelta) >= SuspendGapDetector.DefaultSleepGapThreshold || wallDelta >= ClockJumpThreshold);
            var closeUtc = jumped ? lastPollUtc!.Value : nowUtc;
            var delta = jumped ? TimeSpan.Zero : ComputeClampedDelta(currentUnbiased);

            List<Exception>? errors = null;
            var snapshot = _activeSessions.ToArray();

            foreach (var (gameId, session) in snapshot)
            {
                session.AccumulatedDuration += delta;
                var closedSeconds = session.WholeSeconds;
                var clampedCloseUtc = ClampEndedAt(session.StartedAtUtc, closeUtc);
                try
                {
                    var closed = _db.CloseSession(session.SessionId, gameId, closedSeconds, clampedCloseUtc, reason);
                    _activeSessions.Remove(gameId);
                    if (closed && notifyClosed)
                        SessionClosed?.Invoke(new ClosedSessionInfo(session.SessionId, gameId, closedSeconds, reason));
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
            _suspendGapDetector.Reset();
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

    private static DateTimeOffset ClampEndedAt(DateTimeOffset startedAtUtc, DateTimeOffset candidateEndUtc) =>
        candidateEndUtc < startedAtUtc ? startedAtUtc : candidateEndUtc;

    private sealed class ActiveSession(long sessionId, DateTimeOffset startedAtUtc)
    {
        public long SessionId { get; } = sessionId;
        public DateTimeOffset StartedAtUtc { get; } = startedAtUtc;
        public TimeSpan AccumulatedDuration { get; set; }
        public TimeSpan SinceLastCheckpoint { get; set; }
        public long WholeSeconds => AccumulatedDuration.Ticks / TimeSpan.TicksPerSecond;
    }
}

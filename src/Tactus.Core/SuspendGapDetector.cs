namespace Tactus.Core;

public readonly record struct SuspendGapCheckResult(
    bool IsSleepGapDetected,
    DateTimeOffset LastActivePollUtc,
    DateTimeOffset CurrentUtc,
    TimeSpan WallDelta,
    TimeSpan UnbiasedDelta,
    TimeSpan SleepGap);

/// <summary>
/// Detects Windows Sleep / Hibernate gaps deterministically by comparing wall-clock progression
/// against <see cref="IUnbiasedClock"/> (backed by Win32 <c>QueryUnbiasedInterruptTime</c>,
/// which pauses strictly while the system is suspended or hibernating).
/// </summary>
public sealed class SuspendGapDetector
{
    public static readonly TimeSpan DefaultSleepGapThreshold = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan DefaultWallGapThreshold = TimeSpan.FromSeconds(90);

    private readonly IUnbiasedClock _unbiasedClock;
    private readonly ISystemClock _systemClock;

    public SuspendGapDetector(
        IUnbiasedClock unbiasedClock,
        ISystemClock systemClock,
        TimeSpan? sleepGapThreshold = null,
        TimeSpan? wallGapThreshold = null)
    {
        _unbiasedClock = unbiasedClock ?? throw new ArgumentNullException(nameof(unbiasedClock));
        _systemClock = systemClock ?? throw new ArgumentNullException(nameof(systemClock));
        SleepGapThreshold = sleepGapThreshold ?? DefaultSleepGapThreshold;
        WallGapThreshold = wallGapThreshold ?? DefaultWallGapThreshold;
    }

    public TimeSpan SleepGapThreshold { get; }
    public TimeSpan WallGapThreshold { get; }
    public DateTimeOffset? LastActivePollUtc { get; private set; }
    public TimeSpan? LastUnbiasedTime { get; private set; }

    public void Reset(DateTimeOffset? anchorUtc = null, TimeSpan? anchorUnbiased = null)
    {
        LastActivePollUtc = anchorUtc;
        LastUnbiasedTime = anchorUnbiased;
    }

    public SuspendGapCheckResult EvaluateTick()
    {
        var nowUtc = _systemClock.UtcNow;
        var currentUnbiased = _unbiasedClock.GetUnbiasedTime();

        if (!LastActivePollUtc.HasValue || !LastUnbiasedTime.HasValue)
        {
            LastActivePollUtc = nowUtc;
            LastUnbiasedTime = currentUnbiased;
            return new SuspendGapCheckResult(
                IsSleepGapDetected: false,
                LastActivePollUtc: nowUtc,
                CurrentUtc: nowUtc,
                WallDelta: TimeSpan.Zero,
                UnbiasedDelta: TimeSpan.Zero,
                SleepGap: TimeSpan.Zero);
        }

        var previousPollUtc = LastActivePollUtc.Value;
        var wallDelta = nowUtc - previousPollUtc;
        var rawUnbiasedDelta = currentUnbiased - LastUnbiasedTime.Value;
        var unbiasedDelta = rawUnbiasedDelta < TimeSpan.Zero ? TimeSpan.Zero : rawUnbiasedDelta;
        var sleepGap = wallDelta - unbiasedDelta;

        var isSleepGap = sleepGap >= SleepGapThreshold || wallDelta >= WallGapThreshold;

        LastActivePollUtc = nowUtc;
        LastUnbiasedTime = currentUnbiased;

        return new SuspendGapCheckResult(
            IsSleepGapDetected: isSleepGap,
            LastActivePollUtc: previousPollUtc,
            CurrentUtc: nowUtc,
            WallDelta: wallDelta,
            UnbiasedDelta: unbiasedDelta,
            SleepGap: sleepGap);
    }
}

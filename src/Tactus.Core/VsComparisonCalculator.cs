using System.Globalization;

namespace Tactus.Core;

public enum VsMetricWinner
{
    None = 0,
    GameA = 1,
    GameB = 2
}

public sealed record VsComparisonRow(
    string Label,
    string ValueA,
    string ValueB,
    VsMetricWinner Winner);

public sealed record VsComparisonSummary(
    Game GameA,
    Game GameB,
    GameDetailStats StatsA,
    GameDetailStats StatsB,
    long TotalSecondsA,
    long TotalSecondsB,
    string TotalPlaytimeTextA,
    string TotalPlaytimeTextB,
    string SubPlaytimeTextA,
    string SubPlaytimeTextB,
    bool ShowPriorA,
    bool ShowPriorB,
    VsMetricWinner TotalWinner,
    double BarRatioA,
    double BarRatioB,
    IReadOnlyList<VsComparisonRow> Rows);

public static class VsComparisonCalculator
{
    public static VsComparisonSummary Build(
        Game gameA,
        GameDetailStats statsA,
        Game gameB,
        GameDetailStats statsB,
        DateTimeOffset? referenceLocalNow = null)
    {
        ArgumentNullException.ThrowIfNull(gameA);
        ArgumentNullException.ThrowIfNull(statsA);
        ArgumentNullException.ThrowIfNull(gameB);
        ArgumentNullException.ThrowIfNull(statsB);

        var totalA = Math.Max(0L, statsA.RecordedSeconds) + Math.Max(0L, gameA.ManualOffsetSeconds);
        var totalB = Math.Max(0L, statsB.RecordedSeconds) + Math.Max(0L, gameB.ManualOffsetSeconds);
        var totalWinner = CompareValues(totalA, totalB);

        double ratioA;
        double ratioB;
        var combined = totalA + totalB;
        if (combined > 0)
        {
            ratioA = Math.Clamp((double)totalA / combined, 0.04, 0.96);
            ratioB = 1.0 - ratioA;
        }
        else
        {
            ratioA = 0.5;
            ratioB = 0.5;
        }

        var showPriorA = gameA.ManualOffsetSeconds > 0;
        var showPriorB = gameB.ManualOffsetSeconds > 0;

        var nowLocal = (referenceLocalNow ?? DateTimeOffset.Now).ToLocalTime();

        var rows = new List<VsComparisonRow>(6)
        {
            new(
                "SESSIONS",
                statsA.SessionCount.ToString(CultureInfo.InvariantCulture),
                statsB.SessionCount.ToString(CultureInfo.InvariantCulture),
                CompareValues(statsA.SessionCount, statsB.SessionCount)),
            new(
                "AVG SESSION",
                statsA.SessionCount > 0 ? FormatSessionDuration(statsA.AverageSessionSeconds) : "—",
                statsB.SessionCount > 0 ? FormatSessionDuration(statsB.AverageSessionSeconds) : "—",
                CompareValues(
                    statsA.SessionCount > 0 ? statsA.AverageSessionSeconds : -1,
                    statsB.SessionCount > 0 ? statsB.AverageSessionSeconds : -1)),
            new(
                "LONGEST SESSION",
                statsA.SessionCount > 0 ? FormatSessionDuration(statsA.LongestSessionSeconds) : "—",
                statsB.SessionCount > 0 ? FormatSessionDuration(statsB.LongestSessionSeconds) : "—",
                CompareValues(
                    statsA.SessionCount > 0 ? statsA.LongestSessionSeconds : -1,
                    statsB.SessionCount > 0 ? statsB.LongestSessionSeconds : -1)),
            new(
                "RATING / STATUS",
                FormatRatingAndStatus(gameA),
                FormatRatingAndStatus(gameB),
                CompareDoubleValues(gameA.PersonalRating ?? -1.0, gameB.PersonalRating ?? -1.0)),
            new(
                "FIRST PLAYED",
                FormatLocalDateTime(statsA.FirstPlayedUtc),
                FormatLocalDateTime(statsB.FirstPlayedUtc),
                VsMetricWinner.None),
            new(
                "LAST PLAYED",
                FormatLastPlayed(statsA.LastPlayedUtc, nowLocal),
                FormatLastPlayed(statsB.LastPlayedUtc, nowLocal),
                VsMetricWinner.None)
        };

        return new VsComparisonSummary(
            GameA: gameA,
            GameB: gameB,
            StatsA: statsA,
            StatsB: statsB,
            TotalSecondsA: totalA,
            TotalSecondsB: totalB,
            TotalPlaytimeTextA: FormatDuration(totalA),
            TotalPlaytimeTextB: FormatDuration(totalB),
            SubPlaytimeTextA: FormatPlaytimeBreakdown(statsA.RecordedSeconds, gameA.ManualOffsetSeconds),
            SubPlaytimeTextB: FormatPlaytimeBreakdown(statsB.RecordedSeconds, gameB.ManualOffsetSeconds),
            ShowPriorA: showPriorA,
            ShowPriorB: showPriorB,
            TotalWinner: totalWinner,
            BarRatioA: ratioA,
            BarRatioB: ratioB,
            Rows: rows);
    }

    public static string FormatPlaytimeBreakdown(long recordedSeconds, long manualOffsetSeconds) =>
        manualOffsetSeconds > 0
            ? $"REC {FormatDuration(recordedSeconds)} • PRIOR {FormatDuration(manualOffsetSeconds)}"
            : $"REC {FormatDuration(recordedSeconds)}";

    public static string FormatRatingAndStatus(Game game)
    {
        var status = game.Status switch
        {
            GameStatus.None => "—",
            GameStatus.OnHold => "On Hold",
            _ => game.Status.ToDbString()
        };

        return game.PersonalRating.HasValue
            ? $"{DossierDisplayHelpers.FormatRatingOutOfTen(game.PersonalRating)}  •  {status}"
            : status;
    }

    public static string FormatDuration(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        if (hours > 0)
            return $"{hours.ToString(CultureInfo.InvariantCulture)}h {minutes.ToString("00", CultureInfo.InvariantCulture)}m";

        if (minutes > 0)
            return $"{minutes.ToString(CultureInfo.InvariantCulture)}m";

        return "< 1m";
    }

    public static string FormatSessionDuration(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0s";

        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;

        if (hours > 0)
            return $"{hours.ToString(CultureInfo.InvariantCulture)}h {minutes.ToString("00", CultureInfo.InvariantCulture)}m";

        if (minutes > 0)
            return $"{minutes.ToString(CultureInfo.InvariantCulture)}m {seconds.ToString("00", CultureInfo.InvariantCulture)}s";

        return $"{seconds.ToString(CultureInfo.InvariantCulture)}s";
    }

    private static string FormatLocalDateTime(DateTimeOffset? utc) =>
        utc.HasValue
            ? utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "—";

    private static string FormatLastPlayed(DateTimeOffset? utc, DateTimeOffset nowLocal)
    {
        if (!utc.HasValue)
            return "Never";

        var local = utc.Value.ToLocalTime();
        var deltaDays = (nowLocal.Date - local.Date).Days;
        return deltaDays switch
        {
            <= 0 => "Today",
            1 => "Yesterday",
            < 7 => $"{deltaDays}d ago",
            _ => local.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
        };
    }

    private static VsMetricWinner CompareValues(long a, long b)
    {
        if (a > b) return VsMetricWinner.GameA;
        if (b > a) return VsMetricWinner.GameB;
        return VsMetricWinner.None;
    }

    private static VsMetricWinner CompareDoubleValues(double a, double b)
    {
        if (a > b + 0.001) return VsMetricWinner.GameA;
        if (b > a + 0.001) return VsMetricWinner.GameB;
        return VsMetricWinner.None;
    }
}

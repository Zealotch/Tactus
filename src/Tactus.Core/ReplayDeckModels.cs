namespace Tactus.Core;

public enum ReplayDeckSlideKind
{
    Cover,
    Headliner,
    Rhythm,
    Highlights,
    Memories,
    Summary
}

public sealed record ReplayDeckTopGame
{
    public int Rank { get; init; }
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? Developer { get; init; }
    public string? IconCachePath { get; init; }
    public GameStatus Status { get; init; } = GameStatus.None;
    public double? PersonalRating { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double SharePercent { get; init; }
    public double BarRatio { get; init; }
}

public sealed record ReplayDeckCompositionSegment(
    string Label,
    long TotalSeconds,
    double ShareRatio,
    double SharePercent,
    string HexColor,
    bool IsOthers);

public static class ReplayDeckCompositionHelper
{
    public const string Top1ColorHex = "#E0A84B";
    public const string Top2ColorHex = "#CF7262";
    public const string Top3ColorHex = "#5FA696";
    public const string OthersColorHex = "#4A4A52";

    private static readonly string[] TopPalette = [Top1ColorHex, Top2ColorHex, Top3ColorHex];

    public static IReadOnlyList<ReplayDeckCompositionSegment> BuildSegments(ReplayDeckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (report.TotalSeconds <= 0 || report.TopGames.Count == 0)
            return [];

        var segments = new List<ReplayDeckCompositionSegment>(4);
        long coveredSeconds = 0;
        var topCount = Math.Min(3, report.TopGames.Count);

        for (int i = 0; i < topCount; i++)
        {
            var game = report.TopGames[i];
            if (game.TotalSeconds <= 0)
                continue;

            coveredSeconds += game.TotalSeconds;
            var ratio = Math.Clamp((double)game.TotalSeconds / report.TotalSeconds, 0.0, 1.0);
            segments.Add(new ReplayDeckCompositionSegment(
                Label: game.DisplayName,
                TotalSeconds: game.TotalSeconds,
                ShareRatio: ratio,
                SharePercent: ratio * 100.0,
                HexColor: TopPalette[i],
                IsOthers: false));
        }

        var remainder = report.TotalSeconds - coveredSeconds;
        if (remainder > 0)
        {
            var ratio = Math.Clamp((double)remainder / report.TotalSeconds, 0.0, 1.0);
            segments.Add(new ReplayDeckCompositionSegment(
                Label: "Others",
                TotalSeconds: remainder,
                ShareRatio: ratio,
                SharePercent: ratio * 100.0,
                HexColor: OthersColorHex,
                IsOthers: true));
        }

        return segments;
    }
}

public sealed record ReplayDeckMoment
{
    public required CachedScreenshot Screenshot { get; init; }
    public long GameId { get; init; }
    public required string GameDisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public DateTimeOffset CapturedAtLocal { get; init; }
}

public sealed record ReplayDeckReport
{
    public required string Kicker { get; init; }
    public required string PeriodTitle { get; init; }
    public required string DateSpanLabel { get; init; }
    public required string FileSlug { get; init; }
    public DateOnly StartDateLocal { get; init; }
    public DateOnly EndDateLocal { get; init; }
    public long TotalSeconds { get; init; }
    public int TotalSessions { get; init; }
    public int ActiveDays { get; init; }
    public int PlayedGamesCount { get; init; }
    public long AverageSessionSeconds { get; init; }
    public int LongestStreakDays { get; init; }
    public DateOnly? MostActiveDayDateLocal { get; init; }
    public long MostActiveDaySeconds { get; init; }
    public IReadOnlyList<ReplayDeckTopGame> TopGames { get; init; } = [];
    public TimeOfDayProfile TimeOfDay { get; init; } = TimeOfDayProfile.Empty;
    public AnnualLongestSession? LongestSession { get; init; }
    public IReadOnlyList<AnnualCompletedGame> CompletedGames { get; init; } = [];
    public IReadOnlyList<ReplayDeckMoment> CapturedMoments { get; init; } = [];
    public IReadOnlyList<ReplayDeckSlideKind> ActiveSlides { get; init; } = [];
    public bool HasData => ActiveSlides.Count > 0;
}

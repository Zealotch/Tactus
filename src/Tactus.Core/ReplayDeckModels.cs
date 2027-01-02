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
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double SharePercent { get; init; }
    public double BarRatio { get; init; }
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

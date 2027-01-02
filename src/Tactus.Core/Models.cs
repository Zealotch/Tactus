using System.Text.Json.Serialization;

namespace Tactus.Core;

[JsonConverter(typeof(JsonStringEnumConverter<GameStatus>))]
public enum GameStatus
{
    None,
    Playing,
    Completed,
    OnHold,
    Endless
}

[JsonConverter(typeof(JsonStringEnumConverter<SessionEndReason>))]
public enum SessionEndReason
{
    Normal,
    SystemSuspend,
    AppShutdown,
    CrashRecovery,
    Manual
}

[JsonConverter(typeof(JsonStringEnumConverter<RuleMatchMode>))]
public enum RuleMatchMode
{
    Executable,
    Folder,
    TitleRegex
}

[JsonConverter(typeof(JsonStringEnumConverter<AutoBackupSchedule>))]
public enum AutoBackupSchedule
{
    Off = 0,
    Weekly = 1,
    Monthly = 2,
    Custom = 3
}

public sealed record AutoBackupConfig
{
    public AutoBackupSchedule Schedule { get; init; } = AutoBackupSchedule.Weekly;
    public int CustomIntervalDays { get; init; } = 7;
    public int RetentionCount { get; init; } = 5;
    public string? DestinationFolder { get; init; }
    public DateTimeOffset? LastBackupUtc { get; init; }
    public string? LastError { get; init; }
}

public sealed record AutoBackupRunResult
{
    public bool Success { get; init; }
    public string? BackupFilePath { get; init; }
    public int RotatedDeletedCount { get; init; }
    public int RemainingAutoBackups { get; init; }
    public string? ErrorMessage { get; init; }
    public AutoBackupConfig UpdatedConfig { get; init; } = new();
}

public sealed record IntegrityCheckResult(bool IsHealthy, string Summary);

public sealed record CompactDatabaseResult(
    bool Success,
    string Message,
    long BeforeBytes,
    long AfterBytes,
    long ReclaimedBytes);

public sealed record OrphanIconCleanupResult(
    int ScannedFiles,
    int RemovedFiles,
    long ReclaimedBytes);

public sealed record IconCacheStats(int FileCount, long TotalBytes);

public static class EnumStorage
{
    public static string ToDbString(this GameStatus status) => status switch
    {
        GameStatus.None => "None",
        GameStatus.Playing => "Playing",
        GameStatus.Completed => "Completed",
        GameStatus.OnHold => "OnHold",
        GameStatus.Endless => "Endless",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Invalid GameStatus.")
    };

    public static GameStatus ParseGameStatus(string value) => value switch
    {
        "None" => GameStatus.None,
        "Playing" => GameStatus.Playing,
        "Completed" => GameStatus.Completed,
        "OnHold" => GameStatus.OnHold,
        "Endless" => GameStatus.Endless,
        _ => throw new FormatException($"Unknown GameStatus: '{value}'.")
    };

    public static string ToDbString(this SessionEndReason reason) => reason switch
    {
        SessionEndReason.Normal => "Normal",
        SessionEndReason.SystemSuspend => "SystemSuspend",
        SessionEndReason.AppShutdown => "AppShutdown",
        SessionEndReason.CrashRecovery => "CrashRecovery",
        SessionEndReason.Manual => "Manual",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Invalid SessionEndReason.")
    };

    public static SessionEndReason ParseSessionEndReason(string value) => value switch
    {
        "Normal" => SessionEndReason.Normal,
        "SystemSuspend" => SessionEndReason.SystemSuspend,
        "AppShutdown" => SessionEndReason.AppShutdown,
        "CrashRecovery" => SessionEndReason.CrashRecovery,
        "Manual" => SessionEndReason.Manual,
        _ => throw new FormatException($"Unknown SessionEndReason: '{value}'.")
    };

    public static string ToDbString(this RuleMatchMode mode) => mode switch
    {
        RuleMatchMode.Executable => "Executable",
        RuleMatchMode.Folder => "Folder",
        RuleMatchMode.TitleRegex => "TitleRegex",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Invalid RuleMatchMode.")
    };

    public static RuleMatchMode ParseRuleMatchMode(string value) => value switch
    {
        "Executable" => RuleMatchMode.Executable,
        "Folder" => RuleMatchMode.Folder,
        "TitleRegex" => RuleMatchMode.TitleRegex,
        _ => throw new FormatException($"Unknown RuleMatchMode: '{value}'.")
    };
}

public sealed record Game
{
    public long Id { get; init; }
    public required string DisplayName { get; init; }
    public string? ExePath { get; init; }
    public required string ExeName { get; init; }
    public string? TitleRegex { get; init; }
    public RuleMatchMode MatchMode { get; init; } = RuleMatchMode.Executable;
    public string? Developer { get; init; }
    public long ManualOffsetSeconds { get; init; }
    public GameStatus Status { get; init; } = GameStatus.None;
    public string TagsCsv { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
    public string? IconCachePath { get; init; }
    public bool IsHidden { get; init; }
    public bool IsTrackingPaused { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public long? InstallSizeBytes { get; init; }
    public DateTimeOffset? InstallSizeUpdatedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }
    public double? PersonalRating { get; init; }
    public DateTimeOffset? FirstPlayedOverrideUtc { get; init; }
}

public sealed record Session
{
    public long Id { get; init; }
    public long GameId { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset EndedAtUtc { get; init; }
    public long DurationSeconds { get; init; }
    public bool IsOpen { get; init; } = true;
    public SessionEndReason? EndReason { get; init; }
    public string? Note { get; init; }
}

public sealed record GameSummary
{
    public required Game Game { get; init; }
    public long RecordedSeconds { get; init; }
    public long TotalSeconds => RecordedSeconds + Game.ManualOffsetSeconds;
    public DateTimeOffset? LastPlayedUtc { get; init; }
    public bool IsCurrentlyPlaying { get; init; }
}

public sealed record GameDetailStats
{
    public long RecordedSeconds { get; init; }
    public DateTimeOffset? FirstPlayedUtc { get; init; }
    public DateTimeOffset? EarliestSessionUtc { get; init; }
    public bool IsFirstPlayedOverridden { get; init; }
    public DateTimeOffset? LastPlayedUtc { get; init; }
    public int SessionCount { get; init; }
    public long AverageSessionSeconds { get; init; }
    public long LongestSessionSeconds { get; init; }
    public long Last7DaysSeconds { get; init; }
    public long Last30DaysSeconds { get; init; }
    public bool IsCurrentlyPlaying { get; init; }
    public bool IsPossibleBootstrapper { get; init; }
}

public enum TimeframePeriod
{
    Last7Days,
    Last30Days,
    AllTime
}

public sealed record GlobalOverviewStats
{
    public long TotalRecordedSeconds { get; init; }
    public long TotalManualOffsetSeconds { get; init; }
    public long TotalPlaytimeSeconds => TotalRecordedSeconds + TotalManualOffsetSeconds;
    public long Last7DaysSeconds { get; init; }
    public long Last30DaysSeconds { get; init; }
    public int TotalSessionCount { get; init; }
    public int ActiveDaysLast30Days { get; init; }
    public int PlayedGamesCount { get; init; }
}

public sealed record DailyActivityPoint
{
    public DateOnly Date { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public long? TopGameId { get; init; }
    public string? TopGameName { get; init; }
}

public sealed record TopGameEntry
{
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public long DurationSeconds { get; init; }
    public int SessionCount { get; init; }
    public double ShareRatio { get; init; }
}

public sealed record RecentActivityEntry
{
    public long SessionId { get; init; }
    public long GameId { get; init; }
    public required string GameName { get; init; }
    public string? IconCachePath { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public long DurationSeconds { get; init; }
    public bool IsOpen { get; init; }
    public SessionEndReason? EndReason { get; init; }
}

public sealed record GameRule
{
    public long Id { get; init; }
    public long GameId { get; init; }
    public string? ExePath { get; init; }
    public required string ExeName { get; init; }
    public string? TitleRegex { get; init; }
    public RuleMatchMode MatchMode { get; init; } = RuleMatchMode.Executable;
}

public sealed record RelocateFolderResult
{
    public int UpdatedRuleCount { get; init; }
    public IReadOnlyList<string> MissingExecutablePaths { get; init; } = [];
    public string? NewPrimaryPath { get; init; }
}

public readonly record struct GameMergeResult(
    int MovedSessions,
    int AddedRules,
    long CombinedOffsetSeconds);

public sealed record LibrarySummary
{
    public int GameCount { get; init; }
    public long TotalSeconds { get; init; }
}

public sealed record DatabaseDiagnostics
{
    public required string DatabasePath { get; init; }
    public long DatabaseSizeBytes { get; init; }
    public long WalSizeBytes { get; init; }
    public long ShmSizeBytes { get; init; }
    public int SchemaVersion { get; init; }
    public required string JournalMode { get; init; }
    public int TotalGames { get; init; }
    public int ActiveTrackedGames { get; init; }
    public int PausedGames { get; init; }
    public int HiddenGames { get; init; }
    public int TotalSessions { get; init; }
    public int OpenSessions { get; init; }
}

public readonly record struct RecapMonthKey(int Year, int Month);

public sealed record AvailableRecapPeriods
{
    public IReadOnlyList<int> Years { get; init; } = [];
    public IReadOnlyList<RecapMonthKey> Months { get; init; } = [];
}

public sealed record WeekdayActivityEntry
{
    public DayOfWeek DayOfWeek { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double ShareRatio { get; init; }
    public double RelativeBarRatio { get; init; }
}

public sealed record HourlyActivityEntry
{
    public int Hour { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double RelativeBarRatio { get; init; }
}

public sealed record WeeklyActivityEntry
{
    public DateOnly WeekStartLocal { get; init; }
    public required string WeekLabel { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double RelativeBarRatio { get; init; }
    public bool IsPeak { get; init; }
}

public sealed record PeriodRecap
{
    public DateOnly StartDateLocal { get; init; }
    public DateOnly EndDateLocal { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public int ActiveDays { get; init; }
    public int TotalDaysInPeriod { get; init; }
    public long AverageSessionSeconds { get; init; }
    public long LongestSessionSeconds { get; init; }
    public long? LongestSessionGameId { get; init; }
    public string? LongestSessionGameName { get; init; }
    public DateOnly? LongestSessionDateLocal { get; init; }
    public int LongestStreakDays { get; init; }
    public DateOnly? PeakDayDateLocal { get; init; }
    public long PeakDaySeconds { get; init; }
    public IReadOnlyList<WeekdayActivityEntry> DayOfWeekBreakdown { get; init; } = [];
    public IReadOnlyList<HourlyActivityEntry> HourlyBreakdown { get; init; } = [];
    public int? PeakHour { get; init; }
    public TimeOfDayProfile TimeOfDay { get; init; } = TimeOfDayProfile.Empty;
    public IReadOnlyList<TopGameEntry> TopGames { get; init; } = [];
    public IReadOnlyList<AnnualCompletedGame> CompletedGames { get; init; } = [];
}

public sealed record TimeOfDayBucketGame
{
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public long DurationSeconds { get; init; }
    public int SessionCount { get; init; }
    public double SharePercent { get; init; }
    public double BarRatio { get; init; }
}

public sealed record TimeOfDayBucket
{
    public required string Label { get; init; }
    public required string RangeText { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public long AverageSessionSeconds => SessionCount > 0 ? TotalSeconds / SessionCount : 0;
    public double SharePercent { get; init; }
    public double BarRatio { get; init; }
    public IReadOnlyList<TimeOfDayBucketGame> TopGames { get; init; } = [];
}

public sealed record TimeOfDayProfile
{
    public static TimeOfDayProfile Empty { get; } = new()
    {
        Buckets =
        [
            new TimeOfDayBucket { Label = "Morning", RangeText = "06:00–11:59" },
            new TimeOfDayBucket { Label = "Afternoon", RangeText = "12:00–17:59" },
            new TimeOfDayBucket { Label = "Evening", RangeText = "18:00–23:59" },
            new TimeOfDayBucket { Label = "Late Night", RangeText = "00:00–05:59" }
        ],
        PeakBucketLabel = null,
        TotalSeconds = 0
    };

    public IReadOnlyList<TimeOfDayBucket> Buckets { get; init; } = [];
    public string? PeakBucketLabel { get; init; }
    public long TotalSeconds { get; init; }
}

public sealed record CalendarDaySessionEntry
{
    public long SessionId { get; init; }
    public long GameId { get; init; }
    public required string GameDisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public DateTimeOffset StartedAtLocal { get; init; }
    public DateTimeOffset EndedAtLocal { get; init; }
    public long DurationSeconds { get; init; }
    public bool IsOpen { get; init; }
    public SessionEndReason? EndReason { get; init; }
    public string? Note { get; init; }
}

public sealed record CalendarDayCell
{
    public DateOnly Date { get; init; }
    public bool IsCurrentMonth { get; init; }
    public bool IsToday { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public int IntensityLevel { get; init; }
    public long? TopGameId { get; init; }
    public string? TopGameName { get; init; }
    public string? TopGameIconCachePath { get; init; }
    public string? TopGameExePath { get; init; }
    public int DistinctGameCount { get; init; }
    public IReadOnlyList<CalendarDaySessionEntry> Sessions { get; init; } = [];
}

public sealed record MonthlyCalendarReport
{
    public int Year { get; init; }
    public int Month { get; init; }
    public long TotalSeconds { get; init; }
    public int TotalSessions { get; init; }
    public int ActiveDays { get; init; }
    public IReadOnlyList<CalendarDayCell> Days { get; init; } = [];
}

public sealed record PlaystyleArchetype
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Reason { get; init; }
    public required string Category { get; init; }
}

public sealed record AnnualYoYComparison
{
    public int PreviousYear { get; init; }
    public long PreviousTotalSeconds { get; init; }
    public long DeltaSeconds { get; init; }
    public double DeltaPercent { get; init; }
    public int PreviousTotalSessions { get; init; }
    public string? PreviousTopGameName { get; init; }
    public bool IsYtdComparison { get; init; }
}

public sealed record AutoBackupResult
{
    public bool CreatedNew { get; init; }
    public int SnapshotCount { get; init; }
    public string? LatestBackupPath { get; init; }
    public DateTimeOffset? LatestBackupAtUtc { get; init; }
}

public sealed record DatabaseOptimizationResult
{
    public bool Success { get; init; }
    public required string Message { get; init; }
    public long BytesBefore { get; init; }
    public long BytesAfter { get; init; }
    public long SavedBytes { get; init; }
}

public sealed record BreakdownEntry
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public int GameCount { get; init; }
    public long TotalSeconds { get; init; }
    public double SharePercent { get; init; }
    public double BarRatio { get; init; }
}

public sealed record LibraryBreakdownSummary
{
    public long TotalPlaytimeSeconds { get; init; }
    public IReadOnlyList<BreakdownEntry> ByStatus { get; init; } = [];
    public IReadOnlyList<BreakdownEntry> ByTag { get; init; } = [];
}

public sealed record AnnualPeakMonth
{
    public int MonthIndex { get; init; }
    public required string MonthLabel { get; init; }
    public long TotalSeconds { get; init; }
}

public sealed record AnnualLongestSession
{
    public long GameId { get; init; }
    public required string GameDisplayName { get; init; }
    public string? IconPath { get; init; }
    public long DurationSeconds { get; init; }
    public DateTimeOffset StartedAtLocal { get; init; }
    public string? Note { get; init; }
}

public sealed record AnnualMonthBucket
{
    public int MonthIndex { get; init; }
    public required string MonthLabel { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double RelativeBarRatio { get; init; }
    public bool IsPeak { get; init; }
}

public sealed record AnnualTopGame
{
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? Developer { get; init; }
    public string? IconPath { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public double SharePercent { get; init; }
    public double BarRatio { get; init; }
}

public sealed record AnnualCompletedGame
{
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? IconPath { get; init; }
    public DateTimeOffset CompletedAtLocal { get; init; }
    public double? PersonalRating { get; init; }
    public long YearPlaytimeSeconds { get; init; }
}

public sealed record AnnualRecapReport
{
    public int Year { get; init; }
    public long TotalSeconds { get; init; }
    public int TotalSessions { get; init; }
    public int ActiveDays { get; init; }
    public int PlayedGamesCount { get; init; }
    public int LongestDailyStreakDays { get; init; }
    public AnnualPeakMonth? PeakMonth { get; init; }
    public string? FavoriteDayOfWeek { get; init; }
    public long FavoriteDaySeconds { get; init; }
    public AnnualLongestSession? LongestSession { get; init; }
    public IReadOnlyList<AnnualMonthBucket> MonthlyActivity { get; init; } = [];
    public IReadOnlyList<AnnualTopGame> TopGames { get; init; } = [];
    public IReadOnlyList<AnnualCompletedGame> CompletedGames { get; init; } = [];
    public TimeOfDayProfile TimeOfDay { get; init; } = TimeOfDayProfile.Empty;
    public IReadOnlyList<PlaystyleArchetype> Archetypes { get; init; } = [];
    public AnnualYoYComparison? YearOverYear { get; init; }
}

public sealed record HallOfFameLeaderboardEntry
{
    public int Rank { get; init; }
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? Developer { get; init; }
    public string? IconCachePath { get; init; }
    public string? ExePath { get; init; }
    public long RecordedSeconds { get; init; }
    public long ManualOffsetSeconds { get; init; }
    public long TotalSeconds => RecordedSeconds + ManualOffsetSeconds;
    public int SessionCount { get; init; }
    public GameStatus Status { get; init; }
    public double? PersonalRating { get; init; }
    public bool IsHidden { get; init; }
    public DateTimeOffset? FirstPlayedUtc { get; init; }
    public bool IsFirstPlayedOverridden { get; init; }
    public DateTimeOffset? LastPlayedUtc { get; init; }
}

public sealed record HallOfFameLongestSession
{
    public long GameId { get; init; }
    public required string GameDisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public long DurationSeconds { get; init; }
    public DateTimeOffset StartedAtLocal { get; init; }
}

public sealed record HallOfFameMostActiveDay
{
    public DateOnly DateLocal { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public long? TopGameId { get; init; }
    public string? TopGameName { get; init; }
    public string? TopGameIconCachePath { get; init; }
}

public sealed record HallOfFameLongestStreak
{
    public int Days { get; init; }
    public DateOnly StartDateLocal { get; init; }
    public DateOnly EndDateLocal { get; init; }
    public int TotalSessions { get; init; }
    public long TotalSeconds { get; init; }
}

public sealed record HallOfFameClassicEntry
{
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? Developer { get; init; }
    public string? IconCachePath { get; init; }
    public GameStatus Status { get; init; }
    public double? PersonalRating { get; init; }
    public bool IsHidden { get; init; }
    public long TotalSeconds { get; init; }
    public DateTimeOffset? CompletedAtLocal { get; init; }
}

public sealed record HallOfFameReport
{
    public bool IncludeHidden { get; init; }
    public int TotalGames { get; init; }
    public long TotalPlaytimeSeconds { get; init; }
    public IReadOnlyList<HallOfFameLeaderboardEntry> Leaderboard { get; init; } = [];
    public HallOfFameLongestSession? LongestSession { get; init; }
    public HallOfFameMostActiveDay? MostActiveDay { get; init; }
    public HallOfFameLongestStreak? LongestStreak { get; init; }
    public IReadOnlyList<HallOfFameClassicEntry> TopRatedClassics { get; init; } = [];
}

public sealed record CachedScreenshot
{
    public long Id { get; init; }
    public required string FilePath { get; init; }
    public required string RootFolder { get; init; }
    public long FileSizeBytes { get; init; }
    public DateTimeOffset LastWriteUtc { get; init; }
    public DateTimeOffset CapturedUtc { get; init; }
    public long? MatchedGameId { get; init; }
    public long? MatchedSessionId { get; init; }
}

public sealed record ScreenshotCacheStats
{
    public int TotalIndexed { get; init; }
    public int MatchedCount { get; init; }
    public int UnmatchedCount => Math.Max(0, TotalIndexed - MatchedCount);
    public DateTimeOffset? LastScanUtc { get; init; }
}

public sealed record ScreenshotScanProgress(int CheckedFiles, int MatchedCount);

public sealed record ScreenshotScanResult
{
    public int TotalIndexed { get; init; }
    public int AddedOrUpdatedCount { get; init; }
    public int RemovedCount { get; init; }
    public int MatchedCount { get; init; }
    public int SkippedFoldersCount { get; init; }
    public int ExifReadsAttempted { get; init; }
    public DateTimeOffset CompletedAtUtc { get; init; }
}

public sealed record OnThisDayGameEntry
{
    public long GameId { get; init; }
    public required string DisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public string? ExePath { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public IReadOnlyList<CachedScreenshot> Screenshots { get; init; } = [];
}

public sealed record OnThisDayYearGroup
{
    public int Year { get; init; }
    public DateOnly DateLocal { get; init; }
    public int YearsAgo { get; init; }
    public long TotalSeconds { get; init; }
    public int SessionCount { get; init; }
    public IReadOnlyList<OnThisDayGameEntry> Games { get; init; } = [];
}

public sealed record OnThisDayReport
{
    public DateOnly TodayLocal { get; init; }
    public IReadOnlyList<OnThisDayYearGroup> Years { get; init; } = [];
    public bool HasMemories => Years.Count > 0;
}

public sealed record TierDefinition
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required string ColorHex { get; init; }
}

public static class TierListDefaults
{
    private static readonly Dictionary<string, string> LegacyDefaultColorMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#D4A048"] = "#E0A84B",
        ["#C46D5E"] = "#CF7262",
        ["#5B9A8B"] = "#5FA696",
        ["#6A8CAF"] = "#6D92B8",
        ["#7A7A7A"] = "#8E8E93"
    };

    public static IReadOnlyList<TierDefinition> CreateDefaultTiers() =>
    [
        new TierDefinition { Key = "S", Label = "S", ColorHex = "#E0A84B" },
        new TierDefinition { Key = "A", Label = "A", ColorHex = "#CF7262" },
        new TierDefinition { Key = "B", Label = "B", ColorHex = "#5FA696" },
        new TierDefinition { Key = "C", Label = "C", ColorHex = "#6D92B8" },
        new TierDefinition { Key = "D", Label = "D", ColorHex = "#8E8E93" }
    ];

    public static IReadOnlyList<TierDefinition> NormalizeTiers(IReadOnlyList<TierDefinition>? tiers)
    {
        var defaults = CreateDefaultTiers();
        if (tiers is null || tiers.Count == 0)
            return defaults;

        var byKey = new Dictionary<string, TierDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var tier in tiers)
        {
            if (string.IsNullOrWhiteSpace(tier.Key))
                continue;
            byKey[tier.Key.Trim().ToUpperInvariant()] = tier;
        }

        var result = new List<TierDefinition>(defaults.Count);
        foreach (var def in defaults)
        {
            if (byKey.TryGetValue(def.Key, out var custom))
            {
                var label = string.IsNullOrWhiteSpace(custom.Label) ? def.Label : custom.Label.Trim();
                if (label.Length > 24)
                    label = label[..24];
                var rawColor = string.IsNullOrWhiteSpace(custom.ColorHex) ? def.ColorHex : custom.ColorHex.Trim();
                var color = LegacyDefaultColorMap.TryGetValue(rawColor, out var upgraded) ? upgraded : rawColor;
                result.Add(new TierDefinition { Key = def.Key, Label = label, ColorHex = color });
            }
            else
            {
                result.Add(def);
            }
        }

        return result;
    }
}

public sealed record TierListRecord
{
    public long Id { get; init; }
    public required string Name { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
    public IReadOnlyList<TierDefinition> Tiers { get; init; } = [];
}

public sealed record TierListEntryRecord
{
    public long Id { get; init; }
    public long TierListId { get; init; }
    public long GameId { get; init; }
    public required string TierKey { get; init; }
    public int SortOrder { get; init; }
}

public sealed record TierListDetail
{
    public required TierListRecord List { get; init; }
    public IReadOnlyList<TierListEntryRecord> Entries { get; init; } = [];
}

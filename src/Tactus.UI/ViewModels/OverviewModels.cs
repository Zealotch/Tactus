using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed class HeatmapCellViewModel
{
    public HeatmapCellViewModel(
        DateOnly date,
        long totalSeconds,
        int sessionCount,
        bool isFuture,
        string? topGameName = null)
    {
        Date = date;
        TotalSeconds = totalSeconds;
        SessionCount = sessionCount;
        IsFuture = isFuture;
        TopGameName = topGameName;
        HasActivity = !isFuture && (totalSeconds > 0 || sessionCount > 0);
        IntensityLevel = isFuture ? 0 : ComputeIntensityLevel(totalSeconds);
        if (isFuture)
        {
            ToolTipText = string.Empty;
        }
        else if (!HasActivity)
        {
            ToolTipText = $"{date.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)} • No activity";
        }
        else
        {
            var dateHeader = date.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture);
            var sessLabel = sessionCount == 1 ? "1 session" : $"{sessionCount} sessions";
            var summary = $"{Formatters.FormatDuration(totalSeconds)} • {sessLabel}";
            ToolTipText = !string.IsNullOrWhiteSpace(topGameName)
                ? $"{dateHeader}\n{summary}\nTop: {topGameName} (click to open Calendar)"
                : $"{dateHeader}\n{summary} (click to open Calendar)";
        }
    }

    public DateOnly Date { get; }
    public long TotalSeconds { get; }
    public int SessionCount { get; }
    public bool IsFuture { get; }
    public bool HasActivity { get; }
    public string? TopGameName { get; }
    public int IntensityLevel { get; }
    public string ToolTipText { get; }

    public static int ComputeIntensityLevel(long totalSeconds) => totalSeconds switch
    {
        <= 0 => 0,
        < 1800 => 1,
        < 5400 => 2,
        < 10800 => 3,
        _ => 4
    };
}

public sealed class HeatmapWeekColumnViewModel
{
    public HeatmapWeekColumnViewModel(string monthLabel, IReadOnlyList<HeatmapCellViewModel> days)
    {
        MonthLabel = monthLabel;
        Days = days;
    }

    public string MonthLabel { get; }
    public IReadOnlyList<HeatmapCellViewModel> Days { get; }
}

public static class HeatmapBuilder
{
    public const int WeekCount = 52;

    public static DateOnly GetGridStartDate(DateOnly today)
    {
        var mondayOffset = ((int)today.DayOfWeek + 6) % 7;
        var currentWeekMonday = today.AddDays(-mondayOffset);
        return currentWeekMonday.AddDays(-((WeekCount - 1) * 7));
    }

    public static List<HeatmapWeekColumnViewModel> BuildColumns(
        IReadOnlyList<DailyActivityPoint> dailyPoints,
        DateOnly today)
    {
        var byDate = new Dictionary<DateOnly, DailyActivityPoint>(dailyPoints.Count);
        foreach (var point in dailyPoints)
            byDate[point.Date] = point;

        var gridStart = GetGridStartDate(today);
        var columns = new List<HeatmapWeekColumnViewModel>(WeekCount);
        int lastLabeledMonth = -1;
        int lastLabelColumn = -10;

        for (int week = 0; week < WeekCount; week++)
        {
            var weekStart = gridStart.AddDays(week * 7);
            var days = new List<HeatmapCellViewModel>(7);
            DateOnly? monthStartDate = null;

            for (int dayOfWeek = 0; dayOfWeek < 7; dayOfWeek++)
            {
                var date = weekStart.AddDays(dayOfWeek);
                if (date.Day == 1 && date <= today)
                    monthStartDate = date;

                var isFuture = date > today;
                if (!isFuture && byDate.TryGetValue(date, out var point))
                    days.Add(new HeatmapCellViewModel(date, point.TotalSeconds, point.SessionCount, isFuture: false, point.TopGameName));
                else
                    days.Add(new HeatmapCellViewModel(date, 0, 0, isFuture));
            }

            var monthLabel = string.Empty;
            if (week == 0)
            {
                monthLabel = weekStart.ToString("MMM", CultureInfo.InvariantCulture);
                lastLabeledMonth = weekStart.Month;
                lastLabelColumn = 0;
            }
            else if (monthStartDate.HasValue &&
                     monthStartDate.Value.Month != lastLabeledMonth &&
                     week - lastLabelColumn >= 3)
            {
                monthLabel = monthStartDate.Value.ToString("MMM", CultureInfo.InvariantCulture);
                lastLabeledMonth = monthStartDate.Value.Month;
                lastLabelColumn = week;
            }

            columns.Add(new HeatmapWeekColumnViewModel(monthLabel, days));
        }

        return columns;
    }
}

public sealed class TopGameItemViewModel : ObservableObject
{
    private BitmapSource? _icon;

    public TopGameItemViewModel(TopGameEntry entry, BitmapSource? icon, bool isFirst = false)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        _icon = icon;
        IsFirst = isFirst;
        DurationText = Formatters.FormatDuration(entry.DurationSeconds);
        ShareRatio = entry.ShareRatio > 0 ? Math.Clamp(entry.ShareRatio, 0.03, 1.0) : 0.0;
        SharePercentText = entry.ShareRatio <= 0
            ? "0%"
            : entry.ShareRatio < 0.005
                ? "<1%"
                : $"{Math.Round(entry.ShareRatio * 100).ToString("0", CultureInfo.InvariantCulture)}%";
        SessionCountText = entry.SessionCount == 0
            ? "Offset only"
            : $"{entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")}";
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public bool IsFirst { get; }
    public BitmapSource? Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, value);
    }
    public string DurationText { get; }
    public string SharePercentText { get; }
    public double ShareRatio { get; }
    public string SessionCountText { get; }
}

public sealed class RecentActivityItemViewModel : ObservableObject
{
    private string _durationText;
    private BitmapSource? _icon;

    public RecentActivityItemViewModel(RecentActivityEntry entry, BitmapSource? icon = null)
    {
        SessionId = entry.SessionId;
        GameId = entry.GameId;
        GameName = entry.GameName;
        _icon = icon;
        StartedAtUtc = entry.StartedAtUtc;
        BaseDurationSeconds = entry.DurationSeconds;
        StartedText = Formatters.FormatLocalDateTime(entry.StartedAtUtc);
        IsOpen = entry.IsOpen;
        var displaySeconds = entry.IsOpen
            ? Math.Max(entry.DurationSeconds, (long)Math.Max(0, (DateTimeOffset.UtcNow - entry.StartedAtUtc).TotalSeconds))
            : entry.DurationSeconds;
        _durationText = entry.IsOpen
            ? Formatters.FormatLiveSessionDuration(displaySeconds)
            : Formatters.FormatSessionDuration(entry.DurationSeconds);
        StatusText = entry.IsOpen
            ? "Open"
            : entry.EndReason switch
            {
                SessionEndReason.SystemSuspend => "Sleep",
                SessionEndReason.AppShutdown => "AppShutdown",
                SessionEndReason.CrashRecovery => "CrashRecovery",
                SessionEndReason.Manual => "Manual",
                SessionEndReason.Normal => "Normal",
                _ => "Closed"
            };
        StatusKind = entry.IsOpen
            ? "Open"
            : entry.EndReason switch
            {
                SessionEndReason.Manual => "Manual",
                SessionEndReason.SystemSuspend => "Sleep",
                SessionEndReason.CrashRecovery => "Danger",
                _ => "Normal"
            };
    }

    public long SessionId { get; }
    public long GameId { get; }
    public string GameName { get; }
    public BitmapSource? Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, value);
    }
    public DateTimeOffset StartedAtUtc { get; }
    public long BaseDurationSeconds { get; }
    public string StartedText { get; }
    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }
    public bool IsOpen { get; }
    public string StatusText { get; }
    public string StatusKind { get; }

    public void UpdateLiveDuration(long liveSeconds)
    {
        if (!IsOpen)
            return;

        DurationText = Formatters.FormatLiveSessionDuration(liveSeconds);
    }
}

public sealed class WeekdayBarItemViewModel
{
    public WeekdayBarItemViewModel(WeekdayActivityEntry entry, bool isPeak)
    {
        DayOfWeek = entry.DayOfWeek;
        Label = entry.DayOfWeek switch
        {
            DayOfWeek.Monday => "Mon",
            DayOfWeek.Tuesday => "Tue",
            DayOfWeek.Wednesday => "Wed",
            DayOfWeek.Thursday => "Thu",
            DayOfWeek.Friday => "Fri",
            DayOfWeek.Saturday => "Sat",
            DayOfWeek.Sunday => "Sun",
            _ => entry.DayOfWeek.ToString()
        };
        DurationText = Formatters.FormatDuration(entry.TotalSeconds);
        SharePercentText = entry.ShareRatio <= 0
            ? "0%"
            : entry.ShareRatio < 0.005
                ? "<1%"
                : $"{Math.Round(entry.ShareRatio * 100).ToString("0", CultureInfo.InvariantCulture)}%";
        RelativeBarRatio = entry.RelativeBarRatio > 0 ? Math.Clamp(entry.RelativeBarRatio, 0.04, 1.0) : 0.0;
        IsPeak = isPeak;
        HasActivity = entry.TotalSeconds > 0;
        ToolTipText = entry.SessionCount == 0
            ? $"{entry.DayOfWeek} • No activity"
            : $"{entry.DayOfWeek} • {DurationText} • {entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")} ({SharePercentText})";
    }

    public DayOfWeek DayOfWeek { get; }
    public string Label { get; }
    public string DurationText { get; }
    public string SharePercentText { get; }
    public double RelativeBarRatio { get; }
    public bool IsPeak { get; }
    public bool HasActivity { get; }
    public string ToolTipText { get; }
}

public sealed class HourlyBarItemViewModel
{
    public HourlyBarItemViewModel(HourlyActivityEntry entry, bool isPeak)
    {
        Hour = entry.Hour;
        AxisLabel = entry.Hour is 0 or 6 or 12 or 18 or 23
            ? $"{entry.Hour:D2}"
            : string.Empty;
        DurationText = Formatters.FormatDuration(entry.TotalSeconds);
        RelativeBarRatio = entry.RelativeBarRatio > 0
            ? Math.Clamp(entry.RelativeBarRatio, 0.06, 1.0)
            : 0.0;
        IsPeak = isPeak;
        HasActivity = entry.TotalSeconds > 0;
        ToolTipText = entry.SessionCount == 0
            ? $"{entry.Hour.ToString("D2", CultureInfo.InvariantCulture)}:00–{entry.Hour.ToString("D2", CultureInfo.InvariantCulture)}:59 • No activity"
            : $"{entry.Hour.ToString("D2", CultureInfo.InvariantCulture)}:00–{entry.Hour.ToString("D2", CultureInfo.InvariantCulture)}:59 • {DurationText} • {entry.SessionCount.ToString(CultureInfo.InvariantCulture)} {(entry.SessionCount == 1 ? "session" : "sessions")}";
    }

    public int Hour { get; }
    public string AxisLabel { get; }
    public string DurationText { get; }
    public double RelativeBarRatio { get; }
    public bool IsPeak { get; }
    public bool HasActivity { get; }
    public string ToolTipText { get; }
}

public sealed class WeeklyActivityBarViewModel
{
    public WeeklyActivityBarViewModel(WeeklyActivityEntry entry)
    {
        WeekStartLocal = entry.WeekStartLocal;
        WeekLabel = entry.WeekLabel;
        TotalSeconds = entry.TotalSeconds;
        SessionCount = entry.SessionCount;
        DurationText = Formatters.FormatDuration(entry.TotalSeconds);
        RelativeBarRatio = entry.RelativeBarRatio > 0
            ? Math.Clamp(entry.RelativeBarRatio, 0.08, 1.0)
            : 0.0;
        IsPeak = entry.IsPeak;
        HasActivity = entry.TotalSeconds > 0;
        ToolTipText = entry.TotalSeconds <= 0
            ? $"Week of {entry.WeekLabel} • No activity"
            : $"Week of {entry.WeekLabel} • {DurationText} • {entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")}";
    }

    public DateOnly WeekStartLocal { get; }
    public string WeekLabel { get; }
    public long TotalSeconds { get; }
    public int SessionCount { get; }
    public string DurationText { get; }
    public double RelativeBarRatio { get; }
    public bool IsPeak { get; }
    public bool HasActivity { get; }
    public string ToolTipText { get; }
}

public sealed class BreakdownItemViewModel
{
    public BreakdownItemViewModel(BreakdownEntry entry)
    {
        Key = entry.Key;
        Label = entry.Label;
        GameCount = entry.GameCount;
        GameCountText = entry.GameCount == 1 ? "1 game" : $"{entry.GameCount} games";
        DurationText = Formatters.FormatDuration(entry.TotalSeconds);
        HasPlaytime = entry.TotalSeconds > 0;
        SharePercentText = entry.SharePercent <= 0
            ? "0%"
            : entry.SharePercent < 0.5
                ? "<1%"
                : $"{Math.Round(entry.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%";
        BarRatio = entry.BarRatio > 0 ? Math.Clamp(entry.BarRatio, 0.04, 1.0) : 0.0;
        ToolTipText = $"{entry.Label} • {GameCountText} • {DurationText} ({SharePercentText}) — Click to filter library";
    }

    public string Key { get; }
    public string Label { get; }
    public int GameCount { get; }
    public string GameCountText { get; }
    public string DurationText { get; }
    public bool HasPlaytime { get; }
    public string SharePercentText { get; }
    public double BarRatio { get; }
    public string ToolTipText { get; }
}

public sealed class AnnualMonthBarViewModel
{
    private static readonly string[] FullMonths =
    [
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"
    ];

    public AnnualMonthBarViewModel(AnnualMonthBucket bucket)
    {
        MonthIndex = bucket.MonthIndex;
        MonthLabel = bucket.MonthLabel;
        var fullName = bucket.MonthIndex is >= 1 and <= 12 ? FullMonths[bucket.MonthIndex - 1] : bucket.MonthLabel;
        DurationText = Formatters.FormatDuration(bucket.TotalSeconds);
        RelativeBarRatio = bucket.RelativeBarRatio > 0 ? Math.Clamp(bucket.RelativeBarRatio, 0.06, 1.0) : 0.0;
        IsPeak = bucket.IsPeak;
        HasActivity = bucket.TotalSeconds > 0;
        ToolTipText = bucket.SessionCount == 0
            ? $"{fullName} • No activity"
            : $"{fullName} • {DurationText} • {bucket.SessionCount} {(bucket.SessionCount == 1 ? "session" : "sessions")}";
    }

    public int MonthIndex { get; }
    public string MonthLabel { get; }
    public string DurationText { get; }
    public double RelativeBarRatio { get; }
    public bool IsPeak { get; }
    public bool HasActivity { get; }
    public string ToolTipText { get; }
}

public sealed class AnnualTopGameItemViewModel
{
    public AnnualTopGameItemViewModel(int rank, AnnualTopGame entry, BitmapSource? icon)
    {
        Rank = rank;
        RankText = $"#{rank}";
        IsFirst = rank == 1;
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Icon = icon;
        DurationText = Formatters.FormatDuration(entry.TotalSeconds);
        SharePercentText = entry.SharePercent <= 0
            ? "0%"
            : entry.SharePercent < 0.5
                ? "<1%"
                : $"{Math.Round(entry.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%";
        BarRatio = entry.BarRatio > 0 ? Math.Clamp(entry.BarRatio, 0.04, 1.0) : 0.0;
        SessionCountText = entry.SessionCount == 1 ? "1 session" : $"{entry.SessionCount} sessions";
    }

    public int Rank { get; }
    public string RankText { get; }
    public bool IsFirst { get; }
    public long GameId { get; }
    public string DisplayName { get; }
    public BitmapSource? Icon { get; }
    public string DurationText { get; }
    public string SharePercentText { get; }
    public double BarRatio { get; }
    public string SessionCountText { get; }
}

public sealed class AnnualCompletedGameItemViewModel
{
    public AnnualCompletedGameItemViewModel(AnnualCompletedGame entry, BitmapSource? icon = null)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Icon = icon;
        CompletedDateText = entry.CompletedAtLocal.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        HasRating = entry.PersonalRating.HasValue;
        RatingText = DossierDisplayHelpers.FormatRatingOutOfTen(entry.PersonalRating);
        HasYearPlaytime = entry.YearPlaytimeSeconds > 0;
        YearPlaytimeText = entry.YearPlaytimeSeconds > 0 ? Formatters.FormatDuration(entry.YearPlaytimeSeconds) : string.Empty;
    }

    public string GameIdText => GameId.ToString(CultureInfo.InvariantCulture);
    public long GameId { get; }
    public string DisplayName { get; }
    public BitmapSource? Icon { get; }
    public string CompletedDateText { get; }
    public bool HasRating { get; }
    public string RatingText { get; }
    public bool HasYearPlaytime { get; }
    public string YearPlaytimeText { get; }
}

public sealed class TimeOfDayBucketGameViewModel
{
    public TimeOfDayBucketGameViewModel(TimeOfDayBucketGame entry, BitmapSource? icon)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Icon = icon;
        DurationText = Formatters.FormatDuration(entry.DurationSeconds);
        SessionCountText = entry.SessionCount == 1 ? "1 session" : $"{entry.SessionCount} sessions";
        SharePercentText = entry.SharePercent <= 0
            ? "0%"
            : entry.SharePercent < 0.5
                ? "<1%"
                : $"{Math.Round(entry.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%";
        BarRatio = entry.BarRatio > 0 ? Math.Clamp(entry.BarRatio, 0.05, 1.0) : 0.0;
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public BitmapSource? Icon { get; }
    public string DurationText { get; }
    public string SessionCountText { get; }
    public string SharePercentText { get; }
    public double BarRatio { get; }
}

public sealed class TimeOfDayBucketViewModel : ObservableObject
{
    private bool _isSelected;

    public TimeOfDayBucketViewModel(
        TimeOfDayBucket bucket,
        bool isPeak,
        Func<long, string?, BitmapSource?>? resolveIcon = null)
    {
        Label = bucket.Label;
        RangeText = bucket.RangeText;
        TotalSeconds = bucket.TotalSeconds;
        SessionCount = bucket.SessionCount;
        DurationText = Formatters.FormatDuration(bucket.TotalSeconds);
        SessionCountText = bucket.SessionCount == 1 ? "1 session" : $"{bucket.SessionCount} sessions";
        AverageSessionText = bucket.SessionCount > 0 ? Formatters.FormatSessionDuration(bucket.AverageSessionSeconds) : "—";
        SummaryHeaderText = $"{bucket.Label}  •  {bucket.RangeText}";
        SummaryMetaText = $"{DurationText}  •  {SessionCountText}  •  Avg {AverageSessionText}";
        SharePercentText = bucket.SharePercent <= 0
            ? "0%"
            : bucket.SharePercent < 0.5
                ? "<1%"
                : $"{Math.Round(bucket.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%";
        BarRatio = bucket.BarRatio > 0 ? Math.Clamp(bucket.BarRatio, 0.04, 1.0) : 0.0;
        IsPeak = isPeak;
        HasActivity = bucket.TotalSeconds > 0;
        TopGames = bucket.TopGames
            .Select(g => new TimeOfDayBucketGameViewModel(g, resolveIcon?.Invoke(g.GameId, g.IconCachePath)))
            .ToList();
        HasTopGames = TopGames.Count > 0;
        ToolTipText = bucket.SessionCount == 0
            ? $"{bucket.Label} ({bucket.RangeText}) • No activity"
            : $"{bucket.Label} ({bucket.RangeText}) • {DurationText} ({SharePercentText}) • {SessionCountText} — Click to inspect games";
    }

    public string Label { get; }
    public string RangeText { get; }
    public long TotalSeconds { get; }
    public int SessionCount { get; }
    public string DurationText { get; }
    public string SessionCountText { get; }
    public string AverageSessionText { get; }
    public string SummaryHeaderText { get; }
    public string SummaryMetaText { get; }
    public string SharePercentText { get; }
    public double BarRatio { get; }
    public bool IsPeak { get; }
    public bool HasActivity { get; }
    public IReadOnlyList<TimeOfDayBucketGameViewModel> TopGames { get; }
    public bool HasTopGames { get; }
    public string ToolTipText { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class PlaystyleArchetypeViewModel
{
    public PlaystyleArchetypeViewModel(PlaystyleArchetype archetype)
    {
        Id = archetype.Id;
        Title = archetype.Title;
        Reason = archetype.Reason;
        Category = archetype.Category;
    }

    public string Id { get; }
    public string Title { get; }
    public string Reason { get; }
    public string Category { get; }
    public bool IsTempoIcon => string.Equals(Category, "Tempo", StringComparison.OrdinalIgnoreCase);
    public bool IsAchievementIcon => string.Equals(Category, "Achievement", StringComparison.OrdinalIgnoreCase);
    public bool IsPatternIcon => string.Equals(Category, "Pattern", StringComparison.OrdinalIgnoreCase);
    public bool IsFocusIcon => string.Equals(Category, "Focus", StringComparison.OrdinalIgnoreCase);
    public bool IsHabitIcon => string.Equals(Category, "Habit", StringComparison.OrdinalIgnoreCase);
    public bool IsMilestoneIcon => string.Equals(Category, "Milestone", StringComparison.OrdinalIgnoreCase);
}

public sealed class CalendarDaySessionLineViewModel
{
    public CalendarDaySessionLineViewModel(CalendarDaySessionEntry entry)
    {
        SessionId = entry.SessionId;
        var startStr = entry.StartedAtLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        var endStr = entry.IsOpen
            ? "LIVE"
            : entry.EndedAtLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        TimeRangeText = $"{startStr} – {endStr}";
        DurationText = entry.IsOpen
            ? Formatters.FormatLiveSessionDuration(entry.DurationSeconds)
            : Formatters.FormatSessionDuration(entry.DurationSeconds);
        SummaryLineText = $"{TimeRangeText}  •  {DurationText}";
        IsOpen = entry.IsOpen;
        StatusText = entry.IsOpen
            ? "Open"
            : entry.EndReason switch
            {
                SessionEndReason.SystemSuspend => "Sleep",
                SessionEndReason.AppShutdown => "AppShutdown",
                SessionEndReason.CrashRecovery => "CrashRecovery",
                SessionEndReason.Manual => "Manual",
                SessionEndReason.Normal => "Normal",
                _ => "Closed"
            };
        StatusKind = entry.IsOpen
            ? "Open"
            : entry.EndReason switch
            {
                SessionEndReason.Manual => "Manual",
                SessionEndReason.SystemSuspend => "Sleep",
                SessionEndReason.CrashRecovery => "Danger",
                _ => "Normal"
            };
        ShowNonNormalBadge = entry.IsOpen || entry.EndReason != SessionEndReason.Normal;
        Note = entry.Note;
        HasNote = !string.IsNullOrWhiteSpace(entry.Note);
    }

    public long SessionId { get; }
    public string TimeRangeText { get; }
    public string DurationText { get; }
    public string SummaryLineText { get; }
    public bool IsOpen { get; }
    public string StatusText { get; }
    public string StatusKind { get; }
    public bool ShowNonNormalBadge { get; }
    public string? Note { get; }
    public bool HasNote { get; }
}

public sealed class CalendarDayGameCardViewModel : ObservableObject
{
    private IReadOnlyList<CachedScreenshot> _matchedScreenshots = [];
    private int _representativeIndex;
    private BitmapSource? _representativeThumbnail;
    private bool _thumbnailLoadCompleted;

    public CalendarDayGameCardViewModel(
        CalendarDayGameGroup group,
        DateOnly dateLocal,
        BitmapSource? gameIcon = null)
    {
        GameId = group.GameId;
        GameDisplayName = group.GameDisplayName;
        DateLocal = dateLocal;
        GameIcon = gameIcon;
        TotalDurationSeconds = group.TotalDurationSeconds;
        TotalDurationText = group.TotalDurationSeconds < 60
            ? Formatters.FormatSessionDuration(group.TotalDurationSeconds)
            : Formatters.FormatDuration(group.TotalDurationSeconds);
        Sessions = group.Sessions.Select(static s => new CalendarDaySessionLineViewModel(s)).ToList();
        SessionIds = group.Sessions.Select(static s => s.SessionId).ToList();
        SessionCount = Sessions.Count;
        IsSingleSession = SessionCount == 1;
        HasMultipleSessions = SessionCount > 1;
        SessionCountBadgeText = $"{SessionCount} sessions";
        SingleSession = SessionCount == 1 ? Sessions[0] : null;
    }

    public long GameId { get; }
    public string GameDisplayName { get; }
    public DateOnly DateLocal { get; }
    public BitmapSource? GameIcon { get; }
    public long TotalDurationSeconds { get; }
    public string TotalDurationText { get; }
    public int SessionCount { get; }
    public bool IsSingleSession { get; }
    public bool HasMultipleSessions { get; }
    public string SessionCountBadgeText { get; }
    public IReadOnlyList<long> SessionIds { get; }
    public IReadOnlyList<CalendarDaySessionLineViewModel> Sessions { get; }
    public CalendarDaySessionLineViewModel? SingleSession { get; }

    public IReadOnlyList<CachedScreenshot> MatchedScreenshots => _matchedScreenshots;
    public int RepresentativeIndex => _representativeIndex;
    public int ScreenshotCount => _matchedScreenshots.Count;
    public bool HasScreenshots => _matchedScreenshots.Count > 0;
    public string ScreenshotBadgeText => _matchedScreenshots.Count.ToString(CultureInfo.InvariantCulture);
    public string ScreenshotToolTip => _matchedScreenshots.Count == 1
        ? "Open 1 screenshot captured on this day"
        : $"Open {_matchedScreenshots.Count} screenshots captured on this day";

    public BitmapSource? RepresentativeThumbnail
    {
        get => _representativeThumbnail;
        private set
        {
            if (SetProperty(ref _representativeThumbnail, value))
                OnPropertyChanged(nameof(HasRepresentativeThumbnail));
        }
    }

    public bool HasRepresentativeThumbnail => _representativeThumbnail is not null;
    public bool IsThumbnailUnavailable => _thumbnailLoadCompleted && _representativeThumbnail is null;
    public string ThumbnailPlaceholderText => _thumbnailLoadCompleted ? "Capture unavailable" : "Loading capture...";

    public void SetMatchedScreenshots(IReadOnlyList<CachedScreenshot> screenshots, int representativeIndex)
    {
        _matchedScreenshots = screenshots ?? [];
        _representativeIndex = _matchedScreenshots.Count > 0
            ? Math.Clamp(representativeIndex, 0, _matchedScreenshots.Count - 1)
            : 0;
        _thumbnailLoadCompleted = false;
        OnPropertyChanged(nameof(MatchedScreenshots));
        OnPropertyChanged(nameof(RepresentativeIndex));
        OnPropertyChanged(nameof(ScreenshotCount));
        OnPropertyChanged(nameof(HasScreenshots));
        OnPropertyChanged(nameof(ScreenshotBadgeText));
        OnPropertyChanged(nameof(ScreenshotToolTip));
        OnPropertyChanged(nameof(IsThumbnailUnavailable));
        OnPropertyChanged(nameof(ThumbnailPlaceholderText));
    }

    public void SetRepresentativeThumbnail(BitmapSource? thumbnail)
    {
        _thumbnailLoadCompleted = true;
        RepresentativeThumbnail = thumbnail;
        OnPropertyChanged(nameof(IsThumbnailUnavailable));
        OnPropertyChanged(nameof(ThumbnailPlaceholderText));
    }
}

public sealed class CalendarDayCellViewModel : ObservableObject
{
    private bool _isSelected;

    public CalendarDayCellViewModel(
        CalendarDayCell cell,
        BitmapSource? topGameIcon = null,
        Func<long, string?, BitmapSource?>? resolveGameIcon = null)
    {
        Date = cell.Date;
        DayNumberText = cell.Date.Day.ToString(CultureInfo.InvariantCulture);
        IsCurrentMonth = cell.IsCurrentMonth;
        IsToday = cell.IsToday;
        TotalSeconds = cell.TotalSeconds;
        SessionCount = cell.SessionCount;
        IntensityLevel = cell.IntensityLevel;
        HasActivity = cell.TotalSeconds > 0 || cell.SessionCount > 0;
        DurationShortText = cell.TotalSeconds > 0 ? Formatters.FormatDuration(cell.TotalSeconds) : string.Empty;
        TopGameId = cell.TopGameId;
        TopGameName = cell.TopGameName;
        TopGameIcon = topGameIcon;
        HasTopGameIcon = topGameIcon is not null && HasActivity;
        ExtraGamesCount = Math.Max(0, cell.DistinctGameCount - 1);
        HasExtraGames = ExtraGamesCount > 0 && HasActivity;
        ExtraGamesBadgeText = $"+{ExtraGamesCount}";
        GameCards = CalendarChronicleHelper.GroupDaySessionsByGame(cell.Sessions)
            .Select(g => new CalendarDayGameCardViewModel(
                g,
                cell.Date,
                resolveGameIcon?.Invoke(g.GameId, g.IconCachePath)))
            .ToList();

        if (cell.SessionCount == 0)
        {
            ToolTipText = $"{cell.Date.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)} • No activity";
        }
        else
        {
            var topPart = !string.IsNullOrWhiteSpace(cell.TopGameName)
                ? ExtraGamesCount > 0
                    ? $" • Top: {cell.TopGameName} (+{ExtraGamesCount} more)"
                    : $" • {cell.TopGameName}"
                : string.Empty;
            ToolTipText = $"{cell.Date.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)} • {Formatters.FormatSessionDuration(cell.TotalSeconds)} • {cell.SessionCount} {(cell.SessionCount == 1 ? "session" : "sessions")}{topPart}";
        }
    }

    public DateOnly Date { get; }
    public string DayNumberText { get; }
    public bool IsCurrentMonth { get; }
    public bool IsToday { get; }
    public long TotalSeconds { get; }
    public int SessionCount { get; }
    public int IntensityLevel { get; }
    public bool HasActivity { get; }
    public string DurationShortText { get; }
    public long? TopGameId { get; }
    public string? TopGameName { get; }
    public BitmapSource? TopGameIcon { get; }
    public bool HasTopGameIcon { get; }
    public int ExtraGamesCount { get; }
    public bool HasExtraGames { get; }
    public string ExtraGamesBadgeText { get; }
    public string ToolTipText { get; }
    public IReadOnlyList<CalendarDayGameCardViewModel> GameCards { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class HallOfFameLeaderboardItemViewModel
{
    public HallOfFameLeaderboardItemViewModel(
        HallOfFameLeaderboardEntry entry,
        BitmapSource? icon,
        long topSeconds,
        long totalLibrarySeconds)
    {
        Rank = entry.Rank;
        RankText = $"#{entry.Rank}";
        IsFirst = entry.Rank == 1;
        IsPodium = entry.Rank <= 3;
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Developer = entry.Developer ?? string.Empty;
        HasDeveloper = !string.IsNullOrWhiteSpace(entry.Developer);
        Icon = icon;
        IsHidden = entry.IsHidden;
        HasPlaytime = entry.TotalSeconds > 0;
        TotalPlaytimeText = Formatters.FormatDuration(entry.TotalSeconds);
        PlaytimeBreakdownToolTip = entry.ManualOffsetSeconds > 0
            ? $"REC {Formatters.FormatDuration(entry.RecordedSeconds)} • PRIOR {Formatters.FormatDuration(entry.ManualOffsetSeconds)}"
            : $"REC {Formatters.FormatDuration(entry.RecordedSeconds)}";

        var sharePercent = totalLibrarySeconds > 0 && entry.TotalSeconds > 0
            ? (double)entry.TotalSeconds * 100.0 / totalLibrarySeconds
            : 0.0;
        LifetimeSharePercentText = sharePercent <= 0
            ? "0%"
            : sharePercent < 0.1
                ? "<0.1%"
                : $"{sharePercent.ToString("0.0", CultureInfo.InvariantCulture)}%";

        PrestigeStatusIcon = DossierDisplayHelpers.ResolvePrestigeStatusIcon(entry.Status);
        HasPrestigeStatusIcon = PrestigeStatusIcon != PrestigeStatusIconKind.None;
        IsPrestigePlaying = PrestigeStatusIcon == PrestigeStatusIconKind.PlayingTriangle;
        IsPrestigeCompleted = PrestigeStatusIcon == PrestigeStatusIconKind.CompletedStar;
        IsPrestigeEndless = PrestigeStatusIcon == PrestigeStatusIconKind.EndlessInfinity;
        IsPrestigeOnHold = PrestigeStatusIcon == PrestigeStatusIconKind.OnHoldPause;
        PrestigeStatusToolTip = DossierDisplayHelpers.GetPrestigeStatusToolTip(entry.Status);

        HasRating = entry.PersonalRating.HasValue;
        RatingText = DossierDisplayHelpers.FormatRatingOutOfTen(entry.PersonalRating);
        ShareBarRatio = topSeconds > 0 && entry.TotalSeconds > 0
            ? Math.Clamp((double)entry.TotalSeconds / topSeconds, 0.01, 1.0)
            : 0.0;
    }

    public int Rank { get; }
    public string RankText { get; }
    public bool IsFirst { get; }
    public bool IsPodium { get; }
    public long GameId { get; }
    public string DisplayName { get; }
    public string Developer { get; }
    public bool HasDeveloper { get; }
    public BitmapSource? Icon { get; }
    public bool IsHidden { get; }
    public bool HasPlaytime { get; }
    public string TotalPlaytimeText { get; }
    public string PlaytimeBreakdownToolTip { get; }
    public string LifetimeSharePercentText { get; }
    public PrestigeStatusIconKind PrestigeStatusIcon { get; }
    public bool HasPrestigeStatusIcon { get; }
    public bool IsPrestigePlaying { get; }
    public bool IsPrestigeCompleted { get; }
    public bool IsPrestigeEndless { get; }
    public bool IsPrestigeOnHold { get; }
    public string? PrestigeStatusToolTip { get; }
    public bool HasRating { get; }
    public string RatingText { get; }
    public double ShareBarRatio { get; }
}

public sealed class HallOfFameClassicItemViewModel
{
    public HallOfFameClassicItemViewModel(HallOfFameClassicEntry entry, BitmapSource? icon)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Developer = entry.Developer ?? string.Empty;
        Icon = icon;
        IsHidden = entry.IsHidden;
        HasRating = entry.PersonalRating.HasValue;
        RatingText = DossierDisplayHelpers.FormatRatingOutOfTen(entry.PersonalRating);
        IsCompleted = entry.Status == GameStatus.Completed;
        TotalPlaytimeText = Formatters.FormatDuration(entry.TotalSeconds);
        HasCompletedDate = entry.CompletedAtLocal.HasValue;
        CompletedDateText = entry.CompletedAtLocal.HasValue
            ? $"Completed {entry.CompletedAtLocal.Value.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}"
            : string.Empty;

        SecondaryLineText = HasCompletedDate
            ? CompletedDateText
            : !string.IsNullOrWhiteSpace(Developer)
                ? Developer
                : entry.Status != GameStatus.None
                    ? DossierDisplayHelpers.GetStatusDisplayLabel(entry.Status)
                    : "Rated title";
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public string Developer { get; }
    public BitmapSource? Icon { get; }
    public bool IsHidden { get; }
    public bool HasRating { get; }
    public string RatingText { get; }
    public bool IsCompleted { get; }
    public string TotalPlaytimeText { get; }
    public bool HasCompletedDate { get; }
    public string CompletedDateText { get; }
    public string SecondaryLineText { get; }
}

public sealed class RatingTierTileViewModel
{
    public RatingTierTileViewModel(RatingTierGameEntry entry, BitmapSource? icon)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Developer = entry.Developer ?? string.Empty;
        Icon = icon;
        TotalSeconds = entry.TotalSeconds;
        PlaytimeText = Formatters.FormatDuration(entry.TotalSeconds);
        Status = entry.Status;
        IsHidden = entry.IsHidden;
        PrestigeStatusIcon = DossierDisplayHelpers.ResolvePrestigeStatusIcon(entry.Status);
        HasPrestigeStatusIcon = PrestigeStatusIcon != PrestigeStatusIconKind.None;
        IsPrestigePlaying = PrestigeStatusIcon == PrestigeStatusIconKind.PlayingTriangle;
        IsPrestigeCompleted = PrestigeStatusIcon == PrestigeStatusIconKind.CompletedStar;
        IsPrestigeEndless = PrestigeStatusIcon == PrestigeStatusIconKind.EndlessInfinity;
        IsPrestigeOnHold = PrestigeStatusIcon == PrestigeStatusIconKind.OnHoldPause;
        PrestigeStatusToolTip = DossierDisplayHelpers.GetPrestigeStatusToolTip(entry.Status);

        var statusLabel = entry.Status != GameStatus.None ? $" • {DossierDisplayHelpers.GetStatusDisplayLabel(entry.Status)}" : string.Empty;
        var hiddenLabel = entry.IsHidden ? " • Hidden" : string.Empty;
        ToolTipText = $"{DisplayName}\n{PlaytimeText}{statusLabel}{hiddenLabel}\nClick to open Game Dossier";
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public string Developer { get; }
    public BitmapSource? Icon { get; }
    public long TotalSeconds { get; }
    public string PlaytimeText { get; }
    public GameStatus Status { get; }
    public bool IsHidden { get; }
    public PrestigeStatusIconKind PrestigeStatusIcon { get; }
    public bool HasPrestigeStatusIcon { get; }
    public bool IsPrestigePlaying { get; }
    public bool IsPrestigeCompleted { get; }
    public bool IsPrestigeEndless { get; }
    public bool IsPrestigeOnHold { get; }
    public string? PrestigeStatusToolTip { get; }
    public string ToolTipText { get; }
}

public sealed class RatingTierShelfViewModel
{
    public RatingTierShelfViewModel(RatingTierShelf shelf, IReadOnlyList<RatingTierTileViewModel> games)
    {
        Score = shelf.Score;
        BadgeLabel = shelf.BadgeLabel;
        AccentHex = shelf.AccentHex;
        IsUnrated = shelf.IsUnrated;
        IsPinnacleTier = shelf.IsPinnacleTier;
        TotalPlaytimeSeconds = shelf.TotalPlaytimeSeconds;
        SharePercent = shelf.SharePercent;
        Games = games;
        CountText = games.Count == 1 ? "1 title" : $"{games.Count} titles";
        TelemetryText = $"{Formatters.FormatDuration(shelf.TotalPlaytimeSeconds)} • {RatingTiersBuilder.FormatSharePercent(shelf.SharePercent)}";
        ShowTelemetry = !shelf.IsUnrated;

        var color = ParseColor(shelf.AccentHex);
        AccentBrush = Freeze(color);
        BadgeBorderBrush = Freeze(System.Windows.Media.Color.FromArgb(shelf.IsUnrated ? (byte)0x38 : (byte)0x55, color.R, color.G, color.B));

        if (shelf.IsPinnacleTier)
        {
            var goldGrad = new System.Windows.Media.LinearGradientBrush(
                System.Windows.Media.Color.FromArgb(0x32, color.R, color.G, color.B),
                System.Windows.Media.Color.FromArgb(0x0E, color.R, color.G, color.B),
                new System.Windows.Point(0.5, 0.0),
                new System.Windows.Point(0.5, 1.0));
            goldGrad.Freeze();
            BadgeBgBrush = goldGrad;
            ShelfBackgroundBrush = Freeze(System.Windows.Media.Color.FromRgb(0x16, 0x15, 0x12));
            ShelfBorderBrush = Freeze(System.Windows.Media.Color.FromRgb(0x4A, 0x3B, 0x1B));
            TelemetryForegroundBrush = Freeze(System.Windows.Media.Color.FromRgb(0xD4, 0xBD, 0x86));
        }
        else if (shelf.IsUnrated)
        {
            BadgeBgBrush = Freeze(System.Windows.Media.Color.FromArgb(0x14, color.R, color.G, color.B));
            ShelfBackgroundBrush = Freeze(System.Windows.Media.Color.FromRgb(0x11, 0x11, 0x13));
            ShelfBorderBrush = Freeze(System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x24));
            TelemetryForegroundBrush = Freeze(System.Windows.Media.Color.FromRgb(0x76, 0x76, 0x7D));
        }
        else
        {
            BadgeBgBrush = Freeze(System.Windows.Media.Color.FromArgb(0x1E, color.R, color.G, color.B));
            ShelfBackgroundBrush = Freeze(System.Windows.Media.Color.FromRgb(0x13, 0x13, 0x15));
            ShelfBorderBrush = Freeze(System.Windows.Media.Color.FromRgb(0x24, 0x24, 0x28));
            TelemetryForegroundBrush = Freeze(System.Windows.Media.Color.FromRgb(0x96, 0x96, 0x9E));
        }
    }

    public double? Score { get; }
    public string BadgeLabel { get; }
    public string AccentHex { get; }
    public bool IsUnrated { get; }
    public bool IsPinnacleTier { get; }
    public long TotalPlaytimeSeconds { get; }
    public double SharePercent { get; }
    public string CountText { get; }
    public string TelemetryText { get; }
    public bool ShowTelemetry { get; }
    public System.Windows.Media.SolidColorBrush AccentBrush { get; }
    public System.Windows.Media.Brush BadgeBgBrush { get; }
    public System.Windows.Media.SolidColorBrush BadgeBorderBrush { get; }
    public System.Windows.Media.SolidColorBrush ShelfBackgroundBrush { get; }
    public System.Windows.Media.SolidColorBrush ShelfBorderBrush { get; }
    public System.Windows.Media.SolidColorBrush TelemetryForegroundBrush { get; }
    public IReadOnlyList<RatingTierTileViewModel> Games { get; }

    private static System.Windows.Media.Color ParseColor(string hex)
    {
        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color c)
                return c;
        }
        catch
        {
        }

        return System.Windows.Media.Color.FromRgb(0xE0, 0xA8, 0x4B);
    }

    private static System.Windows.Media.SolidColorBrush Freeze(System.Windows.Media.Color c)
    {
        var b = new System.Windows.Media.SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public sealed record PosterAspectOption(PosterAspectPreset Preset, string Label, string FileSuffix)
{
    public override string ToString() => Label;
}

public sealed class OnThisDayScreenshotThumbViewModel
{
    public OnThisDayScreenshotThumbViewModel(
        CachedScreenshot screenshot,
        BitmapSource? thumbnail,
        long gameId,
        string gameDisplayName,
        BitmapSource? gameIcon,
        DateOnly dateLocal,
        IReadOnlyList<CachedScreenshot> groupScreenshots,
        int indexInGroup)
    {
        Screenshot = screenshot;
        Thumbnail = thumbnail;
        GameId = gameId;
        GameDisplayName = gameDisplayName;
        GameIcon = gameIcon;
        DateLocal = dateLocal;
        GroupScreenshots = groupScreenshots;
        IndexInGroup = indexInGroup;
        ToolTipText = $"{Path.GetFileName(screenshot.FilePath)} • {screenshot.CapturedUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    public CachedScreenshot Screenshot { get; }
    public BitmapSource? Thumbnail { get; }
    public long GameId { get; }
    public string GameDisplayName { get; }
    public BitmapSource? GameIcon { get; }
    public DateOnly DateLocal { get; }
    public IReadOnlyList<CachedScreenshot> GroupScreenshots { get; }
    public int IndexInGroup { get; }
    public string ToolTipText { get; }
}

public sealed class OnThisDayGameItemViewModel
{
    public OnThisDayGameItemViewModel(
        OnThisDayGameEntry entry,
        BitmapSource? icon,
        DateOnly dateLocal,
        IReadOnlyList<OnThisDayScreenshotThumbViewModel> screenshots)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        Icon = icon;
        DateLocal = dateLocal;
        DurationText = Formatters.FormatDuration(entry.TotalSeconds);
        SessionCountText = entry.SessionCount == 1 ? "1 session" : $"{entry.SessionCount} sessions";
        MetaText = $"{DurationText} • {SessionCountText}";
        Screenshots = screenshots;
        HasScreenshots = screenshots.Count > 0;
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public BitmapSource? Icon { get; }
    public DateOnly DateLocal { get; }
    public string DurationText { get; }
    public string SessionCountText { get; }
    public string MetaText { get; }
    public IReadOnlyList<OnThisDayScreenshotThumbViewModel> Screenshots { get; }
    public bool HasScreenshots { get; }
}

public sealed class OnThisDayYearGroupViewModel
{
    public OnThisDayYearGroupViewModel(
        OnThisDayYearGroup group,
        IReadOnlyList<OnThisDayGameItemViewModel> games)
    {
        Year = group.Year;
        DateLocal = group.DateLocal;
        YearsAgoText = group.YearsAgo == 1 ? "1 year ago" : $"{group.YearsAgo} years ago";
        DateText = group.DateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        HeaderText = $"{YearsAgoText}  •  {DateText}";
        SummaryText = $"{Formatters.FormatDuration(group.TotalSeconds)} • {(group.SessionCount == 1 ? "1 session" : $"{group.SessionCount} sessions")}";
        Games = games;
    }

    public int Year { get; }
    public DateOnly DateLocal { get; }
    public string YearsAgoText { get; }
    public string DateText { get; }
    public string HeaderText { get; }
    public string SummaryText { get; }
    public IReadOnlyList<OnThisDayGameItemViewModel> Games { get; }
}

public enum TierPoolFilterMode
{
    All,
    Completed,
    Played
}

public sealed class TierListOptionViewModel : ObservableObject
{
    private string _name;

    public TierListOptionViewModel(TierListRecord record)
    {
        Id = record.Id;
        _name = record.Name;
        Record = record;
    }

    public long Id { get; }
    public TierListRecord Record { get; set; }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public override string ToString() => Name;
}

public sealed class TierGameTileViewModel : ObservableObject
{
    private string? _tierKey;

    public TierGameTileViewModel(GameListItemViewModel source, string? tierKey = null)
    {
        GameId = source.Id;
        DisplayName = source.DisplayName;
        Icon = source.Icon;
        TotalSeconds = source.TotalSeconds;
        PlaytimeText = source.TotalPlaytimeText;
        PersonalRating = source.Game.PersonalRating;
        Status = source.Status;
        IsHidden = source.IsHidden;
        _tierKey = tierKey;
        ToolTipText = PersonalRating.HasValue
            ? $"{DisplayName}  •  {PlaytimeText}  •  {DossierDisplayHelpers.FormatRatingOutOfTen(PersonalRating)}"
            : $"{DisplayName}  •  {PlaytimeText}";
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public BitmapSource? Icon { get; }
    public long TotalSeconds { get; }
    public string PlaytimeText { get; }
    public double? PersonalRating { get; }
    public GameStatus Status { get; }
    public bool IsHidden { get; }
    public string ToolTipText { get; }

    public string? TierKey
    {
        get => _tierKey;
        set
        {
            if (SetProperty(ref _tierKey, value))
                OnPropertyChanged(nameof(IsRanked));
        }
    }

    public bool IsRanked => !string.IsNullOrEmpty(_tierKey);
}

public sealed class TierRowViewModel : ObservableObject
{
    private string _label;
    private bool _isEditingLabel;
    private string _editingLabelText;
    private bool _isDropTarget;

    public TierRowViewModel(TierDefinition definition)
    {
        Key = definition.Key;
        _label = definition.Label;
        _editingLabelText = definition.Label;
        ColorHex = definition.ColorHex;
        var accentColor = ParseColor(definition.ColorHex);
        ColorBrush = FreezeBrush(accentColor);
        BadgeBackgroundBrush = BuildTintedBadgeBrush(accentColor);
    }

    public string Key { get; }
    public string ColorHex { get; }
    public System.Windows.Media.SolidColorBrush ColorBrush { get; }
    public System.Windows.Media.SolidColorBrush BadgeBackgroundBrush { get; }
    public System.Collections.ObjectModel.ObservableCollection<TierGameTileViewModel> Games { get; } = [];
    public bool IsEmpty => Games.Count == 0;
    public bool HasGames => Games.Count > 0;
    public string CountText => Games.Count == 0 ? string.Empty : Games.Count.ToString(CultureInfo.InvariantCulture);
    public double LabelFontSize => _label.Length <= 2 ? 18.0 : (_label.Length <= 6 ? 12.0 : 10.0);

    public string Label
    {
        get => _label;
        set
        {
            if (SetProperty(ref _label, value))
            {
                OnPropertyChanged(nameof(MoveMenuHeader));
                OnPropertyChanged(nameof(LabelFontSize));
            }
        }
    }

    public string MoveMenuHeader => string.Equals(_label, Key, StringComparison.OrdinalIgnoreCase)
        ? $"Move to {Key}"
        : $"Move to {Key} ({_label})";

    public bool IsEditingLabel
    {
        get => _isEditingLabel;
        private set => SetProperty(ref _isEditingLabel, value);
    }

    public string EditingLabelText
    {
        get => _editingLabelText;
        set => SetProperty(ref _editingLabelText, value);
    }

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetProperty(ref _isDropTarget, value);
    }

    public void BeginEditLabel()
    {
        EditingLabelText = _label;
        IsEditingLabel = true;
    }

    public void CancelEditLabel()
    {
        EditingLabelText = _label;
        IsEditingLabel = false;
    }

    public void ApplyLabel(string newLabel)
    {
        Label = newLabel;
        EditingLabelText = newLabel;
        IsEditingLabel = false;
    }

    public void NotifyCountChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasGames));
        OnPropertyChanged(nameof(CountText));
    }

    public TierDefinition ToDefinition() => new()
    {
        Key = Key,
        Label = Label,
        ColorHex = ColorHex
    };

    private static System.Windows.Media.Color ParseColor(string hex)
    {
        try
        {
            if (System.Windows.Media.ColorConverter.ConvertFromString(hex) is System.Windows.Media.Color c)
                return c;
        }
        catch
        {
        }

        return System.Windows.Media.Color.FromRgb(0xE0, 0xA8, 0x4B);
    }

    private static System.Windows.Media.SolidColorBrush FreezeBrush(System.Windows.Media.Color c)
    {
        var b = new System.Windows.Media.SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static System.Windows.Media.SolidColorBrush BuildTintedBadgeBrush(System.Windows.Media.Color accent)
    {
        // ~11% opacity tint of tier accent blended onto #161618
        const double alpha = 0.11;
        byte r = (byte)Math.Clamp(Math.Round((0x16 * (1.0 - alpha)) + (accent.R * alpha)), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round((0x16 * (1.0 - alpha)) + (accent.G * alpha)), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round((0x18 * (1.0 - alpha)) + (accent.B * alpha)), 0, 255);
        return FreezeBrush(System.Windows.Media.Color.FromRgb(r, g, b));
    }
}

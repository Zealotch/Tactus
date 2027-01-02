using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed class HeatmapCellViewModel
{
    public HeatmapCellViewModel(DateOnly date, long totalSeconds, int sessionCount, bool isFuture)
    {
        Date = date;
        TotalSeconds = totalSeconds;
        SessionCount = sessionCount;
        IsFuture = isFuture;
        IntensityLevel = isFuture ? 0 : ComputeIntensityLevel(totalSeconds);
        ToolTipText = isFuture
            ? string.Empty
            : sessionCount == 0
                ? $"{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} • No activity"
                : $"{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} • {Formatters.FormatSessionDuration(totalSeconds)} • {sessionCount} {(sessionCount == 1 ? "session" : "sessions")}";
    }

    public DateOnly Date { get; }
    public long TotalSeconds { get; }
    public int SessionCount { get; }
    public bool IsFuture { get; }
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
                    days.Add(new HeatmapCellViewModel(date, point.TotalSeconds, point.SessionCount, isFuture: false));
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

    public TopGameItemViewModel(TopGameEntry entry, BitmapSource? icon)
    {
        GameId = entry.GameId;
        DisplayName = entry.DisplayName;
        _icon = icon;
        DurationText = Formatters.FormatDuration(entry.DurationSeconds);
        ShareRatio = entry.ShareRatio > 0 ? Math.Clamp(entry.ShareRatio, 0.03, 1.0) : 0.0;
        SharePercentText = entry.ShareRatio <= 0
            ? "0%"
            : entry.ShareRatio < 0.005
                ? "<1%"
                : $"{Math.Round(entry.ShareRatio * 100):0}%";
        SessionCountText = entry.SessionCount == 0
            ? "Offset only"
            : $"{entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")}";
    }

    public long GameId { get; }
    public string DisplayName { get; }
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

    public RecentActivityItemViewModel(RecentActivityEntry entry)
    {
        SessionId = entry.SessionId;
        GameId = entry.GameId;
        GameName = entry.GameName;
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
                : $"{Math.Round(entry.ShareRatio * 100):0}%";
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
            ? $"{entry.Hour:D2}:00–{entry.Hour:D2}:59 • No activity"
            : $"{entry.Hour:D2}:00–{entry.Hour:D2}:59 • {DurationText} • {entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")}";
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
                : $"{Math.Round(entry.SharePercent):0}%";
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
                : $"{Math.Round(entry.SharePercent):0}%";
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
        CompletedDateText = entry.CompletedAtLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
        HasRating = entry.PersonalRating.HasValue;
        RatingText = entry.PersonalRating.HasValue ? $"{entry.PersonalRating.Value}/10" : string.Empty;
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
                : $"{Math.Round(entry.SharePercent):0}%";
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
                : $"{Math.Round(bucket.SharePercent):0}%";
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
}

public sealed class CalendarDaySessionViewModel
{
    public CalendarDaySessionViewModel(CalendarDaySessionEntry entry)
    {
        SessionId = entry.SessionId;
        GameId = entry.GameId;
        GameDisplayName = entry.GameDisplayName;
        var startStr = entry.StartedAtLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        var endStr = entry.IsOpen
            ? "LIVE"
            : entry.EndedAtLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        TimeRangeText = $"{startStr} – {endStr}";
        DurationText = entry.IsOpen
            ? Formatters.FormatLiveSessionDuration(entry.DurationSeconds)
            : Formatters.FormatSessionDuration(entry.DurationSeconds);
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
        Note = entry.Note;
        HasNote = !string.IsNullOrWhiteSpace(entry.Note);
    }

    public long SessionId { get; }
    public long GameId { get; }
    public string GameDisplayName { get; }
    public string TimeRangeText { get; }
    public string DurationText { get; }
    public bool IsOpen { get; }
    public string StatusText { get; }
    public string StatusKind { get; }
    public string? Note { get; }
    public bool HasNote { get; }
}

public sealed class CalendarDayCellViewModel : ObservableObject
{
    private bool _isSelected;

    public CalendarDayCellViewModel(CalendarDayCell cell, BitmapSource? topGameIcon = null)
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
        Sessions = cell.Sessions.Select(static s => new CalendarDaySessionViewModel(s)).ToList();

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
    public IReadOnlyList<CalendarDaySessionViewModel> Sessions { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public sealed class HallOfFameLeaderboardItemViewModel
{
    public HallOfFameLeaderboardItemViewModel(HallOfFameLeaderboardEntry entry, BitmapSource? icon, long topSeconds)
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
        TotalPlaytimeText = Formatters.FormatDuration(entry.TotalSeconds);
        SubPlaytimeText = entry.ManualOffsetSeconds > 0
            ? $"REC {Formatters.FormatDuration(entry.RecordedSeconds)} • PRIOR {Formatters.FormatDuration(entry.ManualOffsetSeconds)}"
            : $"REC {Formatters.FormatDuration(entry.RecordedSeconds)}";
        StatusBadgeText = entry.Status switch
        {
            GameStatus.None => string.Empty,
            GameStatus.OnHold => "ON HOLD",
            _ => entry.Status.ToDbString().ToUpperInvariant()
        };
        HasStatusBadge = !string.IsNullOrEmpty(StatusBadgeText);
        HasRating = entry.PersonalRating.HasValue;
        RatingText = entry.PersonalRating.HasValue ? $"{entry.PersonalRating.Value}/10" : string.Empty;
        ShareBarRatio = topSeconds > 0 && entry.TotalSeconds > 0
            ? Math.Clamp((double)entry.TotalSeconds / topSeconds, 0.04, 1.0)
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
    public string TotalPlaytimeText { get; }
    public string SubPlaytimeText { get; }
    public string StatusBadgeText { get; }
    public bool HasStatusBadge { get; }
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
        HasRating = entry.PersonalRating.HasValue;
        RatingText = entry.PersonalRating.HasValue ? $"{entry.PersonalRating.Value}/10" : string.Empty;
        IsCompleted = entry.Status == GameStatus.Completed;
        StatusBadgeText = entry.Status switch
        {
            GameStatus.None => string.Empty,
            GameStatus.OnHold => "ON HOLD",
            _ => entry.Status.ToDbString().ToUpperInvariant()
        };
        HasStatusBadge = !string.IsNullOrEmpty(StatusBadgeText);
        TotalPlaytimeText = Formatters.FormatDuration(entry.TotalSeconds);
        HasCompletedDate = entry.CompletedAtLocal.HasValue;
        CompletedDateText = entry.CompletedAtLocal.HasValue
            ? $"Completed {entry.CompletedAtLocal.Value.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}"
            : string.Empty;
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public string Developer { get; }
    public BitmapSource? Icon { get; }
    public bool HasRating { get; }
    public string RatingText { get; }
    public bool IsCompleted { get; }
    public string StatusBadgeText { get; }
    public bool HasStatusBadge { get; }
    public string TotalPlaytimeText { get; }
    public bool HasCompletedDate { get; }
    public string CompletedDateText { get; }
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
        ToolTipText = $"{Path.GetFileName(screenshot.FilePath)} • {screenshot.CapturedUtc.ToLocalTime():HH:mm}";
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
            ? $"{DisplayName}  •  {PlaytimeText}  •  {PersonalRating.Value}/10"
            : $"{DisplayName}  •  {PlaytimeText}";
    }

    public long GameId { get; }
    public string DisplayName { get; }
    public BitmapSource? Icon { get; }
    public long TotalSeconds { get; }
    public string PlaytimeText { get; }
    public int? PersonalRating { get; }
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

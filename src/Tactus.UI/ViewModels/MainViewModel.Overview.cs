using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed partial class MainViewModel
{
    public TimeframePeriod SelectedOverviewPeriod
    {
        get => _selectedOverviewPeriod;
        set
        {
            if (SetProperty(ref _selectedOverviewPeriod, value))
            {
                OnPropertyChanged(nameof(IsOverviewPeriod7D));
                OnPropertyChanged(nameof(IsOverviewPeriod30D));
                OnPropertyChanged(nameof(IsOverviewPeriodAll));
                _ = LoadOverviewAsync();
            }
        }
    }

    public bool IsOverviewPeriod7D => _selectedOverviewPeriod == TimeframePeriod.Last7Days;
    public bool IsOverviewPeriod30D => _selectedOverviewPeriod == TimeframePeriod.Last30Days;
    public bool IsOverviewPeriodAll => _selectedOverviewPeriod == TimeframePeriod.AllTime;

    public OverviewSubTab SelectedOverviewTab
    {
        get => _selectedOverviewTab;
        set
        {
            if (SetProperty(ref _selectedOverviewTab, value))
            {
                OnPropertyChanged(nameof(IsOverviewActivityTab));
                OnPropertyChanged(nameof(IsOverviewRecapTab));
                OnPropertyChanged(nameof(IsOverviewAnnualTab));
                OnPropertyChanged(nameof(IsOverviewCalendarTab));
                if (value == OverviewSubTab.PeriodRecap)
                    _ = LoadRecapAsync();
                else if (value == OverviewSubTab.AnnualRecap)
                    _ = LoadAnnualRecapAsync();
                else if (value == OverviewSubTab.Calendar)
                    _ = LoadCalendarAsync();
            }
        }
    }

    public bool IsOverviewActivityTab => _selectedOverviewTab == OverviewSubTab.Activity;
    public bool IsOverviewRecapTab => _selectedOverviewTab == OverviewSubTab.PeriodRecap;
    public bool IsOverviewAnnualTab => _selectedOverviewTab == OverviewSubTab.AnnualRecap;
    public bool IsOverviewCalendarTab => _selectedOverviewTab == OverviewSubTab.Calendar;

    public PosterAspectOption SelectedPosterAspectOption
    {
        get => _selectedPosterAspectOption;
        set
        {
            var next = value ?? PosterAspectOptions[0];
            if (SetProperty(ref _selectedPosterAspectOption, next))
                OnPropertyChanged(nameof(AnnualExportFileName));
        }
    }

    public string CalendarMonthLabel => new DateOnly(_calendarYear, _calendarMonth, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture);
    public string CalendarSummaryText { get => _calendarSummaryText; private set => SetProperty(ref _calendarSummaryText, value); }
    public CalendarDayCellViewModel? SelectedCalendarDay
    {
        get => _selectedCalendarDay;
        private set => SetProperty(ref _selectedCalendarDay, value);
    }
    public string SelectedCalendarDayHeaderText { get => _selectedCalendarDayHeaderText; private set => SetProperty(ref _selectedCalendarDayHeaderText, value); }
    public string SelectedCalendarDaySummaryText { get => _selectedCalendarDaySummaryText; private set => SetProperty(ref _selectedCalendarDaySummaryText, value); }
    public bool HasSelectedCalendarDaySessions => SelectedCalendarDaySessions.Count > 0;

    public int SelectedAnnualYear
    {
        get => _selectedAnnualYear;
        set
        {
            if (SetProperty(ref _selectedAnnualYear, value))
            {
                OnPropertyChanged(nameof(AnnualTopGamesHeaderText));
                OnPropertyChanged(nameof(AnnualCompletedHeaderText));
                OnPropertyChanged(nameof(AnnualEmptyYearText));
                OnPropertyChanged(nameof(AnnualExportFileName));
                if (!_suppressAnnualYearReload)
                    _ = LoadAnnualRecapAsync();
            }
        }
    }

    public AnnualRecapReport? CurrentAnnualReport => _currentAnnualReport;
    public string AnnualTotalPlaytimeText { get => _annualTotalPlaytimeText; private set => SetProperty(ref _annualTotalPlaytimeText, value); }
    public bool AnnualHasPlaytime { get => _annualHasPlaytime; private set => SetProperty(ref _annualHasPlaytime, value); }
    public bool AnnualHasData { get => _annualHasData; private set => SetProperty(ref _annualHasData, value); }
    public bool AnnualHasSessions { get => _annualHasSessions; private set => SetProperty(ref _annualHasSessions, value); }
    public string AnnualSessionsText { get => _annualSessionsText; private set => SetProperty(ref _annualSessionsText, value); }
    public string AnnualActiveDaysText { get => _annualActiveDaysText; private set => SetProperty(ref _annualActiveDaysText, value); }
    public string AnnualPlayedGamesText { get => _annualPlayedGamesText; private set => SetProperty(ref _annualPlayedGamesText, value); }
    public string AnnualLongestStreakText { get => _annualLongestStreakText; private set => SetProperty(ref _annualLongestStreakText, value); }
    public string AnnualPeakMonthText { get => _annualPeakMonthText; private set => SetProperty(ref _annualPeakMonthText, value); }
    public string AnnualPeakMonthSubText { get => _annualPeakMonthSubText; private set => SetProperty(ref _annualPeakMonthSubText, value); }
    public string AnnualFavoriteDayText { get => _annualFavoriteDayText; private set => SetProperty(ref _annualFavoriteDayText, value); }
    public bool AnnualHasLongestSession { get => _annualHasLongestSession; private set => SetProperty(ref _annualHasLongestSession, value); }
    public long AnnualLongestSessionGameId { get => _annualLongestSessionGameId; private set => SetProperty(ref _annualLongestSessionGameId, value); }
    public string AnnualLongestSessionDurationText { get => _annualLongestSessionDurationText; private set => SetProperty(ref _annualLongestSessionDurationText, value); }
    public string AnnualLongestSessionGameText { get => _annualLongestSessionGameText; private set => SetProperty(ref _annualLongestSessionGameText, value); }
    public string AnnualLongestSessionDateText { get => _annualLongestSessionDateText; private set => SetProperty(ref _annualLongestSessionDateText, value); }
    public string AnnualPeakTimeOfDayText { get => _annualPeakTimeOfDayText; private set => SetProperty(ref _annualPeakTimeOfDayText, value); }
    public bool HasAnnualArchetypes => AnnualArchetypes.Count > 0;
    public bool AnnualHasYoY { get => _annualHasYoY; private set => SetProperty(ref _annualHasYoY, value); }
    public string AnnualYoYBadgeText { get => _annualYoYBadgeText; private set => SetProperty(ref _annualYoYBadgeText, value); }
    public bool AnnualYoYIsPositive { get => _annualYoYIsPositive; private set => SetProperty(ref _annualYoYIsPositive, value); }
    public bool AnnualYoYIsNegative { get => _annualYoYIsNegative; private set => SetProperty(ref _annualYoYIsNegative, value); }
    public string AnnualYoYToolTip { get => _annualYoYToolTip; private set => SetProperty(ref _annualYoYToolTip, value); }
    public bool HasAnnualTopGames => AnnualTopGames.Count > 0;
    public bool HasAnnualCompletedGames => AnnualCompletedGames.Count > 0;
    public string AnnualTopGamesHeaderText => $"TOP 5 GAMES OF {_selectedAnnualYear}";
    public string AnnualCompletedHeaderText => $"COMPLETED IN {_selectedAnnualYear}";
    public string AnnualEmptyYearText => $"No recorded sessions in {_selectedAnnualYear} yet.";
    public string AnnualExportFileName => $"Tactus-{_selectedAnnualYear}-Recap{_selectedPosterAspectOption.FileSuffix}.png";

    public RecapPeriodMode RecapMode
    {
        get => _recapMode;
        set
        {
            if (SetProperty(ref _recapMode, value))
            {
                ClampRecapPeriodToCurrent();
                NotifyRecapPeriodChanged();
                _ = LoadRecapAsync();
            }
        }
    }

    public bool IsRecapMonthMode => _recapMode == RecapPeriodMode.Month;
    public bool IsRecapYearMode => _recapMode == RecapPeriodMode.Year;

    public string RecapPeriodLabel => _recapMode == RecapPeriodMode.Month
        ? $"{_recapYear:D4}-{_recapMonth:D2} • {new DateOnly(_recapYear, _recapMonth, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)}"
        : _recapYear.ToString(CultureInfo.InvariantCulture);

    public string RecapExportFileName => _recapMode == RecapPeriodMode.Month
        ? $"tactus-recap-{_recapYear:D4}-{_recapMonth:D2}.md"
        : $"tactus-recap-{_recapYear:D4}.md";

    public bool CanStepRecapNext
    {
        get
        {
            var now = DateTime.Now;
            return _recapMode == RecapPeriodMode.Month
                ? _recapYear < now.Year || (_recapYear == now.Year && _recapMonth < now.Month)
                : _recapYear < now.Year;
        }
    }

    public string RecapTotalPlaytimeText { get => _recapTotalPlaytimeText; private set => SetProperty(ref _recapTotalPlaytimeText, value); }
    public bool RecapHasPlaytime { get => _recapHasPlaytime; private set => SetProperty(ref _recapHasPlaytime, value); }
    public bool RecapHasSessions { get => _recapHasSessions; private set => SetProperty(ref _recapHasSessions, value); }
    public string RecapActiveDaysSummaryText { get => _recapActiveDaysSummaryText; private set => SetProperty(ref _recapActiveDaysSummaryText, value); }
    public string RecapSessionsText { get => _recapSessionsText; private set => SetProperty(ref _recapSessionsText, value); }
    public string RecapAvgSessionText { get => _recapAvgSessionText; private set => SetProperty(ref _recapAvgSessionText, value); }
    public string RecapLongestSessionText { get => _recapLongestSessionText; private set => SetProperty(ref _recapLongestSessionText, value); }
    public string RecapLongestSessionSubText { get => _recapLongestSessionSubText; private set => SetProperty(ref _recapLongestSessionSubText, value); }
    public string RecapLongestStreakText { get => _recapLongestStreakText; private set => SetProperty(ref _recapLongestStreakText, value); }
    public string RecapPeakDayText { get => _recapPeakDayText; private set => SetProperty(ref _recapPeakDayText, value); }
    public string RecapPeakDaySubText { get => _recapPeakDaySubText; private set => SetProperty(ref _recapPeakDaySubText, value); }
    public string RecapPeakHourSummaryText { get => _recapPeakHourSummaryText; private set => SetProperty(ref _recapPeakHourSummaryText, value); }
    public string RecapPeakTimeOfDayText { get => _recapPeakTimeOfDayText; private set => SetProperty(ref _recapPeakTimeOfDayText, value); }
    public bool HasRecapTopGames => RecapTopGames.Count > 0;

    public string OverviewSubtitleText => ShowHidden ? "Including Hidden" : "All Library Activity";
    public string OverviewTotalPlaytimeText { get => _overviewTotalPlaytimeText; private set => SetProperty(ref _overviewTotalPlaytimeText, value); }
    public bool OverviewHasPlaytime { get => _overviewHasPlaytime; private set => SetProperty(ref _overviewHasPlaytime, value); }
    public string OverviewRecordedText { get => _overviewRecordedText; private set => SetProperty(ref _overviewRecordedText, value); }
    public string OverviewManualOffsetText { get => _overviewManualOffsetText; private set => SetProperty(ref _overviewManualOffsetText, value); }
    public string OverviewLast7DaysText { get => _overviewLast7DaysText; private set => SetProperty(ref _overviewLast7DaysText, value); }
    public string OverviewLast30DaysText { get => _overviewLast30DaysText; private set => SetProperty(ref _overviewLast30DaysText, value); }
    public string OverviewActiveDays30Text { get => _overviewActiveDays30Text; private set => SetProperty(ref _overviewActiveDays30Text, value); }
    public string OverviewTotalSessionsText { get => _overviewTotalSessionsText; private set => SetProperty(ref _overviewTotalSessionsText, value); }
    public string OverviewPlayedGamesText { get => _overviewPlayedGamesText; private set => SetProperty(ref _overviewPlayedGamesText, value); }
    public bool HasOverviewTopGames => OverviewTopGames.Count > 0;
    public bool HasOverviewRecentActivity => OverviewRecentActivity.Count > 0;


    private void SelectOverview()
    {
        if (!HasGames)
            return;

        IsOverviewSelected = true;
        if (SelectedGameItem is not null)
        {
            _suppressDetailAutoLoad = true;
            try
            {
                SelectedGameItem = null;
            }
            finally
            {
                _suppressDetailAutoLoad = false;
            }

            ClearDetail();
        }

        _ = LoadOverviewAsync();
        if (IsOverviewRecapTab)
            _ = LoadRecapAsync();
        else if (IsOverviewAnnualTab)
            _ = LoadAnnualRecapAsync();
        else if (IsOverviewCalendarTab)
            _ = LoadCalendarAsync();
    }

    public void OpenOverviewActivity()
    {
        if (!HasGames)
            return;

        SelectedOverviewTab = OverviewSubTab.Activity;
        SelectOverview();
    }

    public void OpenOverviewRecap()
    {
        if (!HasGames)
            return;

        SelectOverview();
        SelectedOverviewTab = OverviewSubTab.PeriodRecap;
        _ = LoadRecapAsync();
    }

    public void OpenOverviewAnnual()
    {
        if (!HasGames)
            return;

        SelectOverview();
        SelectedOverviewTab = OverviewSubTab.AnnualRecap;
        _ = LoadAnnualRecapAsync();
    }

    public void OpenOverviewCalendar()
    {
        if (!HasGames)
            return;

        SelectOverview();
        SelectedOverviewTab = OverviewSubTab.Calendar;
        _ = LoadCalendarAsync();
    }

    private void SetOverviewTab(object? parameter)
    {
        var tab = parameter switch
        {
            OverviewSubTab t => t,
            string s when s.Equals("Calendar", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.Calendar,
            string s when s.Equals("Annual", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.AnnualRecap,
            string s when s.Equals("Recap", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.PeriodRecap,
            string s when s.Equals("Activity", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.Activity,
            _ => SelectedOverviewTab
        };

        SelectedOverviewTab = tab;
    }

    private void StepCalendarPrevious()
    {
        if (_calendarMonth == 1)
        {
            if (_calendarYear > 2000)
            {
                _calendarYear--;
                _calendarMonth = 12;
            }
        }
        else
        {
            _calendarMonth--;
        }

        OnPropertyChanged(nameof(CalendarMonthLabel));
        _ = LoadCalendarAsync();
    }

    private void StepCalendarNext()
    {
        if (_calendarMonth == 12)
        {
            if (_calendarYear < 2100)
            {
                _calendarYear++;
                _calendarMonth = 1;
            }
        }
        else
        {
            _calendarMonth++;
        }

        OnPropertyChanged(nameof(CalendarMonthLabel));
        _ = LoadCalendarAsync();
    }

    private void JumpCalendarToday()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        _calendarYear = today.Year;
        _calendarMonth = today.Month;
        _selectedCalendarDate = today;
        OnPropertyChanged(nameof(CalendarMonthLabel));
        _ = LoadCalendarAsync();
    }

    private void SelectCalendarDayParameter(object? parameter)
    {
        if (parameter is CalendarDayCellViewModel cell)
            ApplySelectedCalendarDay(cell);
    }

    private void ApplySelectedCalendarDay(CalendarDayCellViewModel? target)
    {
        if (_selectedCalendarDay is not null)
            _selectedCalendarDay.IsSelected = false;

        SelectedCalendarDay = target;
        SelectedCalendarDaySessions.Clear();

        if (target is null)
        {
            SelectedCalendarDayHeaderText = string.Empty;
            SelectedCalendarDaySummaryText = "No activity";
            OnPropertyChanged(nameof(HasSelectedCalendarDaySessions));
            return;
        }

        target.IsSelected = true;
        _selectedCalendarDate = target.Date;
        SelectedCalendarDayHeaderText = target.Date.ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture);
        SelectedCalendarDaySummaryText = target.SessionCount == 0
            ? "No activity"
            : $"{Formatters.FormatSessionDuration(target.TotalSeconds)} • {target.SessionCount} {(target.SessionCount == 1 ? "session" : "sessions")}";

        foreach (var sess in target.Sessions)
            SelectedCalendarDaySessions.Add(sess);

        OnPropertyChanged(nameof(HasSelectedCalendarDaySessions));
    }

    public async Task LoadCalendarAsync()
    {
        _calendarCts?.Cancel();
        var cts = new CancellationTokenSource();
        _calendarCts = cts;
        var token = cts.Token;

        var year = _calendarYear;
        var month = _calendarMonth;
        var includeHidden = ShowHidden;

        try
        {
            var report = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _db.GetMonthlyCalendar(year, month, includeHidden, utcNow: DateTimeOffset.UtcNow);
            }, token);

            if (token.IsCancellationRequested)
                return;

            var sessLabel = report.TotalSessions == 1 ? "session" : "sessions";
            var dayLabel = report.ActiveDays == 1 ? "active day" : "active days";
            CalendarSummaryText = $"{Formatters.FormatDuration(report.TotalSeconds)} • {report.TotalSessions} {sessLabel} • {report.ActiveDays} {dayLabel}";
            OnPropertyChanged(nameof(CalendarMonthLabel));

            CalendarDays.Clear();
            CalendarDayCellViewModel? matchingSelected = null;
            CalendarDayCellViewModel? todayInMonth = null;
            CalendarDayCellViewModel? latestActiveInMonth = null;
            CalendarDayCellViewModel? firstInMonth = null;

            foreach (var cell in report.Days)
            {
                var vm = new CalendarDayCellViewModel(cell);
                CalendarDays.Add(vm);

                if (cell.Date == _selectedCalendarDate)
                    matchingSelected = vm;
                if (cell.IsCurrentMonth)
                {
                    firstInMonth ??= vm;
                    if (cell.IsToday)
                        todayInMonth = vm;
                    if (cell.SessionCount > 0)
                        latestActiveInMonth = vm;
                }
            }

            var chosen = matchingSelected ?? todayInMonth ?? latestActiveInMonth ?? firstInMonth;
            ApplySelectedCalendarDay(chosen);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading calendar: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_calendarCts, cts))
                _calendarCts = null;
            cts.Dispose();
        }
    }

    private void SetRecapMode(object? parameter)
    {
        var mode = parameter switch
        {
            RecapPeriodMode m => m,
            string s when s.Equals("Year", StringComparison.OrdinalIgnoreCase) => RecapPeriodMode.Year,
            string s when s.Equals("Month", StringComparison.OrdinalIgnoreCase) => RecapPeriodMode.Month,
            _ => RecapMode
        };

        RecapMode = mode;
    }

    private void StepRecapPrevious()
    {
        if (_recapMode == RecapPeriodMode.Month)
        {
            if (_recapMonth == 1)
            {
                if (_recapYear > 2000)
                {
                    _recapYear--;
                    _recapMonth = 12;
                }
            }
            else
            {
                _recapMonth--;
            }
        }
        else if (_recapYear > 2000)
        {
            _recapYear--;
        }

        NotifyRecapPeriodChanged();
        _ = LoadRecapAsync();
    }

    private void StepRecapNext()
    {
        if (!CanStepRecapNext)
            return;

        if (_recapMode == RecapPeriodMode.Month)
        {
            if (_recapMonth == 12)
            {
                _recapYear++;
                _recapMonth = 1;
            }
            else
            {
                _recapMonth++;
            }
        }
        else
        {
            _recapYear++;
        }

        ClampRecapPeriodToCurrent();
        NotifyRecapPeriodChanged();
        _ = LoadRecapAsync();
    }

    private void ClampRecapPeriodToCurrent()
    {
        var now = DateTime.Now;
        if (_recapYear > now.Year)
        {
            _recapYear = now.Year;
            _recapMonth = now.Month;
        }
        else if (_recapYear == now.Year && _recapMonth > now.Month)
        {
            _recapMonth = now.Month;
        }
    }

    private void NotifyRecapPeriodChanged()
    {
        OnPropertyChanged(nameof(IsRecapMonthMode));
        OnPropertyChanged(nameof(IsRecapYearMode));
        OnPropertyChanged(nameof(RecapPeriodLabel));
        OnPropertyChanged(nameof(RecapExportFileName));
        OnPropertyChanged(nameof(CanStepRecapNext));
        StepRecapNextCommand.RaiseCanExecuteChanged();
    }

    private (DateOnly Start, DateOnly End) GetCurrentRecapRange()
    {
        if (_recapMode == RecapPeriodMode.Month)
        {
            var start = new DateOnly(_recapYear, _recapMonth, 1);
            var end = new DateOnly(_recapYear, _recapMonth, DateTime.DaysInMonth(_recapYear, _recapMonth));
            return (start, end);
        }

        return (new DateOnly(_recapYear, 1, 1), new DateOnly(_recapYear, 12, 31));
    }

    private async Task LoadRecapAsync()
    {
        _recapCts?.Cancel();
        var cts = new CancellationTokenSource();
        _recapCts = cts;
        var token = cts.Token;

        var includeHidden = ShowHidden;
        var (start, end) = GetCurrentRecapRange();
        OnPropertyChanged(nameof(CanStepRecapNext));
        StepRecapNextCommand.RaiseCanExecuteChanged();

        try
        {
            var (recap, openSessions, snapshotUtc) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var periodRecap = _db.GetPeriodRecap(start, end, includeHidden, utcNow: nowUtc);
                var open = _db.GetOpenSessions().ToList();
                return (periodRecap, open, nowUtc);
            }, token);

            if (token.IsCancellationRequested)
                return;

            _activeOpenSessions = openSessions;
            var hiddenGameIds = _allGames.Where(static g => g.IsHidden).Select(static g => g.Id).ToHashSet();
            long recapOpenAtSnapshot = 0;
            foreach (var open in openSessions)
            {
                if (!includeHidden && hiddenGameIds.Contains(open.GameId))
                    continue;
                var localDate = DateOnly.FromDateTime(open.StartedAtUtc.ToLocalTime().DateTime);
                if (localDate >= start && localDate <= end)
                    recapOpenAtSnapshot += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, snapshotUtc);
            }

            _recapRangeStart = start;
            _recapRangeEnd = end;
            _baseRecapClosedSeconds = Math.Max(0L, recap.TotalSeconds - recapOpenAtSnapshot);
            _baseRecapSessionCount = recap.SessionCount;
            _hasRecapBase = true;

            RecapTotalPlaytimeText = Formatters.FormatDuration(recap.TotalSeconds);
            RecapHasPlaytime = recap.TotalSeconds > 0;
            RecapHasSessions = recap.SessionCount > 0;
            RecapActiveDaysSummaryText = $"{recap.ActiveDays} / {recap.TotalDaysInPeriod} active days";
            RecapSessionsText = recap.SessionCount.ToString(CultureInfo.InvariantCulture);
            RecapAvgSessionText = recap.SessionCount == 0
                ? "—"
                : Formatters.FormatSessionDuration(recap.AverageSessionSeconds);
            RecapLongestSessionText = recap.SessionCount == 0
                ? "—"
                : Formatters.FormatSessionDuration(recap.LongestSessionSeconds);
            RecapLongestSessionSubText = recap.SessionCount > 0 && !string.IsNullOrWhiteSpace(recap.LongestSessionGameName)
                ? recap.LongestSessionGameName
                : string.Empty;
            RecapLongestStreakText = recap.LongestStreakDays > 0
                ? $"{recap.LongestStreakDays}d"
                : "—";
            RecapPeakDayText = recap.PeakDayDateLocal.HasValue && recap.PeakDaySeconds > 0
                ? recap.PeakDayDateLocal.Value.ToString("MMM d", CultureInfo.InvariantCulture)
                : "—";
            RecapPeakDaySubText = recap.PeakDayDateLocal.HasValue && recap.PeakDaySeconds > 0
                ? Formatters.FormatDuration(recap.PeakDaySeconds)
                : string.Empty;
            RecapPeakHourSummaryText = recap.PeakHour.HasValue
                ? $"Peak: {recap.PeakHour.Value:D2}:00–{recap.PeakHour.Value + 1:D2}:00"
                : "—";

            long maxWeekdaySeconds = recap.DayOfWeekBreakdown.Count > 0
                ? recap.DayOfWeekBreakdown.Max(static d => d.TotalSeconds)
                : 0;

            RecapWeekdays.Clear();
            foreach (var entry in recap.DayOfWeekBreakdown)
            {
                var isPeak = maxWeekdaySeconds > 0 && entry.TotalSeconds == maxWeekdaySeconds;
                RecapWeekdays.Add(new WeekdayBarItemViewModel(entry, isPeak));
            }

            RecapHours.Clear();
            foreach (var entry in recap.HourlyBreakdown)
            {
                var isPeakHour = recap.PeakHour.HasValue && entry.Hour == recap.PeakHour.Value && entry.TotalSeconds > 0;
                RecapHours.Add(new HourlyBarItemViewModel(entry, isPeakHour));
            }

            RecapPeakTimeOfDayText = !string.IsNullOrWhiteSpace(recap.TimeOfDay.PeakBucketLabel)
                ? $"Peak: {recap.TimeOfDay.PeakBucketLabel}"
                : "—";
            RecapTimeOfDayBuckets.Clear();
            foreach (var bucket in recap.TimeOfDay.Buckets)
            {
                var isPeakBucket = !string.IsNullOrWhiteSpace(recap.TimeOfDay.PeakBucketLabel) &&
                    string.Equals(bucket.Label, recap.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);
                RecapTimeOfDayBuckets.Add(new TimeOfDayBucketViewModel(bucket, isPeakBucket));
            }

            var iconsById = _allGames.ToDictionary(g => g.Id, g => g.Icon);
            RecapTopGames.Clear();
            foreach (var entry in recap.TopGames)
            {
                iconsById.TryGetValue(entry.GameId, out var icon);
                RecapTopGames.Add(new TopGameItemViewModel(entry, icon));
            }

            OnPropertyChanged(nameof(HasRecapTopGames));
            ApplyLiveTickInMemory();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading period recap: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_recapCts, cts))
                _recapCts = null;
            cts.Dispose();
        }
    }

    public async Task ExportRecapMarkdownAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var includeHidden = ShowHidden;
            var (start, end) = GetCurrentRecapRange();
            var label = RecapPeriodLabel;
            await Task.Run(() =>
            {
                var recap = _db.GetPeriodRecap(start, end, includeHidden);
                var service = new ExportService(_db);
                var md = service.ExportPeriodRecapMarkdown(recap, label);
                File.WriteAllText(targetPath, md, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            });
            StatusMessage = $"Exported recap to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadAnnualRecapAsync()
    {
        _annualCts?.Cancel();
        var cts = new CancellationTokenSource();
        _annualCts = cts;
        var token = cts.Token;

        var includeHidden = ShowHidden;
        var requestedYear = _selectedAnnualYear;

        try
        {
            var (years, targetYear, report, openSessions, snapshotUtc) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var availableYears = _db.GetAvailableRecapYears(includeHidden, utcNow: nowUtc);
                var resolvedYear = availableYears.Contains(requestedYear)
                    ? requestedYear
                    : availableYears.Count > 0 ? availableYears[0] : DateTime.Now.Year;
                var annualReport = _db.GetAnnualRecap(resolvedYear, includeHidden, utcNow: nowUtc);
                var open = _db.GetOpenSessions().ToList();
                return (availableYears, resolvedYear, annualReport, open, nowUtc);
            }, token);

            if (token.IsCancellationRequested)
                return;

            _suppressAnnualYearReload = true;
            try
            {
                if (!AnnualRecapYears.SequenceEqual(years))
                {
                    AnnualRecapYears.Clear();
                    foreach (var y in years)
                        AnnualRecapYears.Add(y);
                }

                if (_selectedAnnualYear != targetYear)
                    SelectedAnnualYear = targetYear;
            }
            finally
            {
                _suppressAnnualYearReload = false;
            }

            _currentAnnualReport = report;
            _activeOpenSessions = openSessions;

            var hiddenGameIds = _allGames.Where(static g => g.IsHidden).Select(static g => g.Id).ToHashSet();
            long annualOpenAtSnapshot = 0;
            if (targetYear == DateTime.Now.Year)
            {
                foreach (var open in openSessions)
                {
                    if (!includeHidden && hiddenGameIds.Contains(open.GameId))
                        continue;

                    if (open.StartedAtUtc.ToLocalTime().Year == targetYear)
                        annualOpenAtSnapshot += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, snapshotUtc);
                }
            }

            _annualYear = targetYear;
            _baseAnnualClosedSeconds = Math.Max(0L, report.TotalSeconds - annualOpenAtSnapshot);
            _hasAnnualBase = true;

            AnnualTotalPlaytimeText = Formatters.FormatDuration(report.TotalSeconds);
            AnnualHasPlaytime = report.TotalSeconds > 0;
            AnnualHasSessions = report.TotalSessions > 0;
            AnnualHasData = report.TotalSessions > 0 || report.CompletedGames.Count > 0;
            AnnualSessionsText = report.TotalSessions.ToString(CultureInfo.InvariantCulture);
            AnnualActiveDaysText = report.ActiveDays.ToString(CultureInfo.InvariantCulture);
            AnnualPlayedGamesText = report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture);
            AnnualLongestStreakText = report.LongestDailyStreakDays > 0 ? $"{report.LongestDailyStreakDays}d" : "—";
            AnnualPeakMonthText = report.PeakMonth?.MonthLabel ?? "—";
            AnnualPeakMonthSubText = report.PeakMonth is not null ? Formatters.FormatDuration(report.PeakMonth.TotalSeconds) : string.Empty;
            AnnualFavoriteDayText = report.FavoriteDayOfWeek ?? "—";

            AnnualHasLongestSession = report.LongestSession is not null;
            if (report.LongestSession is not null)
            {
                AnnualLongestSessionGameId = report.LongestSession.GameId;
                AnnualLongestSessionDurationText = Formatters.FormatSessionDuration(report.LongestSession.DurationSeconds);
                AnnualLongestSessionGameText = report.LongestSession.GameDisplayName;
                AnnualLongestSessionDateText = report.LongestSession.StartedAtLocal.ToString("yyyy-MM-dd • HH:mm", CultureInfo.InvariantCulture);
            }
            else
            {
                AnnualLongestSessionGameId = 0;
                AnnualLongestSessionDurationText = "—";
                AnnualLongestSessionGameText = string.Empty;
                AnnualLongestSessionDateText = string.Empty;
            }

            AnnualMonths.Clear();
            foreach (var bucket in report.MonthlyActivity)
                AnnualMonths.Add(new AnnualMonthBarViewModel(bucket));

            AnnualPeakTimeOfDayText = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel)
                ? $"Peak: {report.TimeOfDay.PeakBucketLabel}"
                : "—";
            AnnualTimeOfDayBuckets.Clear();
            foreach (var bucket in report.TimeOfDay.Buckets)
            {
                var isPeakBucket = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel) &&
                    string.Equals(bucket.Label, report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);
                AnnualTimeOfDayBuckets.Add(new TimeOfDayBucketViewModel(bucket, isPeakBucket));
            }

            AnnualArchetypes.Clear();
            foreach (var archetype in report.Archetypes)
                AnnualArchetypes.Add(new PlaystyleArchetypeViewModel(archetype));

            if (report.YearOverYear is { } yoy)
            {
                AnnualHasYoY = true;
                var rounded = (int)Math.Round(yoy.DeltaPercent);
                var sign = rounded > 0 ? "+" : string.Empty;
                AnnualYoYBadgeText = $"{sign}{rounded}% vs {yoy.PreviousYear}";
                AnnualYoYIsPositive = yoy.DeltaSeconds > 0;
                AnnualYoYIsNegative = yoy.DeltaSeconds < 0;
                var prevTop = string.IsNullOrWhiteSpace(yoy.PreviousTopGameName)
                    ? string.Empty
                    : $" • #1 {yoy.PreviousTopGameName}";
                AnnualYoYToolTip = $"{yoy.PreviousYear}: {Formatters.FormatDuration(yoy.PreviousTotalSeconds)} • {yoy.PreviousTotalSessions} {(yoy.PreviousTotalSessions == 1 ? "session" : "sessions")}{prevTop}";
            }
            else
            {
                AnnualHasYoY = false;
                AnnualYoYBadgeText = string.Empty;
                AnnualYoYIsPositive = false;
                AnnualYoYIsNegative = false;
                AnnualYoYToolTip = string.Empty;
            }

            var iconsById = _allGames.ToDictionary(g => g.Id, g => g.Icon);
            AnnualTopGames.Clear();
            for (int i = 0; i < report.TopGames.Count; i++)
            {
                var entry = report.TopGames[i];
                iconsById.TryGetValue(entry.GameId, out var icon);
                AnnualTopGames.Add(new AnnualTopGameItemViewModel(i + 1, entry, icon));
            }

            AnnualCompletedGames.Clear();
            foreach (var comp in report.CompletedGames)
                AnnualCompletedGames.Add(new AnnualCompletedGameItemViewModel(comp));

            OnPropertyChanged(nameof(HasAnnualArchetypes));
            OnPropertyChanged(nameof(HasAnnualTopGames));
            OnPropertyChanged(nameof(HasAnnualCompletedGames));
            OnPropertyChanged(nameof(AnnualTopGamesHeaderText));
            OnPropertyChanged(nameof(AnnualCompletedHeaderText));
            OnPropertyChanged(nameof(AnnualEmptyYearText));
            OnPropertyChanged(nameof(AnnualExportFileName));
            ApplyLiveTickInMemory();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading annual recap: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_annualCts, cts))
                _annualCts = null;
            cts.Dispose();
        }
    }

    public void ExportAnnualPoster(string targetPath)
    {
        var report = _db.GetAnnualRecap(_selectedAnnualYear, ShowHidden, utcNow: DateTimeOffset.UtcNow);
        var preloadedIcons = _allGames.ToDictionary(static g => g.Id, static g => g.Icon);
        var fallbackExePaths = new Dictionary<long, string?>(report.TopGames.Count);
        foreach (var entry in report.TopGames)
        {
            var rules = _db.GetRulesForGame(entry.GameId);
            fallbackExePaths[entry.GameId] = RuleHealthChecker.ResolveLaunchExecutablePath(rules);
        }

        var resolvedIcons = AnnualRecapPosterExporter.ResolveIcons(
            report,
            _iconCacheService,
            fallbackExePaths,
            preloadedIcons);
        var appEmblem = IconCacheService.TryLoadAppEmblem();

        var exporter = new AnnualRecapPosterExporter();
        exporter.ExportPng(report, resolvedIcons, appEmblem, targetPath, preset: SelectedPosterAspectOption.Preset);
        StatusMessage = $"Annual recap poster ({SelectedPosterAspectOption.Label}) saved.";
    }

    public void ExportSelectedGameCard(string targetPath)
    {
        if (SelectedGameItem is null)
            return;

        var nowUtc = DateTimeOffset.UtcNow;
        var game = _db.GetGameById(SelectedGameItem.Id) ?? SelectedGameItem.Game;
        var stats = _db.GetGameDetailStats(game.Id, nowUtc);
        var weeklyActivity = _db.GetGameWeeklyActivity(game.Id, weeks: 12, utcNow: nowUtc);
        var rules = _db.GetRulesForGame(game.Id);
        var fallbackExe = RuleHealthChecker.ResolveLaunchExecutablePath(rules);
        var gameIcon = _iconCacheService.ResolveGameIconForDisplay(game.Id, game.IconCachePath, fallbackExe) ?? DetailIcon;
        var appEmblem = IconCacheService.TryLoadAppEmblem();

        var exporter = new GameDossierCardExporter();
        exporter.ExportPng(game, stats, weeklyActivity, gameIcon, appEmblem, targetPath);
        StatusMessage = "Game dossier card saved.";
    }

    private void SetOverviewPeriod(object? parameter)
    {
        var period = parameter switch
        {
            TimeframePeriod p => p,
            string s when s.Equals("7D", StringComparison.OrdinalIgnoreCase) => TimeframePeriod.Last7Days,
            string s when s.Equals("30D", StringComparison.OrdinalIgnoreCase) => TimeframePeriod.Last30Days,
            string s when s.Equals("ALL", StringComparison.OrdinalIgnoreCase) => TimeframePeriod.AllTime,
            _ => SelectedOverviewPeriod
        };

        SelectedOverviewPeriod = period;
    }

    private void JumpToGameParameter(object? parameter)
    {
        if (parameter is long gameId)
            JumpToGame(gameId);
    }

    public void JumpToGame(long gameId)
    {
        var target = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (target is null)
            return;

        if (target.IsHidden && !ShowHidden)
        {
            _showHidden = true;
            OnPropertyChanged(nameof(ShowHidden));
            OnPropertyChanged(nameof(OverviewSubtitleText));
            OnPropertyChanged(nameof(LibrarySummaryText));
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery) && !FilteredGames.Any(g => g.Id == gameId))
        {
            _searchQuery = string.Empty;
            OnPropertyChanged(nameof(SearchQuery));
        }

        IsOverviewSelected = false;
        ApplyFilterAndSort(preferredGameId: gameId);
    }

    private async Task LoadOverviewAsync()
    {
        _overviewCts?.Cancel();
        var cts = new CancellationTokenSource();
        _overviewCts = cts;
        var token = cts.Token;

        var includeHidden = ShowHidden;
        var period = SelectedOverviewPeriod;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var gridStart = HeatmapBuilder.GetGridStartDate(today);

        try
        {
            var (stats, daily, topGames, recent, openSessions, snapshotUtc) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var overviewStats = _db.GetGlobalOverviewStats(includeHidden, utcNow: nowUtc);
                var dailyActivity = _db.GetDailyActivity(gridStart, today, includeHidden, utcNow: nowUtc);
                var top = _db.GetTopGamesByPeriod(period, limit: 10, includeHidden, utcNow: nowUtc);
                var feed = _db.GetRecentSessionsAcrossGames(limit: 15, includeHidden);
                var open = _db.GetOpenSessions().ToList();
                return (overviewStats, dailyActivity, top, feed, open, nowUtc);
            }, token);

            if (token.IsCancellationRequested)
                return;

            _activeOpenSessions = openSessions;
            var hiddenGameIds = _allGames.Where(static g => g.IsHidden).Select(static g => g.Id).ToHashSet();
            long visibleOpenAtSnapshot = 0;
            foreach (var open in openSessions)
            {
                if (!includeHidden && hiddenGameIds.Contains(open.GameId))
                    continue;
                visibleOpenAtSnapshot += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, snapshotUtc);
            }

            _baseOverviewClosedRecordedSeconds = Math.Max(0L, stats.TotalRecordedSeconds - visibleOpenAtSnapshot);
            _baseOverviewManualOffsetSeconds = stats.TotalManualOffsetSeconds;
            _baseOverviewClosedLast7DaysSeconds = Math.Max(0L, stats.Last7DaysSeconds - visibleOpenAtSnapshot);
            _baseOverviewClosedLast30DaysSeconds = Math.Max(0L, stats.Last30DaysSeconds - visibleOpenAtSnapshot);
            _hasOverviewBase = true;

            OverviewTotalPlaytimeText = Formatters.FormatDuration(stats.TotalPlaytimeSeconds);
            OverviewHasPlaytime = stats.TotalPlaytimeSeconds > 0;
            OverviewRecordedText = Formatters.FormatDuration(stats.TotalRecordedSeconds);
            OverviewManualOffsetText = Formatters.FormatDuration(stats.TotalManualOffsetSeconds);
            OverviewLast7DaysText = Formatters.FormatDuration(stats.Last7DaysSeconds);
            OverviewLast30DaysText = Formatters.FormatDuration(stats.Last30DaysSeconds);
            OverviewActiveDays30Text = stats.ActiveDaysLast30Days.ToString();
            OverviewTotalSessionsText = stats.TotalSessionCount.ToString();
            OverviewPlayedGamesText = stats.PlayedGamesCount.ToString();

            var columns = HeatmapBuilder.BuildColumns(daily, today);
            HeatmapWeeks.Clear();
            foreach (var col in columns)
                HeatmapWeeks.Add(col);

            var iconsById = _allGames.ToDictionary(g => g.Id, g => g.Icon);
            OverviewTopGames.Clear();
            foreach (var entry in topGames)
            {
                iconsById.TryGetValue(entry.GameId, out var icon);
                OverviewTopGames.Add(new TopGameItemViewModel(entry, icon));
            }

            OverviewRecentActivity.Clear();
            foreach (var entry in recent)
                OverviewRecentActivity.Add(new RecentActivityItemViewModel(entry));

            OnPropertyChanged(nameof(HasOverviewTopGames));
            OnPropertyChanged(nameof(HasOverviewRecentActivity));
            ApplyLiveTickInMemory();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading overview: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_overviewCts, cts))
                _overviewCts = null;
            cts.Dispose();
        }
    }

}

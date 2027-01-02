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
                OnPropertyChanged(nameof(IsOverviewHallOfFameTab));
                if (value == OverviewSubTab.PeriodRecap)
                    _ = LoadRecapAsync();
                else if (value == OverviewSubTab.AnnualRecap)
                    _ = LoadAnnualRecapAsync();
                else if (value == OverviewSubTab.Calendar)
                    _ = LoadCalendarAsync();
                else if (value == OverviewSubTab.HallOfFame)
                    _ = LoadHallOfFameAsync();
            }
        }
    }

    public bool IsOverviewActivityTab => _selectedOverviewTab == OverviewSubTab.Activity;
    public bool IsOverviewRecapTab => _selectedOverviewTab == OverviewSubTab.PeriodRecap;
    public bool IsOverviewAnnualTab => _selectedOverviewTab == OverviewSubTab.AnnualRecap;
    public bool IsOverviewCalendarTab => _selectedOverviewTab == OverviewSubTab.Calendar;
    public bool IsOverviewHallOfFameTab => _selectedOverviewTab == OverviewSubTab.HallOfFame;

    public HallOfFameSubView SelectedHallOfFameSubView
    {
        get => _selectedHallOfFameSubView;
        set
        {
            if (SetProperty(ref _selectedHallOfFameSubView, value))
            {
                OnPropertyChanged(nameof(IsHofLeaderboardSubView));
                OnPropertyChanged(nameof(IsHofRatingTiersSubView));
            }
        }
    }

    public bool IsHofLeaderboardSubView => _selectedHallOfFameSubView == HallOfFameSubView.Leaderboard;
    public bool IsHofRatingTiersSubView => _selectedHallOfFameSubView == HallOfFameSubView.RatingTiers;
    public bool HasHallOfFameRatingShelves => HallOfFameRatingShelves.Count > 0;

    public bool HasOnThisDayMemories => OnThisDayYears.Count > 0;
    public string OnThisDayHeaderDateText { get => _onThisDayHeaderDateText; private set => SetProperty(ref _onThisDayHeaderDateText, value); }

    public bool HallOfFameIncludeHidden
    {
        get => _hallOfFameIncludeHidden;
        set
        {
            if (SetProperty(ref _hallOfFameIncludeHidden, value))
            {
                if (!_suppressHallOfFameSave)
                    _ = ToggleHallOfFameIncludeHiddenAsync(value);
            }
        }
    }

    private async Task ToggleHallOfFameIncludeHiddenAsync(bool includeHidden)
    {
        try
        {
            await Task.Run(() => _db.SetHallOfFameIncludeHidden(includeHidden));
        }
        catch
        {
        }

        await LoadHallOfFameCoreAsync(includeHidden);
    }

    public string HallOfFameSummaryText { get => _hallOfFameSummaryText; private set => SetProperty(ref _hallOfFameSummaryText, value); }
    public string HofGameCountText { get => _hofGameCountText; private set => SetProperty(ref _hofGameCountText, value); }
    public string HofTotalPlaytimeText { get => _hofTotalPlaytimeText; private set => SetProperty(ref _hofTotalPlaytimeText, value); }
    public bool HasHallOfFameLeaderboard => HallOfFameLeaderboard.Count > 0;
    public bool HasHallOfFameClassics => HallOfFameClassics.Count > 0;
    public string HofLongestSessionDurationText { get => _hofLongestSessionDurationText; private set => SetProperty(ref _hofLongestSessionDurationText, value); }
    public string HofLongestSessionGameText { get => _hofLongestSessionGameText; private set => SetProperty(ref _hofLongestSessionGameText, value); }
    public string HofLongestSessionDateText { get => _hofLongestSessionDateText; private set => SetProperty(ref _hofLongestSessionDateText, value); }
    public long HofLongestSessionGameId { get => _hofLongestSessionGameId; private set => SetProperty(ref _hofLongestSessionGameId, value); }
    public BitmapSource? HofLongestSessionIcon { get => _hofLongestSessionIcon; private set => SetProperty(ref _hofLongestSessionIcon, value); }
    public bool HasHofLongestSession { get => _hasHofLongestSession; private set => SetProperty(ref _hasHofLongestSession, value); }
    public string HofMostActiveDayDurationText { get => _hofMostActiveDayDurationText; private set => SetProperty(ref _hofMostActiveDayDurationText, value); }
    public string HofMostActiveDayDateText { get => _hofMostActiveDayDateText; private set => SetProperty(ref _hofMostActiveDayDateText, value); }
    public string HofMostActiveDaySubText { get => _hofMostActiveDaySubText; private set => SetProperty(ref _hofMostActiveDaySubText, value); }
    public BitmapSource? HofMostActiveDayIcon { get => _hofMostActiveDayIcon; private set => SetProperty(ref _hofMostActiveDayIcon, value); }
    public bool HasHofMostActiveDay { get => _hasHofMostActiveDay; private set => SetProperty(ref _hasHofMostActiveDay, value); }
    public string HofLongestStreakDaysText { get => _hofLongestStreakDaysText; private set => SetProperty(ref _hofLongestStreakDaysText, value); }
    public string HofLongestStreakRangeText { get => _hofLongestStreakRangeText; private set => SetProperty(ref _hofLongestStreakRangeText, value); }
    public string HofLongestStreakSubText { get => _hofLongestStreakSubText; private set => SetProperty(ref _hofLongestStreakSubText, value); }
    public bool HasHofLongestStreak { get => _hasHofLongestStreak; private set => SetProperty(ref _hasHofLongestStreak, value); }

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
    public string AnnualPeakMonthCalloutText { get => _annualPeakMonthCalloutText; private set => SetProperty(ref _annualPeakMonthCalloutText, value); }
    public string AnnualFavoriteDayText { get => _annualFavoriteDayText; private set => SetProperty(ref _annualFavoriteDayText, value); }
    public string AnnualFavoriteDaySubText { get => _annualFavoriteDaySubText; private set => SetProperty(ref _annualFavoriteDaySubText, value); }
    public bool AnnualHasLongestSession { get => _annualHasLongestSession; private set => SetProperty(ref _annualHasLongestSession, value); }
    public long AnnualLongestSessionGameId { get => _annualLongestSessionGameId; private set => SetProperty(ref _annualLongestSessionGameId, value); }
    public string AnnualLongestSessionDurationText { get => _annualLongestSessionDurationText; private set => SetProperty(ref _annualLongestSessionDurationText, value); }
    public string AnnualLongestSessionGameText { get => _annualLongestSessionGameText; private set => SetProperty(ref _annualLongestSessionGameText, value); }
    public string AnnualLongestSessionDateText { get => _annualLongestSessionDateText; private set => SetProperty(ref _annualLongestSessionDateText, value); }
    public BitmapSource? AnnualLongestSessionIcon { get => _annualLongestSessionIcon; private set => SetProperty(ref _annualLongestSessionIcon, value); }
    public string AnnualPeakTimeOfDayText { get => _annualPeakTimeOfDayText; private set => SetProperty(ref _annualPeakTimeOfDayText, value); }
    public TimeOfDayBucketViewModel? SelectedAnnualTimeOfDayBucket
    {
        get => _selectedAnnualTimeOfDayBucket;
        private set
        {
            if (ReferenceEquals(_selectedAnnualTimeOfDayBucket, value))
                return;

            if (_selectedAnnualTimeOfDayBucket is not null)
                _selectedAnnualTimeOfDayBucket.IsSelected = false;

            _selectedAnnualTimeOfDayBucket = value;
            if (_selectedAnnualTimeOfDayBucket is not null)
                _selectedAnnualTimeOfDayBucket.IsSelected = true;

            OnPropertyChanged(nameof(SelectedAnnualTimeOfDayBucket));
            OnPropertyChanged(nameof(HasSelectedAnnualTimeOfDayBucket));
        }
    }
    public bool HasSelectedAnnualTimeOfDayBucket => _selectedAnnualTimeOfDayBucket is not null;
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
    public bool IsRecapSeasonMode => _recapMode == RecapPeriodMode.Season;
    public bool IsRecapYearMode => _recapMode == RecapPeriodMode.Year;
    public bool IsRecapCustomMode => _recapMode == RecapPeriodMode.Custom;
    public bool IsRecapSteppableMode => _recapMode is RecapPeriodMode.Month or RecapPeriodMode.Year;

    public MeteorologicalSeason RecapSeason
    {
        get => _recapSeason;
        set
        {
            if (SetProperty(ref _recapSeason, value))
            {
                NotifyRecapPeriodChanged();
                if (IsRecapSeasonMode)
                    _ = LoadRecapAsync();
            }
        }
    }

    public int RecapSeasonYear
    {
        get => _recapSeasonYear;
        set
        {
            var maxYear = SeasonRangeHelper.GetCurrentSeason(DateOnly.FromDateTime(DateTime.Now)).Year;
            var clamped = Math.Clamp(value, 2000, maxYear);
            if (SetProperty(ref _recapSeasonYear, clamped))
            {
                NotifyRecapPeriodChanged();
                if (IsRecapSeasonMode)
                    _ = LoadRecapAsync();
            }
        }
    }

    public bool IsRecapWinter => _recapSeason == MeteorologicalSeason.Winter;
    public bool IsRecapSpring => _recapSeason == MeteorologicalSeason.Spring;
    public bool IsRecapSummer => _recapSeason == MeteorologicalSeason.Summer;
    public bool IsRecapFall => _recapSeason == MeteorologicalSeason.Fall;
    public string RecapSeasonDateSpanText => SeasonRangeHelper.GetSeasonRange(_recapSeason, _recapSeasonYear).DateSpanLabel;
    public bool CanStepRecapSeasonYearNext => _recapSeasonYear < SeasonRangeHelper.GetCurrentSeason(DateOnly.FromDateTime(DateTime.Now)).Year;
    public bool HasRecapCompletedGames => RecapCompletedGames.Count > 0;
    public string RecapCompletedHeaderText => _recapMode == RecapPeriodMode.Season
        ? $"COMPLETED IN {SeasonRangeHelper.GetSeasonRange(_recapSeason, _recapSeasonYear).Label.ToUpperInvariant()}"
        : "COMPLETED IN PERIOD";

    public DateTime RecapCustomStartDate
    {
        get => _recapCustomStartDate;
        set
        {
            var clamped = value.Date;
            if (SetProperty(ref _recapCustomStartDate, clamped))
            {
                if (_recapCustomStartDate > _recapCustomEndDate)
                {
                    _recapCustomEndDate = _recapCustomStartDate;
                    OnPropertyChanged(nameof(RecapCustomEndDate));
                }

                NotifyRecapPeriodChanged();
                if (IsRecapCustomMode)
                    _ = LoadRecapAsync();
            }
        }
    }

    public DateTime RecapCustomEndDate
    {
        get => _recapCustomEndDate;
        set
        {
            var clamped = value.Date;
            if (SetProperty(ref _recapCustomEndDate, clamped))
            {
                if (_recapCustomEndDate < _recapCustomStartDate)
                {
                    _recapCustomStartDate = _recapCustomEndDate;
                    OnPropertyChanged(nameof(RecapCustomStartDate));
                }

                NotifyRecapPeriodChanged();
                if (IsRecapCustomMode)
                    _ = LoadRecapAsync();
            }
        }
    }

    public string RecapPeriodLabel => _recapMode switch
    {
        RecapPeriodMode.Month => $"{_recapYear.ToString("D4", CultureInfo.InvariantCulture)}-{_recapMonth.ToString("D2", CultureInfo.InvariantCulture)} • {new DateOnly(_recapYear, _recapMonth, 1).ToString("MMMM yyyy", CultureInfo.InvariantCulture)}",
        RecapPeriodMode.Season => SeasonRangeHelper.GetSeasonRange(_recapSeason, _recapSeasonYear).Label,
        RecapPeriodMode.Year => _recapYear.ToString(CultureInfo.InvariantCulture),
        _ => $"{DateOnly.FromDateTime(_recapCustomStartDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} → {DateOnly.FromDateTime(_recapCustomEndDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
    };

    public string RecapExportFileName => _recapMode switch
    {
        RecapPeriodMode.Month => $"tactus-recap-{_recapYear.ToString("D4", CultureInfo.InvariantCulture)}-{_recapMonth.ToString("D2", CultureInfo.InvariantCulture)}.md",
        RecapPeriodMode.Season => $"tactus-recap-{SeasonRangeHelper.GetSeasonRange(_recapSeason, _recapSeasonYear).FileSlug}.md",
        RecapPeriodMode.Year => $"tactus-recap-{_recapYear.ToString("D4", CultureInfo.InvariantCulture)}.md",
        _ => $"tactus-recap-{DateOnly.FromDateTime(_recapCustomStartDate).ToString("yyyyMMdd", CultureInfo.InvariantCulture)}-{DateOnly.FromDateTime(_recapCustomEndDate).ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.md"
    };

    public bool CanStepRecapNext
    {
        get
        {
            if (_recapMode is RecapPeriodMode.Custom or RecapPeriodMode.Season)
                return false;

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
    public TimeOfDayBucketViewModel? SelectedRecapTimeOfDayBucket
    {
        get => _selectedRecapTimeOfDayBucket;
        private set
        {
            if (ReferenceEquals(_selectedRecapTimeOfDayBucket, value))
                return;

            if (_selectedRecapTimeOfDayBucket is not null)
                _selectedRecapTimeOfDayBucket.IsSelected = false;

            _selectedRecapTimeOfDayBucket = value;
            if (_selectedRecapTimeOfDayBucket is not null)
                _selectedRecapTimeOfDayBucket.IsSelected = true;

            OnPropertyChanged(nameof(SelectedRecapTimeOfDayBucket));
            OnPropertyChanged(nameof(HasSelectedRecapTimeOfDayBucket));
        }
    }
    public bool HasSelectedRecapTimeOfDayBucket => _selectedRecapTimeOfDayBucket is not null;
    public bool HasRecapTopGames => RecapTopGames.Count > 0;

    public string OverviewSubtitleText => ShowHidden ? "Including Hidden" : "All Library Activity";
    public string OverviewTotalPlaytimeText { get => _overviewTotalPlaytimeText; private set => SetProperty(ref _overviewTotalPlaytimeText, value); }
    public bool OverviewHasPlaytime { get => _overviewHasPlaytime; private set => SetProperty(ref _overviewHasPlaytime, value); }
    public string OverviewRecordedText { get => _overviewRecordedText; private set => SetProperty(ref _overviewRecordedText, value); }
    public string OverviewManualOffsetText { get => _overviewManualOffsetText; private set => SetProperty(ref _overviewManualOffsetText, value); }
    public bool OverviewHasManualOffset { get => _overviewHasManualOffset; private set => SetProperty(ref _overviewHasManualOffset, value); }

    private void ToggleRecapTimeOfDayBucketParameter(object? parameter)
    {
        if (parameter is not TimeOfDayBucketViewModel bucket || !bucket.HasActivity)
            return;

        SelectedRecapTimeOfDayBucket = ReferenceEquals(SelectedRecapTimeOfDayBucket, bucket) ? null : bucket;
    }

    private void ToggleAnnualTimeOfDayBucketParameter(object? parameter)
    {
        if (parameter is not TimeOfDayBucketViewModel bucket || !bucket.HasActivity)
            return;

        SelectedAnnualTimeOfDayBucket = ReferenceEquals(SelectedAnnualTimeOfDayBucket, bucket) ? null : bucket;
    }

    private BitmapSource? ResolveOverviewIcon(
        IReadOnlyDictionary<long, BitmapSource?> iconsById,
        long gameId,
        string? iconCachePath)
    {
        if (iconsById.TryGetValue(gameId, out var icon) && icon is not null)
            return icon;

        return _iconCacheService.LoadGameIcon(gameId, iconCachePath);
    }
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
        else if (IsOverviewHallOfFameTab)
            _ = LoadHallOfFameAsync();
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
            string s when s.Equals("HallOfFame", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.HallOfFame,
            string s when s.Equals("Calendar", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.Calendar,
            string s when s.Equals("Annual", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.AnnualRecap,
            string s when s.Equals("Recap", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.PeriodRecap,
            string s when s.Equals("Activity", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.Activity,
            _ => SelectedOverviewTab
        };

        SelectedOverviewTab = tab;
    }

    private void SetHallOfFameSubView(object? parameter)
    {
        var sub = parameter switch
        {
            HallOfFameSubView s => s,
            string str when str.Equals("RatingTiers", StringComparison.OrdinalIgnoreCase) => HallOfFameSubView.RatingTiers,
            string str when str.Equals("Leaderboard", StringComparison.OrdinalIgnoreCase) => HallOfFameSubView.Leaderboard,
            _ => SelectedHallOfFameSubView
        };

        SelectedHallOfFameSubView = sub;
    }

    public BitmapSource? RenderRatingTiersCardBitmap()
    {
        var shelves = BuildRatingTiersCardShelves();
        if (shelves.Count == 0)
            return null;

        var exporter = new RatingTiersCardExporter();
        return exporter.RenderBitmap(shelves, IconCacheService.TryLoadAppEmblem());
    }

    public void ExportRatingTiersPng(string targetPath)
    {
        var shelves = BuildRatingTiersCardShelves();
        if (shelves.Count == 0)
            return;

        var exporter = new RatingTiersCardExporter();
        exporter.ExportPng(shelves, IconCacheService.TryLoadAppEmblem(), targetPath);
        StatusMessage = "Rating Tiers PNG exported.";
    }

    private List<RatingTiersCardShelf> BuildRatingTiersCardShelves()
    {
        var preloaded = _allGames.ToDictionary(static g => g.Id, static g => g.Icon);
        var result = new List<RatingTiersCardShelf>(HallOfFameRatingShelves.Count);
        foreach (var shelf in HallOfFameRatingShelves)
        {
            var tiles = new List<RatingTiersCardTile>(shelf.Games.Count);
            foreach (var tile in shelf.Games)
            {
                var icon = tile.Icon;
                if (icon is null)
                {
                    var game = _allGames.FirstOrDefault(g => g.Id == tile.GameId)?.Game;
                    if (game is not null)
                    {
                        var rules = _db.GetRulesForGame(game.Id);
                        var fallbackExe = RuleHealthChecker.ResolveLaunchExecutablePath(rules);
                        icon = _iconCacheService.ResolveGameIconForDisplay(game.Id, game.IconCachePath, fallbackExe)
                            ?? (preloaded.TryGetValue(game.Id, out var cached) ? cached : null);
                    }
                }

                tiles.Add(new RatingTiersCardTile(
                    tile.GameId,
                    tile.DisplayName,
                    tile.PlaytimeText,
                    icon,
                    tile.PrestigeStatusIcon));
            }

            result.Add(new RatingTiersCardShelf(
                shelf.BadgeLabel,
                shelf.AccentHex,
                shelf.IsUnrated,
                shelf.IsPinnacleTier,
                shelf.ShowTelemetry ? shelf.TelemetryText : string.Empty,
                tiles));
        }

        return result;
    }

    private void JumpToCalendarDateParameter(object? parameter)
    {
        if (parameter is DateOnly date)
            JumpToCalendarDate(date);
    }

    public void JumpToCalendarDate(DateOnly date)
    {
        if (!HasGames)
            return;

        _calendarYear = date.Year;
        _calendarMonth = date.Month;
        _selectedCalendarDate = date;
        OnPropertyChanged(nameof(CalendarMonthLabel));
        IsOverviewSelected = true;
        if (SelectedOverviewTab != OverviewSubTab.Calendar)
            SelectedOverviewTab = OverviewSubTab.Calendar;
        else
            _ = LoadCalendarAsync();
    }

    public async Task LoadOnThisDayAsync()
    {
        _onThisDayCts?.Cancel();
        var cts = new CancellationTokenSource();
        _onThisDayCts = cts;
        var token = cts.Token;

        var includeHidden = ShowHidden;
        var iconsById = _allGames.ToDictionary(static g => g.Id, static g => g.Icon);

        try
        {
            var (report, thumbsByPath) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var rep = _db.GetOnThisDayMemories(includeHidden, utcNow: DateTimeOffset.UtcNow);
                var thumbs = new Dictionary<string, BitmapImage?>(StringComparer.OrdinalIgnoreCase);
                foreach (var year in rep.Years)
                {
                    foreach (var game in year.Games)
                    {
                        foreach (var shot in game.Screenshots)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!thumbs.ContainsKey(shot.FilePath))
                                thumbs[shot.FilePath] = SafeImageLoader.LoadBitmapFrozen(shot.FilePath, decodePixelWidth: 140);
                        }
                    }
                }

                return (rep, thumbs);
            }, token);

            if (token.IsCancellationRequested)
                return;

            OnThisDayHeaderDateText = report.TodayLocal.ToString("MMM d", CultureInfo.InvariantCulture).ToUpperInvariant();
            OnThisDayYears.Clear();
            foreach (var year in report.Years)
            {
                var gameVms = new List<OnThisDayGameItemViewModel>(year.Games.Count);
                foreach (var game in year.Games)
                {
                    var icon = ResolveOverviewIcon(iconsById, game.GameId, game.IconCachePath);
                    var shotVms = new List<OnThisDayScreenshotThumbViewModel>(game.Screenshots.Count);
                    for (int i = 0; i < game.Screenshots.Count; i++)
                    {
                        var shot = game.Screenshots[i];
                        thumbsByPath.TryGetValue(shot.FilePath, out var thumb);
                        shotVms.Add(new OnThisDayScreenshotThumbViewModel(
                            shot,
                            thumb,
                            game.GameId,
                            game.DisplayName,
                            icon,
                            year.DateLocal,
                            game.Screenshots,
                            i));
                    }

                    gameVms.Add(new OnThisDayGameItemViewModel(game, icon, year.DateLocal, shotVms));
                }

                OnThisDayYears.Add(new OnThisDayYearGroupViewModel(year, gameVms));
            }

            OnPropertyChanged(nameof(HasOnThisDayMemories));
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            if (ReferenceEquals(_onThisDayCts, cts))
                _onThisDayCts = null;
            cts.Dispose();
        }
    }

    public Task LoadHallOfFameAsync() => LoadHallOfFameCoreAsync(overrideIncludeHidden: null);

    private async Task LoadHallOfFameCoreAsync(bool? overrideIncludeHidden)
    {
        _hallOfFameCts?.Cancel();
        var cts = new CancellationTokenSource();
        _hallOfFameCts = cts;
        var token = cts.Token;

        try
        {
            var (resolvedIncludeHidden, report, ratingShelves) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var incHidden = overrideIncludeHidden ?? _db.GetHallOfFameIncludeHidden();
                var hof = _db.GetHallOfFame(incHidden, leaderboardLimit: 12, classicsLimit: 10, utcNow: nowUtc);
                var summaries = _db.GetGameSummaries(includeHidden: incHidden, utcNow: nowUtc);
                var shelves = RatingTiersBuilder.BuildShelves(summaries, incHidden);
                return (incHidden, hof, shelves);
            }, token);

            if (token.IsCancellationRequested)
                return;

            _suppressHallOfFameSave = true;
            try
            {
                HallOfFameIncludeHidden = resolvedIncludeHidden;
            }
            finally
            {
                _suppressHallOfFameSave = false;
            }

            var gameWord = report.TotalGames == 1 ? "game" : "games";
            HofGameCountText = $"{report.TotalGames} {gameWord}";
            HofTotalPlaytimeText = Formatters.FormatDuration(report.TotalPlaytimeSeconds);
            HallOfFameSummaryText = $"{HofGameCountText} • {HofTotalPlaytimeText} lifetime";

            var iconsById = _allGames.ToDictionary(static g => g.Id, static g => g.Icon);
            long topSeconds = report.Leaderboard.Count > 0 ? report.Leaderboard[0].TotalSeconds : 0;

            HallOfFameLeaderboard.Clear();
            foreach (var entry in report.Leaderboard)
            {
                var icon = ResolveOverviewIcon(iconsById, entry.GameId, entry.IconCachePath);
                HallOfFameLeaderboard.Add(new HallOfFameLeaderboardItemViewModel(entry, icon, topSeconds, report.TotalPlaytimeSeconds));
            }

            HallOfFameClassics.Clear();
            foreach (var classic in report.TopRatedClassics)
            {
                var icon = ResolveOverviewIcon(iconsById, classic.GameId, classic.IconCachePath);
                HallOfFameClassics.Add(new HallOfFameClassicItemViewModel(classic, icon));
            }

            HallOfFameRatingShelves.Clear();
            foreach (var shelf in ratingShelves)
            {
                var tiles = shelf.Games
                    .Select(g => new RatingTierTileViewModel(g, ResolveOverviewIcon(iconsById, g.GameId, g.IconCachePath)))
                    .ToList();
                HallOfFameRatingShelves.Add(new RatingTierShelfViewModel(shelf, tiles));
            }

            if (report.LongestSession is { } ls)
            {
                HasHofLongestSession = true;
                HofLongestSessionGameId = ls.GameId;
                HofLongestSessionDurationText = Formatters.FormatSessionDuration(ls.DurationSeconds);
                HofLongestSessionGameText = ls.GameDisplayName;
                HofLongestSessionDateText = ls.StartedAtLocal.ToString("MMM d, yyyy • HH:mm", CultureInfo.InvariantCulture);
                HofLongestSessionIcon = ResolveOverviewIcon(iconsById, ls.GameId, ls.IconCachePath);
            }
            else
            {
                HasHofLongestSession = false;
                HofLongestSessionGameId = 0;
                HofLongestSessionDurationText = "—";
                HofLongestSessionGameText = "No sessions yet";
                HofLongestSessionDateText = string.Empty;
                HofLongestSessionIcon = null;
            }

            if (report.MostActiveDay is { } mad)
            {
                HasHofMostActiveDay = true;
                HofMostActiveDayDurationText = Formatters.FormatDuration(mad.TotalSeconds);
                HofMostActiveDayDateText = mad.DateLocal.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture);
                var sLabel = mad.SessionCount == 1 ? "session" : "sessions";
                HofMostActiveDaySubText = !string.IsNullOrWhiteSpace(mad.TopGameName)
                    ? $"{mad.SessionCount} {sLabel} • Top: {mad.TopGameName}"
                    : $"{mad.SessionCount} {sLabel}";
                HofMostActiveDayIcon = mad.TopGameId.HasValue
                    ? ResolveOverviewIcon(iconsById, mad.TopGameId.Value, mad.TopGameIconCachePath)
                    : null;
            }
            else
            {
                HasHofMostActiveDay = false;
                HofMostActiveDayDurationText = "—";
                HofMostActiveDayDateText = "No activity yet";
                HofMostActiveDaySubText = string.Empty;
                HofMostActiveDayIcon = null;
            }

            if (report.LongestStreak is { } streak)
            {
                HasHofLongestStreak = true;
                HofLongestStreakDaysText = streak.Days == 1 ? "1 day" : $"{streak.Days} days";
                HofLongestStreakRangeText = streak.StartDateLocal == streak.EndDateLocal
                    ? streak.StartDateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
                    : $"{streak.StartDateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} – {streak.EndDateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
                var streakSessLabel = streak.TotalSessions == 1 ? "1 session" : $"{streak.TotalSessions} sessions";
                HofLongestStreakSubText = $"{streakSessLabel} • {Formatters.FormatDuration(streak.TotalSeconds)}";
            }
            else
            {
                HasHofLongestStreak = false;
                HofLongestStreakDaysText = "—";
                HofLongestStreakRangeText = "No streak yet";
                HofLongestStreakSubText = string.Empty;
            }

            OnPropertyChanged(nameof(HasHallOfFameLeaderboard));
            OnPropertyChanged(nameof(HasHallOfFameClassics));
            OnPropertyChanged(nameof(HasHallOfFameRatingShelves));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading Hall of Fame: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_hallOfFameCts, cts))
                _hallOfFameCts = null;
            cts.Dispose();
        }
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
        _dayChronicleCts?.Cancel();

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

        foreach (var card in target.GameCards)
            SelectedCalendarDaySessions.Add(card);

        OnPropertyChanged(nameof(HasSelectedCalendarDaySessions));

        if (target.GameCards.Count > 0)
            _ = LoadSelectedCalendarDayScreenshotsAsync(target);
    }

    private async Task LoadSelectedCalendarDayScreenshotsAsync(CalendarDayCellViewModel target)
    {
        _dayChronicleCts?.Cancel();
        var cts = new CancellationTokenSource();
        _dayChronicleCts = cts;
        var token = cts.Token;

        var gameCards = target.GameCards.ToList();
        var sessionIds = gameCards
            .SelectMany(static c => c.SessionIds)
            .Distinct()
            .ToList();
        if (sessionIds.Count == 0)
            return;

        try
        {
            var map = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _db.GetScreenshotsForSessions(sessionIds);
            }, token);

            if (token.IsCancellationRequested || !ReferenceEquals(_selectedCalendarDay, target))
                return;

            var decodeTargets = new List<(CalendarDayGameCardViewModel Card, string Path)>();
            foreach (var card in gameCards)
            {
                var combined = new List<CachedScreenshot>();
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sid in card.SessionIds)
                {
                    if (!map.TryGetValue(sid, out var shots) || shots.Count == 0)
                        continue;

                    foreach (var shot in shots)
                    {
                        if (seenPaths.Add(shot.FilePath))
                            combined.Add(shot);
                    }
                }

                if (combined.Count == 0)
                    continue;

                combined.Sort(static (a, b) =>
                {
                    var cmp = a.CapturedUtc.CompareTo(b.CapturedUtc);
                    return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
                });

                var repIndex = CalendarChronicleHelper.SelectRepresentativeScreenshotIndex(combined);
                card.SetMatchedScreenshots(combined, repIndex);
                var repPath = combined[repIndex].FilePath;
                if (_dayChronicleThumbCache.TryGetValue(repPath, out var cachedThumb) && cachedThumb is not null)
                    card.SetRepresentativeThumbnail(cachedThumb);
                else
                    decodeTargets.Add((card, repPath));
            }

            foreach (var (cardVm, path) in decodeTargets)
            {
                if (token.IsCancellationRequested || !ReferenceEquals(_selectedCalendarDay, target))
                    return;

                BitmapImage? decoded = null;
                try
                {
                    decoded = await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        return SafeImageLoader.LoadBitmapFrozen(path, decodePixelWidth: 360);
                    }, token);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    decoded = null;
                }

                if (token.IsCancellationRequested || !ReferenceEquals(_selectedCalendarDay, target))
                    return;

                if (decoded is not null)
                {
                    if (_dayChronicleThumbCache.Count >= 120)
                        _dayChronicleThumbCache.Clear();

                    _dayChronicleThumbCache[path] = decoded;
                }

                cardVm.SetRepresentativeThumbnail(decoded);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            if (ReferenceEquals(_dayChronicleCts, cts))
                _dayChronicleCts = null;
            cts.Dispose();
        }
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

            var iconsById = _allGames.ToDictionary(static g => g.Id, static g => g.Icon);
            CalendarDays.Clear();
            CalendarDayCellViewModel? matchingSelected = null;
            CalendarDayCellViewModel? todayInMonth = null;
            CalendarDayCellViewModel? latestActiveInMonth = null;
            CalendarDayCellViewModel? firstInMonth = null;

            foreach (var cell in report.Days)
            {
                BitmapSource? topIcon = null;
                if (cell.TopGameId.HasValue)
                {
                    if (!iconsById.TryGetValue(cell.TopGameId.Value, out topIcon) || topIcon is null)
                    {
                        topIcon = _iconCacheService.LoadGameIcon(cell.TopGameId.Value, cell.TopGameIconCachePath);
                    }
                }

                var vm = new CalendarDayCellViewModel(
                    cell,
                    topIcon,
                    (id, path) => ResolveOverviewIcon(iconsById, id, path));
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
            string s when s.Equals("Season", StringComparison.OrdinalIgnoreCase) => RecapPeriodMode.Season,
            string s when s.Equals("Custom", StringComparison.OrdinalIgnoreCase) => RecapPeriodMode.Custom,
            string s when s.Equals("Year", StringComparison.OrdinalIgnoreCase) => RecapPeriodMode.Year,
            string s when s.Equals("Month", StringComparison.OrdinalIgnoreCase) => RecapPeriodMode.Month,
            _ => RecapMode
        };

        RecapMode = mode;
    }

    private void SetRecapSeason(object? parameter)
    {
        var season = parameter switch
        {
            MeteorologicalSeason s => s,
            string str when Enum.TryParse<MeteorologicalSeason>(str, ignoreCase: true, out var parsed) => parsed,
            _ => RecapSeason
        };

        RecapSeason = season;
    }

    private void StepRecapSeasonYearPrevious()
    {
        if (_recapSeasonYear > 2000)
            RecapSeasonYear = _recapSeasonYear - 1;
    }

    private void StepRecapSeasonYearNext()
    {
        if (CanStepRecapSeasonYearNext)
            RecapSeasonYear = _recapSeasonYear + 1;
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
        OnPropertyChanged(nameof(IsRecapSeasonMode));
        OnPropertyChanged(nameof(IsRecapYearMode));
        OnPropertyChanged(nameof(IsRecapCustomMode));
        OnPropertyChanged(nameof(IsRecapSteppableMode));
        OnPropertyChanged(nameof(IsRecapWinter));
        OnPropertyChanged(nameof(IsRecapSpring));
        OnPropertyChanged(nameof(IsRecapSummer));
        OnPropertyChanged(nameof(IsRecapFall));
        OnPropertyChanged(nameof(RecapSeasonYear));
        OnPropertyChanged(nameof(RecapSeasonDateSpanText));
        OnPropertyChanged(nameof(CanStepRecapSeasonYearNext));
        OnPropertyChanged(nameof(RecapCompletedHeaderText));
        OnPropertyChanged(nameof(RecapPeriodLabel));
        OnPropertyChanged(nameof(RecapExportFileName));
        OnPropertyChanged(nameof(CanStepRecapNext));
        StepRecapNextCommand.RaiseCanExecuteChanged();
        StepRecapSeasonYearNextCommand.RaiseCanExecuteChanged();
    }

    private (DateOnly Start, DateOnly End) GetCurrentRecapRange()
    {
        if (_recapMode == RecapPeriodMode.Month)
        {
            var start = new DateOnly(_recapYear, _recapMonth, 1);
            var end = new DateOnly(_recapYear, _recapMonth, DateTime.DaysInMonth(_recapYear, _recapMonth));
            return (start, end);
        }

        if (_recapMode == RecapPeriodMode.Season)
        {
            var range = SeasonRangeHelper.GetSeasonRange(_recapSeason, _recapSeasonYear);
            return (range.StartDateLocal, range.EndDateLocal);
        }

        if (_recapMode == RecapPeriodMode.Custom)
        {
            var s = DateOnly.FromDateTime(_recapCustomStartDate);
            var e = DateOnly.FromDateTime(_recapCustomEndDate);
            return s <= e ? (s, e) : (e, s);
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
            RecapLongestStreakText = RuleHealthChecker.FormatStreakDays(recap.LongestStreakDays);
            RecapPeakDayText = recap.PeakDayDateLocal.HasValue && recap.PeakDaySeconds > 0
                ? recap.PeakDayDateLocal.Value.ToString("MMM d", CultureInfo.InvariantCulture)
                : "—";
            RecapPeakDaySubText = recap.PeakDayDateLocal.HasValue && recap.PeakDaySeconds > 0
                ? Formatters.FormatDuration(recap.PeakDaySeconds)
                : string.Empty;
            RecapPeakHourSummaryText = recap.PeakHour.HasValue
                ? $"Peak: {recap.PeakHour.Value.ToString("D2", CultureInfo.InvariantCulture)}:00–{(recap.PeakHour.Value + 1).ToString("D2", CultureInfo.InvariantCulture)}:00"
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

            var iconsById = _allGames.ToDictionary(g => g.Id, g => g.Icon);
            SelectedRecapTimeOfDayBucket = null;
            RecapPeakTimeOfDayText = !string.IsNullOrWhiteSpace(recap.TimeOfDay.PeakBucketLabel)
                ? $"Peak: {recap.TimeOfDay.PeakBucketLabel}"
                : "—";
            RecapTimeOfDayBuckets.Clear();
            foreach (var bucket in recap.TimeOfDay.Buckets)
            {
                var isPeakBucket = !string.IsNullOrWhiteSpace(recap.TimeOfDay.PeakBucketLabel) &&
                    string.Equals(bucket.Label, recap.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);
                RecapTimeOfDayBuckets.Add(new TimeOfDayBucketViewModel(
                    bucket,
                    isPeakBucket,
                    (id, path) => ResolveOverviewIcon(iconsById, id, path)));
            }

            RecapTopGames.Clear();
            foreach (var entry in recap.TopGames)
            {
                iconsById.TryGetValue(entry.GameId, out var icon);
                RecapTopGames.Add(new TopGameItemViewModel(entry, icon));
            }

            RecapCompletedGames.Clear();
            foreach (var comp in recap.CompletedGames)
            {
                var icon = ResolveOverviewIcon(iconsById, comp.GameId, comp.IconPath);
                RecapCompletedGames.Add(new AnnualCompletedGameItemViewModel(comp, icon));
            }

            OnPropertyChanged(nameof(HasRecapTopGames));
            OnPropertyChanged(nameof(HasRecapCompletedGames));
            OnPropertyChanged(nameof(RecapCompletedHeaderText));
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
        var useDefaultYear = !_hasInitializedAnnualYear || requestedYear <= 0;

        try
        {
            var (years, targetYear, report, openSessions, snapshotUtc) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var availableYears = _db.GetAvailableRecapYears(includeHidden, utcNow: nowUtc);
                int resolvedYear;
                if (useDefaultYear)
                {
                    var defaultYear = _db.GetDefaultAnnualRecapYear(includeHidden, utcNow: nowUtc);
                    resolvedYear = availableYears.Contains(defaultYear)
                        ? defaultYear
                        : availableYears.Count > 0 ? availableYears[0] : DateTime.Now.Year;
                }
                else
                {
                    resolvedYear = availableYears.Contains(requestedYear)
                        ? requestedYear
                        : availableYears.Count > 0 ? availableYears[0] : DateTime.Now.Year;
                }

                var annualReport = _db.GetAnnualRecap(resolvedYear, includeHidden, utcNow: nowUtc);
                var open = _db.GetOpenSessions().ToList();
                return (availableYears, resolvedYear, annualReport, open, nowUtc);
            }, token);

            if (token.IsCancellationRequested)
                return;

            _hasInitializedAnnualYear = true;
            _suppressAnnualYearReload = true;
            try
            {
                if (!AnnualRecapYears.SequenceEqual(years))
                {
                    AnnualRecapYears.Clear();
                    foreach (var y in years)
                        AnnualRecapYears.Add(y);
                }

                _selectedAnnualYear = targetYear;
                OnPropertyChanged(nameof(SelectedAnnualYear));
                OnPropertyChanged(nameof(AnnualTopGamesHeaderText));
                OnPropertyChanged(nameof(AnnualCompletedHeaderText));
                OnPropertyChanged(nameof(AnnualEmptyYearText));
                OnPropertyChanged(nameof(AnnualExportFileName));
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
            AnnualLongestStreakText = RuleHealthChecker.FormatStreakDays(report.LongestDailyStreakDays);
            AnnualPeakMonthText = report.PeakMonth?.MonthLabel ?? "—";
            AnnualPeakMonthSubText = report.PeakMonth is not null ? Formatters.FormatDuration(report.PeakMonth.TotalSeconds) : string.Empty;
            AnnualPeakMonthCalloutText = report.PeakMonth is not null ? $"Peak: {report.PeakMonth.MonthLabel}" : "—";
            AnnualFavoriteDayText = report.FavoriteDayOfWeek ?? "—";
            AnnualFavoriteDaySubText = report.FavoriteDaySeconds > 0 ? Formatters.FormatDuration(report.FavoriteDaySeconds) : string.Empty;

            var iconsById = _allGames.ToDictionary(g => g.Id, g => g.Icon);
            AnnualHasLongestSession = report.LongestSession is not null;
            if (report.LongestSession is not null)
            {
                AnnualLongestSessionGameId = report.LongestSession.GameId;
                AnnualLongestSessionDurationText = Formatters.FormatSessionDuration(report.LongestSession.DurationSeconds);
                AnnualLongestSessionGameText = report.LongestSession.GameDisplayName;
                AnnualLongestSessionDateText = report.LongestSession.StartedAtLocal.ToString("yyyy-MM-dd • HH:mm", CultureInfo.InvariantCulture);
                AnnualLongestSessionIcon = ResolveOverviewIcon(iconsById, report.LongestSession.GameId, report.LongestSession.IconPath);
            }
            else
            {
                AnnualLongestSessionGameId = 0;
                AnnualLongestSessionDurationText = "—";
                AnnualLongestSessionGameText = string.Empty;
                AnnualLongestSessionDateText = string.Empty;
                AnnualLongestSessionIcon = null;
            }

            AnnualMonths.Clear();
            foreach (var bucket in report.MonthlyActivity)
                AnnualMonths.Add(new AnnualMonthBarViewModel(bucket));

            SelectedAnnualTimeOfDayBucket = null;
            AnnualPeakTimeOfDayText = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel)
                ? $"Peak: {report.TimeOfDay.PeakBucketLabel}"
                : "—";
            AnnualTimeOfDayBuckets.Clear();
            foreach (var bucket in report.TimeOfDay.Buckets)
            {
                var isPeakBucket = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel) &&
                    string.Equals(bucket.Label, report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);
                AnnualTimeOfDayBuckets.Add(new TimeOfDayBucketViewModel(
                    bucket,
                    isPeakBucket,
                    (id, path) => ResolveOverviewIcon(iconsById, id, path)));
            }

            AnnualArchetypes.Clear();
            foreach (var archetype in report.Archetypes)
                AnnualArchetypes.Add(new PlaystyleArchetypeViewModel(archetype));

            if (report.YearOverYear is { } yoy)
            {
                AnnualHasYoY = true;
                var rounded = (int)Math.Round(yoy.DeltaPercent);
                var sign = rounded > 0 ? "+" : string.Empty;
                var suffix = yoy.IsYtdComparison ? " YTD" : string.Empty;
                AnnualYoYBadgeText = $"{sign}{rounded}% vs {yoy.PreviousYear}{suffix}";
                AnnualYoYIsPositive = yoy.DeltaSeconds > 0;
                AnnualYoYIsNegative = yoy.DeltaSeconds < 0;
                var prevTop = string.IsNullOrWhiteSpace(yoy.PreviousTopGameName)
                    ? string.Empty
                    : $" • #1 {yoy.PreviousTopGameName}";
                var scopeWord = yoy.IsYtdComparison ? $"{yoy.PreviousYear} YTD" : yoy.PreviousYear.ToString(CultureInfo.InvariantCulture);
                AnnualYoYToolTip = $"{scopeWord}: {Formatters.FormatDuration(yoy.PreviousTotalSeconds)} • {yoy.PreviousTotalSessions} {(yoy.PreviousTotalSessions == 1 ? "session" : "sessions")}{prevTop}";
            }
            else
            {
                AnnualHasYoY = false;
                AnnualYoYBadgeText = string.Empty;
                AnnualYoYIsPositive = false;
                AnnualYoYIsNegative = false;
                AnnualYoYToolTip = string.Empty;
            }

            AnnualTopGames.Clear();
            for (int i = 0; i < report.TopGames.Count; i++)
            {
                var entry = report.TopGames[i];
                var icon = ResolveOverviewIcon(iconsById, entry.GameId, entry.IconPath);
                AnnualTopGames.Add(new AnnualTopGameItemViewModel(i + 1, entry, icon));
            }

            AnnualCompletedGames.Clear();
            foreach (var comp in report.CompletedGames)
            {
                var icon = ResolveOverviewIcon(iconsById, comp.GameId, comp.IconPath);
                AnnualCompletedGames.Add(new AnnualCompletedGameItemViewModel(comp, icon));
            }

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

    public (ReplayDeckReport Report, Dictionary<long, BitmapSource?> Icons, BitmapSource? AppEmblem) BuildAnnualReplayDeckContext()
    {
        var report = _db.GetAnnualReplayDeck(_selectedAnnualYear, ShowHidden, utcNow: DateTimeOffset.UtcNow);
        return (report, ResolveReplayDeckIcons(report), IconCacheService.TryLoadAppEmblem());
    }

    public (ReplayDeckReport Report, Dictionary<long, BitmapSource?> Icons, BitmapSource? AppEmblem) BuildSeasonalReplayDeckContext()
    {
        var report = _db.GetSeasonalReplayDeck(_recapSeason, _recapSeasonYear, ShowHidden, utcNow: DateTimeOffset.UtcNow);
        return (report, ResolveReplayDeckIcons(report), IconCacheService.TryLoadAppEmblem());
    }

    private Dictionary<long, BitmapSource?> ResolveReplayDeckIcons(ReplayDeckReport report)
    {
        var preloaded = _allGames.ToDictionary(static g => g.Id, static g => g.Icon);
        var resolved = new Dictionary<long, BitmapSource?>();

        void EnsureGame(long gameId, string? iconCachePath)
        {
            if (resolved.ContainsKey(gameId))
                return;

            var rules = _db.GetRulesForGame(gameId);
            var fallbackExe = RuleHealthChecker.ResolveLaunchExecutablePath(rules);
            var icon = _iconCacheService.ResolveGameIconForDisplay(gameId, iconCachePath, fallbackExe);
            if (icon is null && preloaded.TryGetValue(gameId, out var cached))
                icon = cached;
            resolved[gameId] = icon;
        }

        foreach (var game in report.TopGames)
            EnsureGame(game.GameId, game.IconCachePath);

        if (report.LongestSession is { } ls)
            EnsureGame(ls.GameId, ls.IconPath);

        foreach (var comp in report.CompletedGames)
            EnsureGame(comp.GameId, comp.IconPath);

        foreach (var moment in report.CapturedMoments)
            EnsureGame(moment.GameId, moment.IconCachePath);

        return resolved;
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

        ExportGameCard(SelectedGameItem.Id, targetPath);
    }

    public void ExportGameCard(long gameId, string targetPath)
    {
        var (game, stats, weeklyActivity, gameIcon, appEmblem) = LoadGameCardRenderContext(gameId);
        if (game is null)
            return;

        var exporter = new GameDossierCardExporter();
        exporter.ExportPng(game, stats, weeklyActivity, gameIcon, appEmblem, targetPath);
        StatusMessage = "Game dossier card saved.";
    }

    public BitmapSource? RenderGameCardBitmap(long gameId)
    {
        var (game, stats, weeklyActivity, gameIcon, appEmblem) = LoadGameCardRenderContext(gameId);
        if (game is null)
            return null;

        var exporter = new GameDossierCardExporter();
        return exporter.RenderCardBitmap(game, stats, weeklyActivity, gameIcon, appEmblem);
    }

    private (Game? Game, GameDetailStats Stats, IReadOnlyList<WeeklyActivityEntry> Weekly, BitmapSource? Icon, BitmapSource? Emblem) LoadGameCardRenderContext(long gameId)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var game = _db.GetGameById(gameId) ?? _allGames.FirstOrDefault(g => g.Id == gameId)?.Game;
        if (game is null)
            return (null, new GameDetailStats(), [], null, null);

        var stats = _db.GetGameDetailStats(game.Id, nowUtc);
        var weeklyActivity = _db.GetGameWeeklyActivity(game.Id, weeks: 12, utcNow: nowUtc);
        var rules = _db.GetRulesForGame(game.Id);
        var fallbackExe = RuleHealthChecker.ResolveLaunchExecutablePath(rules);
        var cachedIcon = _allGames.FirstOrDefault(g => g.Id == gameId)?.Icon;
        var gameIcon = _iconCacheService.ResolveGameIconForDisplay(game.Id, game.IconCachePath, fallbackExe) ?? cachedIcon;
        var appEmblem = IconCacheService.TryLoadAppEmblem();
        return (game, stats, weeklyActivity, gameIcon, appEmblem);
    }

    public IReadOnlyList<GameListItemViewModel> GetAllGameItemsOrderedByName() =>
        _allGames.OrderBy(static g => g.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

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
            OverviewHasManualOffset = stats.TotalManualOffsetSeconds > 0;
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
            for (int i = 0; i < topGames.Count; i++)
            {
                var entry = topGames[i];
                var icon = ResolveOverviewIcon(iconsById, entry.GameId, entry.IconCachePath);
                OverviewTopGames.Add(new TopGameItemViewModel(entry, icon, isFirst: i == 0));
            }

            OverviewRecentActivity.Clear();
            foreach (var entry in recent)
            {
                var icon = ResolveOverviewIcon(iconsById, entry.GameId, entry.IconCachePath);
                OverviewRecentActivity.Add(new RecentActivityItemViewModel(entry, icon));
            }

            OnPropertyChanged(nameof(HasOverviewTopGames));
            OnPropertyChanged(nameof(HasOverviewRecentActivity));
            ApplyLiveTickInMemory();
            _ = LoadOnThisDayAsync();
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

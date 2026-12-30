using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public enum GameSortOption
{
    LastPlayed,
    MostPlayed,
    NameAsc
}

public enum OverviewSubTab
{
    Activity,
    PeriodRecap
}

public enum RecapPeriodMode
{
    Month,
    Year
}

public sealed record StatusFilterOption(GameStatus? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record TagFilterOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class GameListItemViewModel : ObservableObject
{
    private BitmapSource? _icon;
    private readonly long _baseClosedRecordedSeconds;
    private long _liveOpenSeconds;

    public GameListItemViewModel(GameSummary summary, BitmapSource? icon, long openSecondsAtSnapshot = 0)
    {
        Summary = summary;
        _icon = icon;
        var clampedOpen = Math.Max(0L, openSecondsAtSnapshot);
        _baseClosedRecordedSeconds = Math.Max(0L, summary.RecordedSeconds - clampedOpen);
        _liveOpenSeconds = clampedOpen;
    }

    public GameSummary Summary { get; private set; }
    public Game Game => Summary.Game;

    public void UpdateInstallSize(long sizeBytes, DateTimeOffset updatedAtUtc)
    {
        Summary = Summary with
        {
            Game = Summary.Game with
            {
                InstallSizeBytes = sizeBytes,
                InstallSizeUpdatedAtUtc = updatedAtUtc
            }
        };
    }

    public void SetLiveOpenSeconds(long liveOpenSeconds)
    {
        var clamped = Math.Max(0L, liveOpenSeconds);
        if (_liveOpenSeconds == clamped)
            return;

        _liveOpenSeconds = clamped;
        OnPropertyChanged(nameof(TotalSeconds));
        OnPropertyChanged(nameof(TotalPlaytimeText));
    }

    public long Id => Game.Id;
    public string DisplayName => Game.DisplayName;
    public string ExeName => Game.ExeName;
    public string? Developer => Game.Developer;
    public string SubLabel => string.IsNullOrWhiteSpace(Developer) ? ExeName : Developer;
    public string TagsCsv => Game.TagsCsv;
    public bool IsHidden => Game.IsHidden;
    public bool IsTrackingPaused => Game.IsTrackingPaused;
    public bool IsCurrentlyPlaying => Summary.IsCurrentlyPlaying;
    public long TotalSeconds => _baseClosedRecordedSeconds + _liveOpenSeconds + Game.ManualOffsetSeconds;
    public DateTimeOffset? LastPlayedUtc => Summary.LastPlayedUtc;
    public string TotalPlaytimeText => Formatters.FormatDuration(TotalSeconds);
    public string LastPlayedText => Formatters.FormatLastPlayed(Summary.LastPlayedUtc);

    public BitmapSource? Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, value);
    }
}

public sealed class SessionItemViewModel : ObservableObject
{
    private string _durationText;
    private double _relativeDurationRatio;

    public SessionItemViewModel(Session session, long maxDurationSeconds)
    {
        SessionId = session.Id;
        StartedAtUtc = session.StartedAtUtc;
        DurationSeconds = session.DurationSeconds;
        StartedText = Formatters.FormatLocalDateTime(session.StartedAtUtc);
        Note = session.Note;
        IsOpen = session.IsOpen;
        CanDelete = !session.IsOpen;
        CanEdit = !session.IsOpen;
        DeleteToolTip = session.IsOpen ? "Cannot delete active session" : "Delete session";
        EditToolTip = session.IsOpen ? "Cannot edit active session" : "Edit duration / note";
        StatusText = session.IsOpen
            ? "Open"
            : session.EndReason?.ToString() ?? "Closed";
        StatusKind = session.IsOpen
            ? "Open"
            : session.EndReason switch
            {
                SessionEndReason.Manual => "Manual",
                SessionEndReason.SystemSuspend => "Warn",
                SessionEndReason.CrashRecovery => "Danger",
                _ => "Normal"
            };

        var displaySeconds = TactusDb.GetEffectiveSessionDurationSeconds(
            session.DurationSeconds,
            session.StartedAtUtc,
            session.IsOpen,
            DateTimeOffset.UtcNow);
        var effectiveMax = Math.Max(maxDurationSeconds, displaySeconds);
        _durationText = session.IsOpen
            ? Formatters.FormatLiveSessionDuration(displaySeconds)
            : Formatters.FormatSessionDuration(session.DurationSeconds);
        _relativeDurationRatio = effectiveMax > 0 && displaySeconds > 0
            ? Math.Clamp((double)displaySeconds / effectiveMax, 0.05, 1.0)
            : 0.0;
    }

    public long SessionId { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public long DurationSeconds { get; }
    public string StartedText { get; }
    public string? Note { get; }
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
    public string DurationText
    {
        get => _durationText;
        private set => SetProperty(ref _durationText, value);
    }
    public bool IsOpen { get; }
    public bool CanDelete { get; }
    public bool CanEdit { get; }
    public string DeleteToolTip { get; }
    public string EditToolTip { get; }
    public string StatusText { get; }
    public string StatusKind { get; }
    public double RelativeDurationRatio
    {
        get => _relativeDurationRatio;
        private set => SetProperty(ref _relativeDurationRatio, value);
    }

    public void UpdateLiveDuration(long liveSeconds, long maxDurationSeconds)
    {
        if (!IsOpen)
            return;

        DurationText = Formatters.FormatLiveSessionDuration(liveSeconds);
        var effectiveMax = Math.Max(maxDurationSeconds, liveSeconds);
        RelativeDurationRatio = effectiveMax > 0 && liveSeconds > 0
            ? Math.Clamp((double)liveSeconds / effectiveMax, 0.05, 1.0)
            : 0.0;
    }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int SessionPageSize = 20;

    private readonly TactusDb _db;
    private readonly BackupService _backupService;
    private readonly DaemonBridge _daemonBridge;
    private readonly IconCacheService _iconCacheService;
    private readonly FolderScanService _folderScanService;
    private readonly RunningProcessService _runningProcessService;
    private readonly string _dataDirectory;

    private List<GameListItemViewModel> _allGames = [];
    private List<Session> _activeOpenSessions = [];
    private readonly List<Session> _loadedSessions = [];
    private int _totalSessionCount;
    private GameListItemViewModel? _selectedGameItem;
    private bool _isOverviewSelected;
    private OverviewSubTab _selectedOverviewTab = OverviewSubTab.Activity;
    private TimeframePeriod _selectedOverviewPeriod = TimeframePeriod.Last30Days;
    private RecapPeriodMode _recapMode = RecapPeriodMode.Month;
    private int _recapYear = DateTime.Now.Year;
    private int _recapMonth = DateTime.Now.Month;
    private CancellationTokenSource? _detailCts;
    private CancellationTokenSource? _overviewCts;
    private CancellationTokenSource? _recapCts;
    private CancellationTokenSource? _folderSizeCts;
    private CancellationTokenSource? _statusClearCts;
    private readonly DispatcherTimer _liveTimer;
    private readonly DispatcherTimer _daemonStatusSyncTimer;
    private int _liveTickCounter;
    private bool _isCheckingOpenSessions;
    private bool _isSyncingDaemonState;
    private bool _isDisposed;
    private long _baseDetailClosedRecordedSeconds;
    private long _baseDetailManualOffsetSeconds;
    private long _baseDetailClosedLast7DaysSeconds;
    private long _baseDetailClosedLast30DaysSeconds;
    private bool _hasOverviewBase;
    private long _baseOverviewClosedRecordedSeconds;
    private long _baseOverviewManualOffsetSeconds;
    private long _baseOverviewClosedLast7DaysSeconds;
    private long _baseOverviewClosedLast30DaysSeconds;
    private bool _hasRecapBase;
    private DateOnly _recapRangeStart;
    private DateOnly _recapRangeEnd;
    private long _baseRecapClosedSeconds;
    private int _baseRecapSessionCount;
    private bool _isLoadingDetail;
    private bool _suppressDetailAutoLoad;

    private string _searchQuery = string.Empty;
    private GameSortOption _selectedSort = GameSortOption.LastPlayed;
    private bool _showHidden;
    private bool _isFilterPanelOpen;
    private StatusFilterOption _selectedStatusFilter;
    private TagFilterOption _selectedTagFilter;
    private bool _hasAvailableTags;
    private bool _isDaemonRunning;
    private bool _isGlobalTrackingPaused;
    private bool _isStartupEnabled;
    private bool _autoStartAttempted;
    private bool _isBusy;
    private string _statusMessage = string.Empty;

    private BitmapSource? _detailIcon;
    private string _editDisplayName = string.Empty;
    private string _editDeveloper = string.Empty;
    private GameStatus _editStatus = GameStatus.None;
    private string _editTagsCsv = string.Empty;
    private string _editManualOffsetHours = "0";
    private string _editManualOffsetMinutes = "0";
    private bool _editIsHidden;
    private string _editNotes = string.Empty;
    private bool _hasUnsavedChanges;

    private string _totalPlaytimeText = "0m";
    private bool _hasPlaytime;
    private string _recordedPlaytimeText = "0m";
    private string _manualOffsetText = "0m";
    private string _firstPlayedText = "—";
    private string _lastPlayedText = "Never";
    private string _sessionCountText = "0";
    private string _averageSessionText = "—";
    private string _longestSessionText = "—";
    private string _last7DaysText = "0m";
    private string _last30DaysText = "0m";
    private bool _isSelectedPlaying;
    private bool _isSelectedTrackingPaused;
    private bool _isSelectedPossibleBootstrapper;
    private string _completedAtBadgeText = string.Empty;
    private bool _hasCompletedAt;

    private string _ruleExePath = string.Empty;
    private string _ruleExeName = string.Empty;
    private string _ruleTitleRegex = string.Empty;
    private bool _isEmulatorRule;
    private bool _isFolderRule;
    private bool _hasExePath;
    private bool _hasSelectedCustomIcon;
    private IReadOnlyList<GameRule> _selectedGameRules = [];
    private string _additionalRulesBadgeText = string.Empty;
    private string? _allRulesTooltip;

    private string _folderSizeText = "Not calculated";
    private string _calculateFolderSizeButtonText = "Calculate";
    private string? _folderSizeTooltip;
    private bool _isCalculatingFolderSize;

    private string _overviewTotalPlaytimeText = "0m";
    private bool _overviewHasPlaytime;
    private string _overviewRecordedText = "0m";
    private string _overviewManualOffsetText = "0m";
    private string _overviewLast7DaysText = "0m";
    private string _overviewLast30DaysText = "0m";
    private string _overviewActiveDays30Text = "0";
    private string _overviewTotalSessionsText = "0";
    private string _overviewPlayedGamesText = "0";

    private string _recapTotalPlaytimeText = "0m";
    private bool _recapHasPlaytime;
    private bool _recapHasSessions;
    private string _recapActiveDaysSummaryText = "0 / 0 active days";
    private string _recapSessionsText = "0";
    private string _recapAvgSessionText = "—";
    private string _recapLongestSessionText = "—";
    private string _recapLongestSessionSubText = string.Empty;
    private string _recapLongestStreakText = "—";
    private string _recapPeakDayText = "—";
    private string _recapPeakDaySubText = string.Empty;
    private string _recapPeakHourSummaryText = "—";

    public MainViewModel(
        TactusDb db,
        BackupService backupService,
        DaemonBridge daemonBridge,
        IconCacheService iconCacheService,
        FolderScanService folderScanService,
        RunningProcessService runningProcessService,
        string dataDirectory)
    {
        _db = db;
        _backupService = backupService;
        _daemonBridge = daemonBridge;
        _iconCacheService = iconCacheService;
        _folderScanService = folderScanService;
        _runningProcessService = runningProcessService;
        _dataDirectory = dataDirectory;

        StatusFilterOptions =
        [
            new StatusFilterOption(null, "All Statuses"),
            new StatusFilterOption(GameStatus.Playing, "Playing"),
            new StatusFilterOption(GameStatus.Completed, "Completed"),
            new StatusFilterOption(GameStatus.OnHold, "On Hold"),
            new StatusFilterOption(GameStatus.Endless, "Endless"),
            new StatusFilterOption(GameStatus.None, "None")
        ];
        _selectedStatusFilter = StatusFilterOptions[0];
        _selectedTagFilter = new TagFilterOption(null, "No tags yet");
        AvailableTagFilters.Add(_selectedTagFilter);

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync());
        StartDaemonCommand = new AsyncRelayCommand(StartDaemonAsync, () => !IsDaemonRunning);
        ToggleGlobalPauseCommand = new AsyncRelayCommand(ToggleGlobalPauseAsync, () => !IsBusy);
        ToggleStartupCommand = new RelayCommand(ToggleStartup);
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
        SaveChangesCommand = new AsyncRelayCommand(SaveChangesAsync, () => HasSelectedGame && HasUnsavedChanges);
        DiscardChangesCommand = new RelayCommand(DiscardChanges, () => HasSelectedGame && HasUnsavedChanges);
        ToggleFilterPanelCommand = new RelayCommand(() => IsFilterPanelOpen = !IsFilterPanelOpen);
        ClearFilterCommand = new RelayCommand(ClearAllFilters);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => HasSelectedGame && HasExePath);
        CalculateFolderSizeCommand = new AsyncRelayCommand(CalculateFolderSizeAsync, () => HasSelectedGame && HasExePath && !IsCalculatingFolderSize);
        ReExtractIconCommand = new AsyncRelayCommand(ReExtractIconAsync, () => HasSelectedGame && HasExePath && !IsFolderRule);
        ResetCustomIconCommand = new AsyncRelayCommand(ResetCustomIconAsync, () => HasSelectedGame && HasSelectedCustomIcon);
        ToggleTrackingPausedCommand = new AsyncRelayCommand(ToggleTrackingPausedAsync, () => HasSelectedGame);
        LoadMoreSessionsCommand = new AsyncRelayCommand(LoadMoreSessionsAsync, () => HasSelectedGame && HasMoreSessions);
        SelectOverviewCommand = new RelayCommand(SelectOverview);
        SelectOverviewTabCommand = new RelayCommand(SetOverviewTab);
        SelectOverviewPeriodCommand = new RelayCommand(SetOverviewPeriod);
        SelectRecapModeCommand = new RelayCommand(SetRecapMode);
        StepRecapPreviousCommand = new RelayCommand(StepRecapPrevious);
        StepRecapNextCommand = new RelayCommand(StepRecapNext, () => CanStepRecapNext);
        JumpToGameCommand = new RelayCommand(JumpToGameParameter);
        FilterByTagCommand = new RelayCommand(FilterByTag);

        _liveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _liveTimer.Tick += OnLiveTimerTick;

        _daemonStatusSyncTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(5)
        };
        _daemonStatusSyncTimer.Tick += OnDaemonStatusSyncTimerTick;
        _daemonStatusSyncTimer.Start();
    }

    public TactusDb Database => _db;
    public DaemonBridge DaemonBridge => _daemonBridge;
    public IconCacheService IconCacheService => _iconCacheService;
    public FolderScanService FolderScanService => _folderScanService;
    public RunningProcessService RunningProcessService => _runningProcessService;

    public ObservableCollection<GameListItemViewModel> FilteredGames { get; } = [];
    public ObservableCollection<TagFilterOption> AvailableTagFilters { get; } = [];
    public ObservableCollection<SessionItemViewModel> RecentSessions { get; } = [];
    public ObservableCollection<string> SelectedGameTags { get; } = [];
    public ObservableCollection<HeatmapWeekColumnViewModel> HeatmapWeeks { get; } = [];
    public ObservableCollection<TopGameItemViewModel> OverviewTopGames { get; } = [];
    public ObservableCollection<RecentActivityItemViewModel> OverviewRecentActivity { get; } = [];
    public ObservableCollection<WeekdayBarItemViewModel> RecapWeekdays { get; } = [];
    public ObservableCollection<HourlyBarItemViewModel> RecapHours { get; } = [];
    public ObservableCollection<TopGameItemViewModel> RecapTopGames { get; } = [];

    public IReadOnlyList<GameStatus> StatusOptions { get; } = Enum.GetValues<GameStatus>();
    public IReadOnlyList<GameSortOption> SortOptions { get; } = Enum.GetValues<GameSortOption>();
    public IReadOnlyList<StatusFilterOption> StatusFilterOptions { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand StartDaemonCommand { get; }
    public AsyncRelayCommand ToggleGlobalPauseCommand { get; }
    public RelayCommand ToggleStartupCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public AsyncRelayCommand SaveChangesCommand { get; }
    public RelayCommand DiscardChangesCommand { get; }
    public RelayCommand ToggleFilterPanelCommand { get; }
    public RelayCommand ClearFilterCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public AsyncRelayCommand CalculateFolderSizeCommand { get; }
    public AsyncRelayCommand ReExtractIconCommand { get; }
    public AsyncRelayCommand ResetCustomIconCommand { get; }
    public AsyncRelayCommand ToggleTrackingPausedCommand { get; }
    public AsyncRelayCommand LoadMoreSessionsCommand { get; }
    public RelayCommand SelectOverviewCommand { get; }
    public RelayCommand SelectOverviewTabCommand { get; }
    public RelayCommand SelectOverviewPeriodCommand { get; }
    public RelayCommand SelectRecapModeCommand { get; }
    public RelayCommand StepRecapPreviousCommand { get; }
    public RelayCommand StepRecapNextCommand { get; }
    public RelayCommand JumpToGameCommand { get; }
    public RelayCommand FilterByTagCommand { get; }

    public GameListItemViewModel? SelectedGameItem
    {
        get => _selectedGameItem;
        set
        {
            if (SetProperty(ref _selectedGameItem, value))
            {
                if (value is not null && _isOverviewSelected)
                {
                    _isOverviewSelected = false;
                    OnPropertyChanged(nameof(IsOverviewSelected));
                }

                OnPropertyChanged(nameof(HasSelectedGame));
                OnPropertyChanged(nameof(IsDossierVisible));
                OnPropertyChanged(nameof(IsNoSelectionFallbackVisible));
                CancelFolderSizeCalculation();
                ApplyPersistedFolderSize(value?.Game);
                SaveChangesCommand.RaiseCanExecuteChanged();
                DiscardChangesCommand.RaiseCanExecuteChanged();
                OpenFolderCommand.RaiseCanExecuteChanged();
                CalculateFolderSizeCommand.RaiseCanExecuteChanged();
                ReExtractIconCommand.RaiseCanExecuteChanged();
                ResetCustomIconCommand.RaiseCanExecuteChanged();
                ToggleTrackingPausedCommand.RaiseCanExecuteChanged();
                LoadMoreSessionsCommand.RaiseCanExecuteChanged();

                if (!_suppressDetailAutoLoad)
                {
                    StatusMessage = string.Empty;
                    if (value is not null)
                        _ = LoadSelectedDetailAsync(value.Game);
                    else
                        ClearDetail();
                }
            }
        }
    }

    public bool IsOverviewSelected
    {
        get => _isOverviewSelected;
        private set
        {
            if (SetProperty(ref _isOverviewSelected, value))
            {
                OnPropertyChanged(nameof(IsDossierVisible));
                OnPropertyChanged(nameof(IsNoSelectionFallbackVisible));
            }
        }
    }

    public bool HasGames => _allGames.Count > 0;
    public bool HasFilteredGames => FilteredGames.Count > 0;
    public bool HasNoFilterMatches => HasGames && !HasFilteredGames;
    public bool HasSelectedGame => _selectedGameItem is not null;
    public bool IsDossierVisible => !IsOverviewSelected && HasSelectedGame;
    public bool IsNoSelectionFallbackVisible => !IsOverviewSelected && !HasSelectedGame;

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
                if (value == OverviewSubTab.PeriodRecap)
                    _ = LoadRecapAsync();
            }
        }
    }

    public bool IsOverviewActivityTab => _selectedOverviewTab == OverviewSubTab.Activity;
    public bool IsOverviewRecapTab => _selectedOverviewTab == OverviewSubTab.PeriodRecap;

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

    public string LibrarySummaryText
    {
        get
        {
            var scope = ShowHidden ? _allGames : _allGames.Where(static g => !g.IsHidden);
            int visibleCount = 0;
            long visibleTotalSeconds = 0;
            foreach (var g in scope)
            {
                visibleCount++;
                visibleTotalSeconds += g.TotalSeconds;
            }

            if (HasAnyActiveFilter && FilteredGames.Count < visibleCount)
            {
                long filteredTotalSeconds = 0;
                foreach (var g in FilteredGames)
                    filteredTotalSeconds += g.TotalSeconds;

                return $"{FilteredGames.Count} / {visibleCount} GAMES • {Formatters.FormatDuration(filteredTotalSeconds)}";
            }

            var label = visibleCount == 1 ? "GAME" : "GAMES";
            return $"{visibleCount} {label} • {Formatters.FormatDuration(visibleTotalSeconds)}";
        }
    }

    public bool IsFilterPanelOpen
    {
        get => _isFilterPanelOpen;
        set => SetProperty(ref _isFilterPanelOpen, value);
    }

    public StatusFilterOption SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            var next = value ?? StatusFilterOptions[0];
            if (SetProperty(ref _selectedStatusFilter, next))
            {
                OnPropertyChanged(nameof(HasFacetFilters));
                OnPropertyChanged(nameof(HasAnyActiveFilter));
                ApplyFilterAndSort();
            }
        }
    }

    public TagFilterOption SelectedTagFilter
    {
        get => _selectedTagFilter;
        set
        {
            var next = value ?? (AvailableTagFilters.Count > 0 ? AvailableTagFilters[0] : new TagFilterOption(null, "All Tags"));
            if (SetProperty(ref _selectedTagFilter, next))
            {
                OnPropertyChanged(nameof(HasFacetFilters));
                OnPropertyChanged(nameof(HasAnyActiveFilter));
                ApplyFilterAndSort();
            }
        }
    }

    public bool HasAvailableTags
    {
        get => _hasAvailableTags;
        private set => SetProperty(ref _hasAvailableTags, value);
    }

    public bool HasFacetFilters =>
        _selectedStatusFilter.Value.HasValue || !string.IsNullOrWhiteSpace(_selectedTagFilter.Value);

    public bool HasAnyActiveFilter =>
        !string.IsNullOrWhiteSpace(_searchQuery) || HasFacetFilters;

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                OnPropertyChanged(nameof(HasAnyActiveFilter));
                ApplyFilterAndSort();
            }
        }
    }

    public GameSortOption SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (SetProperty(ref _selectedSort, value))
                ApplyFilterAndSort();
        }
    }

    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (SetProperty(ref _showHidden, value))
            {
                OnPropertyChanged(nameof(OverviewSubtitleText));
                OnPropertyChanged(nameof(LibrarySummaryText));
                ApplyFilterAndSort();
                _ = LoadOverviewAsync();
                if (IsOverviewSelected && IsOverviewRecapTab)
                    _ = LoadRecapAsync();
            }
        }
    }

    public bool IsDaemonRunning
    {
        get => _isDaemonRunning;
        private set
        {
            if (SetProperty(ref _isDaemonRunning, value))
            {
                OnPropertyChanged(nameof(DaemonStatusText));
                OnPropertyChanged(nameof(DaemonBadgeText));
                OnPropertyChanged(nameof(DaemonChipState));
                StartDaemonCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsGlobalTrackingPaused
    {
        get => _isGlobalTrackingPaused;
        private set
        {
            if (SetProperty(ref _isGlobalTrackingPaused, value))
            {
                OnPropertyChanged(nameof(DaemonStatusText));
                OnPropertyChanged(nameof(DaemonBadgeText));
                OnPropertyChanged(nameof(DaemonChipState));
                OnPropertyChanged(nameof(ToggleGlobalPauseMenuHeader));
            }
        }
    }

    public string DaemonChipState => !IsDaemonRunning ? "Stopped" : (IsGlobalTrackingPaused ? "Paused" : "Live");
    public string DaemonStatusText => !IsDaemonRunning ? "Daemon: Stopped" : (IsGlobalTrackingPaused ? "Daemon: Tracking Paused" : "Daemon: Running");
    public string DaemonBadgeText => !IsDaemonRunning ? "DAEMON STOPPED" : (IsGlobalTrackingPaused ? "TRACKING PAUSED" : "DAEMON LIVE");
    public string ToggleGlobalPauseMenuHeader => IsGlobalTrackingPaused ? "Resume Tracking" : "Pause All Tracking";

    public bool IsStartupEnabled
    {
        get => _isStartupEnabled;
        private set => SetProperty(ref _isStartupEnabled, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            SetProperty(ref _statusMessage, value);
            if (string.IsNullOrEmpty(value))
                CancelStatusClearTimer();
            else
                ScheduleStatusClear();
        }
    }

    public BitmapSource? DetailIcon
    {
        get => _detailIcon;
        private set => SetProperty(ref _detailIcon, value);
    }

    public string EditDisplayName
    {
        get => _editDisplayName;
        set
        {
            if (SetProperty(ref _editDisplayName, value))
                MarkDirty();
        }
    }

    public string EditDeveloper
    {
        get => _editDeveloper;
        set
        {
            if (SetProperty(ref _editDeveloper, value))
                MarkDirty();
        }
    }

    public GameStatus EditStatus
    {
        get => _editStatus;
        set
        {
            if (SetProperty(ref _editStatus, value))
                MarkDirty();
        }
    }

    public string EditTagsCsv
    {
        get => _editTagsCsv;
        set
        {
            if (SetProperty(ref _editTagsCsv, value))
                MarkDirty();
        }
    }

    public string EditManualOffsetHours
    {
        get => _editManualOffsetHours;
        set
        {
            if (SetProperty(ref _editManualOffsetHours, value))
                MarkDirty();
        }
    }

    public string EditManualOffsetMinutes
    {
        get => _editManualOffsetMinutes;
        set
        {
            if (SetProperty(ref _editManualOffsetMinutes, value))
                MarkDirty();
        }
    }

    public bool EditIsHidden
    {
        get => _editIsHidden;
        set
        {
            if (SetProperty(ref _editIsHidden, value))
                MarkDirty();
        }
    }

    public string EditNotes
    {
        get => _editNotes;
        set
        {
            if (SetProperty(ref _editNotes, value))
                MarkDirty();
        }
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        private set
        {
            if (SetProperty(ref _hasUnsavedChanges, value))
            {
                SaveChangesCommand.RaiseCanExecuteChanged();
                DiscardChangesCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string TotalPlaytimeText { get => _totalPlaytimeText; private set => SetProperty(ref _totalPlaytimeText, value); }
    public bool HasPlaytime { get => _hasPlaytime; private set => SetProperty(ref _hasPlaytime, value); }
    public string RecordedPlaytimeText { get => _recordedPlaytimeText; private set => SetProperty(ref _recordedPlaytimeText, value); }
    public string ManualOffsetText { get => _manualOffsetText; private set => SetProperty(ref _manualOffsetText, value); }
    public string FirstPlayedText { get => _firstPlayedText; private set => SetProperty(ref _firstPlayedText, value); }
    public string LastPlayedText { get => _lastPlayedText; private set => SetProperty(ref _lastPlayedText, value); }
    public string SessionCountText { get => _sessionCountText; private set => SetProperty(ref _sessionCountText, value); }
    public int TotalSessionCount
    {
        get => _totalSessionCount;
        private set
        {
            if (SetProperty(ref _totalSessionCount, value))
                NotifySessionPaginationChanged();
        }
    }
    public int RemainingSessionCount => Math.Max(0, _totalSessionCount - RecentSessions.Count);
    public bool HasMoreSessions => RemainingSessionCount > 0;
    public string LoadMoreSessionsText => $"Load {SessionPageSize} more ({RemainingSessionCount} remaining)";
    public string SessionLedgerCountText => RecentSessions.Count < _totalSessionCount
        ? $"{RecentSessions.Count} / {_totalSessionCount}"
        : $"{_totalSessionCount} TOTAL";
    public string AverageSessionText { get => _averageSessionText; private set => SetProperty(ref _averageSessionText, value); }
    public string LongestSessionText { get => _longestSessionText; private set => SetProperty(ref _longestSessionText, value); }
    public string Last7DaysText { get => _last7DaysText; private set => SetProperty(ref _last7DaysText, value); }
    public string Last30DaysText { get => _last30DaysText; private set => SetProperty(ref _last30DaysText, value); }
    public bool IsSelectedPlaying { get => _isSelectedPlaying; private set => SetProperty(ref _isSelectedPlaying, value); }
    public bool IsSelectedTrackingPaused
    {
        get => _isSelectedTrackingPaused;
        private set
        {
            if (SetProperty(ref _isSelectedTrackingPaused, value))
            {
                OnPropertyChanged(nameof(TrackingStateText));
                OnPropertyChanged(nameof(ToggleTrackingButtonText));
            }
        }
    }
    public string TrackingStateText => IsSelectedTrackingPaused ? "Tracking: Paused" : "Tracking: Active";
    public string ToggleTrackingButtonText => IsSelectedTrackingPaused ? "Resume Tracking" : "Pause Tracking";
    public bool IsSelectedPossibleBootstrapper { get => _isSelectedPossibleBootstrapper; private set => SetProperty(ref _isSelectedPossibleBootstrapper, value); }
    public string CompletedAtBadgeText { get => _completedAtBadgeText; private set => SetProperty(ref _completedAtBadgeText, value); }
    public bool HasCompletedAt { get => _hasCompletedAt; private set => SetProperty(ref _hasCompletedAt, value); }
    public bool HasSelectedGameTags => SelectedGameTags.Count > 0;

    public string RuleExePath { get => _ruleExePath; private set => SetProperty(ref _ruleExePath, value); }
    public string RuleExeName { get => _ruleExeName; private set => SetProperty(ref _ruleExeName, value); }
    public string RuleTitleRegex { get => _ruleTitleRegex; private set => SetProperty(ref _ruleTitleRegex, value); }
    public bool IsEmulatorRule
    {
        get => _isEmulatorRule;
        private set
        {
            if (SetProperty(ref _isEmulatorRule, value))
            {
                OnPropertyChanged(nameof(HasPrimaryRuleBadge));
                OnPropertyChanged(nameof(PrimaryRuleBadgeText));
            }
        }
    }
    public bool IsFolderRule
    {
        get => _isFolderRule;
        private set
        {
            if (SetProperty(ref _isFolderRule, value))
            {
                OnPropertyChanged(nameof(HasPrimaryRuleBadge));
                OnPropertyChanged(nameof(PrimaryRuleBadgeText));
                ReExtractIconCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool HasPrimaryRuleBadge => IsFolderRule || IsEmulatorRule;
    public string PrimaryRuleBadgeText => IsFolderRule ? "[FOLDER]" : IsEmulatorRule ? "[TITLE]" : string.Empty;
    public bool HasSelectedCustomIcon
    {
        get => _hasSelectedCustomIcon;
        private set
        {
            if (SetProperty(ref _hasSelectedCustomIcon, value))
                ResetCustomIconCommand.RaiseCanExecuteChanged();
        }
    }
    public bool HasAdditionalRules => _selectedGameRules.Count > 1;
    public string AdditionalRulesBadgeText { get => _additionalRulesBadgeText; private set => SetProperty(ref _additionalRulesBadgeText, value); }
    public string? AllRulesTooltip { get => _allRulesTooltip; private set => SetProperty(ref _allRulesTooltip, value); }
    public bool HasExePath
    {
        get => _hasExePath;
        private set
        {
            if (SetProperty(ref _hasExePath, value))
            {
                OpenFolderCommand.RaiseCanExecuteChanged();
                CalculateFolderSizeCommand.RaiseCanExecuteChanged();
                ReExtractIconCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string FolderSizeText { get => _folderSizeText; private set => SetProperty(ref _folderSizeText, value); }
    public string CalculateFolderSizeButtonText { get => _calculateFolderSizeButtonText; private set => SetProperty(ref _calculateFolderSizeButtonText, value); }
    public string? FolderSizeTooltip { get => _folderSizeTooltip; private set => SetProperty(ref _folderSizeTooltip, value); }

    public bool IsCalculatingFolderSize
    {
        get => _isCalculatingFolderSize;
        private set
        {
            if (SetProperty(ref _isCalculatingFolderSize, value))
                CalculateFolderSizeCommand.RaiseCanExecuteChanged();
        }
    }

    public IReadOnlyList<Game> GetMergeTargetCandidates()
    {
        if (SelectedGameItem is null)
            return [];

        var sourceId = SelectedGameItem.Id;
        return _allGames
            .Where(g => g.Id != sourceId)
            .Select(g => g.Game)
            .OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task InitializeAsync(bool autoStartDaemon)
    {
        await RefreshAsync();
        _ = RunAutoBackupInBackgroundAsync();

        if (!autoStartDaemon || _autoStartAttempted || IsDaemonRunning)
            return;

        _autoStartAttempted = true;
        if (!_daemonBridge.TryStartDaemon())
            return;

        for (var attempt = 0; attempt < 10; attempt++)
        {
            await Task.Delay(250);
            var running = await Task.Run(() => _daemonBridge.IsDaemonRunning());
            if (running)
            {
                IsDaemonRunning = true;
                StatusMessage = "Daemon started automatically.";
                return;
            }
        }
    }

    private async Task RunAutoBackupInBackgroundAsync()
    {
        try
        {
            await Task.Run(() => AutoBackupService.EnsurePeriodicBackupIfDue(_db, _dataDirectory));
        }
        catch
        {
        }
    }

    public void RefreshDaemonMenuState()
    {
        IsDaemonRunning = _daemonBridge.IsDaemonRunning();
        IsStartupEnabled = _daemonBridge.IsWindowsStartupEnabled();
        try
        {
            IsGlobalTrackingPaused = _db.IsGlobalTrackingPaused();
        }
        catch
        {
        }
    }

    private async Task ToggleGlobalPauseAsync()
    {
        var nextPaused = !IsGlobalTrackingPaused;
        try
        {
            await Task.Run(() => _db.SetGlobalTrackingPaused(nextPaused));
            IsGlobalTrackingPaused = nextPaused;
            _daemonBridge.SignalConfigReload();

            StatusMessage = nextPaused ? "All tracking paused." : "Tracking resumed.";
            ScheduleStatusClear();

            if (nextPaused && _activeOpenSessions.Count > 0)
            {
                await Task.Delay(200);
                if (!_isDisposed)
                    await RefreshAsync(SelectedGameItem?.Id, preserveSessionCount: Math.Max(SessionPageSize, _loadedSessions.Count));
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update tracking state: {ex.Message}";
        }
    }

    private void OnDaemonStatusSyncTimerTick(object? sender, EventArgs e)
    {
        if (_isDisposed || _isSyncingDaemonState || IsBusy)
            return;

        _ = SyncDaemonStatusAsync();
    }

    private async Task SyncDaemonStatusAsync()
    {
        if (_isSyncingDaemonState || _isDisposed)
            return;

        _isSyncingDaemonState = true;
        try
        {
            var (daemonRunning, globalPaused, openCount) = await Task.Run(() =>
            {
                var running = _daemonBridge.IsDaemonRunning();
                var paused = _db.IsGlobalTrackingPaused();
                var open = _db.GetOpenSessions().Count;
                return (running, paused, open);
            });

            if (_isDisposed)
                return;

            var pausedChanged = globalPaused != IsGlobalTrackingPaused;
            IsDaemonRunning = daemonRunning;
            IsGlobalTrackingPaused = globalPaused;

            if ((pausedChanged && (_activeOpenSessions.Count > 0 || openCount > 0)) ||
                (!_liveTimer.IsEnabled && openCount > 0))
            {
                await RefreshAsync(SelectedGameItem?.Id, preserveSessionCount: Math.Max(SessionPageSize, _loadedSessions.Count));
            }
        }
        catch
        {
        }
        finally
        {
            _isSyncingDaemonState = false;
        }
    }

    public async Task RefreshAsync(long? selectGameId = null, int? preserveSessionCount = null)
    {
        IsBusy = true;
        try
        {
            var stayInOverview = IsOverviewSelected && !selectGameId.HasValue;
            var previousId = selectGameId ?? SelectedGameItem?.Id;

            var (items, openSessions, daemonRunning, startupEnabled, globalPaused) = await Task.Run(() =>
            {
                var snapshotUtc = DateTimeOffset.UtcNow;
                var summaries = _db.GetGameSummaries(includeHidden: true, utcNow: snapshotUtc);
                var open = _db.GetOpenSessions().ToList();
                var openAtSnapshotByGame = new Dictionary<long, long>();
                foreach (var s in open)
                {
                    var eff = TactusDb.GetEffectiveSessionDurationSeconds(s.DurationSeconds, s.StartedAtUtc, s.IsOpen, snapshotUtc);
                    openAtSnapshotByGame[s.GameId] = openAtSnapshotByGame.TryGetValue(s.GameId, out var prev) ? prev + eff : eff;
                }

                var list = new List<GameListItemViewModel>(summaries.Count);
                foreach (var summary in summaries)
                {
                    var icon = _iconCacheService.LoadGameIcon(summary.Game.Id, summary.Game.IconCachePath);
                    var openSec = openAtSnapshotByGame.TryGetValue(summary.Game.Id, out var o) ? o : 0L;
                    list.Add(new GameListItemViewModel(summary, icon, openSec));
                }

                return (list, open, _daemonBridge.IsDaemonRunning(), _daemonBridge.IsWindowsStartupEnabled(), _db.IsGlobalTrackingPaused());
            });

            IsDaemonRunning = daemonRunning;
            IsStartupEnabled = startupEnabled;
            IsGlobalTrackingPaused = globalPaused;
            _allGames = items;
            _activeOpenSessions = openSessions;
            RebuildAvailableTagFilters();
            OnPropertyChanged(nameof(HasGames));
            OnPropertyChanged(nameof(LibrarySummaryText));

            _suppressDetailAutoLoad = true;
            try
            {
                if (stayInOverview && HasGames)
                {
                    ApplyFilterAndSort(keepNoSelection: true);
                    IsOverviewSelected = true;
                }
                else
                {
                    if (!HasGames)
                        IsOverviewSelected = false;
                    ApplyFilterAndSort(previousId);
                }
            }
            finally
            {
                _suppressDetailAutoLoad = false;
            }

            if (IsOverviewSelected)
            {
                ClearDetail();
            }
            else if (SelectedGameItem is not null)
            {
                await LoadSelectedDetailAsync(SelectedGameItem.Game, preserveSessionCount);
            }
            else
            {
                ClearDetail();
            }

            if (HasGames)
            {
                await LoadOverviewAsync();
                if (IsOverviewSelected && IsOverviewRecapTab)
                    await LoadRecapAsync();
            }

            ApplyLiveTickInMemory();
            UpdateLiveTimerState();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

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

    private void SetOverviewTab(object? parameter)
    {
        var tab = parameter switch
        {
            OverviewSubTab t => t,
            string s when s.Equals("Recap", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.PeriodRecap,
            string s when s.Equals("Activity", StringComparison.OrdinalIgnoreCase) => OverviewSubTab.Activity,
            _ => SelectedOverviewTab
        };

        SelectedOverviewTab = tab;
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

    private void RebuildAvailableTagFilters()
    {
        var previousTag = _selectedTagFilter.Value;
        var distinctTags = LibraryFilter.ExtractDistinctTags(_allGames.Select(static g => g.TagsCsv));

        AvailableTagFilters.Clear();
        if (distinctTags.Count == 0)
        {
            HasAvailableTags = false;
            var emptyOption = new TagFilterOption(null, "No tags yet");
            AvailableTagFilters.Add(emptyOption);
            _selectedTagFilter = emptyOption;
        }
        else
        {
            HasAvailableTags = true;
            var allOption = new TagFilterOption(null, "All Tags");
            AvailableTagFilters.Add(allOption);
            TagFilterOption? restored = null;
            foreach (var tag in distinctTags)
            {
                var opt = new TagFilterOption(tag, tag);
                AvailableTagFilters.Add(opt);
                if (!string.IsNullOrWhiteSpace(previousTag) &&
                    string.Equals(tag, previousTag, StringComparison.OrdinalIgnoreCase))
                {
                    restored = opt;
                }
            }

            _selectedTagFilter = restored ?? allOption;
        }

        OnPropertyChanged(nameof(SelectedTagFilter));
        OnPropertyChanged(nameof(HasFacetFilters));
        OnPropertyChanged(nameof(HasAnyActiveFilter));
    }

    private void ApplyFilterAndSort(long? preferredGameId = null, bool keepNoSelection = false)
    {
        var currentSelectedId = preferredGameId ?? SelectedGameItem?.Id;
        var criteria = new LibraryFilterCriteria(
            SearchQuery: SearchQuery,
            StatusFilter: _selectedStatusFilter.Value,
            TagFilter: _selectedTagFilter.Value,
            IncludeHidden: ShowHidden);

        var filtered = _allGames.Where(g => LibraryFilter.Matches(
            g.DisplayName,
            g.Developer,
            g.TagsCsv,
            g.Game.Status,
            g.IsHidden,
            criteria,
            g.ExeName));

        filtered = SelectedSort switch
        {
            GameSortOption.MostPlayed => filtered
                .OrderByDescending(g => g.TotalSeconds)
                .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase),
            GameSortOption.NameAsc => filtered
                .OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase),
            _ => filtered
                .OrderByDescending(g => g.IsCurrentlyPlaying)
                .ThenByDescending(g => g.LastPlayedUtc.HasValue)
                .ThenByDescending(g => g.LastPlayedUtc ?? DateTimeOffset.MinValue)
                .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
        };

        var ordered = filtered.ToList();
        FilteredGames.Clear();
        foreach (var item in ordered)
            FilteredGames.Add(item);

        OnPropertyChanged(nameof(HasFilteredGames));
        OnPropertyChanged(nameof(HasNoFilterMatches));
        OnPropertyChanged(nameof(LibrarySummaryText));

        if ((keepNoSelection || IsOverviewSelected) && !preferredGameId.HasValue)
        {
            SelectedGameItem = null;
            return;
        }

        if (currentSelectedId.HasValue)
        {
            var match = FilteredGames.FirstOrDefault(g => g.Id == currentSelectedId.Value);
            if (match is not null)
            {
                if (!ReferenceEquals(SelectedGameItem, match))
                    SelectedGameItem = match;
                return;
            }
        }

        SelectedGameItem = FilteredGames.FirstOrDefault();
    }

    private async Task LoadSelectedDetailAsync(Game game, int? minSessionLimit = null)
    {
        _detailCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detailCts = cts;
        var token = cts.Token;

        _isLoadingDetail = true;
        try
        {
            DetailIcon = SelectedGameItem?.Icon;
            EditDisplayName = game.DisplayName;
            EditDeveloper = game.Developer ?? string.Empty;
            EditStatus = game.Status;
            EditTagsCsv = game.TagsCsv;
            EditManualOffsetHours = (game.ManualOffsetSeconds / 3600).ToString();
            EditManualOffsetMinutes = ((game.ManualOffsetSeconds % 3600) / 60).ToString();
            EditIsHidden = game.IsHidden;
            EditNotes = game.Notes;
            HasUnsavedChanges = false;

            RuleExePath = game.ExePath ?? string.Empty;
            RuleExeName = game.ExeName;
            RuleTitleRegex = game.TitleRegex ?? string.Empty;
            IsFolderRule = game.MatchMode == RuleMatchMode.Folder;
            IsEmulatorRule = game.MatchMode == RuleMatchMode.TitleRegex || !string.IsNullOrWhiteSpace(game.TitleRegex);
            HasExePath = !string.IsNullOrWhiteSpace(game.ExePath);
            HasSelectedCustomIcon = _iconCacheService.HasCustomGameIcon(game.Id);
            IsSelectedTrackingPaused = game.IsTrackingPaused;
            if (game.Status == GameStatus.Completed && game.CompletedAtUtc.HasValue)
            {
                CompletedAtBadgeText = $"Completed {game.CompletedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
                HasCompletedAt = true;
            }
            else
            {
                CompletedAtBadgeText = string.Empty;
                HasCompletedAt = false;
            }
            ApplyPersistedFolderSize(game);
            PopulateSelectedGameTags(game.TagsCsv);
        }
        finally
        {
            _isLoadingDetail = false;
        }

        var fetchLimit = Math.Max(SessionPageSize, minSessionLimit ?? SessionPageSize);

        try
        {
            var (stats, sessions, rules, openSessions, snapshotUtc) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var detailStats = _db.GetGameDetailStats(game.Id, nowUtc);
                var recent = _db.GetSessionsForGame(game.Id, limit: fetchLimit, offset: 0);
                var gameRules = _db.GetRulesForGame(game.Id);
                var open = _db.GetOpenSessions().ToList();
                return (detailStats, recent, gameRules, open, nowUtc);
            }, token);

            if (token.IsCancellationRequested || SelectedGameItem?.Id != game.Id)
                return;

            ApplySelectedGameRules(rules);

            _activeOpenSessions = openSessions;
            long detailOpenAtSnapshot = 0;
            foreach (var open in openSessions)
            {
                if (open.GameId == game.Id)
                    detailOpenAtSnapshot += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, snapshotUtc);
            }

            _baseDetailClosedRecordedSeconds = Math.Max(0L, stats.RecordedSeconds - detailOpenAtSnapshot);
            _baseDetailManualOffsetSeconds = game.ManualOffsetSeconds;
            _baseDetailClosedLast7DaysSeconds = Math.Max(0L, stats.Last7DaysSeconds - detailOpenAtSnapshot);
            _baseDetailClosedLast30DaysSeconds = Math.Max(0L, stats.Last30DaysSeconds - detailOpenAtSnapshot);
            var totalSeconds = stats.RecordedSeconds + game.ManualOffsetSeconds;
            TotalPlaytimeText = Formatters.FormatDuration(totalSeconds);
            HasPlaytime = totalSeconds > 0;
            RecordedPlaytimeText = Formatters.FormatDuration(stats.RecordedSeconds);
            ManualOffsetText = Formatters.FormatDuration(game.ManualOffsetSeconds);
            FirstPlayedText = Formatters.FormatLocalDateTime(stats.FirstPlayedUtc);
            LastPlayedText = Formatters.FormatLastPlayed(stats.LastPlayedUtc);
            SessionCountText = stats.SessionCount.ToString();
            AverageSessionText = stats.SessionCount == 0
                ? "—"
                : Formatters.FormatSessionDuration(stats.AverageSessionSeconds);
            LongestSessionText = stats.SessionCount == 0
                ? "—"
                : Formatters.FormatSessionDuration(stats.LongestSessionSeconds);
            Last7DaysText = Formatters.FormatDuration(stats.Last7DaysSeconds);
            Last30DaysText = Formatters.FormatDuration(stats.Last30DaysSeconds);
            IsSelectedPlaying = stats.IsCurrentlyPlaying;
            IsSelectedPossibleBootstrapper = stats.IsPossibleBootstrapper;

            _loadedSessions.Clear();
            _loadedSessions.AddRange(sessions);
            _totalSessionCount = stats.SessionCount;
            RebuildRecentSessions();
            OnPropertyChanged(nameof(TotalSessionCount));
            NotifySessionPaginationChanged();
            ApplyLiveTickInMemory();
            UpdateLiveTimerState();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading game details: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_detailCts, cts))
                _detailCts = null;
            cts.Dispose();
        }
    }

    private async Task LoadMoreSessionsAsync()
    {
        if (SelectedGameItem is null || !HasMoreSessions)
            return;

        var gameId = SelectedGameItem.Id;
        var offset = _loadedSessions.Count;

        try
        {
            var nextPage = await Task.Run(() => _db.GetSessionsForGame(gameId, limit: SessionPageSize, offset: offset));
            if (SelectedGameItem?.Id != gameId)
                return;

            if (nextPage.Count > 0)
            {
                var seenIds = new HashSet<long>(_loadedSessions.Select(s => s.Id));
                foreach (var session in nextPage)
                {
                    if (seenIds.Add(session.Id))
                        _loadedSessions.Add(session);
                }

                if (_loadedSessions.Count > _totalSessionCount)
                {
                    _totalSessionCount = _loadedSessions.Count;
                    OnPropertyChanged(nameof(TotalSessionCount));
                }

                RebuildRecentSessions();
            }
            else if (_totalSessionCount > _loadedSessions.Count)
            {
                _totalSessionCount = _loadedSessions.Count;
                OnPropertyChanged(nameof(TotalSessionCount));
            }

            NotifySessionPaginationChanged();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to load more sessions: {ex.Message}";
        }
    }

    public async Task AddManualSessionAsync(DateTimeOffset startedAt, long durationSeconds, string? note = null)
    {
        if (SelectedGameItem is null)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count + 1);
        IsBusy = true;
        try
        {
            await Task.Run(() => _db.AddManualSession(gameId, startedAt, durationSeconds, note: note));
            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Manual session logged.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to log session: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DeleteSessionAsync(SessionItemViewModel sessionItem)
    {
        if (SelectedGameItem is null || sessionItem.IsOpen)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        IsBusy = true;
        try
        {
            var deleted = await Task.Run(() => _db.DeleteClosedSession(sessionItem.SessionId));
            if (!deleted)
            {
                StatusMessage = "Cannot delete an active or missing session.";
                return;
            }

            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Session deleted.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to delete session: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task EditSessionAsync(SessionItemViewModel sessionItem, long newDurationSeconds, string? note)
    {
        if (SelectedGameItem is null || sessionItem.IsOpen)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        IsBusy = true;
        try
        {
            var updated = await Task.Run(() => _db.UpdateClosedSession(sessionItem.SessionId, newDurationSeconds, note));
            if (!updated)
            {
                StatusMessage = "Cannot edit an active or missing session.";
                return;
            }

            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Session updated.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to update session: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ToggleTrackingPausedAsync()
    {
        if (SelectedGameItem is null)
            return;

        var gameId = SelectedGameItem.Id;
        var displayName = SelectedGameItem.DisplayName;
        var targetPaused = !IsSelectedTrackingPaused;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);

        IsBusy = true;
        try
        {
            var updated = await Task.Run(() => _db.SetGameTrackingPaused(gameId, targetPaused));
            if (!updated)
            {
                StatusMessage = "Failed to update tracking state.";
                return;
            }

            _daemonBridge.SignalConfigReload();
            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = targetPaused
                ? $"Tracking paused for {displayName}."
                : $"Tracking resumed for {displayName}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to update tracking state: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RebuildRecentSessions()
    {
        RecentSessions.Clear();
        long maxDuration = _loadedSessions.Count > 0 ? _loadedSessions.Max(s => s.DurationSeconds) : 0;
        foreach (var session in _loadedSessions)
            RecentSessions.Add(new SessionItemViewModel(session, maxDuration));
    }

    private void NotifySessionPaginationChanged()
    {
        OnPropertyChanged(nameof(RemainingSessionCount));
        OnPropertyChanged(nameof(HasMoreSessions));
        OnPropertyChanged(nameof(LoadMoreSessionsText));
        OnPropertyChanged(nameof(SessionLedgerCountText));
        LoadMoreSessionsCommand.RaiseCanExecuteChanged();
    }

    private void ClearDetail()
    {
        _detailCts?.Cancel();
        _isLoadingDetail = true;
        try
        {
            DetailIcon = null;
            EditDisplayName = string.Empty;
            EditDeveloper = string.Empty;
            EditStatus = GameStatus.None;
            EditTagsCsv = string.Empty;
            EditManualOffsetHours = "0";
            EditManualOffsetMinutes = "0";
            EditIsHidden = false;
            EditNotes = string.Empty;
            HasUnsavedChanges = false;

            TotalPlaytimeText = "0m";
            HasPlaytime = false;
            RecordedPlaytimeText = "0m";
            ManualOffsetText = "0m";
            FirstPlayedText = "—";
            LastPlayedText = "Never";
            SessionCountText = "0";
            AverageSessionText = "—";
            LongestSessionText = "—";
            Last7DaysText = "0m";
            Last30DaysText = "0m";
            IsSelectedPlaying = false;
            IsSelectedTrackingPaused = false;
            IsSelectedPossibleBootstrapper = false;
            CompletedAtBadgeText = string.Empty;
            HasCompletedAt = false;
            _baseDetailClosedRecordedSeconds = 0;
            _baseDetailManualOffsetSeconds = 0;
            _baseDetailClosedLast7DaysSeconds = 0;
            _baseDetailClosedLast30DaysSeconds = 0;

            RuleExePath = string.Empty;
            RuleExeName = string.Empty;
            RuleTitleRegex = string.Empty;
            IsFolderRule = false;
            IsEmulatorRule = false;
            HasExePath = false;
            HasSelectedCustomIcon = false;
            ApplySelectedGameRules([]);
            FolderSizeText = "Not calculated";
            CalculateFolderSizeButtonText = "Calculate";
            FolderSizeTooltip = null;
            SelectedGameTags.Clear();
            OnPropertyChanged(nameof(HasSelectedGameTags));
            _loadedSessions.Clear();
            RecentSessions.Clear();
            _totalSessionCount = 0;
            OnPropertyChanged(nameof(TotalSessionCount));
            NotifySessionPaginationChanged();
        }
        finally
        {
            _isLoadingDetail = false;
        }
    }

    private void MarkDirty()
    {
        if (!_isLoadingDetail && HasSelectedGame)
            HasUnsavedChanges = true;
    }

    private void DiscardChanges()
    {
        if (SelectedGameItem is null)
            return;

        var game = SelectedGameItem.Game;
        _isLoadingDetail = true;
        try
        {
            EditDisplayName = game.DisplayName;
            EditDeveloper = game.Developer ?? string.Empty;
            EditStatus = game.Status;
            EditTagsCsv = game.TagsCsv;
            EditManualOffsetHours = (game.ManualOffsetSeconds / 3600).ToString();
            EditManualOffsetMinutes = ((game.ManualOffsetSeconds % 3600) / 60).ToString();
            EditIsHidden = game.IsHidden;
            EditNotes = game.Notes;
            HasUnsavedChanges = false;
            StatusMessage = "Changes discarded.";
        }
        finally
        {
            _isLoadingDetail = false;
        }
    }

    public void ClearAllFilters()
    {
        var hadAny = HasAnyActiveFilter;
        _searchQuery = string.Empty;
        _selectedStatusFilter = StatusFilterOptions[0];
        if (AvailableTagFilters.Count > 0)
            _selectedTagFilter = AvailableTagFilters[0];

        OnPropertyChanged(nameof(SearchQuery));
        OnPropertyChanged(nameof(SelectedStatusFilter));
        OnPropertyChanged(nameof(SelectedTagFilter));
        OnPropertyChanged(nameof(HasFacetFilters));
        OnPropertyChanged(nameof(HasAnyActiveFilter));

        ApplyFilterAndSort();

        if (!hadAny && !HasFilteredGames && HasGames && !ShowHidden)
            ShowHidden = true;
    }

    private async Task StartDaemonAsync()
    {
        var started = _daemonBridge.TryStartDaemon();
        if (!started)
        {
            StatusMessage = "Tactus.Daemon.exe was not found next to Tactus.UI.exe.";
            return;
        }

        for (var attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(250);
            if (await Task.Run(() => _daemonBridge.IsDaemonRunning()))
            {
                IsDaemonRunning = true;
                StatusMessage = "Daemon started.";
                return;
            }
        }

        IsDaemonRunning = await Task.Run(() => _daemonBridge.IsDaemonRunning());
        StatusMessage = IsDaemonRunning ? "Daemon started." : "Daemon launch requested.";
    }

    private void ToggleStartup()
    {
        var target = !IsStartupEnabled;
        var ok = _daemonBridge.SetWindowsStartupEnabled(target);
        _isStartupEnabled = _daemonBridge.IsWindowsStartupEnabled();
        OnPropertyChanged(nameof(IsStartupEnabled));

        if (ok)
        {
            StatusMessage = _isStartupEnabled
                ? "Daemon enabled on Windows startup."
                : "Daemon removed from Windows startup.";
        }
        else
        {
            StatusMessage = target
                ? "Could not enable Windows startup (Tactus.Daemon.exe not found)."
                : "Could not update Windows startup setting.";
        }
    }

    private void OpenDataFolder()
    {
        if (!_daemonBridge.OpenDataDirectory())
            StatusMessage = "Failed to open Tactus data folder.";
    }

    public async Task SaveChangesAsync()
    {
        if (SelectedGameItem is null)
            return;

        var trimmedName = EditDisplayName.Trim();
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            StatusMessage = "Display name cannot be empty.";
            return;
        }

        if (!long.TryParse(EditManualOffsetHours.Trim(), out var hours) || hours < 0 || hours > 1_000_000 ||
            !long.TryParse(EditManualOffsetMinutes.Trim(), out var minutes) || minutes < 0 || minutes > 59)
        {
            StatusMessage = "Manual offset must be 0–1,000,000 hours and 0–59 minutes.";
            return;
        }

        var current = SelectedGameItem.Game;
        var originalHours = current.ManualOffsetSeconds / 3600;
        var originalMinutes = (current.ManualOffsetSeconds % 3600) / 60;

        long offsetSeconds;
        try
        {
            offsetSeconds = hours == originalHours && minutes == originalMinutes
                ? current.ManualOffsetSeconds
                : checked(hours * 3600 + minutes * 60);
        }
        catch (OverflowException)
        {
            StatusMessage = "Manual offset value is too large.";
            return;
        }

        var updated = current with
        {
            DisplayName = trimmedName,
            Developer = string.IsNullOrWhiteSpace(EditDeveloper) ? null : EditDeveloper.Trim(),
            Status = EditStatus,
            TagsCsv = EditTagsCsv.Trim(),
            ManualOffsetSeconds = offsetSeconds,
            IsHidden = EditIsHidden,
            Notes = EditNotes
        };

        try
        {
            await Task.Run(() => _db.UpdateGame(updated));
            _daemonBridge.SignalConfigReload();
            HasUnsavedChanges = false;
            StatusMessage = $"Saved changes for {updated.DisplayName}.";
            await RefreshAsync(updated.Id);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }

    public async Task OnRulesChangedAsync()
    {
        if (SelectedGameItem is null)
            return;

        var gameId = SelectedGameItem.Id;
        var displayName = SelectedGameItem.DisplayName;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        _daemonBridge.SignalConfigReload();
        await RefreshAsync(gameId, preserveSessionCount: keepLimit);
        StatusMessage = $"Updated detection rules for {displayName}.";
    }

    public async Task RelocateSelectedGameFolderAsync(string newFolderPath)
    {
        if (SelectedGameItem is null || string.IsNullOrWhiteSpace(newFolderPath))
            return;

        var current = SelectedGameItem.Game;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _db.RelocateGameFolder(current.Id, newFolderPath));

            if (result.UpdatedRuleCount == 0)
            {
                StatusMessage = "No executable-based rules to relocate.";
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.NewPrimaryPath) && File.Exists(result.NewPrimaryPath))
            {
                try
                {
                    var newIconFile = await _iconCacheService.ImportCustomIconAsync(result.NewPrimaryPath);
                    if (newIconFile is not null)
                    {
                        var latest = await Task.Run(() => _db.GetGameById(current.Id));
                        if (latest is not null)
                        {
                            var oldIconFile = latest.IconCachePath;
                            await Task.Run(() =>
                            {
                                _db.UpdateGame(latest with { IconCachePath = newIconFile });
                                if (!string.Equals(oldIconFile, newIconFile, StringComparison.OrdinalIgnoreCase))
                                    _iconCacheService.TryDeleteIcon(oldIconFile);
                            });
                        }
                    }
                }
                catch
                {
                }
            }

            _daemonBridge.SignalConfigReload();
            await RefreshAsync(current.Id, preserveSessionCount: keepLimit);

            var ruleLabel = result.UpdatedRuleCount == 1 ? "rule" : "rules";
            StatusMessage = result.MissingExecutablePaths.Count == 0
                ? $"Folder relocated ({result.UpdatedRuleCount} {ruleLabel} updated)."
                : $"Folder relocated ({result.UpdatedRuleCount} {ruleLabel} updated, {result.MissingExecutablePaths.Count} executable not found).";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Relocate failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplySelectedGameRules(IReadOnlyList<GameRule> rules)
    {
        _selectedGameRules = rules;
        OnPropertyChanged(nameof(HasAdditionalRules));
        AdditionalRulesBadgeText = rules.Count > 1 ? $"+{rules.Count - 1} more" : string.Empty;

        if (rules.Count > 1)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Tracking {rules.Count} rules:");
            foreach (var r in rules)
            {
                var detail = r.MatchMode == RuleMatchMode.Folder
                    ? $"[FOLDER] {r.ExePath}"
                    : !string.IsNullOrWhiteSpace(r.TitleRegex)
                        ? $"[TITLE] {r.ExeName}  /{r.TitleRegex}/"
                        : r.ExePath ?? r.ExeName;
                sb.Append("• ").AppendLine(detail);
            }

            AllRulesTooltip = sb.ToString().TrimEnd();
        }
        else
        {
            AllRulesTooltip = null;
        }
    }

    public async Task SetCustomIconAsync(string sourceImagePath)
    {
        if (SelectedGameItem is null || string.IsNullOrWhiteSpace(sourceImagePath))
            return;

        var game = SelectedGameItem.Game;
        IsBusy = true;
        try
        {
            var saved = await _iconCacheService.SaveCustomGameIconAsync(game.Id, sourceImagePath);
            if (!saved)
            {
                StatusMessage = "Could not decode image file for custom icon.";
                return;
            }

            await RefreshGameIconInMemoryAsync(game.Id, game.IconCachePath);
            StatusMessage = "Custom icon updated.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Custom icon update failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ResetCustomIconAsync()
    {
        if (SelectedGameItem is null || !HasSelectedCustomIcon)
            return;

        var game = SelectedGameItem.Game;
        IsBusy = true;
        try
        {
            await Task.Run(() => _iconCacheService.DeleteCustomGameIcon(game.Id));
            await RefreshGameIconInMemoryAsync(game.Id, game.IconCachePath);
            StatusMessage = "Custom icon reset.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not reset custom icon: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshGameIconInMemoryAsync(long gameId, string? iconCachePath)
    {
        var (icon, hasCustom) = await Task.Run(() => (
            _iconCacheService.LoadGameIcon(gameId, iconCachePath),
            _iconCacheService.HasCustomGameIcon(gameId)));

        var item = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (item is not null)
            item.Icon = icon;

        if (SelectedGameItem?.Id == gameId)
        {
            DetailIcon = icon;
            HasSelectedCustomIcon = hasCustom;
        }

        foreach (var top in OverviewTopGames)
        {
            if (top.GameId == gameId)
                top.Icon = icon;
        }

        foreach (var top in RecapTopGames)
        {
            if (top.GameId == gameId)
                top.Icon = icon;
        }
    }

    public async Task ChangeIconAsync(string sourcePath)
    {
        if (SelectedGameItem is null)
            return;

        var current = SelectedGameItem.Game;
        string? newIconFile = null;
        var dbUpdated = false;
        IsBusy = true;
        try
        {
            newIconFile = await _iconCacheService.ImportCustomIconAsync(sourcePath);
            if (newIconFile is null)
            {
                StatusMessage = "Could not extract or decode icon from selected file.";
                return;
            }

            var oldIconFile = current.IconCachePath;
            var updated = current with { IconCachePath = newIconFile };
            await Task.Run(() =>
            {
                _db.UpdateGame(updated);
                dbUpdated = true;
                if (!string.Equals(oldIconFile, newIconFile, StringComparison.OrdinalIgnoreCase))
                    _iconCacheService.TryDeleteIcon(oldIconFile);
            });

            _daemonBridge.SignalConfigReload();
            StatusMessage = "Icon updated.";
            await RefreshAsync(updated.Id);
        }
        catch (Exception ex)
        {
            if (!dbUpdated && newIconFile is not null)
                _iconCacheService.TryDeleteIcon(newIconFile);
            StatusMessage = $"Icon update failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ReExtractIconAsync()
    {
        if (SelectedGameItem?.Game.ExePath is not { Length: > 0 } exePath || IsFolderRule)
            return;

        await ChangeIconAsync(exePath);
    }

    public async Task MergeSelectedIntoAsync(long targetGameId)
    {
        if (SelectedGameItem is null)
            return;

        var source = SelectedGameItem.Game;
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                _db.MergeGame(source.Id, targetGameId);
                _iconCacheService.TryDeleteIcon(source.IconCachePath);
                _iconCacheService.TransferCustomGameIconOnMerge(source.Id, targetGameId);
            });

            _daemonBridge.SignalConfigReload();
            StatusMessage = $"Merged '{source.DisplayName}' into target game.";
            await RefreshAsync(targetGameId);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Merge failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DeleteSelectedGameAsync()
    {
        if (SelectedGameItem is null)
            return;

        var target = SelectedGameItem.Game;
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                _db.DeleteGame(target.Id);
                _iconCacheService.TryDeleteIcon(target.IconCachePath);
                _iconCacheService.DeleteCustomGameIcon(target.Id);
            });

            _daemonBridge.SignalConfigReload();
            StatusMessage = $"Deleted '{target.DisplayName}'.";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Delete failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void FilterByTag(object? parameter)
    {
        if (parameter is not string tag || string.IsNullOrWhiteSpace(tag))
            return;

        var trimmed = tag.Trim();
        var matchingOption = AvailableTagFilters.FirstOrDefault(
            t => !string.IsNullOrWhiteSpace(t.Value) && string.Equals(t.Value, trimmed, StringComparison.OrdinalIgnoreCase));

        if (matchingOption is not null)
        {
            SelectedTagFilter = matchingOption;
            IsFilterPanelOpen = true;
        }
        else
        {
            SearchQuery = $"tag:{trimmed}";
        }
    }

    private void PopulateSelectedGameTags(string? tagsCsv)
    {
        SelectedGameTags.Clear();
        if (!string.IsNullOrWhiteSpace(tagsCsv))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in tagsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw.Length > 0 && seen.Add(raw))
                    SelectedGameTags.Add(raw);
            }
        }

        OnPropertyChanged(nameof(HasSelectedGameTags));
    }

    private void ApplyPersistedFolderSize(Game? game)
    {
        if (game?.InstallSizeBytes is long sizeBytes)
        {
            FolderSizeText = Formatters.FormatBytes(sizeBytes);
            FolderSizeTooltip = game.InstallSizeUpdatedAtUtc.HasValue
                ? $"Last calculated: {Formatters.FormatLocalDateTime(game.InstallSizeUpdatedAtUtc)}"
                : null;
            CalculateFolderSizeButtonText = "Recalculate";
        }
        else
        {
            FolderSizeText = "Not calculated";
            FolderSizeTooltip = null;
            CalculateFolderSizeButtonText = "Calculate";
        }
    }

    public async Task ExportSessionsCsvAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var includeHidden = ShowHidden;
            await Task.Run(() =>
            {
                var service = new ExportService(_db);
                var csv = service.ExportSessionsCsv(includeHidden);
                File.WriteAllText(targetPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            });
            StatusMessage = $"Exported sessions to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportSummaryMarkdownAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            var includeHidden = ShowHidden;
            await Task.Run(() =>
            {
                var service = new ExportService(_db);
                var md = service.ExportSummaryMarkdown(includeHidden);
                File.WriteAllText(targetPath, md, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            });
            StatusMessage = $"Exported summary to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportBackupAsync(string targetPath)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _backupService.Export(targetPath));
            StatusMessage = $"Backup exported to {Path.GetFileName(targetPath)}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ImportBackupAsync(string sourcePath)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _backupService.Import(sourcePath));
            _daemonBridge.SignalConfigReload();
            StatusMessage = $"Backup imported from {Path.GetFileName(sourcePath)}.";
            await RefreshAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void OpenFolder()
    {
        var exePath = SelectedGameItem?.Game.ExePath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        try
        {
            if (Directory.Exists(exePath))
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true
                });
            }
            else if (File.Exists(exePath))
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{exePath}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                var dir = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    using var _ = Process.Start(new ProcessStartInfo
                    {
                        FileName = dir,
                        UseShellExecute = true
                    });
                }
                else
                {
                    StatusMessage = "Game folder does not exist on disk.";
                }
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open folder: {ex.Message}";
        }
    }

    private async Task CalculateFolderSizeAsync()
    {
        var exePath = SelectedGameItem?.Game.ExePath;
        var gameId = SelectedGameItem?.Id;
        if (string.IsNullOrWhiteSpace(exePath) || !gameId.HasValue)
            return;

        CancelFolderSizeCalculation();
        var cts = new CancellationTokenSource();
        _folderSizeCts = cts;
        var token = cts.Token;

        IsCalculatingFolderSize = true;
        FolderSizeText = "Calculating...";
        FolderSizeTooltip = null;
        try
        {
            var result = await _folderScanService.CalculateDirectorySizeAsync(exePath, token);
            if (!token.IsCancellationRequested)
            {
                var updatedAtUtc = DateTimeOffset.UtcNow;
                await Task.Run(() => _db.UpdateGameInstallSize(gameId.Value, result.TotalBytes, updatedAtUtc), token);

                var matchedItem = _allGames.FirstOrDefault(g => g.Id == gameId.Value);
                matchedItem?.UpdateInstallSize(result.TotalBytes, updatedAtUtc);

                if (SelectedGameItem?.Id == gameId.Value)
                {
                    FolderSizeText = string.IsNullOrWhiteSpace(result.FolderName)
                        ? Formatters.FormatBytes(result.TotalBytes)
                        : $"{Formatters.FormatBytes(result.TotalBytes)} ({result.FolderName})";
                    FolderSizeTooltip = $"{result.RootDirectory}\nLast calculated: {Formatters.FormatLocalDateTime(updatedAtUtc)}";
                    CalculateFolderSizeButtonText = "Recalculate";
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (SelectedGameItem?.Id == gameId.Value)
                ApplyPersistedFolderSize(SelectedGameItem.Game);
        }
        catch (Exception ex)
        {
            if (SelectedGameItem?.Id == gameId.Value)
            {
                FolderSizeText = $"Error: {ex.Message}";
                FolderSizeTooltip = null;
            }
        }
        finally
        {
            if (ReferenceEquals(_folderSizeCts, cts))
            {
                _folderSizeCts = null;
                IsCalculatingFolderSize = false;
            }

            cts.Dispose();
        }
    }

    private void ScheduleStatusClear()
    {
        CancelStatusClearTimer();
        var cts = new CancellationTokenSource();
        _statusClearCts = cts;
        var token = cts.Token;
        _ = ClearStatusAfterDelayAsync(cts, token);
    }

    private async Task ClearStatusAfterDelayAsync(CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            await Task.Delay(4000, token);
            if (!token.IsCancellationRequested && ReferenceEquals(_statusClearCts, cts))
                StatusMessage = string.Empty;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_statusClearCts, cts))
                _statusClearCts = null;
            cts.Dispose();
        }
    }

    private void CancelStatusClearTimer()
    {
        var cts = _statusClearCts;
        _statusClearCts = null;
        cts?.Cancel();
    }

    private void CancelFolderSizeCalculation()
    {
        var cts = _folderSizeCts;
        _folderSizeCts = null;
        cts?.Cancel();
        IsCalculatingFolderSize = false;
    }

    private void UpdateLiveTimerState()
    {
        if (_isDisposed)
            return;

        var hasOpenSession = _allGames.Any(g => g.IsCurrentlyPlaying) || _loadedSessions.Any(s => s.IsOpen);
        if (hasOpenSession)
        {
            if (!_liveTimer.IsEnabled)
            {
                _liveTickCounter = 0;
                _liveTimer.Start();
            }
        }
        else
        {
            StopLiveTimer();
        }
    }

    private void ApplyLiveTickInMemory()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var liveOpenByGameId = new Dictionary<long, long>();
        foreach (var open in _activeOpenSessions)
        {
            var liveSeconds = TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, nowUtc);
            if (liveOpenByGameId.TryGetValue(open.GameId, out var prev))
                liveOpenByGameId[open.GameId] = prev + liveSeconds;
            else
                liveOpenByGameId[open.GameId] = liveSeconds;
        }

        long visibleLiveOpenSeconds = 0;
        var hiddenGameIds = new HashSet<long>();
        foreach (var gameItem in _allGames)
        {
            var liveOpen = liveOpenByGameId.TryGetValue(gameItem.Id, out var s) ? s : 0L;
            gameItem.SetLiveOpenSeconds(liveOpen);
            if (gameItem.IsHidden)
                hiddenGameIds.Add(gameItem.Id);
            if (ShowHidden || !gameItem.IsHidden)
                visibleLiveOpenSeconds += liveOpen;
        }

        if (_activeOpenSessions.Count > 0 || visibleLiveOpenSeconds > 0)
            OnPropertyChanged(nameof(LibrarySummaryText));

        if (_hasOverviewBase)
        {
            var liveOverviewRecorded = _baseOverviewClosedRecordedSeconds + visibleLiveOpenSeconds;
            var liveOverviewTotal = liveOverviewRecorded + _baseOverviewManualOffsetSeconds;
            OverviewRecordedText = Formatters.FormatDuration(liveOverviewRecorded);
            OverviewTotalPlaytimeText = Formatters.FormatDuration(liveOverviewTotal);
            OverviewHasPlaytime = liveOverviewTotal > 0;
            OverviewLast7DaysText = Formatters.FormatDuration(_baseOverviewClosedLast7DaysSeconds + visibleLiveOpenSeconds);
            OverviewLast30DaysText = Formatters.FormatDuration(_baseOverviewClosedLast30DaysSeconds + visibleLiveOpenSeconds);

            foreach (var feedItem in OverviewRecentActivity)
            {
                if (!feedItem.IsOpen)
                    continue;

                var liveSeconds = TactusDb.GetEffectiveSessionDurationSeconds(
                    feedItem.BaseDurationSeconds,
                    feedItem.StartedAtUtc,
                    isOpen: true,
                    nowUtc);
                feedItem.UpdateLiveDuration(liveSeconds);
            }
        }

        if (_hasRecapBase)
        {
            long recapLiveOpenSeconds = 0;
            foreach (var open in _activeOpenSessions)
            {
                if (!ShowHidden && hiddenGameIds.Contains(open.GameId))
                    continue;

                var localDate = DateOnly.FromDateTime(open.StartedAtUtc.ToLocalTime().DateTime);
                if (localDate >= _recapRangeStart && localDate <= _recapRangeEnd)
                    recapLiveOpenSeconds += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, nowUtc);
            }

            var liveRecapTotal = _baseRecapClosedSeconds + recapLiveOpenSeconds;
            RecapTotalPlaytimeText = Formatters.FormatDuration(liveRecapTotal);
            RecapHasPlaytime = liveRecapTotal > 0;
            if (_baseRecapSessionCount > 0)
                RecapAvgSessionText = Formatters.FormatSessionDuration(liveRecapTotal / _baseRecapSessionCount);
        }

        if (SelectedGameItem is null || !IsSelectedPlaying)
            return;

        long maxDuration = _loadedSessions.Count > 0 ? _loadedSessions.Max(s => s.DurationSeconds) : 0;
        foreach (var item in RecentSessions)
        {
            if (!item.IsOpen)
                continue;

            var liveSeconds = TactusDb.GetEffectiveSessionDurationSeconds(
                item.DurationSeconds,
                item.StartedAtUtc,
                isOpen: true,
                nowUtc);
            item.UpdateLiveDuration(liveSeconds, maxDuration);
        }

        var detailLiveOpen = liveOpenByGameId.TryGetValue(SelectedGameItem.Id, out var d) ? d : 0L;
        var liveRecorded = _baseDetailClosedRecordedSeconds + detailLiveOpen;
        var liveTotal = liveRecorded + _baseDetailManualOffsetSeconds;
        RecordedPlaytimeText = Formatters.FormatDuration(liveRecorded);
        TotalPlaytimeText = Formatters.FormatDuration(liveTotal);
        HasPlaytime = liveTotal > 0;
        Last7DaysText = Formatters.FormatDuration(_baseDetailClosedLast7DaysSeconds + detailLiveOpen);
        Last30DaysText = Formatters.FormatDuration(_baseDetailClosedLast30DaysSeconds + detailLiveOpen);
    }

    private void OnLiveTimerTick(object? sender, EventArgs e)
    {
        if (_isDisposed)
        {
            StopLiveTimer();
            return;
        }

        ApplyLiveTickInMemory();

        _liveTickCounter++;
        if (_liveTickCounter % 10 == 0 && !_isCheckingOpenSessions && !IsBusy)
            _ = CheckOpenSessionsAsync();
    }

    private async Task CheckOpenSessionsAsync()
    {
        if (_isCheckingOpenSessions || _isDisposed)
            return;

        _isCheckingOpenSessions = true;
        try
        {
            var openSessions = await Task.Run(() => _db.GetOpenSessions());
            if (_isDisposed)
                return;

            var openGameIds = openSessions.Select(s => s.GameId).ToHashSet();
            var cachedPlayingIds = _allGames.Where(g => g.IsCurrentlyPlaying).Select(g => g.Id).ToHashSet();

            if (!openGameIds.SetEquals(cachedPlayingIds))
            {
                var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
                await RefreshAsync(SelectedGameItem?.Id, preserveSessionCount: keepLimit);
            }
            else if (openSessions.Count == 0)
            {
                StopLiveTimer();
            }
        }
        catch
        {
        }
        finally
        {
            _isCheckingOpenSessions = false;
        }
    }

    public void StopLiveTimer()
    {
        if (_liveTimer.IsEnabled)
            _liveTimer.Stop();
        _liveTickCounter = 0;
    }

    public void Dispose()
    {
        _isDisposed = true;
        StopLiveTimer();
        _liveTimer.Tick -= OnLiveTimerTick;
        if (_daemonStatusSyncTimer.IsEnabled)
            _daemonStatusSyncTimer.Stop();
        _daemonStatusSyncTimer.Tick -= OnDaemonStatusSyncTimerTick;
        CancelStatusClearTimer();
        CancelFolderSizeCalculation();
        var detailCts = _detailCts;
        _detailCts = null;
        detailCts?.Cancel();

        var overviewCts = _overviewCts;
        _overviewCts = null;
        overviewCts?.Cancel();

        var recapCts = _recapCts;
        _recapCts = null;
        recapCts?.Cancel();
    }
}

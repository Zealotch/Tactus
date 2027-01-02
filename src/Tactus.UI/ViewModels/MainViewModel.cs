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
    PeriodRecap,
    AnnualRecap,
    Calendar,
    HallOfFame
}

public enum HallOfFameSubView
{
    Leaderboard,
    RatingTiers
}

public enum RecapPeriodMode
{
    Month,
    Season,
    Year,
    Custom
}

public sealed record StatusFilterOption(GameStatus? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record TagFilterOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record RatingOption(double? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record SessionYearFilterOption(int? Year, string Label)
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

    public void UpdateTagsCsv(string tagsCsv)
    {
        Summary = Summary with
        {
            Game = Summary.Game with
            {
                TagsCsv = tagsCsv
            }
        };
        OnPropertyChanged(nameof(TagsCsv));
    }

    public void UpdateGame(Game updatedGame)
    {
        Summary = Summary with { Game = updatedGame };
        OnPropertyChanged(nameof(Game));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ExeName));
        OnPropertyChanged(nameof(Developer));
        OnPropertyChanged(nameof(SubLabel));
        OnPropertyChanged(nameof(TagsCsv));
        OnPropertyChanged(nameof(IsHidden));
        OnPropertyChanged(nameof(IsTrackingPaused));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsStatusNone));
        OnPropertyChanged(nameof(IsStatusPlaying));
        OnPropertyChanged(nameof(IsStatusCompleted));
        OnPropertyChanged(nameof(IsStatusOnHold));
        OnPropertyChanged(nameof(IsStatusEndless));
        OnPropertyChanged(nameof(PrestigeStatusIcon));
        OnPropertyChanged(nameof(HasPrestigeStatusIcon));
        OnPropertyChanged(nameof(IsPrestigePlaying));
        OnPropertyChanged(nameof(IsPrestigeCompleted));
        OnPropertyChanged(nameof(IsPrestigeEndless));
        OnPropertyChanged(nameof(IsPrestigeOnHold));
        OnPropertyChanged(nameof(PrestigeStatusToolTip));
        OnPropertyChanged(nameof(ToggleTrackingMenuHeader));
        OnPropertyChanged(nameof(ToggleHiddenMenuHeader));
        OnPropertyChanged(nameof(HasExePath));
        OnPropertyChanged(nameof(TotalSeconds));
        OnPropertyChanged(nameof(TotalPlaytimeText));
    }

    public GameStatus Status => Game.Status;
    public bool IsStatusNone => Game.Status == GameStatus.None;
    public bool IsStatusPlaying => Game.Status == GameStatus.Playing;
    public bool IsStatusCompleted => Game.Status == GameStatus.Completed;
    public bool IsStatusOnHold => Game.Status == GameStatus.OnHold;
    public bool IsStatusEndless => Game.Status == GameStatus.Endless;
    public PrestigeStatusIconKind PrestigeStatusIcon => DossierDisplayHelpers.ResolvePrestigeStatusIcon(Game.Status);
    public bool HasPrestigeStatusIcon => PrestigeStatusIcon != PrestigeStatusIconKind.None;
    public bool IsPrestigePlaying => PrestigeStatusIcon == PrestigeStatusIconKind.PlayingTriangle;
    public bool IsPrestigeCompleted => PrestigeStatusIcon == PrestigeStatusIconKind.CompletedStar;
    public bool IsPrestigeEndless => PrestigeStatusIcon == PrestigeStatusIconKind.EndlessInfinity;
    public bool IsPrestigeOnHold => PrestigeStatusIcon == PrestigeStatusIconKind.OnHoldPause;
    public string? PrestigeStatusToolTip => DossierDisplayHelpers.GetPrestigeStatusToolTip(Game.Status);
    public string ToggleTrackingMenuHeader => IsTrackingPaused ? "Resume Tracking" : "Pause Tracking";
    public string ToggleHiddenMenuHeader => IsHidden ? "Unhide" : "Hide from main list";
    public bool HasExePath => !string.IsNullOrWhiteSpace(Game.ExePath);

    public void SetLiveOpenSeconds(long liveOpenSeconds)
    {
        var clamped = Math.Max(0L, liveOpenSeconds);
        if (_liveOpenSeconds == clamped)
            return;

        _liveOpenSeconds = clamped;
        OnPropertyChanged(nameof(TotalSeconds));
        OnPropertyChanged(nameof(TotalPlaytimeText));
        OnPropertyChanged(nameof(LiveBadgeText));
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
    public string LiveBadgeText => $"LIVE {Formatters.FormatLiveSessionDuration(_liveOpenSeconds)}";
    public long TotalSeconds => _baseClosedRecordedSeconds + _liveOpenSeconds + Game.ManualOffsetSeconds;
    public DateTimeOffset? LastPlayedUtc => Summary.LastPlayedUtc;
    public string TotalPlaytimeText => Formatters.FormatDuration(TotalSeconds);
    public string LastPlayedText => Formatters.FormatLastPlayed(Summary.LastPlayedUtc);

    public BitmapSource? Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, value);
    }

    public override string ToString() => DisplayName;
}

public sealed class SessionItemViewModel : ObservableObject
{
    private string _durationText;
    private double _relativeDurationRatio;
    private string? _note;
    private bool _isEditingNote;
    private string _editingNoteText = string.Empty;
    private int _screenshotCount;

    public SessionItemViewModel(Session session, long maxDurationSeconds, int screenshotCount = 0)
    {
        SessionId = session.Id;
        StartedAtUtc = session.StartedAtUtc;
        EndedAtUtc = session.EndedAtUtc;
        DurationSeconds = session.DurationSeconds;
        _screenshotCount = Math.Max(0, screenshotCount);
        StartedText = Formatters.FormatLocalDateTime(session.StartedAtUtc);
        var (dateText, rangeText) = SessionLedgerFilter.FormatSessionStartedRange(
            session.StartedAtUtc,
            session.EndedAtUtc,
            session.IsOpen);
        StartedDateText = dateText;
        StartedTimeRangeText = rangeText;
        _note = session.Note;
        IsOpen = session.IsOpen;
        CanDelete = !session.IsOpen;
        CanEdit = !session.IsOpen;
        DeleteToolTip = session.IsOpen ? "Cannot delete active session" : "Delete session";
        EditToolTip = session.IsOpen ? "Cannot edit active session" : "Edit duration / note";
        StatusText = session.IsOpen
            ? "Open"
            : session.EndReason switch
            {
                SessionEndReason.SystemSuspend => "Sleep",
                SessionEndReason.AppShutdown => "AppShutdown",
                SessionEndReason.CrashRecovery => "CrashRecovery",
                SessionEndReason.Manual => "Manual",
                SessionEndReason.Normal => "Normal",
                _ => "Closed"
            };
        StatusKind = session.IsOpen
            ? "Open"
            : session.EndReason switch
            {
                SessionEndReason.Manual => "Manual",
                SessionEndReason.SystemSuspend => "Sleep",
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
    public DateTimeOffset EndedAtUtc { get; }
    public long DurationSeconds { get; }
    public string StartedText { get; }
    public string StartedDateText { get; }
    public string StartedTimeRangeText { get; }
    public string? Note => _note;
    public bool HasNote => !string.IsNullOrWhiteSpace(_note);
    public string NoteMenuHeader => HasNote ? "Edit Note" : "Add Note";
    public int ScreenshotCount => _screenshotCount;
    public bool HasScreenshots => _screenshotCount > 0;
    public string ScreenshotBadgeToolTip => _screenshotCount == 1
        ? "View 1 session screenshot"
        : $"View {_screenshotCount} session screenshots";
    public string ViewScreenshotsMenuHeader => $"View Screenshots ({_screenshotCount})";

    public void SetScreenshotCount(int count)
    {
        var clamped = Math.Max(0, count);
        if (_screenshotCount == clamped)
            return;

        _screenshotCount = clamped;
        OnPropertyChanged(nameof(ScreenshotCount));
        OnPropertyChanged(nameof(HasScreenshots));
        OnPropertyChanged(nameof(ScreenshotBadgeToolTip));
        OnPropertyChanged(nameof(ViewScreenshotsMenuHeader));
    }
    public bool ShowNoteDisplay => HasNote && !_isEditingNote;
    public bool ShowAddNoteTrigger => CanEdit && !HasNote && !_isEditingNote;

    public bool IsEditingNote
    {
        get => _isEditingNote;
        private set
        {
            if (SetProperty(ref _isEditingNote, value))
            {
                OnPropertyChanged(nameof(ShowNoteDisplay));
                OnPropertyChanged(nameof(ShowAddNoteTrigger));
            }
        }
    }

    public string EditingNoteText
    {
        get => _editingNoteText;
        set => SetProperty(ref _editingNoteText, value);
    }

    public void BeginEditNote()
    {
        if (!CanEdit)
            return;

        EditingNoteText = _note ?? string.Empty;
        IsEditingNote = true;
    }

    public void CancelEditNote()
    {
        IsEditingNote = false;
        EditingNoteText = _note ?? string.Empty;
    }

    public void ApplyNote(string? normalizedNote)
    {
        _note = normalizedNote;
        _editingNoteText = normalizedNote ?? string.Empty;
        IsEditingNote = false;
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(NoteMenuHeader));
        OnPropertyChanged(nameof(ShowNoteDisplay));
        OnPropertyChanged(nameof(ShowAddNoteTrigger));
        OnPropertyChanged(nameof(EditingNoteText));
    }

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
    public bool CanMergeWithPrevious { get; private set; }
    public SessionItemViewModel? MergeTargetPrevious { get; private set; }
    public string StatusText { get; }
    public string StatusKind { get; }
    public double RelativeDurationRatio
    {
        get => _relativeDurationRatio;
        private set => SetProperty(ref _relativeDurationRatio, value);
    }

    public void SetMergeTarget(SessionItemViewModel? previousSession)
    {
        var canMerge = !IsOpen && previousSession is not null && !previousSession.IsOpen;
        MergeTargetPrevious = canMerge ? previousSession : null;
        CanMergeWithPrevious = canMerge;
        OnPropertyChanged(nameof(CanMergeWithPrevious));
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

public sealed partial class MainViewModel : ObservableObject, IDisposable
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
    private long? _loadedSessionsGameId;
    private bool _isAllSessionsLoadedForCurrentGame;
    private bool _suppressSessionFilterReload;
    private SessionYearFilterOption _selectedSessionYearFilter = new(null, "All Years");
    private bool _sessionFilterHasNotesOnly;
    private bool _hasSessionYearFilter;
    private int _notedSessionCount;
    private int _totalSessionCount;
    private GameListItemViewModel? _selectedGameItem;
    private bool _isOverviewSelected;
    private OverviewSubTab _selectedOverviewTab = OverviewSubTab.Activity;
    private TimeframePeriod _selectedOverviewPeriod = TimeframePeriod.Last30Days;
    private RecapPeriodMode _recapMode = RecapPeriodMode.Month;
    private int _recapYear = DateTime.Now.Year;
    private int _recapMonth = DateTime.Now.Month;
    private MeteorologicalSeason _recapSeason = SeasonRangeHelper.GetCurrentSeason(DateOnly.FromDateTime(DateTime.Now)).Season;
    private int _recapSeasonYear = SeasonRangeHelper.GetCurrentSeason(DateOnly.FromDateTime(DateTime.Now)).Year;
    private DateTime _recapCustomStartDate = DateTime.Today.AddDays(-29);
    private DateTime _recapCustomEndDate = DateTime.Today;
    private CancellationTokenSource? _detailCts;
    private CancellationTokenSource? _overviewCts;
    private CancellationTokenSource? _recapCts;
    private CancellationTokenSource? _annualCts;
    private CancellationTokenSource? _calendarCts;
    private CancellationTokenSource? _hallOfFameCts;
    private CancellationTokenSource? _folderSizeCts;
    private CancellationTokenSource? _statusClearCts;
    private CancellationTokenSource? _toastCts;
    private CancellationTokenSource? _notesDebounceCts;
    private long? _pendingTextSaveGameId;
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
    private bool _hasAnnualBase;
    private int _annualYear = DateTime.Now.Year;
    private long _baseAnnualClosedSeconds;
    private bool _suppressAnnualYearReload;
    private int _selectedAnnualYear = DateTime.Now.Year;
    private AnnualRecapReport? _currentAnnualReport;
    private bool _isLoadingDetail;
    private bool _suppressDetailAutoLoad;
    private bool _preserveSelectionDuringListRefresh;
    private bool _hasCompletedInitialLoad;

    private string _searchQuery = string.Empty;
    private GameSortOption _selectedSort = GameSortOption.LastPlayed;
    private bool _showHidden;
    private bool _isFilterPanelOpen;
    private StatusFilterOption _selectedStatusFilter;
    private TagFilterOption _selectedTagFilter;
    private bool _hasAvailableTags;
    private bool _isDaemonRunning;
    private bool _isGlobalTrackingPaused;
    private bool _isTrackingOverlayEnabled = true;
    private bool _isSessionEndOverlayEnabled = true;
    private OverlayCorner _overlayCorner = OverlayCorner.TopRight;
    private int _overlayDurationSeconds = OverlayCornerHelper.DefaultDurationSeconds;
    private bool _isDriveLetterFallbackEnabled;
    private bool _isStartupEnabled;
    private bool _autoStartAttempted;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private string _toastMessage = string.Empty;
    private bool _isToastVisible;

    private BitmapSource? _detailIcon;
    private string _editDisplayName = string.Empty;
    private string _editDeveloper = string.Empty;
    private GameStatus _editStatus = GameStatus.None;
    private RatingOption _editPersonalRating = new(null, "—");
    private string _editTagsCsv = string.Empty;
    private string _newTagInput = string.Empty;
    private string _editManualOffsetHours = "0";
    private string _editManualOffsetMinutes = "0";
    private bool _editIsHidden;
    private string _editNotes = string.Empty;
    private bool _hasUnsavedChanges;

    private string _totalPlaytimeText = "0m";
    private bool _hasPlaytime;
    private string _recordedPlaytimeText = "0m";
    private string _manualOffsetText = "0m";
    private bool _hasManualOffset;
    private string _firstPlayedText = "—";
    private bool _isFirstPlayedOverridden;
    private DateTimeOffset? _selectedFirstPlayedOverrideUtc;
    private DateTimeOffset? _selectedEarliestSessionUtc;
    private string _firstPlayedToolTip = "Click to set a custom First Played date";
    private string _lastPlayedText = "Never";
    private string _sessionCountText = "0";
    private string _averageSessionText = "—";
    private string _longestSessionText = "—";
    private string _last7DaysText = "0m";
    private string _last30DaysText = "0m";
    private bool _isSelectedPlaying;
    private string _selectedLiveSessionDurationText = "LIVE 0s";
    private bool _isSelectedTrackingPaused;
    private bool _isRescanningWatchedFolders;
    private bool _isScanningScreenshots;
    private string _screenshotStatusText = "Read-only — files are never modified";
    private CancellationTokenSource? _screenshotScanCts;
    private Dictionary<long, int> _sessionScreenshotCounts = [];
    private CancellationTokenSource? _dayChronicleCts;
    private readonly Dictionary<string, BitmapImage?> _dayChronicleThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private string _onThisDayHeaderDateText = string.Empty;
    private CancellationTokenSource? _onThisDayCts;
    private TierListOptionViewModel? _selectedTierList;
    private bool _suppressTierListReload;
    private string _tierPoolSearchText = string.Empty;
    private TierPoolFilterMode _tierPoolFilterMode = TierPoolFilterMode.All;
    private bool _tierPoolIncludeHidden;
    private CancellationTokenSource? _tierListCts;
    private AutoBackupConfig _autoBackupConfig = new();
    private AutoBackupScheduleOption _selectedAutoBackupSchedule;
    private string _autoBackupCustomDaysText = "7";
    private string _autoBackupRetentionText = "5";
    private bool _isRunningAutoBackup;
    private bool _suppressAutoBackupSave;
    private List<GameListItemViewModel> _selectedGames = [];
    private bool _isBulkTagInputVisible;
    private string _bulkTagInput = string.Empty;
    private bool _isSelectedPossibleBootstrapper;
    private string _completedAtBadgeText = string.Empty;
    private bool _hasCompletedAt;
    private DateTimeOffset? _selectedCompletedAtUtc;
    private DateTimeOffset? _selectedLatestSessionUtc;
    private bool _isTagSuggestionsOpen;
    private bool _isTagInputFocused;
    private string _weeklyActivityPeakText = "No activity in 12w";
    private bool _hasWeeklyActivity;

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
    private RuleHealthReport _selectedRuleHealth = RuleHealthReport.EmptyHealthy;
    private string _brokenRuleWarningText = string.Empty;
    private string? _brokenRuleTooltip;
    private string? _launchExecutablePath;

    private string _folderSizeText = "Not calculated";
    private string _calculateFolderSizeButtonText = "Calculate";
    private string? _folderSizeTooltip;
    private bool _isCalculatingFolderSize;

    private string _overviewTotalPlaytimeText = "0m";
    private bool _overviewHasPlaytime;
    private string _overviewRecordedText = "0m";
    private string _overviewManualOffsetText = "0m";
    private bool _overviewHasManualOffset;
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
    private string _recapPeakTimeOfDayText = "—";
    private TimeOfDayBucketViewModel? _selectedRecapTimeOfDayBucket;

    private string _annualTotalPlaytimeText = "0m";
    private bool _annualHasPlaytime;
    private bool _annualHasData;
    private bool _annualHasSessions;
    private string _annualSessionsText = "0";
    private string _annualActiveDaysText = "0";
    private string _annualPlayedGamesText = "0";
    private string _annualLongestStreakText = "—";
    private string _annualPeakMonthText = "—";
    private string _annualPeakMonthSubText = string.Empty;
    private string _annualPeakMonthCalloutText = "—";
    private string _annualFavoriteDayText = "—";
    private string _annualFavoriteDaySubText = string.Empty;
    private bool _hasInitializedAnnualYear;
    private bool _annualHasLongestSession;
    private long _annualLongestSessionGameId;
    private string _annualLongestSessionDurationText = "—";
    private string _annualLongestSessionGameText = string.Empty;
    private string _annualLongestSessionDateText = string.Empty;
    private BitmapSource? _annualLongestSessionIcon;
    private string _annualPeakTimeOfDayText = "—";
    private TimeOfDayBucketViewModel? _selectedAnnualTimeOfDayBucket;
    private bool _annualHasYoY;
    private string _annualYoYBadgeText = string.Empty;
    private bool _annualYoYIsPositive;
    private bool _annualYoYIsNegative;
    private string _annualYoYToolTip = string.Empty;
    private PosterAspectOption _selectedPosterAspectOption;

    private int _calendarYear = DateTime.Now.Year;
    private int _calendarMonth = DateTime.Now.Month;
    private DateOnly _selectedCalendarDate = DateOnly.FromDateTime(DateTime.Now);
    private string _calendarSummaryText = "0m • 0 sessions • 0 active days";
    private CalendarDayCellViewModel? _selectedCalendarDay;
    private string _selectedCalendarDayHeaderText = DateOnly.FromDateTime(DateTime.Now).ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture);
    private string _selectedCalendarDaySummaryText = "No activity";

    private bool _hallOfFameIncludeHidden;
    private bool _suppressHallOfFameSave;
    private HallOfFameSubView _selectedHallOfFameSubView = HallOfFameSubView.Leaderboard;
    private string _hallOfFameSummaryText = "0 games • 0m lifetime";
    private string _hofGameCountText = "0 games";
    private string _hofTotalPlaytimeText = "0m";
    private string _hofLongestSessionDurationText = "—";
    private string _hofLongestSessionGameText = "No sessions yet";
    private string _hofLongestSessionDateText = string.Empty;
    private long _hofLongestSessionGameId;
    private BitmapSource? _hofLongestSessionIcon;
    private bool _hasHofLongestSession;
    private string _hofMostActiveDayDurationText = "—";
    private string _hofMostActiveDayDateText = "No activity yet";
    private string _hofMostActiveDaySubText = string.Empty;
    private BitmapSource? _hofMostActiveDayIcon;
    private bool _hasHofMostActiveDay;
    private string _hofLongestStreakDaysText = "—";
    private string _hofLongestStreakRangeText = "No streak yet";
    private string _hofLongestStreakSubText = string.Empty;
    private bool _hasHofLongestStreak;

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
        RatingOptions =
        [
            new RatingOption(null, "—"),
            new RatingOption(10.0, "10"),
            new RatingOption(9.5, "9.5"),
            new RatingOption(9.0, "9"),
            new RatingOption(8.5, "8.5"),
            new RatingOption(8.0, "8"),
            new RatingOption(7.5, "7.5"),
            new RatingOption(7.0, "7"),
            new RatingOption(6.5, "6.5"),
            new RatingOption(6.0, "6"),
            new RatingOption(5.5, "5.5"),
            new RatingOption(5.0, "5"),
            new RatingOption(4.5, "4.5"),
            new RatingOption(4.0, "4"),
            new RatingOption(3.5, "3.5"),
            new RatingOption(3.0, "3"),
            new RatingOption(2.5, "2.5"),
            new RatingOption(2.0, "2"),
            new RatingOption(1.5, "1.5"),
            new RatingOption(1.0, "1"),
            new RatingOption(0.5, "0.5")
        ];
        _editPersonalRating = RatingOptions[0];
        PosterAspectOptions =
        [
            new PosterAspectOption(PosterAspectPreset.Portrait4x5, "4:5 Portrait", string.Empty),
            new PosterAspectOption(PosterAspectPreset.Story9x16, "9:16 Story", "-Story"),
            new PosterAspectOption(PosterAspectPreset.Landscape16x9, "16:9 Landscape", "-Wide")
        ];
        _selectedPosterAspectOption = PosterAspectOptions[0];
        AutoBackupScheduleOptions =
        [
            new AutoBackupScheduleOption(AutoBackupSchedule.Off, "Off"),
            new AutoBackupScheduleOption(AutoBackupSchedule.Weekly, "Weekly (7 days)"),
            new AutoBackupScheduleOption(AutoBackupSchedule.Monthly, "Monthly (30 days)"),
            new AutoBackupScheduleOption(AutoBackupSchedule.Custom, "Custom")
        ];
        _selectedAutoBackupSchedule = AutoBackupScheduleOptions[1];
        SessionYearFilterOptions.Add(_selectedSessionYearFilter);
        _selectedStatusFilter = StatusFilterOptions[0];
        _selectedTagFilter = new TagFilterOption(null, "No tags yet");
        AvailableTagFilters.Add(_selectedTagFilter);

        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync());
        StartDaemonCommand = new AsyncRelayCommand(StartDaemonAsync, () => !IsDaemonRunning);
        ToggleGlobalPauseCommand = new AsyncRelayCommand(ToggleGlobalPauseAsync, () => !IsBusy);
        ToggleTrackingOverlayCommand = new AsyncRelayCommand(ToggleTrackingOverlayAsync, () => !IsBusy);
        ToggleSessionEndOverlayCommand = new AsyncRelayCommand(ToggleSessionEndOverlayAsync, () => !IsBusy);
        SetOverlayCornerCommand = new RelayCommand(SetOverlayCornerParameter, _ => !IsBusy);
        SetOverlayDurationCommand = new RelayCommand(SetOverlayDurationParameter, _ => !IsBusy);
        TestOverlayCommand = new RelayCommand(() => PreviewOverlay(previewEnd: false));
        PreviewStartOverlayCommand = new RelayCommand(() => PreviewOverlay(previewEnd: false));
        PreviewEndOverlayCommand = new RelayCommand(() => PreviewOverlay(previewEnd: true));
        ToggleDriveLetterFallbackCommand = new AsyncRelayCommand(ToggleDriveLetterFallbackAsync, () => !IsBusy);
        ToggleStartupCommand = new RelayCommand(ToggleStartup);
        OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
        SaveChangesCommand = new AsyncRelayCommand(SaveChangesAsync, () => HasSelectedGame && HasUnsavedChanges);
        DiscardChangesCommand = new RelayCommand(DiscardChanges, () => HasSelectedGame && HasUnsavedChanges);
        ToggleFilterPanelCommand = new RelayCommand(() => IsFilterPanelOpen = !IsFilterPanelOpen);
        ClearFilterCommand = new RelayCommand(ClearAllFilters);
        OpenFolderCommand = new RelayCommand(OpenFolder, () => CanOpenInstallFolder);
        CalculateFolderSizeCommand = new AsyncRelayCommand(CalculateFolderSizeAsync, () => CanCalculateInstallSize);
        ReExtractIconCommand = new AsyncRelayCommand(ReExtractIconAsync, () => HasSelectedGame && HasExePath && !IsFolderRule);
        ResetCustomIconCommand = new AsyncRelayCommand(ResetCustomIconAsync, () => HasSelectedGame && HasSelectedCustomIcon);
        ToggleTrackingPausedCommand = new AsyncRelayCommand(ToggleTrackingPausedAsync, () => CanToggleTrackingPaused);
        ToggleTagSuggestionsCommand = new RelayCommand(() => IsTagSuggestionsOpen = !IsTagSuggestionsOpen, () => HasSuggestedTags);
        LoadMoreSessionsCommand = new AsyncRelayCommand(LoadMoreSessionsAsync, () => HasSelectedGame && HasMoreSessions);
        SelectOverviewCommand = new RelayCommand(SelectOverview);
        SelectOverviewTabCommand = new RelayCommand(SetOverviewTab);
        SelectHallOfFameSubViewCommand = new RelayCommand(SetHallOfFameSubView);
        SelectOverviewPeriodCommand = new RelayCommand(SetOverviewPeriod);
        SelectRecapModeCommand = new RelayCommand(SetRecapMode);
        SelectRecapSeasonCommand = new RelayCommand(SetRecapSeason);
        StepRecapSeasonYearPreviousCommand = new RelayCommand(StepRecapSeasonYearPrevious);
        StepRecapSeasonYearNextCommand = new RelayCommand(StepRecapSeasonYearNext, () => CanStepRecapSeasonYearNext);
        StepRecapPreviousCommand = new RelayCommand(StepRecapPrevious);
        StepRecapNextCommand = new RelayCommand(StepRecapNext, () => CanStepRecapNext);
        SelectRecapTimeOfDayBucketCommand = new RelayCommand(ToggleRecapTimeOfDayBucketParameter);
        ClearRecapTimeOfDayBucketCommand = new RelayCommand(() => SelectedRecapTimeOfDayBucket = null);
        SelectAnnualTimeOfDayBucketCommand = new RelayCommand(ToggleAnnualTimeOfDayBucketParameter);
        ClearAnnualTimeOfDayBucketCommand = new RelayCommand(() => SelectedAnnualTimeOfDayBucket = null);
        StepCalendarPreviousCommand = new RelayCommand(StepCalendarPrevious);
        StepCalendarNextCommand = new RelayCommand(StepCalendarNext);
        JumpCalendarTodayCommand = new RelayCommand(JumpCalendarToday);
        SelectCalendarDayCommand = new RelayCommand(SelectCalendarDayParameter);
        JumpToGameCommand = new RelayCommand(JumpToGameParameter);
        FilterByTagCommand = new RelayCommand(FilterByTag);
        AddTagCommand = new RelayCommand(() => CommitNewTagInput());
        RemoveTagCommand = new RelayCommand(RemoveTagParameter);
        AddSuggestedTagCommand = new RelayCommand(AddSuggestedTagParameter);
        ToggleSessionHasNotesFilterCommand = new RelayCommand(() => SessionFilterHasNotesOnly = !SessionFilterHasNotesOnly);
        ResetSessionFilterCommand = new RelayCommand(ResetSessionFilters);
        RemoveWatchedFolderCommand = new AsyncRelayCommand(RemoveWatchedFolderParameterAsync, _ => !IsBusy && !IsRescanningWatchedFolders);
        RemoveScreenshotFolderCommand = new AsyncRelayCommand(RemoveScreenshotFolderParameterAsync);
        JumpToCalendarDateCommand = new RelayCommand(JumpToCalendarDateParameter);
        SetTierPoolFilterCommand = new RelayCommand(SetTierPoolFilter);
        BulkSetStatusCommand = new AsyncRelayCommand(BulkSetStatusParameterAsync, _ => HasBulkSelection && !IsBusy);
        BulkToggleHiddenCommand = new AsyncRelayCommand(BulkToggleHiddenAsync, () => HasBulkSelection && !IsBusy);
        ToggleBulkTagInputCommand = new RelayCommand(() =>
        {
            IsBulkTagInputVisible = !IsBulkTagInputVisible;
            if (!IsBulkTagInputVisible)
                BulkTagInput = string.Empty;
        }, () => HasBulkSelection);
        ApplyBulkTagCommand = new AsyncRelayCommand(ApplyBulkTagAsync, () => HasBulkSelection && !IsBusy && !string.IsNullOrWhiteSpace(BulkTagInput));
        ClearBulkSelectionCommand = new RelayCommand(() => BulkSelectionClearRequested?.Invoke(this, EventArgs.Empty), () => HasBulkSelection);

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
    public ObservableCollection<SessionYearFilterOption> SessionYearFilterOptions { get; } = [];
    public ObservableCollection<SessionItemViewModel> RecentSessions { get; } = [];
    public ObservableCollection<WeeklyActivityBarViewModel> SelectedGameWeeklyActivity { get; } = [];
    public ObservableCollection<string> SelectedGameTags { get; } = [];
    public ObservableCollection<string> SuggestedTags { get; } = [];
    public ObservableCollection<HeatmapWeekColumnViewModel> HeatmapWeeks { get; } = [];
    public ObservableCollection<TopGameItemViewModel> OverviewTopGames { get; } = [];
    public ObservableCollection<RecentActivityItemViewModel> OverviewRecentActivity { get; } = [];
    public ObservableCollection<WeekdayBarItemViewModel> RecapWeekdays { get; } = [];
    public ObservableCollection<HourlyBarItemViewModel> RecapHours { get; } = [];
    public ObservableCollection<TimeOfDayBucketViewModel> RecapTimeOfDayBuckets { get; } = [];
    public ObservableCollection<TopGameItemViewModel> RecapTopGames { get; } = [];
    public ObservableCollection<AnnualCompletedGameItemViewModel> RecapCompletedGames { get; } = [];
    public ObservableCollection<int> AnnualRecapYears { get; } = [DateTime.Now.Year];
    public ObservableCollection<AnnualMonthBarViewModel> AnnualMonths { get; } = [];
    public ObservableCollection<TimeOfDayBucketViewModel> AnnualTimeOfDayBuckets { get; } = [];
    public ObservableCollection<PlaystyleArchetypeViewModel> AnnualArchetypes { get; } = [];
    public ObservableCollection<AnnualTopGameItemViewModel> AnnualTopGames { get; } = [];
    public ObservableCollection<AnnualCompletedGameItemViewModel> AnnualCompletedGames { get; } = [];
    public ObservableCollection<CalendarDayCellViewModel> CalendarDays { get; } = [];
    public ObservableCollection<CalendarDayGameCardViewModel> SelectedCalendarDaySessions { get; } = [];
    public ObservableCollection<HallOfFameLeaderboardItemViewModel> HallOfFameLeaderboard { get; } = [];
    public ObservableCollection<HallOfFameClassicItemViewModel> HallOfFameClassics { get; } = [];
    public ObservableCollection<RatingTierShelfViewModel> HallOfFameRatingShelves { get; } = [];
    public ObservableCollection<WatchedFolderItem> WatchedFolders { get; } = [];
    public ObservableCollection<WatchedFolderItem> ScreenshotFolders { get; } = [];
    public ObservableCollection<OnThisDayYearGroupViewModel> OnThisDayYears { get; } = [];
    public ObservableCollection<TierListOptionViewModel> TierLists { get; } = [];
    public ObservableCollection<TierRowViewModel> TierRows { get; } = [];
    public ObservableCollection<TierGameTileViewModel> UnrankedTierGames { get; } = [];

    public event EventHandler? BulkSelectionClearRequested;
    public event EventHandler? SettingsAutoSaved;
    public event EventHandler? DossierAutoSaved;
    public event EventHandler? TierListAutoSaved;

    public IReadOnlyList<GameStatus> StatusOptions { get; } = Enum.GetValues<GameStatus>();
    public IReadOnlyList<RatingOption> RatingOptions { get; }
    public IReadOnlyList<PosterAspectOption> PosterAspectOptions { get; }
    public IReadOnlyList<AutoBackupScheduleOption> AutoBackupScheduleOptions { get; }
    public IReadOnlyList<GameSortOption> SortOptions { get; } = Enum.GetValues<GameSortOption>();
    public IReadOnlyList<StatusFilterOption> StatusFilterOptions { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand StartDaemonCommand { get; }
    public AsyncRelayCommand ToggleGlobalPauseCommand { get; }
    public AsyncRelayCommand ToggleTrackingOverlayCommand { get; }
    public AsyncRelayCommand ToggleSessionEndOverlayCommand { get; }
    public RelayCommand SetOverlayCornerCommand { get; }
    public RelayCommand SetOverlayDurationCommand { get; }
    public RelayCommand TestOverlayCommand { get; }
    public RelayCommand PreviewStartOverlayCommand { get; }
    public RelayCommand PreviewEndOverlayCommand { get; }
    public AsyncRelayCommand ToggleDriveLetterFallbackCommand { get; }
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
    public RelayCommand ToggleTagSuggestionsCommand { get; }
    public AsyncRelayCommand LoadMoreSessionsCommand { get; }
    public RelayCommand SelectOverviewCommand { get; }
    public RelayCommand SelectOverviewTabCommand { get; }
    public RelayCommand SelectHallOfFameSubViewCommand { get; }
    public RelayCommand SelectOverviewPeriodCommand { get; }
    public RelayCommand SelectRecapModeCommand { get; }
    public RelayCommand SelectRecapSeasonCommand { get; }
    public RelayCommand StepRecapSeasonYearPreviousCommand { get; }
    public RelayCommand StepRecapSeasonYearNextCommand { get; }
    public RelayCommand StepRecapPreviousCommand { get; }
    public RelayCommand StepRecapNextCommand { get; }
    public RelayCommand SelectRecapTimeOfDayBucketCommand { get; }
    public RelayCommand ClearRecapTimeOfDayBucketCommand { get; }
    public RelayCommand SelectAnnualTimeOfDayBucketCommand { get; }
    public RelayCommand ClearAnnualTimeOfDayBucketCommand { get; }
    public RelayCommand StepCalendarPreviousCommand { get; }
    public RelayCommand StepCalendarNextCommand { get; }
    public RelayCommand JumpCalendarTodayCommand { get; }
    public RelayCommand SelectCalendarDayCommand { get; }
    public RelayCommand JumpToGameCommand { get; }
    public RelayCommand FilterByTagCommand { get; }
    public RelayCommand AddTagCommand { get; }
    public RelayCommand RemoveTagCommand { get; }
    public RelayCommand AddSuggestedTagCommand { get; }
    public RelayCommand ToggleSessionHasNotesFilterCommand { get; }
    public RelayCommand ResetSessionFilterCommand { get; }
    public AsyncRelayCommand RemoveWatchedFolderCommand { get; }
    public AsyncRelayCommand RemoveScreenshotFolderCommand { get; }
    public RelayCommand JumpToCalendarDateCommand { get; }
    public RelayCommand SetTierPoolFilterCommand { get; }
    public AsyncRelayCommand BulkSetStatusCommand { get; }
    public AsyncRelayCommand BulkToggleHiddenCommand { get; }
    public RelayCommand ToggleBulkTagInputCommand { get; }
    public AsyncRelayCommand ApplyBulkTagCommand { get; }
    public RelayCommand ClearBulkSelectionCommand { get; }

    public GameListItemViewModel? SelectedGameItem
    {
        get => _selectedGameItem;
        set
        {
            if (_preserveSelectionDuringListRefresh && value is null && _selectedGameItem is not null)
                return;

            if (ReferenceEquals(_selectedGameItem, value))
                return;

            FlushPendingDossierSavesSync();

            if (SetProperty(ref _selectedGameItem, value))
            {
                if (value is not null && _isOverviewSelected)
                {
                    _isOverviewSelected = false;
                    OnPropertyChanged(nameof(IsOverviewSelected));
                }

                OnPropertyChanged(nameof(HasSelectedGame));
                OnPropertyChanged(nameof(CanMergeSelectedGame));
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
            {
                CancelStatusClearTimer();
            }
            else
            {
                ScheduleStatusClear();
                ShowToast(value);
            }
        }
    }

    public string ToastMessage
    {
        get => _toastMessage;
        private set => SetProperty(ref _toastMessage, value);
    }

    public bool IsToastVisible
    {
        get => _isToastVisible;
        private set => SetProperty(ref _isToastVisible, value);
    }

    public void ShowToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || _isDisposed)
            return;

        ToastMessage = message;
        IsToastVisible = true;
        ScheduleToastClear();
    }


    public async Task InitializeAsync(bool autoStartDaemon)
    {
        await RefreshAsync();
        _ = RunAutoBackupInBackgroundAsync();
        _ = SyncScreenshotsInBackgroundAsync(silent: true);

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


    public async Task RefreshAsync(long? selectGameId = null, int? preserveSessionCount = null)
    {
        IsBusy = true;
        try
        {
            var isInitialColdLaunch = !_hasCompletedInitialLoad && !selectGameId.HasValue;
            var stayInOverview = (isInitialColdLaunch || IsOverviewSelected) && !selectGameId.HasValue;
            var previousId = selectGameId ?? SelectedGameItem?.Id;

            var (items, openSessions, daemonRunning, startupEnabled, globalPaused, overlayEnabled, endOverlayEnabled, overlayCorner, overlayDuration, driveFallback, hofIncludeHidden) = await Task.Run(() =>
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

                return (
                    list,
                    open,
                    _daemonBridge.IsDaemonRunning(),
                    _daemonBridge.IsWindowsStartupEnabled(),
                    _db.IsGlobalTrackingPaused(),
                    _db.IsTrackingOverlayEnabled(),
                    _db.IsSessionEndOverlayEnabled(),
                    _db.GetOverlayCorner(),
                    _db.GetOverlayDurationSeconds(),
                    _db.IsDriveLetterFallbackEnabled(),
                    _db.GetHallOfFameIncludeHidden());
            });

            IsDaemonRunning = daemonRunning;
            IsStartupEnabled = startupEnabled;
            IsGlobalTrackingPaused = globalPaused;
            IsTrackingOverlayEnabled = overlayEnabled;
            IsSessionEndOverlayEnabled = endOverlayEnabled;
            OverlayCorner = overlayCorner;
            OverlayDurationSeconds = overlayDuration;
            IsDriveLetterFallbackEnabled = driveFallback;
            _suppressHallOfFameSave = true;
            try
            {
                HallOfFameIncludeHidden = hofIncludeHidden;
            }
            finally
            {
                _suppressHallOfFameSave = false;
            }
            _allGames = items;
            _activeOpenSessions = openSessions;
            RebuildAvailableTagFilters();
            RefreshWatchedFolders();
            RefreshScreenshotFolders();
            OnPropertyChanged(nameof(HasGames));
            OnPropertyChanged(nameof(CanMergeSelectedGame));
            OnPropertyChanged(nameof(LibrarySummaryText));

            _suppressDetailAutoLoad = true;
            try
            {
                if (stayInOverview && HasGames)
                {
                    if (isInitialColdLaunch)
                        SelectedOverviewTab = OverviewSubTab.Activity;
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

            _hasCompletedInitialLoad = true;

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
                else if (IsOverviewSelected && IsOverviewAnnualTab)
                    await LoadAnnualRecapAsync();
                else if (IsOverviewSelected && IsOverviewCalendarTab)
                    await LoadCalendarAsync();
                else if (IsOverviewSelected && IsOverviewHallOfFameTab)
                    await LoadHallOfFameAsync();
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

    private void ScheduleToastClear()
    {
        CancelToastTimer();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        var token = cts.Token;
        _ = ClearToastAfterDelayAsync(cts, token);
    }

    private async Task ClearToastAfterDelayAsync(CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            await Task.Delay(3000, token);
            if (!token.IsCancellationRequested && ReferenceEquals(_toastCts, cts))
                IsToastVisible = false;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_toastCts, cts))
                _toastCts = null;
            cts.Dispose();
        }
    }

    private void CancelToastTimer()
    {
        var cts = _toastCts;
        _toastCts = null;
        cts?.Cancel();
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

        if (_hasAnnualBase && _annualYear == DateTime.Now.Year)
        {
            long annualLiveOpenSeconds = 0;
            foreach (var open in _activeOpenSessions)
            {
                if (!ShowHidden && hiddenGameIds.Contains(open.GameId))
                    continue;

                var localYear = open.StartedAtUtc.ToLocalTime().Year;
                if (localYear == _annualYear)
                    annualLiveOpenSeconds += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, nowUtc);
            }

            var liveAnnualTotal = _baseAnnualClosedSeconds + annualLiveOpenSeconds;
            AnnualTotalPlaytimeText = Formatters.FormatDuration(liveAnnualTotal);
            AnnualHasPlaytime = liveAnnualTotal > 0;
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
        SelectedLiveSessionDurationText = $"LIVE {Formatters.FormatLiveSessionDuration(detailLiveOpen)}";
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
        CancelToastTimer();
        FlushPendingDossierSavesSync();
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

        var annualCts = _annualCts;
        _annualCts = null;
        annualCts?.Cancel();

        var calendarCts = _calendarCts;
        _calendarCts = null;
        calendarCts?.Cancel();

        var dayChronicleCts = _dayChronicleCts;
        _dayChronicleCts = null;
        dayChronicleCts?.Cancel();

        var hofCts = _hallOfFameCts;
        _hallOfFameCts = null;
        hofCts?.Cancel();

        var screenshotScanCts = _screenshotScanCts;
        _screenshotScanCts = null;
        screenshotScanCts?.Cancel();

        var onThisDayCts = _onThisDayCts;
        _onThisDayCts = null;
        onThisDayCts?.Cancel();

        var tierListCts = _tierListCts;
        _tierListCts = null;
        tierListCts?.Cancel();
    }
}

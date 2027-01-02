using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed record MergeGameCandidateInfo(
    Game Game,
    int SessionCount,
    int RuleCount,
    long TotalSeconds,
    bool IsCurrentlyPlaying)
{
    public string DisplayName => IsCurrentlyPlaying ? $"{Game.DisplayName} (LIVE)" : Game.DisplayName;
}

public sealed record MergeGameDialogData(
    string SourceDisplayName,
    int SourceSessionCount,
    int SourceRuleCount,
    long SourceTotalSeconds,
    IReadOnlyList<MergeGameCandidateInfo> Candidates);

public sealed partial class MainViewModel
{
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
            if (SetProperty(ref _editDisplayName, value) && !_isLoadingDetail)
                ScheduleDebouncedTextSave();
        }
    }

    public string EditDeveloper
    {
        get => _editDeveloper;
        set
        {
            if (SetProperty(ref _editDeveloper, value))
            {
                OnPropertyChanged(nameof(HasDeveloperText));
                if (!_isLoadingDetail)
                    ScheduleDebouncedTextSave();
            }
        }
    }

    public bool HasDeveloperText => !string.IsNullOrWhiteSpace(_editDeveloper);

    public GameStatus EditStatus
    {
        get => _editStatus;
        set
        {
            if (SetProperty(ref _editStatus, value))
            {
                OnPropertyChanged(nameof(IsSelectedStatusCompleted));
                NotifyMissingExecutableVisualStateChanged();
                if (!_isLoadingDetail)
                    _ = SaveImmediatePropertyAsync();
            }
        }
    }

    public bool IsSelectedStatusCompleted => _editStatus == GameStatus.Completed;

    public RatingOption EditPersonalRating
    {
        get => _editPersonalRating;
        set
        {
            var next = value ?? RatingOptions[0];
            if (SetProperty(ref _editPersonalRating, next))
            {
                OnPropertyChanged(nameof(EditPersonalRatingValue));
                if (!_isLoadingDetail)
                    _ = SaveImmediatePropertyAsync();
            }
        }
    }

    public double? EditPersonalRatingValue => _editPersonalRating.Value;

    public async Task ToggleRatingTickAsync(double clickedScore)
    {
        if (!HasSelectedGame)
            return;

        var next = DossierDisplayHelpers.ToggleRating(_editPersonalRating.Value, clickedScore);
        await SetPersonalRatingAsync(next);
    }

    public async Task SetPersonalRatingAsync(double? rating)
    {
        if (!HasSelectedGame)
            return;

        var normalized = DossierDisplayHelpers.NormalizeRating(rating);
        var option = FindRatingOption(normalized);
        if (ReferenceEquals(_editPersonalRating, option) ||
            (!_editPersonalRating.Value.HasValue && !option.Value.HasValue) ||
            (_editPersonalRating.Value.HasValue && option.Value.HasValue && Math.Abs(_editPersonalRating.Value.Value - option.Value.Value) < 0.001))
            return;

        _editPersonalRating = option;
        OnPropertyChanged(nameof(EditPersonalRating));
        OnPropertyChanged(nameof(EditPersonalRatingValue));
        if (!_isLoadingDetail)
            await SaveImmediatePropertyAsync();
    }

    public SessionYearFilterOption SelectedSessionYearFilter
    {
        get => _selectedSessionYearFilter;
        set
        {
            var next = value ?? (SessionYearFilterOptions.Count > 0 ? SessionYearFilterOptions[0] : new SessionYearFilterOption(null, "All Years"));
            if (SetProperty(ref _selectedSessionYearFilter, next))
                OnSessionLedgerFilterChanged();
        }
    }

    public bool SessionFilterHasNotesOnly
    {
        get => _sessionFilterHasNotesOnly;
        set
        {
            if (SetProperty(ref _sessionFilterHasNotesOnly, value))
                OnSessionLedgerFilterChanged();
        }
    }

    public bool HasSessionYearFilter
    {
        get => _hasSessionYearFilter;
        private set
        {
            if (SetProperty(ref _hasSessionYearFilter, value))
                OnPropertyChanged(nameof(ShowSessionFilterDivider));
        }
    }

    public int NotedSessionCount
    {
        get => _notedSessionCount;
        private set
        {
            if (SetProperty(ref _notedSessionCount, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(ShowHasNotesFilterPill));
                OnPropertyChanged(nameof(HasNotesFilterLabel));
                OnPropertyChanged(nameof(ShowSessionFilterDivider));
            }
        }
    }

    public bool ShowHasNotesFilterPill => SessionLedgerFilter.ShouldShowHasNotesFilter(_notedSessionCount);
    public bool ShowSessionFilterDivider => HasSessionYearFilter || ShowHasNotesFilterPill;
    public string HasNotesFilterLabel => SessionLedgerFilter.FormatNotesFilterLabel(_notedSessionCount);

    public bool IsSessionLedgerFilterActive => _selectedSessionYearFilter.Year.HasValue || _sessionFilterHasNotesOnly;
    public bool ShowEmptySessionsMessage => _totalSessionCount == 0;
    public bool ShowFilteredEmptySessionsMessage => _totalSessionCount > 0 && IsSessionLedgerFilterActive && RecentSessions.Count == 0;

    public string EditTagsCsv
    {
        get => _editTagsCsv;
        set
        {
            if (SetProperty(ref _editTagsCsv, value))
                MarkDirty();
        }
    }

    public string NewTagInput
    {
        get => _newTagInput;
        set => SetProperty(ref _newTagInput, value);
    }

    public bool HasSuggestedTags => SuggestedTags.Count > 0;
    public bool IsTagSuggestionsOpen
    {
        get => _isTagSuggestionsOpen;
        set
        {
            if (SetProperty(ref _isTagSuggestionsOpen, value))
            {
                OnPropertyChanged(nameof(ShowTagSuggestions));
                OnPropertyChanged(nameof(TagSuggestToggleText));
            }
        }
    }
    public bool IsTagInputFocused
    {
        get => _isTagInputFocused;
        set
        {
            if (SetProperty(ref _isTagInputFocused, value))
                OnPropertyChanged(nameof(ShowTagSuggestions));
        }
    }
    public bool ShowTagSuggestions => HasSuggestedTags && (_isTagSuggestionsOpen || _isTagInputFocused);
    public string TagSuggestToggleText => _isTagSuggestionsOpen ? "Hide" : "+ Suggest";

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
            if (SetProperty(ref _editIsHidden, value) && !_isLoadingDetail)
                _ = SaveImmediatePropertyAsync(refreshSidebarKeepingDossier: true);
        }
    }

    public string EditNotes
    {
        get => _editNotes;
        set
        {
            if (SetProperty(ref _editNotes, value))
            {
                OnPropertyChanged(nameof(FieldNotesWordCountText));
                if (!_isLoadingDetail)
                    ScheduleDebouncedTextSave();
            }
        }
    }

    public string FieldNotesWordCountText => DossierDisplayHelpers.FormatWordCount(_editNotes);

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
    public bool HasManualOffset { get => _hasManualOffset; private set => SetProperty(ref _hasManualOffset, value); }
    public long SelectedRecordedSeconds => _baseDetailClosedRecordedSeconds + GetSelectedLiveOpenSeconds();
    public long SelectedManualOffsetSeconds => _baseDetailManualOffsetSeconds;
    public string FirstPlayedText { get => _firstPlayedText; private set => SetProperty(ref _firstPlayedText, value); }
    public bool IsFirstPlayedOverridden { get => _isFirstPlayedOverridden; private set => SetProperty(ref _isFirstPlayedOverridden, value); }
    public DateTimeOffset? SelectedFirstPlayedOverrideUtc => _selectedFirstPlayedOverrideUtc;
    public DateTimeOffset? SelectedEarliestSessionUtc => _selectedEarliestSessionUtc;
    public bool HasEarliestRecordedSession => _selectedEarliestSessionUtc.HasValue;
    public string FirstSessionDateToolTip => _selectedEarliestSessionUtc.HasValue
        ? $"Set to earliest recorded session ({DossierDisplayHelpers.FormatCompletedDateIso(_selectedEarliestSessionUtc)})"
        : "No recorded sessions for this game";
    public string FirstPlayedToolTip { get => _firstPlayedToolTip; private set => SetProperty(ref _firstPlayedToolTip, value); }
    public string LastPlayedText { get => _lastPlayedText; private set => SetProperty(ref _lastPlayedText, value); }

    private long GetSelectedLiveOpenSeconds()
    {
        if (SelectedGameItem is null)
            return 0;

        var nowUtc = DateTimeOffset.UtcNow;
        long total = 0;
        foreach (var open in _activeOpenSessions)
        {
            if (open.GameId == SelectedGameItem.Id)
                total += TactusDb.GetEffectiveSessionDurationSeconds(open.DurationSeconds, open.StartedAtUtc, open.IsOpen, nowUtc);
        }

        return total;
    }

    private void NotifyDossierAutoSaved() => DossierAutoSaved?.Invoke(this, EventArgs.Empty);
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
    public int RemainingSessionCount => Math.Max(0, _totalSessionCount - _loadedSessions.Count);
    public bool HasMoreSessions => !IsSessionLedgerFilterActive && RemainingSessionCount > 0;
    public string LoadMoreSessionsText => $"Load {SessionPageSize} more ({RemainingSessionCount} remaining)";
    public string SessionLedgerCountText => IsSessionLedgerFilterActive
        ? $"{RecentSessions.Count} / {_totalSessionCount} SHOWN"
        : RecentSessions.Count < _totalSessionCount
            ? $"{RecentSessions.Count} / {_totalSessionCount}"
            : $"{_totalSessionCount} TOTAL";
    public string SessionLedgerCountPillText => IsSessionLedgerFilterActive || RecentSessions.Count < _totalSessionCount
        ? $"{RecentSessions.Count} / {_totalSessionCount}"
        : _totalSessionCount.ToString(CultureInfo.InvariantCulture);
    public string AverageSessionText { get => _averageSessionText; private set => SetProperty(ref _averageSessionText, value); }
    public string LongestSessionText { get => _longestSessionText; private set => SetProperty(ref _longestSessionText, value); }
    public string Last7DaysText { get => _last7DaysText; private set => SetProperty(ref _last7DaysText, value); }
    public string Last30DaysText { get => _last30DaysText; private set => SetProperty(ref _last30DaysText, value); }
    public bool IsSelectedPlaying
    {
        get => _isSelectedPlaying;
        private set
        {
            if (SetProperty(ref _isSelectedPlaying, value))
                OnPropertyChanged(nameof(CanMergeSelectedGame));
        }
    }
    public string SelectedLiveSessionDurationText { get => _selectedLiveSessionDurationText; private set => SetProperty(ref _selectedLiveSessionDurationText, value); }
    public bool CanMergeSelectedGame => HasSelectedGame && _allGames.Count >= 2 && !IsSelectedPlaying;
    public bool IsSelectedTrackingPaused
    {
        get => _isSelectedTrackingPaused;
        private set
        {
            if (SetProperty(ref _isSelectedTrackingPaused, value))
            {
                OnPropertyChanged(nameof(ToggleTrackingButtonText));
                NotifyMissingExecutableVisualStateChanged();
            }
        }
    }
    public MissingExecutableVisualState SelectedMissingExeVisualState =>
        RuleHealthChecker.ResolveMissingExecutableVisualState(EditStatus, _selectedRuleHealth.IsBroken, IsSelectedTrackingPaused);
    public bool IsSelectedRulePathBroken => SelectedMissingExeVisualState == MissingExecutableVisualState.BrokenWarning;
    public bool IsSelectedRulePathArchived => SelectedMissingExeVisualState == MissingExecutableVisualState.ArchivedStandby;
    public bool IsSelectedTrackingStandby => !IsSelectedTrackingPaused && IsSelectedRulePathArchived;
    public bool IsSelectedTrackingMuted => IsSelectedTrackingPaused || IsSelectedTrackingStandby;
    public bool CanToggleTrackingPaused => HasSelectedGame && !IsSelectedTrackingStandby;
    public string ToggleTrackingToolTip => IsSelectedTrackingStandby
        ? "Tracking is already in standby while uninstalled"
        : IsSelectedTrackingPaused
            ? "Resume passive tracking for this game"
            : "Pause passive tracking for this game";
    public string TrackingStateText => IsSelectedTrackingPaused
        ? "Tracking: Paused"
        : IsSelectedTrackingStandby
            ? "Tracking: Standby (Uninstalled)"
            : "Tracking: Active";
    public string ToggleTrackingButtonText => IsSelectedTrackingPaused ? "Resume Tracking" : "Pause Tracking";

    private void NotifyMissingExecutableVisualStateChanged()
    {
        OnPropertyChanged(nameof(SelectedMissingExeVisualState));
        OnPropertyChanged(nameof(IsSelectedRulePathBroken));
        OnPropertyChanged(nameof(IsSelectedRulePathArchived));
        OnPropertyChanged(nameof(IsSelectedTrackingStandby));
        OnPropertyChanged(nameof(IsSelectedTrackingMuted));
        OnPropertyChanged(nameof(CanToggleTrackingPaused));
        OnPropertyChanged(nameof(ToggleTrackingToolTip));
        OnPropertyChanged(nameof(TrackingStateText));
        ToggleTrackingPausedCommand.RaiseCanExecuteChanged();
    }
    public bool IsSelectedPossibleBootstrapper { get => _isSelectedPossibleBootstrapper; private set => SetProperty(ref _isSelectedPossibleBootstrapper, value); }
    public string CompletedAtBadgeText { get => _completedAtBadgeText; private set => SetProperty(ref _completedAtBadgeText, value); }
    public bool HasCompletedAt { get => _hasCompletedAt; private set => SetProperty(ref _hasCompletedAt, value); }
    public DateTimeOffset? SelectedCompletedAtUtc => _selectedCompletedAtUtc;
    public string SelectedCompletedAtDateText => DossierDisplayHelpers.FormatCompletedDateIso(_selectedCompletedAtUtc);
    public DateTimeOffset? SelectedLatestSessionUtc => _selectedLatestSessionUtc;
    public bool HasLatestRecordedSession => _selectedLatestSessionUtc.HasValue;
    public string LastSessionCompletionDateToolTip => _selectedLatestSessionUtc.HasValue
        ? $"Set to latest recorded session ({DossierDisplayHelpers.FormatCompletedDateIso(_selectedLatestSessionUtc)})"
        : "No recorded sessions for this game";
    public string WeeklyActivityPeakText { get => _weeklyActivityPeakText; private set => SetProperty(ref _weeklyActivityPeakText, value); }
    public bool HasWeeklyActivity { get => _hasWeeklyActivity; private set => SetProperty(ref _hasWeeklyActivity, value); }
    public bool HasSelectedGameTags => SelectedGameTags.Count > 0;

    public string RuleExePath
    {
        get => _ruleExePath;
        private set
        {
            if (SetProperty(ref _ruleExePath, value))
            {
                OnPropertyChanged(nameof(RuleParentDirectoryDisplay));
                OnPropertyChanged(nameof(RuleExecutableFileNameDisplay));
            }
        }
    }
    public string RuleParentDirectoryDisplay => DossierDisplayHelpers.FormatMiddleTruncatedPath(_ruleExePath, maxParentLength: 30).ParentPrefix;
    public string RuleExecutableFileNameDisplay => DossierDisplayHelpers.FormatMiddleTruncatedPath(_ruleExePath, maxParentLength: 30).FileName;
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
    public string BrokenRuleWarningText { get => _brokenRuleWarningText; private set => SetProperty(ref _brokenRuleWarningText, value); }
    public string? BrokenRuleTooltip { get => _brokenRuleTooltip; private set => SetProperty(ref _brokenRuleTooltip, value); }
    public bool CanLaunchGame => HasSelectedGame && !string.IsNullOrWhiteSpace(_launchExecutablePath);
    public string LaunchGameToolTip => CanLaunchGame && SelectedGameItem is not null
        ? $"Launch {SelectedGameItem.DisplayName}"
        : "No valid executable path linked";
    public bool CanOpenInstallFolder
    {
        get => _canOpenInstallFolder;
        private set
        {
            if (SetProperty(ref _canOpenInstallFolder, value))
            {
                OnPropertyChanged(nameof(CanCalculateInstallSize));
                OnPropertyChanged(nameof(OpenFolderToolTip));
                OnPropertyChanged(nameof(CalculateFolderSizeToolTip));
                OpenFolderCommand.RaiseCanExecuteChanged();
                CalculateFolderSizeCommand.RaiseCanExecuteChanged();
            }
        }
    }
    private bool _canOpenInstallFolder;
    public bool CanCalculateInstallSize => CanOpenInstallFolder && !IsCalculatingFolderSize;
    public string OpenFolderToolTip => CanOpenInstallFolder
        ? "Open game install folder in Explorer"
        : "Install folder not found on disk";
    public string CalculateFolderSizeToolTip => CanOpenInstallFolder
        ? "Calculate total size of game install folder on disk"
        : "Install folder not found on disk";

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
            {
                OnPropertyChanged(nameof(CanCalculateInstallSize));
                CalculateFolderSizeCommand.RaiseCanExecuteChanged();
            }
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

    public async Task<MergeGameDialogData?> GetMergeDialogDataAsync()
    {
        if (SelectedGameItem is null || IsSelectedPlaying)
            return null;

        var sourceItem = SelectedGameItem;
        var otherItems = _allGames
            .Where(g => g.Id != sourceItem.Id)
            .OrderBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (otherItems.Count == 0)
            return null;

        return await Task.Run(() =>
        {
            var allRules = _db.GetAllRules();
            var ruleCounts = allRules
                .GroupBy(static r => r.GameId)
                .ToDictionary(static g => g.Key, static g => g.Count());

            var sourceSessions = _db.GetSessionsByGameId(sourceItem.Id).Count;
            var sourceRules = ruleCounts.TryGetValue(sourceItem.Id, out var sr) ? sr : 1;

            var candidates = new List<MergeGameCandidateInfo>(otherItems.Count);
            foreach (var item in otherItems)
            {
                var sessCount = _db.GetSessionsByGameId(item.Id).Count;
                var rCount = ruleCounts.TryGetValue(item.Id, out var rc) ? rc : 1;
                candidates.Add(new MergeGameCandidateInfo(
                    item.Game,
                    sessCount,
                    rCount,
                    item.TotalSeconds,
                    item.IsCurrentlyPlaying));
            }

            return new MergeGameDialogData(
                sourceItem.DisplayName,
                sourceSessions,
                sourceRules,
                sourceItem.TotalSeconds,
                candidates);
        });
    }


    private async Task LoadSelectedDetailAsync(Game game, int? minSessionLimit = null)
    {
        _detailCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detailCts = cts;
        var token = cts.Token;

        var isDifferentGame = _loadedSessionsGameId != game.Id;
        _loadedSessionsGameId = game.Id;
        if (isDifferentGame)
        {
            _suppressSessionFilterReload = true;
            try
            {
                _isAllSessionsLoadedForCurrentGame = false;
                var allOpt = new SessionYearFilterOption(null, "All Years");
                SessionYearFilterOptions.Clear();
                SessionYearFilterOptions.Add(allOpt);
                _selectedSessionYearFilter = allOpt;
                _sessionFilterHasNotesOnly = false;
                HasSessionYearFilter = false;
                OnPropertyChanged(nameof(SelectedSessionYearFilter));
                OnPropertyChanged(nameof(SessionFilterHasNotesOnly));
                OnPropertyChanged(nameof(IsSessionLedgerFilterActive));
            }
            finally
            {
                _suppressSessionFilterReload = false;
            }
        }

        _isLoadingDetail = true;
        try
        {
            DetailIcon = SelectedGameItem?.Icon;
            EditDisplayName = game.DisplayName;
            EditDeveloper = game.Developer ?? string.Empty;
            EditStatus = game.Status;
            EditPersonalRating = FindRatingOption(game.PersonalRating);
            EditTagsCsv = game.TagsCsv;
            NewTagInput = string.Empty;
            IsTagSuggestionsOpen = false;
            IsTagInputFocused = false;
            PopulateSelectedGameTags(game.TagsCsv);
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
            CanOpenInstallFolder = HasExePath && RuleHealthChecker.DoesInstallFolderExist(game.ExePath);
            HasSelectedCustomIcon = _iconCacheService.HasCustomGameIcon(game.Id);
            IsSelectedTrackingPaused = game.IsTrackingPaused;
            UpdateCompletedAtBadge(game);
            ApplyPersistedFolderSize(game);
            PopulateSelectedGameTags(game.TagsCsv);
        }
        finally
        {
            _isLoadingDetail = false;
        }

        var fetchLimit = Math.Max(SessionPageSize, minSessionLimit ?? SessionPageSize);
        var loadAllForFilter = IsSessionLedgerFilterActive;

        try
        {
            var (stats, sessions, availableYears, notedCount, screenshotCounts, weeklyActivity, rules, ruleHealth, openSessions, snapshotUtc) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var nowUtc = DateTimeOffset.UtcNow;
                var detailStats = _db.GetGameDetailStats(game.Id, nowUtc);
                var effectiveLimit = loadAllForFilter
                    ? Math.Max(fetchLimit, Math.Max(detailStats.SessionCount, SessionPageSize))
                    : fetchLimit;
                var recent = _db.GetSessionsForGame(game.Id, limit: effectiveLimit, offset: 0);
                var years = _db.GetSessionYearsForGame(game.Id);
                var notesCount = _db.CountSessionsWithNotesForGame(game.Id);
                var shotCounts = _db.GetScreenshotCountsBySessionForGame(game.Id);
                var weekly = _db.GetGameWeeklyActivity(game.Id, weeks: 12, utcNow: nowUtc);
                var gameRules = _db.GetRulesForGame(game.Id);
                var health = RuleHealthChecker.EvaluateGameRuleHealth(gameRules);
                var open = _db.GetOpenSessions().ToList();
                return (detailStats, recent, years, notesCount, shotCounts, weekly, gameRules, health, open, nowUtc);
            }, token);

            if (token.IsCancellationRequested || SelectedGameItem?.Id != game.Id)
                return;

            ApplySelectedGameRules(rules, ruleHealth);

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
            HasManualOffset = game.ManualOffsetSeconds > 0;
            _selectedFirstPlayedOverrideUtc = game.FirstPlayedOverrideUtc;
            _selectedEarliestSessionUtc = stats.EarliestSessionUtc;
            _selectedLatestSessionUtc = stats.LastPlayedUtc;
            OnPropertyChanged(nameof(SelectedFirstPlayedOverrideUtc));
            OnPropertyChanged(nameof(SelectedEarliestSessionUtc));
            OnPropertyChanged(nameof(HasEarliestRecordedSession));
            OnPropertyChanged(nameof(FirstSessionDateToolTip));
            OnPropertyChanged(nameof(SelectedLatestSessionUtc));
            OnPropertyChanged(nameof(HasLatestRecordedSession));
            OnPropertyChanged(nameof(LastSessionCompletionDateToolTip));
            IsFirstPlayedOverridden = stats.IsFirstPlayedOverridden;
            FirstPlayedText = stats.IsFirstPlayedOverridden
                ? DossierDisplayHelpers.FormatCompletedDateIso(stats.FirstPlayedUtc)
                : Formatters.FormatLocalDateTime(stats.FirstPlayedUtc);
            FirstPlayedToolTip = stats.IsFirstPlayedOverridden
                ? stats.EarliestSessionUtc.HasValue
                    ? $"Custom First Played date (Auto: {Formatters.FormatLocalDateTime(stats.EarliestSessionUtc)}). Click to change or reset."
                    : "Custom First Played date. Click to change or reset."
                : "Click to set a custom First Played date";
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
            SelectedLiveSessionDurationText = $"LIVE {Formatters.FormatLiveSessionDuration(detailOpenAtSnapshot)}";
            IsSelectedPossibleBootstrapper = stats.IsPossibleBootstrapper;

            _loadedSessions.Clear();
            _loadedSessions.AddRange(sessions);
            _sessionScreenshotCounts = screenshotCounts;
            _totalSessionCount = stats.SessionCount;
            NotedSessionCount = notedCount;
            if (SessionLedgerFilter.ShouldAutoResetHasNotesFilter(_sessionFilterHasNotesOnly, notedCount))
            {
                _suppressSessionFilterReload = true;
                try
                {
                    _sessionFilterHasNotesOnly = false;
                    OnPropertyChanged(nameof(SessionFilterHasNotesOnly));
                    OnPropertyChanged(nameof(IsSessionLedgerFilterActive));
                }
                finally
                {
                    _suppressSessionFilterReload = false;
                }
            }
            _isAllSessionsLoadedForCurrentGame = _loadedSessions.Count >= _totalSessionCount;
            RebuildSessionYearFilterOptions(availableYears);
            RebuildRecentSessions();
            PopulateWeeklyActivity(weeklyActivity);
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

    public async Task SaveSessionInlineNoteAsync(SessionItemViewModel sessionItem, string? rawNote)
    {
        if (SelectedGameItem is null || sessionItem.IsOpen)
        {
            sessionItem.CancelEditNote();
            return;
        }

        string? normalized;
        try
        {
            normalized = TactusDb.NormalizeSessionNote(rawNote);
        }
        catch (ArgumentException ex)
        {
            StatusMessage = ex.Message;
            return;
        }

        if (string.Equals(normalized, sessionItem.Note, StringComparison.Ordinal))
        {
            sessionItem.CancelEditNote();
            return;
        }

        var gameId = SelectedGameItem.Id;
        try
        {
            var (updated, newNotedCount) = await Task.Run(() =>
            {
                var ok = _db.UpdateClosedSessionNote(sessionItem.SessionId, normalized);
                var count = _db.CountSessionsWithNotesForGame(gameId);
                return (ok, count);
            });

            if (SelectedGameItem?.Id != gameId)
                return;

            if (!updated)
            {
                sessionItem.CancelEditNote();
                StatusMessage = "Cannot edit note on an active or missing session.";
                return;
            }

            for (int i = 0; i < _loadedSessions.Count; i++)
            {
                if (_loadedSessions[i].Id == sessionItem.SessionId)
                {
                    _loadedSessions[i] = _loadedSessions[i] with { Note = normalized };
                    break;
                }
            }

            sessionItem.ApplyNote(normalized);
            NotedSessionCount = newNotedCount;

            if (SessionLedgerFilter.ShouldAutoResetHasNotesFilter(_sessionFilterHasNotesOnly, newNotedCount))
            {
                _suppressSessionFilterReload = true;
                try
                {
                    _sessionFilterHasNotesOnly = false;
                    OnPropertyChanged(nameof(SessionFilterHasNotesOnly));
                }
                finally
                {
                    _suppressSessionFilterReload = false;
                }

                RebuildRecentSessions();
                NotifySessionPaginationChanged();
            }
            else if (_sessionFilterHasNotesOnly && normalized is null)
            {
                RebuildRecentSessions();
                NotifySessionPaginationChanged();
            }
        }
        catch (Exception ex)
        {
            sessionItem.CancelEditNote();
            StatusMessage = $"Failed to save session note: {ex.Message}";
        }
    }

    public async Task MergeSessionWithPreviousAsync(SessionItemViewModel newerSession)
    {
        if (SelectedGameItem is null || newerSession.IsOpen || newerSession.MergeTargetPrevious is not { } olderSession || olderSession.IsOpen)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        IsBusy = true;
        try
        {
            await Task.Run(() => _db.MergeClosedSessions(newerSession.SessionId, olderSession.SessionId));
            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Sessions merged.";
            ShowToast("Sessions merged.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to merge sessions: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task TrimSessionEndAsync(SessionItemViewModel sessionItem, int trimSeconds)
    {
        if (SelectedGameItem is null || sessionItem.IsOpen)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        IsBusy = true;
        try
        {
            await Task.Run(() => _db.TrimSessionEnd(sessionItem.SessionId, trimSeconds));
            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Session trimmed.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Trim failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task SplitSessionAsync(SessionItemViewModel sessionItem, int firstPartSeconds)
    {
        if (SelectedGameItem is null || sessionItem.IsOpen)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count + 1);
        IsBusy = true;
        try
        {
            await Task.Run(() => _db.SplitSession(sessionItem.SessionId, firstPartSeconds));
            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Session split into 2 parts.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Split failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DiscardActiveSessionAsync()
    {
        if (SelectedGameItem is null || !IsSelectedPlaying)
            return;

        var gameId = SelectedGameItem.Id;
        var keepLimit = Math.Max(SessionPageSize, _loadedSessions.Count);
        IsBusy = true;
        try
        {
            bool sentIpc = await Task.Run(() => _daemonBridge.IsDaemonRunning() && _daemonBridge.SendDiscardActiveSession(gameId));
            if (sentIpc)
            {
                await Task.Delay(180);
                await Task.Run(() =>
                {
                    if (_db.GetOpenSessions().Any(s => s.GameId == gameId))
                        _db.DeleteOpenSession(gameId);
                });
            }
            else
            {
                await Task.Run(() => _db.DeleteOpenSession(gameId));
            }

            await RefreshAsync(gameId, preserveSessionCount: keepLimit);
            StatusMessage = "Active session discarded.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to discard active session: {ex.Message}";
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
        var criteria = new SessionLedgerFilterCriteria(
            YearLocal: _selectedSessionYearFilter.Year,
            HasNotesOnly: _sessionFilterHasNotesOnly);

        var evaluated = SessionLedgerFilter.FilterAndEvaluateMerge(_loadedSessions, criteria);
        long maxDuration = evaluated.Count > 0 ? evaluated.Max(e => e.Session.DurationSeconds) : 0;

        var items = new List<SessionItemViewModel>(evaluated.Count);
        foreach (var entry in evaluated)
        {
            var shotCount = _sessionScreenshotCounts.TryGetValue(entry.Session.Id, out var c) ? c : 0;
            items.Add(new SessionItemViewModel(entry.Session, maxDuration, shotCount));
        }

        for (int i = 0; i < evaluated.Count; i++)
        {
            if (evaluated[i].CanMergeWithPrevious && i + 1 < items.Count)
                items[i].SetMergeTarget(items[i + 1]);
        }

        foreach (var item in items)
            RecentSessions.Add(item);

        OnPropertyChanged(nameof(IsSessionLedgerFilterActive));
        OnPropertyChanged(nameof(ShowEmptySessionsMessage));
        OnPropertyChanged(nameof(ShowFilteredEmptySessionsMessage));
    }

    public async Task RefreshSelectedSessionScreenshotCountsAsync(long gameId)
    {
        try
        {
            var counts = await Task.Run(() => _db.GetScreenshotCountsBySessionForGame(gameId));
            if (SelectedGameItem?.Id != gameId)
                return;

            _sessionScreenshotCounts = counts;
            foreach (var row in RecentSessions)
                row.SetScreenshotCount(counts.TryGetValue(row.SessionId, out var c) ? c : 0);
        }
        catch
        {
        }
    }

    public Task<IReadOnlyList<CachedScreenshot>> GetScreenshotsForSessionAsync(long sessionId) =>
        Task.Run(() => _db.GetScreenshotsForSession(sessionId));

    private void RebuildSessionYearFilterOptions(IReadOnlyList<int> years)
    {
        _suppressSessionFilterReload = true;
        try
        {
            var previousYear = _selectedSessionYearFilter.Year;
            var allOption = new SessionYearFilterOption(null, "All Years");
            SessionYearFilterOptions.Clear();
            SessionYearFilterOptions.Add(allOption);

            SessionYearFilterOption? restored = null;
            foreach (var year in years)
            {
                var opt = new SessionYearFilterOption(year, year.ToString(CultureInfo.InvariantCulture));
                SessionYearFilterOptions.Add(opt);
                if (previousYear.HasValue && previousYear.Value == year)
                    restored = opt;
            }

            _selectedSessionYearFilter = restored ?? allOption;
            HasSessionYearFilter = years.Count > 1;
            OnPropertyChanged(nameof(SelectedSessionYearFilter));
            OnPropertyChanged(nameof(IsSessionLedgerFilterActive));
        }
        finally
        {
            _suppressSessionFilterReload = false;
        }
    }

    private void OnSessionLedgerFilterChanged()
    {
        if (_suppressSessionFilterReload)
            return;

        if (IsSessionLedgerFilterActive &&
            !_isAllSessionsLoadedForCurrentGame &&
            SelectedGameItem is not null &&
            _totalSessionCount > _loadedSessions.Count)
        {
            _ = EnsureAllSessionsLoadedForFilterAsync(SelectedGameItem.Id);
            return;
        }

        RebuildRecentSessions();
        NotifySessionPaginationChanged();
    }

    private async Task EnsureAllSessionsLoadedForFilterAsync(long gameId)
    {
        try
        {
            var allSessions = await Task.Run(() =>
                _db.GetSessionsForGame(gameId, limit: Math.Max(_totalSessionCount, 10000), offset: 0));
            if (SelectedGameItem?.Id != gameId)
                return;

            _loadedSessions.Clear();
            _loadedSessions.AddRange(allSessions);
            _totalSessionCount = Math.Max(_totalSessionCount, _loadedSessions.Count);
            _isAllSessionsLoadedForCurrentGame = true;
            RebuildRecentSessions();
            NotifySessionPaginationChanged();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to filter sessions: {ex.Message}";
        }
    }

    private void ResetSessionFilters()
    {
        _suppressSessionFilterReload = true;
        try
        {
            _selectedSessionYearFilter = SessionYearFilterOptions.Count > 0
                ? SessionYearFilterOptions[0]
                : new SessionYearFilterOption(null, "All Years");
            _sessionFilterHasNotesOnly = false;
            OnPropertyChanged(nameof(SelectedSessionYearFilter));
            OnPropertyChanged(nameof(SessionFilterHasNotesOnly));
        }
        finally
        {
            _suppressSessionFilterReload = false;
        }

        RebuildRecentSessions();
        NotifySessionPaginationChanged();
    }

    private RatingOption FindRatingOption(double? rating)
    {
        var normalized = DossierDisplayHelpers.NormalizeRating(rating);
        if (!normalized.HasValue)
            return RatingOptions[0];

        foreach (var opt in RatingOptions)
        {
            if (opt.Value.HasValue && Math.Abs(opt.Value.Value - normalized.Value) < 0.001)
                return opt;
        }

        return RatingOptions[0];
    }

    private void PopulateWeeklyActivity(IReadOnlyList<WeeklyActivityEntry> entries)
    {
        SelectedGameWeeklyActivity.Clear();
        long peakSeconds = 0;
        foreach (var entry in entries)
        {
            if (entry.TotalSeconds > peakSeconds)
                peakSeconds = entry.TotalSeconds;
            SelectedGameWeeklyActivity.Add(new WeeklyActivityBarViewModel(entry));
        }

        HasWeeklyActivity = peakSeconds > 0;
        WeeklyActivityPeakText = peakSeconds > 0
            ? $"Peak: {Formatters.FormatDuration(peakSeconds)}"
            : "No activity in 12w";
    }

    private void NotifySessionPaginationChanged()
    {
        OnPropertyChanged(nameof(RemainingSessionCount));
        OnPropertyChanged(nameof(HasMoreSessions));
        OnPropertyChanged(nameof(LoadMoreSessionsText));
        OnPropertyChanged(nameof(SessionLedgerCountText));
        OnPropertyChanged(nameof(SessionLedgerCountPillText));
        OnPropertyChanged(nameof(IsSessionLedgerFilterActive));
        OnPropertyChanged(nameof(ShowEmptySessionsMessage));
        OnPropertyChanged(nameof(ShowFilteredEmptySessionsMessage));
        LoadMoreSessionsCommand.RaiseCanExecuteChanged();
    }

    private void ClearDetail()
    {
        _detailCts?.Cancel();
        _loadedSessionsGameId = null;
        _isAllSessionsLoadedForCurrentGame = false;
        _isLoadingDetail = true;
        try
        {
            DetailIcon = null;
            EditDisplayName = string.Empty;
            EditDeveloper = string.Empty;
            EditStatus = GameStatus.None;
            EditPersonalRating = RatingOptions[0];
            EditTagsCsv = string.Empty;
            NewTagInput = string.Empty;
            EditManualOffsetHours = "0";
            EditManualOffsetMinutes = "0";
            EditIsHidden = false;
            EditNotes = string.Empty;
            HasUnsavedChanges = false;

            TotalPlaytimeText = "0m";
            HasPlaytime = false;
            RecordedPlaytimeText = "0m";
            ManualOffsetText = "0m";
            HasManualOffset = false;
            FirstPlayedText = "—";
            IsFirstPlayedOverridden = false;
            _selectedFirstPlayedOverrideUtc = null;
            _selectedEarliestSessionUtc = null;
            OnPropertyChanged(nameof(SelectedFirstPlayedOverrideUtc));
            OnPropertyChanged(nameof(SelectedEarliestSessionUtc));
            OnPropertyChanged(nameof(HasEarliestRecordedSession));
            OnPropertyChanged(nameof(FirstSessionDateToolTip));
            FirstPlayedToolTip = "Click to set a custom First Played date";
            LastPlayedText = "Never";
            SessionCountText = "0";
            AverageSessionText = "—";
            LongestSessionText = "—";
            Last7DaysText = "0m";
            Last30DaysText = "0m";
            IsSelectedPlaying = false;
            SelectedLiveSessionDurationText = "LIVE 0s";
            IsSelectedTrackingPaused = false;
            IsSelectedPossibleBootstrapper = false;
            _selectedCompletedAtUtc = null;
            _selectedLatestSessionUtc = null;
            OnPropertyChanged(nameof(SelectedCompletedAtUtc));
            OnPropertyChanged(nameof(SelectedCompletedAtDateText));
            OnPropertyChanged(nameof(SelectedLatestSessionUtc));
            OnPropertyChanged(nameof(HasLatestRecordedSession));
            OnPropertyChanged(nameof(LastSessionCompletionDateToolTip));
            CompletedAtBadgeText = string.Empty;
            HasCompletedAt = false;
            IsTagSuggestionsOpen = false;
            IsTagInputFocused = false;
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
            CanOpenInstallFolder = false;
            HasSelectedCustomIcon = false;
            ApplySelectedGameRules([], RuleHealthReport.EmptyHealthy);
            FolderSizeText = "Not calculated";
            CalculateFolderSizeButtonText = "Calculate";
            FolderSizeTooltip = null;
            SelectedGameTags.Clear();
            SuggestedTags.Clear();
            OnPropertyChanged(nameof(HasSelectedGameTags));
            OnPropertyChanged(nameof(HasSuggestedTags));
            _loadedSessions.Clear();
            RecentSessions.Clear();
            SelectedGameWeeklyActivity.Clear();
            HasWeeklyActivity = false;
            WeeklyActivityPeakText = "No activity in 12w";
            _totalSessionCount = 0;
            NotedSessionCount = 0;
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

    private void ScheduleDebouncedTextSave()
    {
        if (SelectedGameItem is null || _isLoadingDetail || _isDisposed)
            return;

        _pendingTextSaveGameId = SelectedGameItem.Id;
        CancelNotesDebounceTimer();
        var cts = new CancellationTokenSource();
        _notesDebounceCts = cts;
        var token = cts.Token;
        _ = RunDebouncedTextSaveAsync(cts, token, SelectedGameItem.Id);
    }

    private async Task RunDebouncedTextSaveAsync(CancellationTokenSource cts, CancellationToken token, long gameId)
    {
        try
        {
            await Task.Delay(700, token);
            if (token.IsCancellationRequested || _isDisposed || SelectedGameItem?.Id != gameId)
                return;

            await SaveImmediatePropertyAsync();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_notesDebounceCts, cts))
                _notesDebounceCts = null;
            cts.Dispose();
        }
    }

    private void CancelNotesDebounceTimer()
    {
        var cts = _notesDebounceCts;
        _notesDebounceCts = null;
        cts?.Cancel();
    }

    public void FlushPendingDossierSavesSync()
    {
        if (_pendingTextSaveGameId is null || SelectedGameItem is null || SelectedGameItem.Id != _pendingTextSaveGameId.Value)
        {
            CancelNotesDebounceTimer();
            _pendingTextSaveGameId = null;
            return;
        }

        CancelNotesDebounceTimer();
        _pendingTextSaveGameId = null;

        var current = SelectedGameItem.Game;
        var trimmedName = string.IsNullOrWhiteSpace(EditDisplayName) ? current.DisplayName : EditDisplayName.Trim();
        var updated = BuildUpdatedGameFromDossierFields(current, trimmedName);
        if (updated == current)
            return;

        try
        {
            _db.UpdateGame(updated);
            SelectedGameItem.UpdateGame(updated);
            _daemonBridge.SignalConfigReload();
        }
        catch
        {
        }
    }

    public async Task FlushPendingDossierSavesAsync()
    {
        if (_pendingTextSaveGameId is null || SelectedGameItem is null || SelectedGameItem.Id != _pendingTextSaveGameId.Value)
            return;

        CancelNotesDebounceTimer();
        await SaveImmediatePropertyAsync();
    }

    private Game BuildUpdatedGameFromDossierFields(Game current, string trimmedName)
    {
        DateTimeOffset? completedAt;
        if (EditStatus != GameStatus.Completed)
            completedAt = null;
        else if (current.Status == GameStatus.Completed)
            completedAt = current.CompletedAtUtc;
        else
            completedAt = current.CompletedAtUtc ?? DateTimeOffset.UtcNow;

        return current with
        {
            DisplayName = trimmedName,
            Developer = string.IsNullOrWhiteSpace(EditDeveloper) ? null : DossierDisplayHelpers.SanitizeSingleLineText(EditDeveloper),
            Status = EditStatus,
            CompletedAtUtc = completedAt,
            PersonalRating = EditPersonalRating.Value,
            TagsCsv = EditTagsCsv.Trim(),
            IsHidden = EditIsHidden,
            Notes = EditNotes
        };
    }

    public async Task CommitInlineTitleAsync(string? rawTitle)
    {
        if (SelectedGameItem is null || _isDisposed)
            return;

        var sanitized = DossierDisplayHelpers.SanitizeSingleLineText(rawTitle);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            _isLoadingDetail = true;
            try
            {
                EditDisplayName = SelectedGameItem.Game.DisplayName;
            }
            finally
            {
                _isLoadingDetail = false;
            }

            return;
        }

        _isLoadingDetail = true;
        try
        {
            EditDisplayName = sanitized;
        }
        finally
        {
            _isLoadingDetail = false;
        }

        await SaveImmediatePropertyAsync();
    }

    public async Task CommitInlineDeveloperAsync(string? rawDeveloper)
    {
        if (SelectedGameItem is null || _isDisposed)
            return;

        var sanitized = DossierDisplayHelpers.SanitizeSingleLineText(rawDeveloper);
        _isLoadingDetail = true;
        try
        {
            EditDeveloper = sanitized;
        }
        finally
        {
            _isLoadingDetail = false;
        }

        await SaveImmediatePropertyAsync();
    }

    private readonly SemaphoreSlim _dossierSaveGate = new(1, 1);

    private async Task SaveImmediatePropertyAsync(bool refreshSidebarKeepingDossier = false)
    {
        var item = SelectedGameItem;
        if (item is null || _isLoadingDetail || _isDisposed)
            return;

        CancelNotesDebounceTimer();
        _pendingTextSaveGameId = null;

        var targetGameId = item.Id;
        var capturedCurrent = item.Game;
        var capturedTrimmedName = EditDisplayName.Trim();
        if (string.IsNullOrWhiteSpace(capturedTrimmedName))
            capturedTrimmedName = capturedCurrent.DisplayName;

        var capturedUpdated = BuildUpdatedGameFromDossierFields(capturedCurrent, capturedTrimmedName);
        if (capturedUpdated == capturedCurrent)
            return;

        await _dossierSaveGate.WaitAsync();
        try
        {
            if (_isDisposed)
                return;

            // If the same game is still selected, rebuild from the latest UI fields on top of the latest item.Game
            // so rapid sequential edits (e.g. rating wheel scroll) persist the newest state cleanly.
            var latestCurrent = item.Game;
            Game toSave;
            if (SelectedGameItem?.Id == targetGameId && !_isLoadingDetail)
            {
                var latestName = EditDisplayName.Trim();
                if (string.IsNullOrWhiteSpace(latestName))
                    latestName = latestCurrent.DisplayName;
                toSave = BuildUpdatedGameFromDossierFields(latestCurrent, latestName);
            }
            else
            {
                toSave = capturedUpdated;
            }

            if (toSave == latestCurrent)
                return;

            await Task.Run(() => _db.UpdateGame(toSave));
            if (_isDisposed)
                return;

            var refreshed = await Task.Run(() => _db.GetGameById(toSave.Id)) ?? toSave;
            item.UpdateGame(refreshed);
            OnPropertyChanged(nameof(LibrarySummaryText));
            _daemonBridge.SignalConfigReload();

            if (SelectedGameItem?.Id == refreshed.Id)
            {
                UpdateCompletedAtBadge(refreshed);
                NotifyDossierAutoSaved();
            }

            if (refreshSidebarKeepingDossier || SelectedSort == GameSortOption.NameAsc)
                RefreshSidebarListKeepingCurrentDossier();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
        finally
        {
            _dossierSaveGate.Release();
        }
    }

    private void UpdateCompletedAtBadge(Game game)
    {
        if (game.Status == GameStatus.Completed && game.CompletedAtUtc.HasValue)
        {
            _selectedCompletedAtUtc = game.CompletedAtUtc.Value;
            CompletedAtBadgeText = $"Completed {DossierDisplayHelpers.FormatCompletedDateIso(game.CompletedAtUtc)}";
            HasCompletedAt = true;
        }
        else
        {
            _selectedCompletedAtUtc = null;
            CompletedAtBadgeText = string.Empty;
            HasCompletedAt = false;
        }

        OnPropertyChanged(nameof(IsSelectedStatusCompleted));
        OnPropertyChanged(nameof(SelectedCompletedAtUtc));
        OnPropertyChanged(nameof(SelectedCompletedAtDateText));
    }

    public async Task SetSelectedCompletedDateAsync(DateOnly chosenLocalDate)
    {
        var item = SelectedGameItem;
        if (item is null || _isDisposed)
            return;

        var completedAtUtc = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(chosenLocalDate);

        await _dossierSaveGate.WaitAsync();
        try
        {
            if (_isDisposed)
                return;

            var current = item.Game;
            var updated = current with
            {
                Status = GameStatus.Completed,
                CompletedAtUtc = completedAtUtc
            };

            await Task.Run(() => _db.UpdateGame(updated));
            if (_isDisposed)
                return;

            var refreshed = await Task.Run(() => _db.GetGameById(updated.Id)) ?? updated;
            item.UpdateGame(refreshed);
            _daemonBridge.SignalConfigReload();

            if (SelectedGameItem?.Id == refreshed.Id)
            {
                UpdateCompletedAtBadge(refreshed);
                NotifyDossierAutoSaved();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update completed date: {ex.Message}";
        }
        finally
        {
            _dossierSaveGate.Release();
        }
    }

    public async Task ClearSelectedCompletedDateAsync()
    {
        var item = SelectedGameItem;
        if (item is null || _isDisposed)
            return;

        var gameId = item.Id;
        await _dossierSaveGate.WaitAsync();
        try
        {
            if (_isDisposed)
                return;

            await Task.Run(() => _db.SetGameCompletedAt(gameId, null));
            if (_isDisposed)
                return;

            var refreshed = await Task.Run(() => _db.GetGameById(gameId)) ?? (item.Game with { CompletedAtUtc = null });
            item.UpdateGame(refreshed);
            _daemonBridge.SignalConfigReload();

            if (SelectedGameItem?.Id == refreshed.Id)
            {
                UpdateCompletedAtBadge(refreshed);
                NotifyDossierAutoSaved();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not clear completed date: {ex.Message}";
        }
        finally
        {
            _dossierSaveGate.Release();
        }
    }

    public async Task AdjustGamePlaytimeAsync(long gameId, long newManualOffsetSeconds)
    {
        if (newManualOffsetSeconds < 0)
            return;

        try
        {
            await Task.Run(() => _db.SetGameManualOffset(gameId, newManualOffsetSeconds));
            if (_isDisposed)
                return;

            var item = _allGames.FirstOrDefault(g => g.Id == gameId);
            if (item is not null)
            {
                var updated = item.Game with { ManualOffsetSeconds = newManualOffsetSeconds };
                item.UpdateGame(updated);
            }

            if (SelectedGameItem?.Id == gameId)
            {
                _baseDetailManualOffsetSeconds = newManualOffsetSeconds;
                var liveRecorded = _baseDetailClosedRecordedSeconds + GetSelectedLiveOpenSeconds();
                var totalSeconds = liveRecorded + newManualOffsetSeconds;
                TotalPlaytimeText = Formatters.FormatDuration(totalSeconds);
                HasPlaytime = totalSeconds > 0;
                ManualOffsetText = Formatters.FormatDuration(newManualOffsetSeconds);
                HasManualOffset = newManualOffsetSeconds > 0;
                NotifyDossierAutoSaved();
            }

            OnPropertyChanged(nameof(LibrarySummaryText));
            if (SelectedSort == GameSortOption.MostPlayed)
                RefreshSidebarListKeepingCurrentDossier();
            if (IsOverviewSelected)
                _ = LoadOverviewAsync();
            if (IsOverviewSelected && IsOverviewHallOfFameTab)
                _ = LoadHallOfFameAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not adjust playtime: {ex.Message}";
        }
    }

    public async Task SetSelectedFirstPlayedOverrideAsync(DateTimeOffset? overrideUtc)
    {
        var item = SelectedGameItem;
        if (item is null)
            return;

        var gameId = item.Id;
        var normalizedUtc = overrideUtc?.ToUniversalTime();
        try
        {
            await Task.Run(() => _db.SetGameFirstPlayedOverride(gameId, normalizedUtc));
            if (_isDisposed || SelectedGameItem?.Id != gameId)
                return;

            var updated = item.Game with { FirstPlayedOverrideUtc = normalizedUtc };
            item.UpdateGame(updated);
            _selectedFirstPlayedOverrideUtc = normalizedUtc;
            IsFirstPlayedOverridden = normalizedUtc.HasValue;

            var effectiveFirst = normalizedUtc ?? _selectedEarliestSessionUtc;
            FirstPlayedText = normalizedUtc.HasValue
                ? DossierDisplayHelpers.FormatCompletedDateIso(normalizedUtc)
                : Formatters.FormatLocalDateTime(effectiveFirst);
            FirstPlayedToolTip = normalizedUtc.HasValue
                ? _selectedEarliestSessionUtc.HasValue
                    ? $"Custom First Played date (Auto: {Formatters.FormatLocalDateTime(_selectedEarliestSessionUtc)}). Click to change or reset."
                    : "Custom First Played date. Click to change or reset."
                : "Click to set a custom First Played date";

            NotifyDossierAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update First Played date: {ex.Message}";
        }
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
            EditPersonalRating = FindRatingOption(game.PersonalRating);
            EditTagsCsv = game.TagsCsv;
            NewTagInput = string.Empty;
            PopulateSelectedGameTags(game.TagsCsv);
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
            PersonalRating = EditPersonalRating.Value,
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
                    var latest = await Task.Run(() => _db.GetGameById(current.Id));
                    var oldIconFile = latest?.IconCachePath;
                    if (!string.IsNullOrWhiteSpace(oldIconFile))
                        await Task.Run(() => _iconCacheService.TryDeleteIcon(oldIconFile));

                    var newIconFile = await _iconCacheService.ExtractAndCacheIconAsync(result.NewPrimaryPath);
                    if (latest is not null && newIconFile is not null)
                    {
                        await Task.Run(() => _db.UpdateGame(latest with { IconCachePath = newIconFile }));
                    }
                }
                catch
                {
                }
            }

            if (!string.IsNullOrWhiteSpace(result.NewPrimaryPath) && RuleHealthChecker.DoesInstallFolderExist(result.NewPrimaryPath))
            {
                try
                {
                    var sizeResult = await _folderScanService.CalculateDirectorySizeAsync(result.NewPrimaryPath);
                    if (sizeResult.TotalBytes > 0)
                        await Task.Run(() => _db.UpdateGameInstallSize(current.Id, sizeResult.TotalBytes, DateTimeOffset.UtcNow));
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

    private void ApplySelectedGameRules(IReadOnlyList<GameRule> rules, RuleHealthReport ruleHealth)
    {
        _selectedGameRules = rules;
        OnPropertyChanged(nameof(HasAdditionalRules));
        AdditionalRulesBadgeText = rules.Count > 1
            ? (rules.Count == 2 ? "+1 more rule" : $"+{rules.Count - 1} more rules")
            : string.Empty;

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

        _selectedRuleHealth = ruleHealth;
        if (ruleHealth.IsBroken)
        {
            if (ruleHealth.CheckedPathCount == 1)
            {
                BrokenRuleWarningText = IsFolderRule
                    ? "Tracked folder not found on disk"
                    : "Executable not found on disk";
            }
            else
            {
                BrokenRuleWarningText = $"{ruleHealth.MissingPathCount} of {ruleHealth.CheckedPathCount} linked paths missing";
            }

            var missingSb = new StringBuilder("Missing path(s):");
            foreach (var p in ruleHealth.MissingPaths)
                missingSb.AppendLine().Append("• ").Append(p);
            BrokenRuleTooltip = missingSb.ToString();
        }
        else
        {
            BrokenRuleWarningText = string.Empty;
            BrokenRuleTooltip = null;
        }

        _launchExecutablePath = RuleHealthChecker.ResolveLaunchExecutablePath(rules);
        CanOpenInstallFolder = HasExePath && RuleHealthChecker.DoesInstallFolderExist(RuleExePath);
        ApplyPersistedFolderSize(SelectedGameItem?.Game);
        NotifyMissingExecutableVisualStateChanged();
        OnPropertyChanged(nameof(CanLaunchGame));
        OnPropertyChanged(nameof(LaunchGameToolTip));
    }

    public bool TryLaunchSelectedGame(out string? errorMessage)
    {
        errorMessage = null;
        if (SelectedGameItem is null ||
            string.IsNullOrWhiteSpace(_launchExecutablePath) ||
            !File.Exists(_launchExecutablePath))
        {
            errorMessage = "No valid executable path linked.";
            return false;
        }

        var exePath = _launchExecutablePath;
        var displayName = SelectedGameItem.DisplayName;
        try
        {
            var workingDir = Path.GetDirectoryName(exePath) ?? string.Empty;
            using var _ = Process.Start(new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                WorkingDirectory = workingDir
            });
            ShowToast($"Launching {displayName}...");
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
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

    public async Task MergeSelectedIntoAsync(long targetGameId, string? targetDisplayName = null)
    {
        if (SelectedGameItem is null)
            return;

        var source = SelectedGameItem.Game;
        var targetName = targetDisplayName;
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                _db.MergeGames(source.Id, targetGameId);
                _iconCacheService.TryDeleteIcon(source.IconCachePath);
                _iconCacheService.DeleteCustomGameIcon(source.Id);
                targetName ??= _db.GetGameById(targetGameId)?.DisplayName ?? "target game";
            });

            _daemonBridge.SignalConfigReload();
            await RefreshAsync(targetGameId);
            StatusMessage = $"Merged into {targetName}.";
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


    private void PopulateSelectedGameTags(string? tagsCsv)
    {
        SelectedGameTags.Clear();
        foreach (var tag in LibraryFilter.ParseTags(tagsCsv))
            SelectedGameTags.Add(tag);

        SuggestedTags.Clear();
        var suggested = LibraryFilter.GetSuggestedTags(
            _allGames.Select(static g => g.TagsCsv),
            tagsCsv,
            maxCount: 8);
        foreach (var tag in suggested)
            SuggestedTags.Add(tag);

        OnPropertyChanged(nameof(HasSelectedGameTags));
        OnPropertyChanged(nameof(HasSuggestedTags));
        OnPropertyChanged(nameof(ShowTagSuggestions));
        ToggleTagSuggestionsCommand.RaiseCanExecuteChanged();
    }

    public void CommitNewTagInput()
    {
        var candidate = NewTagInput;
        NewTagInput = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
            return;

        AddSpecificTag(candidate);
    }

    public void RemoveLastTag()
    {
        if (SelectedGameTags.Count == 0)
            return;

        RemoveSpecificTag(SelectedGameTags[^1]);
    }

    private void AddSuggestedTagParameter(object? parameter)
    {
        if (parameter is string tag && !string.IsNullOrWhiteSpace(tag))
            AddSpecificTag(tag);
    }

    private void RemoveTagParameter(object? parameter)
    {
        if (parameter is string tag && !string.IsNullOrWhiteSpace(tag))
            RemoveSpecificTag(tag);
    }

    private void AddSpecificTag(string candidate)
    {
        if (SelectedGameItem is null)
            return;

        var nextCsv = LibraryFilter.AddTag(_editTagsCsv, candidate);
        if (string.Equals(nextCsv, _editTagsCsv, StringComparison.Ordinal))
            return;

        ApplyTagsChangeImmediate(nextCsv);
    }

    private void RemoveSpecificTag(string tagToRemove)
    {
        if (SelectedGameItem is null)
            return;

        var nextCsv = LibraryFilter.RemoveTag(_editTagsCsv, tagToRemove);
        if (string.Equals(nextCsv, _editTagsCsv, StringComparison.Ordinal))
            return;

        ApplyTagsChangeImmediate(nextCsv);
    }

    private void ApplyTagsChangeImmediate(string nextCsv)
    {
        var item = SelectedGameItem;
        if (item is null)
            return;

        var prevLoading = _isLoadingDetail;
        _isLoadingDetail = true;
        try
        {
            EditTagsCsv = nextCsv;
        }
        finally
        {
            _isLoadingDetail = prevLoading;
        }

        item.UpdateTagsCsv(nextCsv);
        PopulateSelectedGameTags(nextCsv);
        RebuildAvailableTagFilters();

        var updatedGame = item.Game;
        _ = PersistGameTagsAsync(updatedGame);
    }

    private async Task PersistGameTagsAsync(Game updatedGame)
    {
        try
        {
            await Task.Run(() => _db.UpdateGame(updatedGame));
            _daemonBridge.SignalConfigReload();
            NotifyDossierAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed saving tags: {ex.Message}";
        }
    }

    private void ApplyPersistedFolderSize(Game? game)
    {
        if (game?.InstallSizeBytes is long sizeBytes)
        {
            FolderSizeText = DossierDisplayHelpers.FormatInstallSize(sizeBytes, CanOpenInstallFolder);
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


    private void CancelFolderSizeCalculation()
    {
        var cts = _folderSizeCts;
        _folderSizeCts = null;
        cts?.Cancel();
        IsCalculatingFolderSize = false;
    }

}

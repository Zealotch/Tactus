using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using Tactus.Core;
using Tactus.Core.Steam;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed class ScanCandidateItem : ObservableObject
{
    private bool _isSelected;

    public ScanCandidateItem(ScannedExeCandidate candidate, Action onSelectionChanged)
    {
        Candidate = candidate;
        _onSelectionChanged = onSelectionChanged;
    }

    private readonly Action _onSelectionChanged;

    public ScannedExeCandidate Candidate { get; }
    public string DisplayName => Candidate.DisplayName;
    public string? Developer => Candidate.Developer;
    public string ExePath => Candidate.ExePath;
    public string ExeName => Candidate.ExeName;
    public bool IsSteamPath => Candidate.IsSteamPath;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                _onSelectionChanged();
        }
    }
}

public sealed class ProcessCandidateItem : ObservableObject
{
    private bool _isSelected;
    private readonly Action _onSelectionChanged;

    public ProcessCandidateItem(RunningProcessCandidate candidate, Action onSelectionChanged)
    {
        Candidate = candidate;
        _onSelectionChanged = onSelectionChanged;
    }

    public RunningProcessCandidate Candidate { get; }
    public string ExeName => Candidate.ExeName;
    public string ExePath => Candidate.ExePath;
    public string PrimaryWindowTitle => Candidate.PrimaryWindowTitle;
    public IReadOnlyList<string> WindowTitles => Candidate.WindowTitles;
    public bool IsSystemPath => Candidate.IsSystemPath;
    public bool IsSteamPath => Candidate.IsSteamPath;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                _onSelectionChanged();
        }
    }
}

public sealed class EmulatorPresetChoice(string label, string? exeName)
{
    public string Label { get; } = label;
    public string? ExeName { get; } = exeName;
    public override string ToString() => Label;
}

public sealed class SteamCandidateItem : ObservableObject
{
    private bool _isSelected;
    private SteamInstalledGameCandidate _candidate;
    private readonly Action _onSelectionChanged;

    public SteamCandidateItem(SteamInstalledGameCandidate candidate, Action onSelectionChanged)
    {
        _candidate = candidate;
        _onSelectionChanged = onSelectionChanged;
        _isSelected = !candidate.AlreadyInTactus;
    }

    public SteamInstalledGameCandidate Candidate => _candidate;
    public string AppId => _candidate.AppId;
    public string DisplayName => _candidate.DisplayName;
    public bool UseFolderRuleFallback => _candidate.UseFolderRuleFallback;
    public string TargetPathText => _candidate.UseFolderRuleFallback
        ? Path.GetFileName(Path.TrimEndingDirectorySeparator(_candidate.InstallDirectory))
        : (_candidate.RelativeExePath ?? Path.GetFileName(_candidate.DetectedExePath ?? string.Empty));
    public string TargetPathToolTip => _candidate.UseFolderRuleFallback
        ? $"Folder rule: {_candidate.InstallDirectory}"
        : (_candidate.DetectedExePath ?? _candidate.InstallDirectory);
    public bool AlreadyInTactus => _candidate.AlreadyInTactus;
    public string StatusBadgeText => _candidate.AlreadyInTactus ? "IN LIBRARY" : "NEW";
    public bool HasExistingRecordedWarning => _candidate.AlreadyInTactus && _candidate.ExistingRecordedSeconds > 0;
    public string? WarningToolTip => HasExistingRecordedWarning
        ? $"Already tracked in Tactus ({Formatters.FormatDuration(_candidate.ExistingRecordedSeconds)} recorded) — updating offset may double-count playtime."
        : null;
    public string PlaytimeText => _candidate.SteamPlaytimeSeconds > 0
        ? Formatters.FormatDuration(_candidate.SteamPlaytimeSeconds)
        : "0m";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                _onSelectionChanged();
        }
    }

    public void UpdatePlaytimeMinutes(int minutes)
    {
        var clamped = Math.Max(0, minutes);
        if (_candidate.SteamPlaytimeMinutes == clamped)
            return;

        _candidate = _candidate with { SteamPlaytimeMinutes = clamped };
        OnPropertyChanged(nameof(Candidate));
        OnPropertyChanged(nameof(PlaytimeText));
    }
}

public sealed class AddGamesViewModel : ObservableObject, IDisposable
{
    private readonly TactusDb _db;
    private readonly DaemonBridge _daemonBridge;
    private readonly IconCacheService _iconCacheService;
    private readonly FolderScanService _folderScanService;
    private readonly RunningProcessService _runningProcessService;
    private readonly LocalMetadataExtractor _metadataExtractor = new();

    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _processCts;
    private CancellationTokenSource? _steamCts;

    private List<ScanCandidateItem> _allFolderCandidates = [];
    private List<ProcessCandidateItem> _allProcessCandidates = [];
    private List<SteamCandidateItem> _allSteamCandidates = [];
    private bool _steamInitialized;

    private int _selectedTabIndex;
    private string _statusMessage = string.Empty;
    private bool _isBusy;

    private string _selectedFolderPath = string.Empty;
    private string _folderSearchQuery = string.Empty;
    private bool _hideSteamInFolder = true;
    private bool _isScanningFolder;

    private string _processSearchQuery = string.Empty;
    private bool _hideSystemAndSteamProcesses = true;
    private bool _isLoadingProcesses;
    private ProcessCandidateItem? _selectedProcessItem;

    private RuleMatchMode _manualRuleMode = RuleMatchMode.Executable;
    private EmulatorPresetChoice? _selectedEmulatorPreset;
    private string _manualDisplayName = string.Empty;
    private string _manualDeveloper = string.Empty;
    private string _manualExePath = string.Empty;
    private string _manualExeName = string.Empty;
    private string _manualFolderPath = string.Empty;
    private string _manualTitleRegex = string.Empty;
    private string _sampleWindowTitle = string.Empty;
    private string _regexTestResultText = string.Empty;
    private string _regexTestState = "None";

    private string _steamRootPath = string.Empty;
    private SteamAccountInfo? _selectedSteamAccount;
    private string _steamSearchQuery = string.Empty;
    private bool _importSteamPlaytimeAsOffset = true;
    private bool _tagSteamImportedGames;
    private bool _isScanningSteam;
    private string _steamEmptyTitle = "Locate your local Steam folder";
    private string _steamEmptySubtitle = "Reads libraryfolders.vdf, appmanifest_*.acf, and localconfig.vdf completely offline.";

    public AddGamesViewModel(
        TactusDb db,
        DaemonBridge daemonBridge,
        IconCacheService iconCacheService,
        FolderScanService folderScanService,
        RunningProcessService runningProcessService)
    {
        _db = db;
        _daemonBridge = daemonBridge;
        _iconCacheService = iconCacheService;
        _folderScanService = folderScanService;
        _runningProcessService = runningProcessService;

        var presets = new List<EmulatorPresetChoice>
        {
            new("Custom emulator / process...", null)
        };
        foreach (var preset in EmulatorPresets.All)
            presets.Add(new($"{preset.Name} ({preset.ExeName})", preset.ExeName));
        EmulatorPresetOptions = presets;
        _selectedEmulatorPreset = presets[0];

        SelectAllVisibleFolderCommand = new RelayCommand(SelectAllVisibleFolder, () => FilteredFolderCandidates.Count > 0);
        ClearFolderSelectionCommand = new RelayCommand(ClearFolderSelection, () => SelectedFolderCount > 0);
        AddSelectedFolderCommand = new AsyncRelayCommand(AddSelectedFolderAsync, () => SelectedFolderCount > 0 && !IsBusy);
        RescanWatchedFoldersCommand = new AsyncRelayCommand(RescanWatchedFoldersAsync, () => HasWatchedFolders && !IsScanningFolder && !IsBusy);

        RefreshProcessesCommand = new AsyncRelayCommand(RefreshProcessesAsync);
        AddSelectedProcessesCommand = new AsyncRelayCommand(AddSelectedProcessesAsync, () => SelectedProcessCount > 0 && !IsBusy);
        UseInEmulatorTabCommand = new RelayCommand(UseSelectedProcessInEmulatorTab, () => SelectedProcessItem is not null);

        AddManualGameCommand = new AsyncRelayCommand(AddManualGameAsync, () => !IsBusy);

        ScanSteamCommand = new AsyncRelayCommand(ScanSteamAsync, () => !IsScanningSteam && !IsBusy);
        SelectNewSteamCommand = new RelayCommand(SelectNewSteam, () => FilteredSteamCandidates.Any(c => !c.AlreadyInTactus));
        ClearSteamSelectionCommand = new RelayCommand(ClearSteamSelection, () => SelectedSteamCount > 0);
        ImportSelectedSteamCommand = new AsyncRelayCommand(ImportSelectedSteamAsync, () => SelectedSteamCount > 0 && !IsBusy && !IsScanningSteam);
    }

    public bool GamesAdded { get; private set; }

    public ObservableCollection<ScanCandidateItem> FilteredFolderCandidates { get; } = [];
    public ObservableCollection<ProcessCandidateItem> FilteredProcesses { get; } = [];
    public ObservableCollection<string> ActiveTitlesForExe { get; } = [];
    public ObservableCollection<SteamAccountInfo> SteamAccounts { get; } = [];
    public ObservableCollection<SteamCandidateItem> FilteredSteamCandidates { get; } = [];
    public IReadOnlyList<EmulatorPresetChoice> EmulatorPresetOptions { get; }
    public bool HasActiveTitlesForExe => ActiveTitlesForExe.Count > 0;
    public bool HasSteamAccounts => SteamAccounts.Count > 0;
    public bool HasSteamCandidates => FilteredSteamCandidates.Count > 0;

    public RelayCommand SelectAllVisibleFolderCommand { get; }
    public RelayCommand ClearFolderSelectionCommand { get; }
    public AsyncRelayCommand AddSelectedFolderCommand { get; }
    public AsyncRelayCommand RescanWatchedFoldersCommand { get; }
    public bool HasWatchedFolders => _db.GetWatchedFolders().Count > 0;
    public AsyncRelayCommand RefreshProcessesCommand { get; }
    public AsyncRelayCommand AddSelectedProcessesCommand { get; }
    public RelayCommand UseInEmulatorTabCommand { get; }
    public AsyncRelayCommand AddManualGameCommand { get; }
    public AsyncRelayCommand ScanSteamCommand { get; }
    public RelayCommand SelectNewSteamCommand { get; }
    public RelayCommand ClearSteamSelectionCommand { get; }
    public AsyncRelayCommand ImportSelectedSteamCommand { get; }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (SetProperty(ref _selectedTabIndex, value) && value == 3 && !_steamInitialized)
                _ = InitializeSteamTabAsync();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                AddSelectedFolderCommand.RaiseCanExecuteChanged();
                RescanWatchedFoldersCommand.RaiseCanExecuteChanged();
                AddSelectedProcessesCommand.RaiseCanExecuteChanged();
                AddManualGameCommand.RaiseCanExecuteChanged();
                ScanSteamCommand.RaiseCanExecuteChanged();
                ImportSelectedSteamCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SelectedFolderPath
    {
        get => _selectedFolderPath;
        private set
        {
            if (SetProperty(ref _selectedFolderPath, value))
                OnPropertyChanged(nameof(HasSelectedFolder));
        }
    }

    public bool HasSelectedFolder => !string.IsNullOrWhiteSpace(_selectedFolderPath);

    public string FolderSearchQuery
    {
        get => _folderSearchQuery;
        set
        {
            if (SetProperty(ref _folderSearchQuery, value))
                ApplyFolderFilter();
        }
    }

    public bool HideSteamInFolder
    {
        get => _hideSteamInFolder;
        set
        {
            if (SetProperty(ref _hideSteamInFolder, value))
                ApplyFolderFilter();
        }
    }

    public bool IsScanningFolder
    {
        get => _isScanningFolder;
        private set
        {
            if (SetProperty(ref _isScanningFolder, value))
                RescanWatchedFoldersCommand.RaiseCanExecuteChanged();
        }
    }

    public int SelectedFolderCount => _allFolderCandidates.Count(c => c.IsSelected);
    public string AddSelectedFolderLabel => $"Add Selected ({SelectedFolderCount})";

    public string ProcessSearchQuery
    {
        get => _processSearchQuery;
        set
        {
            if (SetProperty(ref _processSearchQuery, value))
                ApplyProcessFilter();
        }
    }

    public bool HideSystemAndSteamProcesses
    {
        get => _hideSystemAndSteamProcesses;
        set
        {
            if (SetProperty(ref _hideSystemAndSteamProcesses, value))
                ApplyProcessFilter();
        }
    }

    public bool IsLoadingProcesses
    {
        get => _isLoadingProcesses;
        private set => SetProperty(ref _isLoadingProcesses, value);
    }

    public ProcessCandidateItem? SelectedProcessItem
    {
        get => _selectedProcessItem;
        set
        {
            if (SetProperty(ref _selectedProcessItem, value))
                UseInEmulatorTabCommand.RaiseCanExecuteChanged();
        }
    }

    public int SelectedProcessCount => _allProcessCandidates.Count(p => p.IsSelected);
    public string AddSelectedProcessesLabel => $"Add Selected ({SelectedProcessCount})";

    public RuleMatchMode ManualRuleMode
    {
        get => _manualRuleMode;
        set
        {
            if (SetProperty(ref _manualRuleMode, value))
            {
                OnPropertyChanged(nameof(IsStandardMode));
                OnPropertyChanged(nameof(IsFolderMode));
                OnPropertyChanged(nameof(IsEmulatorMode));
                EvaluateRegexTest();
            }
        }
    }

    public bool IsStandardMode
    {
        get => _manualRuleMode == RuleMatchMode.Executable;
        set
        {
            if (value)
                ManualRuleMode = RuleMatchMode.Executable;
        }
    }

    public bool IsFolderMode
    {
        get => _manualRuleMode == RuleMatchMode.Folder;
        set
        {
            if (value)
                ManualRuleMode = RuleMatchMode.Folder;
        }
    }

    public bool IsEmulatorMode
    {
        get => _manualRuleMode == RuleMatchMode.TitleRegex;
        set
        {
            if (value)
                ManualRuleMode = RuleMatchMode.TitleRegex;
            else if (_manualRuleMode == RuleMatchMode.TitleRegex)
                ManualRuleMode = RuleMatchMode.Executable;
        }
    }

    public EmulatorPresetChoice? SelectedEmulatorPreset
    {
        get => _selectedEmulatorPreset;
        set
        {
            if (SetProperty(ref _selectedEmulatorPreset, value) && value?.ExeName is { Length: > 0 } exeName)
                ManualExeName = exeName.ToLowerInvariant();
        }
    }

    public string ManualFolderPath
    {
        get => _manualFolderPath;
        set => SetProperty(ref _manualFolderPath, value);
    }

    public string ManualDisplayName
    {
        get => _manualDisplayName;
        set => SetProperty(ref _manualDisplayName, value);
    }

    public string ManualDeveloper
    {
        get => _manualDeveloper;
        set => SetProperty(ref _manualDeveloper, value);
    }

    public string ManualExePath
    {
        get => _manualExePath;
        set
        {
            if (SetProperty(ref _manualExePath, value) && !string.IsNullOrWhiteSpace(value))
            {
                var fileName = Path.GetFileName(value.Trim());
                if (!string.IsNullOrWhiteSpace(fileName))
                    ManualExeName = fileName.ToLowerInvariant();
            }
        }
    }

    public string ManualExeName
    {
        get => _manualExeName;
        set
        {
            if (SetProperty(ref _manualExeName, value))
                RefreshActiveTitlesForExe();
        }
    }

    public string ManualTitleRegex
    {
        get => _manualTitleRegex;
        set
        {
            if (SetProperty(ref _manualTitleRegex, value))
                EvaluateRegexTest();
        }
    }

    public string SampleWindowTitle
    {
        get => _sampleWindowTitle;
        set
        {
            if (SetProperty(ref _sampleWindowTitle, value))
                EvaluateRegexTest();
        }
    }

    public string RegexTestResultText
    {
        get => _regexTestResultText;
        private set => SetProperty(ref _regexTestResultText, value);
    }

    public string RegexTestState
    {
        get => _regexTestState;
        private set => SetProperty(ref _regexTestState, value);
    }

    public string SteamRootPath
    {
        get => _steamRootPath;
        set => SetProperty(ref _steamRootPath, value);
    }

    public SteamAccountInfo? SelectedSteamAccount
    {
        get => _selectedSteamAccount;
        set
        {
            if (SetProperty(ref _selectedSteamAccount, value))
                ApplySelectedSteamAccountPlaytimes();
        }
    }

    public string SteamSearchQuery
    {
        get => _steamSearchQuery;
        set
        {
            if (SetProperty(ref _steamSearchQuery, value))
                ApplySteamFilter();
        }
    }

    public bool ImportSteamPlaytimeAsOffset
    {
        get => _importSteamPlaytimeAsOffset;
        set => SetProperty(ref _importSteamPlaytimeAsOffset, value);
    }

    public bool TagSteamImportedGames
    {
        get => _tagSteamImportedGames;
        set => SetProperty(ref _tagSteamImportedGames, value);
    }

    public bool IsScanningSteam
    {
        get => _isScanningSteam;
        private set
        {
            if (SetProperty(ref _isScanningSteam, value))
            {
                ScanSteamCommand.RaiseCanExecuteChanged();
                ImportSelectedSteamCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string SteamEmptyTitle
    {
        get => _steamEmptyTitle;
        private set => SetProperty(ref _steamEmptyTitle, value);
    }

    public string SteamEmptySubtitle
    {
        get => _steamEmptySubtitle;
        private set => SetProperty(ref _steamEmptySubtitle, value);
    }

    public int SelectedSteamCount => _allSteamCandidates.Count(c => c.IsSelected);
    public string ImportSelectedSteamLabel => $"Import Selected ({SelectedSteamCount})";

    public void LoadPreScannedCandidates(IReadOnlyList<ScannedExeCandidate> candidates, string folderSummaryLabel, string? statusMessage = null)
    {
        SelectedTabIndex = 0;
        SelectedFolderPath = folderSummaryLabel;
        _allFolderCandidates = candidates
            .Select(c => new ScanCandidateItem(c, NotifyFolderSelectionChanged))
            .ToList();
        HideSteamInFolder = false;
        ApplyFolderFilter();
        NotifyFolderSelectionChanged();
        StatusMessage = statusMessage ?? $"Found {_allFolderCandidates.Count} new executable{(_allFolderCandidates.Count == 1 ? "" : "s")} in watched folders.";
    }

    public async Task RescanWatchedFoldersAsync()
    {
        IReadOnlyList<string> watched;
        try
        {
            watched = await Task.Run(() => _db.GetWatchedFolders());
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not load watched folders: {ex.Message}";
            return;
        }

        if (watched.Count == 0)
        {
            StatusMessage = "No watched folders configured.";
            return;
        }

        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var token = cts.Token;

        SelectedFolderPath = watched.Count == 1 ? watched[0] : $"{watched.Count} watched folders";
        IsScanningFolder = true;
        StatusMessage = "Scanning watched folders...";
        try
        {
            var (rules, driveFallback) = await Task.Run(() => (_db.GetAllRules(), _db.IsDriveLetterFallbackEnabled()), token);
            var scanResult = await _folderScanService.ScanWatchedFoldersAsync(watched, rules, token, driveFallback);

            _allFolderCandidates = scanResult.Candidates
                .Select(c => new ScanCandidateItem(c, NotifyFolderSelectionChanged))
                .ToList();
            ApplyFolderFilter();
            NotifyFolderSelectionChanged();

            if (_allFolderCandidates.Count == 0)
            {
                StatusMessage = scanResult.SkippedDuplicateCount > 0
                    ? $"No new games found ({scanResult.SkippedDuplicateCount} already in library)."
                    : "No new games found in watched folders.";
            }
            else
            {
                var exeSuffix = _allFolderCandidates.Count == 1 ? "" : "s";
                var notes = new List<string>();
                if (scanResult.SkippedDuplicateCount > 0)
                    notes.Add($"{scanResult.SkippedDuplicateCount} already tracked");
                if (scanResult.SkippedDirectoryCount > 0)
                    notes.Add($"{scanResult.SkippedDirectoryCount} unreadable folder{(scanResult.SkippedDirectoryCount == 1 ? "" : "s")} skipped");
                StatusMessage = notes.Count > 0
                    ? $"Found {_allFolderCandidates.Count} new executable{exeSuffix} ({string.Join(", ", notes)})."
                    : $"Found {_allFolderCandidates.Count} new executable{exeSuffix} in watched folders.";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Rescan failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts))
            {
                _scanCts = null;
                IsScanningFolder = false;
            }
            cts.Dispose();
        }
    }

    public async Task ScanFolderAsync(string folderPath)
    {
        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var token = cts.Token;

        SelectedFolderPath = folderPath;
        IsScanningFolder = true;
        StatusMessage = "Scanning folder...";
        try
        {
            var (existingRules, driveFallback) = await Task.Run(() => (_db.GetAllRules(), _db.IsDriveLetterFallbackEnabled()), token);
            var scanResult = await _folderScanService.ScanFolderAsync(folderPath, existingRules, token, driveFallback);

            _allFolderCandidates = scanResult.Candidates
                .Select(c => new ScanCandidateItem(c, NotifyFolderSelectionChanged))
                .ToList();
            ApplyFolderFilter();
            NotifyFolderSelectionChanged();

            var exeSuffix = _allFolderCandidates.Count == 1 ? "" : "s";
            var notes = new List<string>();
            if (scanResult.SkippedDuplicateCount > 0)
                notes.Add($"{scanResult.SkippedDuplicateCount} already tracked");
            if (scanResult.SkippedDirectoryCount > 0)
                notes.Add($"{scanResult.SkippedDirectoryCount} unreadable folder{(scanResult.SkippedDirectoryCount == 1 ? "" : "s")} skipped");
            StatusMessage = notes.Count > 0
                ? $"Found {_allFolderCandidates.Count} executable{exeSuffix} ({string.Join(", ", notes)})."
                : $"Found {_allFolderCandidates.Count} executable{exeSuffix}.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Scan failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts))
            {
                _scanCts = null;
                IsScanningFolder = false;
            }
            cts.Dispose();
        }
    }

    public async Task RefreshProcessesAsync()
    {
        _processCts?.Cancel();
        _processCts?.Dispose();
        var cts = new CancellationTokenSource();
        _processCts = cts;

        IsLoadingProcesses = true;
        try
        {
            var processes = await _runningProcessService.GetRunningProcessesAsync(cts.Token);
            _allProcessCandidates = processes
                .Select(p => new ProcessCandidateItem(p, NotifyProcessSelectionChanged))
                .ToList();

            ApplyProcessFilter();
            NotifyProcessSelectionChanged();
            RefreshActiveTitlesForExe();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Process scan failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_processCts, cts))
                IsLoadingProcesses = false;
        }
    }

    public async Task ApplyBrowsedExeAsync(string exePath)
    {
        ManualExePath = exePath;
        try
        {
            var metadata = await Task.Run(() => _metadataExtractor.Extract(exePath));
            if (string.IsNullOrWhiteSpace(ManualDisplayName))
                ManualDisplayName = metadata.DisplayName;
            if (string.IsNullOrWhiteSpace(ManualDeveloper) && !string.IsNullOrWhiteSpace(metadata.Developer))
                ManualDeveloper = metadata.Developer;
        }
        catch (Exception ex)
        {
            if (string.IsNullOrWhiteSpace(ManualDisplayName))
            {
                try
                {
                    var fallbackName = Path.GetFileNameWithoutExtension(exePath);
                    if (!string.IsNullOrWhiteSpace(fallbackName))
                        ManualDisplayName = fallbackName;
                }
                catch
                {
                }
            }

            StatusMessage = $"Could not read executable metadata: {ex.Message}";
        }
    }

    public void ApplyBrowsedFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return;

        ManualFolderPath = folderPath.Trim();
        if (string.IsNullOrWhiteSpace(ManualDisplayName))
        {
            var trimmed = Path.TrimEndingDirectorySeparator(ManualFolderPath);
            var folderName = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(folderName))
                ManualDisplayName = folderName;
        }
    }

    public void ApplyPickedWindow(string processName, string? executablePath, string windowTitle)
    {
        ManualRuleMode = RuleMatchMode.TitleRegex;
        ManualExeName = processName;
        if (!string.IsNullOrWhiteSpace(executablePath))
            ManualExePath = executablePath;
        SampleWindowTitle = windowTitle;

        var safeRegex = EmulatorPresets.BuildSafeTitleRegex(windowTitle, processName);
        ManualTitleRegex = safeRegex;

        var matchingPreset = EmulatorPresetOptions.FirstOrDefault(p =>
            p.ExeName is not null && string.Equals(p.ExeName, processName, StringComparison.OrdinalIgnoreCase));
        _selectedEmulatorPreset = matchingPreset ?? EmulatorPresetOptions[0];
        OnPropertyChanged(nameof(SelectedEmulatorPreset));

        if (string.IsNullOrWhiteSpace(ManualDisplayName))
        {
            string suggestedName;
            try
            {
                suggestedName = Regex.Unescape(safeRegex).Trim();
            }
            catch (ArgumentException)
            {
                suggestedName = windowTitle.Trim();
            }

            ManualDisplayName = string.IsNullOrWhiteSpace(suggestedName) ? windowTitle.Trim() : suggestedName;
        }

        RefreshActiveTitlesForExe();
        EvaluateRegexTest();
        StatusMessage = $"Picked window from {processName}.";
    }

    private void ApplyFolderFilter()
    {
        var query = FolderSearchQuery.Trim();
        IEnumerable<ScanCandidateItem> items = _allFolderCandidates;

        if (HideSteamInFolder)
            items = items.Where(i => !i.IsSteamPath);

        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(i =>
                i.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.ExePath.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        FilteredFolderCandidates.Clear();
        foreach (var item in items)
            FilteredFolderCandidates.Add(item);

        SelectAllVisibleFolderCommand.RaiseCanExecuteChanged();
    }

    private void ApplyProcessFilter()
    {
        var query = ProcessSearchQuery.Trim();
        IEnumerable<ProcessCandidateItem> items = _allProcessCandidates;

        if (HideSystemAndSteamProcesses)
            items = items.Where(i => !i.IsSystemPath && !i.IsSteamPath);

        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(i =>
                i.ExeName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.ExePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.PrimaryWindowTitle.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        FilteredProcesses.Clear();
        foreach (var item in items)
            FilteredProcesses.Add(item);
    }

    private void SelectAllVisibleFolder()
    {
        foreach (var item in FilteredFolderCandidates)
            item.IsSelected = true;
    }

    private void ClearFolderSelection()
    {
        foreach (var item in _allFolderCandidates)
            item.IsSelected = false;
    }

    private void NotifyFolderSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedFolderCount));
        OnPropertyChanged(nameof(AddSelectedFolderLabel));
        ClearFolderSelectionCommand.RaiseCanExecuteChanged();
        AddSelectedFolderCommand.RaiseCanExecuteChanged();
    }

    private void NotifyProcessSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedProcessCount));
        OnPropertyChanged(nameof(AddSelectedProcessesLabel));
        AddSelectedProcessesCommand.RaiseCanExecuteChanged();
    }

    private void UseSelectedProcessInEmulatorTab()
    {
        if (SelectedProcessItem is null)
            return;

        IsEmulatorMode = true;
        ManualExePath = SelectedProcessItem.ExePath;
        ManualExeName = SelectedProcessItem.ExeName.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(SelectedProcessItem.PrimaryWindowTitle))
            SampleWindowTitle = SelectedProcessItem.PrimaryWindowTitle;

        RefreshActiveTitlesForExe();
        SelectedTabIndex = 2;
    }

    private void RefreshActiveTitlesForExe()
    {
        ActiveTitlesForExe.Clear();
        var exeName = ManualExeName.Trim();
        if (!string.IsNullOrEmpty(exeName))
        {
            foreach (var proc in _allProcessCandidates)
            {
                if (string.Equals(proc.ExeName, exeName, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var title in proc.WindowTitles)
                    {
                        if (!ActiveTitlesForExe.Contains(title))
                            ActiveTitlesForExe.Add(title);
                    }
                }
            }
        }

        OnPropertyChanged(nameof(HasActiveTitlesForExe));
    }

    private void EvaluateRegexTest()
    {
        if (!IsEmulatorMode || string.IsNullOrWhiteSpace(ManualTitleRegex))
        {
            RegexTestResultText = string.Empty;
            RegexTestState = "None";
            return;
        }

        Regex compiled;
        try
        {
            compiled = new Regex(ManualTitleRegex, RegexValidator.RuleOptions, RegexValidator.DefaultTimeout);
        }
        catch (ArgumentException)
        {
            RegexTestResultText = "INVALID";
            RegexTestState = "Error";
            return;
        }

        if (string.IsNullOrEmpty(SampleWindowTitle))
        {
            RegexTestResultText = "READY";
            RegexTestState = "None";
            return;
        }

        try
        {
            if (compiled.IsMatch(SampleWindowTitle))
            {
                RegexTestResultText = "MATCH";
                RegexTestState = "Match";
            }
            else
            {
                RegexTestResultText = "NO MATCH";
                RegexTestState = "NoMatch";
            }
        }
        catch (RegexMatchTimeoutException)
        {
            RegexTestResultText = "TIMEOUT";
            RegexTestState = "Error";
        }
    }

    private async Task AddSelectedFolderAsync()
    {
        var selected = _allFolderCandidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        IsBusy = true;
        StatusMessage = $"Adding {selected.Count} game(s)...";
        try
        {
            var (added, skipped) = await InsertBatchWithIconsAsync(
                selected.Select(s => (s.DisplayName, s.Developer, s.ExePath, s.ExeName)).ToList());

            if (added > 0)
            {
                GamesAdded = true;
                var addedPaths = new HashSet<string>(
                    selected.Select(s => PathNormalizer.NormalizeExePath(s.ExePath)!),
                    StringComparer.OrdinalIgnoreCase);
                _allFolderCandidates.RemoveAll(c => addedPaths.Contains(PathNormalizer.NormalizeExePath(c.ExePath)!));
                ApplyFolderFilter();
                NotifyFolderSelectionChanged();
                StatusMessage = skipped > 0
                    ? $"Added {added} game(s) ({skipped} duplicate{(skipped == 1 ? "" : "s")} skipped)."
                    : $"Added {added} game(s).";
            }
            else
            {
                StatusMessage = "Selected executables were already registered.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Add failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task AddSelectedProcessesAsync()
    {
        var selected = _allProcessCandidates.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        IsBusy = true;
        StatusMessage = $"Adding {selected.Count} process(es)...";
        try
        {
            var items = await Task.Run(() =>
            {
                var list = new List<(string DisplayName, string? Developer, string ExePath, string ExeName)>(selected.Count);
                foreach (var proc in selected)
                {
                    var meta = _metadataExtractor.Extract(proc.ExePath);
                    list.Add((meta.DisplayName, meta.Developer, proc.ExePath, proc.ExeName));
                }

                return list;
            });

            var (added, skipped) = await InsertBatchWithIconsAsync(items);
            foreach (var proc in selected)
                proc.IsSelected = false;

            if (added > 0)
            {
                GamesAdded = true;
                StatusMessage = skipped > 0
                    ? $"Added {added} game(s) ({skipped} duplicate{(skipped == 1 ? "" : "s")} skipped)."
                    : $"Added {added} game(s).";
            }
            else
            {
                StatusMessage = "Selected processes were already registered.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Add failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task AddManualGameAsync()
    {
        var displayName = ManualDisplayName.Trim();
        var developer = string.IsNullOrWhiteSpace(ManualDeveloper) ? null : ManualDeveloper.Trim();
        var mode = ManualRuleMode;

        if (string.IsNullOrWhiteSpace(displayName))
        {
            StatusMessage = "Display Name is required.";
            return;
        }

        string? exePath;
        string exeName;
        string? titleRegex;

        if (mode == RuleMatchMode.Folder)
        {
            var folderPath = ManualFolderPath.Trim();
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                StatusMessage = "Game folder path is required for Folder mode.";
                return;
            }

            exePath = folderPath;
            exeName = PathNormalizer.NormalizeFolderDisplayName(folderPath);
            titleRegex = null;
        }
        else if (mode == RuleMatchMode.TitleRegex)
        {
            exePath = string.IsNullOrWhiteSpace(ManualExePath) ? null : ManualExePath.Trim();
            exeName = ManualExeName.Trim();
            titleRegex = ManualTitleRegex;

            if (string.IsNullOrWhiteSpace(exeName))
            {
                StatusMessage = "Executable name (e.g. rpcs3.exe) is required for Emulator / Title mode.";
                return;
            }

            if (string.IsNullOrWhiteSpace(titleRegex))
            {
                StatusMessage = "TitleRegex is required for Emulator / Title mode.";
                return;
            }
        }
        else
        {
            exePath = string.IsNullOrWhiteSpace(ManualExePath) ? null : ManualExePath.Trim();
            exeName = ManualExeName.Trim();
            titleRegex = null;

            if (string.IsNullOrWhiteSpace(exePath))
            {
                StatusMessage = "Executable path is required for Standard mode.";
                return;
            }

            if (string.IsNullOrWhiteSpace(exeName))
                exeName = Path.GetFileName(exePath);
        }

        IsBusy = true;
        try
        {
            if (mode == RuleMatchMode.Executable && !string.IsNullOrWhiteSpace(exePath))
            {
                var duplicate = await Task.Run(() =>
                {
                    var existingRules = _db.GetAllRules();
                    var driveFallback = _db.IsDriveLetterFallbackEnabled();
                    return LibraryFilter.IsExecutableTrackedByRules(exePath, existingRules, driveFallback);
                });
                if (duplicate)
                {
                    StatusMessage = "This executable is already registered in your library.";
                    return;
                }
            }

            var game = new Game
            {
                DisplayName = displayName,
                Developer = developer,
                ExePath = exePath,
                ExeName = exeName,
                TitleRegex = titleRegex,
                MatchMode = mode,
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            var gameId = await Task.Run(() => _db.InsertGame(game));

            if (mode != RuleMatchMode.Folder && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                var iconFile = await _iconCacheService.ExtractAndCacheIconAsync(exePath);
                if (iconFile is not null)
                {
                    await Task.Run(() =>
                    {
                        var inserted = _db.GetGameById(gameId);
                        if (inserted is not null)
                            _db.UpdateGame(inserted with { IconCachePath = iconFile });
                    });
                }
            }

            _daemonBridge.SignalConfigReload();
            GamesAdded = true;
            StatusMessage = $"Added '{displayName}'.";

            ManualDisplayName = string.Empty;
            ManualDeveloper = string.Empty;
            if (mode == RuleMatchMode.TitleRegex)
            {
                ManualTitleRegex = string.Empty;
            }
            else if (mode == RuleMatchMode.Folder)
            {
                ManualFolderPath = string.Empty;
            }
            else
            {
                ManualExePath = string.Empty;
                ManualExeName = string.Empty;
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Add failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<(int AddedCount, int SkippedCount)> InsertBatchWithIconsAsync(
        IReadOnlyList<(string DisplayName, string? Developer, string ExePath, string ExeName)> entries)
    {
        var (inserted, skipped) = await Task.Run(() =>
        {
            var existingRules = _db.GetAllRules();
            var driveFallback = _db.IsDriveLetterFallbackEnabled();
            var seenBatchPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenBatchRelPaths = driveFallback ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            var addedList = new List<(long GameId, string ExePath)>();
            var skippedCount = 0;
            var now = DateTimeOffset.UtcNow;

            foreach (var entry in entries)
            {
                var normalized = PathNormalizer.NormalizeExePath(entry.ExePath);
                if (normalized is null || !seenBatchPaths.Add(normalized))
                {
                    skippedCount++;
                    continue;
                }

                if (seenBatchRelPaths is not null)
                {
                    var rel = PathNormalizer.StripDriveLetter(normalized);
                    if (rel is not null && !seenBatchRelPaths.Add(rel))
                    {
                        skippedCount++;
                        continue;
                    }
                }

                if (LibraryFilter.IsExecutableTrackedByRules(normalized, existingRules, driveFallback))
                {
                    skippedCount++;
                    continue;
                }

                try
                {
                    var id = _db.InsertGame(new Game
                    {
                        DisplayName = entry.DisplayName,
                        Developer = entry.Developer,
                        ExePath = entry.ExePath,
                        ExeName = entry.ExeName,
                        CreatedAtUtc = now
                    });
                    addedList.Add((id, entry.ExePath));
                }
                catch
                {
                    skippedCount++;
                }
            }

            return (addedList, skippedCount);
        });

        if (inserted.Count == 0)
            return (0, skipped);

        var iconMap = await _iconCacheService.ExtractAndCacheBatchAsync(inserted);
        if (iconMap.Count > 0)
        {
            await Task.Run(() =>
            {
                foreach (var (gameId, iconFile) in iconMap)
                {
                    var game = _db.GetGameById(gameId);
                    if (game is not null)
                        _db.UpdateGame(game with { IconCachePath = iconFile });
                }
            });
        }

        _daemonBridge.SignalConfigReload();
        return (inserted.Count, skipped);
    }

    private HashSet<string> GetExistingNormalizedExePaths()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in _db.GetAllRules())
        {
            if (rule.TitleRegex is null && !string.IsNullOrWhiteSpace(rule.ExePath))
                set.Add(rule.ExePath);
        }

        return set;
    }

    public async Task InitializeSteamTabAsync()
    {
        if (_steamInitialized)
            return;
        _steamInitialized = true;

        if (string.IsNullOrWhiteSpace(SteamRootPath))
        {
            var detected = await Task.Run(SteamLocalImportService.DetectSteamInstallPath);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                SteamRootPath = detected;
                await ScanSteamAsync();
            }
            else
            {
                SteamEmptyTitle = "Steam installation not detected";
                SteamEmptySubtitle = "Click Browse... to select your local Steam folder, then click Scan.";
            }
        }
        else
        {
            await ScanSteamAsync();
        }
    }

    public async Task ScanSteamFromFolderAsync(string folderPath)
    {
        SteamRootPath = folderPath.Trim();
        _steamInitialized = true;
        await ScanSteamAsync();
    }

    public async Task ScanSteamAsync()
    {
        var root = SteamRootPath.Trim();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _allSteamCandidates.Clear();
            FilteredSteamCandidates.Clear();
            SteamAccounts.Clear();
            _selectedSteamAccount = null;
            OnPropertyChanged(nameof(SelectedSteamAccount));
            OnPropertyChanged(nameof(HasSteamAccounts));
            OnPropertyChanged(nameof(HasSteamCandidates));
            NotifySteamSelectionChanged();
            SteamEmptyTitle = "Steam folder not found";
            SteamEmptySubtitle = "Select a valid Steam installation directory containing steamapps\\libraryfolders.vdf.";
            StatusMessage = "Steam folder not found.";
            return;
        }

        _steamCts?.Cancel();
        var cts = new CancellationTokenSource();
        _steamCts = cts;
        var token = cts.Token;

        IsScanningSteam = true;
        StatusMessage = "Scanning local Steam libraries...";
        try
        {
            var previousAccountId = _selectedSteamAccount?.AccountId;

            var (accounts, chosenAccount, candidates) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var discoveredAccounts = SteamLocalImportService.DiscoverAccounts(root);
                var selectedAcct = discoveredAccounts.FirstOrDefault(a =>
                                       previousAccountId is not null &&
                                       string.Equals(a.AccountId, previousAccountId, StringComparison.Ordinal))
                                   ?? discoveredAccounts.FirstOrDefault();

                token.ThrowIfCancellationRequested();
                var scanned = SteamLocalImportService.ScanInstalledGames(root, selectedAcct, _db);
                return (discoveredAccounts, selectedAcct, scanned);
            }, token);

            token.ThrowIfCancellationRequested();

            SteamAccounts.Clear();
            foreach (var acct in accounts)
                SteamAccounts.Add(acct);
            _selectedSteamAccount = chosenAccount;
            OnPropertyChanged(nameof(SelectedSteamAccount));
            OnPropertyChanged(nameof(HasSteamAccounts));

            _allSteamCandidates = candidates
                .Select(c => new SteamCandidateItem(c, NotifySteamSelectionChanged))
                .ToList();

            ApplySteamFilter();
            NotifySteamSelectionChanged();

            if (_allSteamCandidates.Count == 0)
            {
                SteamEmptyTitle = "No installed Steam games found";
                SteamEmptySubtitle = "Check that your Steam libraries contain appmanifest_*.acf files and installed game folders.";
                StatusMessage = "No installed Steam games found.";
            }
            else
            {
                var newCount = _allSteamCandidates.Count(c => !c.AlreadyInTactus);
                var suffix = _allSteamCandidates.Count == 1 ? "" : "s";
                StatusMessage = $"Found {_allSteamCandidates.Count} Steam game{suffix} ({newCount} new).";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Steam scan failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_steamCts, cts))
            {
                _steamCts = null;
                IsScanningSteam = false;
            }
            cts.Dispose();
        }
    }

    private void ApplySelectedSteamAccountPlaytimes()
    {
        var map = _selectedSteamAccount?.PlaytimeMinutesByAppId;
        foreach (var item in _allSteamCandidates)
        {
            var minutes = 0;
            if (map is not null && map.TryGetValue(item.AppId, out var mins) && mins > 0)
                minutes = mins;
            item.UpdatePlaytimeMinutes(minutes);
        }
    }

    private void ApplySteamFilter()
    {
        var query = SteamSearchQuery.Trim();
        IEnumerable<SteamCandidateItem> items = _allSteamCandidates;

        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(i =>
                i.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.TargetPathText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.AppId.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        FilteredSteamCandidates.Clear();
        foreach (var item in items)
            FilteredSteamCandidates.Add(item);

        if (_allSteamCandidates.Count > 0 && FilteredSteamCandidates.Count == 0)
        {
            SteamEmptyTitle = "No matching Steam games";
            SteamEmptySubtitle = "Try a different search filter.";
        }

        OnPropertyChanged(nameof(HasSteamCandidates));
        SelectNewSteamCommand.RaiseCanExecuteChanged();
    }

    private void SelectNewSteam()
    {
        foreach (var item in FilteredSteamCandidates)
            item.IsSelected = !item.AlreadyInTactus;
    }

    private void ClearSteamSelection()
    {
        foreach (var item in _allSteamCandidates)
            item.IsSelected = false;
    }

    private void NotifySteamSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedSteamCount));
        OnPropertyChanged(nameof(ImportSelectedSteamLabel));
        ClearSteamSelectionCommand.RaiseCanExecuteChanged();
        ImportSelectedSteamCommand.RaiseCanExecuteChanged();
        SelectNewSteamCommand.RaiseCanExecuteChanged();
    }

    private async Task ImportSelectedSteamAsync()
    {
        var selected = _allSteamCandidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        IsBusy = true;
        StatusMessage = $"Importing {selected.Count} Steam game(s)...";
        try
        {
            var requests = selected
                .Select(s => new SteamGameImportRequest
                {
                    Candidate = s.Candidate,
                    UpdateExistingOffsetIfPresent = ImportSteamPlaytimeAsOffset
                })
                .ToList();

            var importOffset = ImportSteamPlaytimeAsOffset;
            var addTag = TagSteamImportedGames;

            var result = await Task.Run(() =>
                SteamLocalImportService.ImportSelectedGames(_db, requests, importOffset, addTag));

            if (result.ImportedExecutables.Count > 0)
            {
                var iconInput = result.ImportedExecutables
                    .Select(e => (e.GameId, e.ExePath))
                    .ToList();
                var iconMap = await _iconCacheService.ExtractAndCacheBatchAsync(iconInput);
                if (iconMap.Count > 0)
                {
                    await Task.Run(() =>
                    {
                        foreach (var (gameId, iconFile) in iconMap)
                        {
                            var game = _db.GetGameById(gameId);
                            if (game is not null)
                                _db.UpdateGame(game with { IconCachePath = iconFile });
                        }
                    });
                }
            }

            if (result.ImportedCount > 0 || result.UpdatedCount > 0)
            {
                GamesAdded = true;
                _daemonBridge.SignalConfigReload();
            }

            await ScanSteamAsync();

            var parts = new List<string>();
            if (result.ImportedCount > 0)
                parts.Add($"Imported {result.ImportedCount} Steam game{(result.ImportedCount == 1 ? "" : "s")}");
            if (result.UpdatedCount > 0)
                parts.Add($"updated {result.UpdatedCount} offset{(result.UpdatedCount == 1 ? "" : "s")}");
            if (parts.Count == 0)
                parts.Add("No changes applied");

            StatusMessage = string.Join(", ", parts) + ".";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Steam import failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _processCts?.Cancel();
        _processCts?.Dispose();
        _steamCts?.Cancel();
        _steamCts?.Dispose();
    }
}

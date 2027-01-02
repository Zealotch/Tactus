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
                else if (IsOverviewSelected && IsOverviewAnnualTab)
                    _ = LoadAnnualRecapAsync();
                else if (IsOverviewSelected && IsOverviewCalendarTab)
                    _ = LoadCalendarAsync();
            }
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


    private void RefreshSidebarListKeepingCurrentDossier()
    {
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
        _preserveSelectionDuringListRefresh = true;
        try
        {
            FilteredGames.Clear();
            foreach (var item in ordered)
                FilteredGames.Add(item);
        }
        finally
        {
            _preserveSelectionDuringListRefresh = false;
        }

        OnPropertyChanged(nameof(HasFilteredGames));
        OnPropertyChanged(nameof(HasNoFilterMatches));
        OnPropertyChanged(nameof(LibrarySummaryText));
    }

    public async Task SetGameStatusFromContextMenuAsync(long gameId, GameStatus status)
    {
        var item = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (item is null)
            return;

        var current = item.Game;
        if (current.Status == status)
            return;

        var completedAt = status == GameStatus.Completed
            ? (current.CompletedAtUtc ?? DateTimeOffset.UtcNow)
            : (DateTimeOffset?)null;
        var updated = current with { Status = status, CompletedAtUtc = completedAt };

        try
        {
            await Task.Run(() => _db.UpdateGame(updated));
            if (_isDisposed)
                return;

            var refreshed = await Task.Run(() => _db.GetGameById(gameId)) ?? updated;
            item.UpdateGame(refreshed);
            _daemonBridge.SignalConfigReload();

            if (SelectedGameItem?.Id == gameId)
            {
                _isLoadingDetail = true;
                try
                {
                    EditStatus = refreshed.Status;
                    UpdateCompletedAtBadge(refreshed);
                }
                finally
                {
                    _isLoadingDetail = false;
                }
                NotifyDossierAutoSaved();
            }

            RefreshSidebarListKeepingCurrentDossier();
            if (IsOverviewSelected && IsOverviewHallOfFameTab)
                _ = LoadHallOfFameAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update status: {ex.Message}";
        }
    }

    public async Task ToggleGameTrackingPausedFromContextMenuAsync(long gameId)
    {
        var item = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (item is null)
            return;

        var nextPaused = !item.IsTrackingPaused;
        try
        {
            await Task.Run(() => _db.SetGameTrackingPaused(gameId, nextPaused));
            if (_isDisposed)
                return;

            var updated = item.Game with { IsTrackingPaused = nextPaused };
            item.UpdateGame(updated);
            _daemonBridge.SignalConfigReload();

            if (SelectedGameItem?.Id == gameId)
            {
                IsSelectedTrackingPaused = nextPaused;
                NotifyDossierAutoSaved();
            }

            StatusMessage = nextPaused
                ? $"Tracking paused for {item.DisplayName}."
                : $"Tracking resumed for {item.DisplayName}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update tracking state: {ex.Message}";
        }
    }

    public async Task ToggleGameHiddenFromContextMenuAsync(long gameId)
    {
        var item = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (item is null)
            return;

        var nextHidden = !item.IsHidden;
        var updated = item.Game with { IsHidden = nextHidden };

        try
        {
            await Task.Run(() => _db.UpdateGame(updated));
            if (_isDisposed)
                return;

            item.UpdateGame(updated);
            _daemonBridge.SignalConfigReload();

            bool isCurrentlyOpen = !IsOverviewSelected && SelectedGameItem?.Id == gameId;
            if (PlaytimeOffsetCalculator.ShouldNavigateToOverviewAfterHide(
                isCurrentlyOpenInDossier: isCurrentlyOpen,
                isNowHidden: nextHidden,
                showHiddenChecked: ShowHidden,
                triggeredFromSidebarContextMenu: true))
            {
                SelectOverview();
                RefreshSidebarListKeepingCurrentDossier();
            }
            else
            {
                if (SelectedGameItem?.Id == gameId)
                {
                    _isLoadingDetail = true;
                    try
                    {
                        EditIsHidden = nextHidden;
                    }
                    finally
                    {
                        _isLoadingDetail = false;
                    }
                    NotifyDossierAutoSaved();
                }

                RefreshSidebarListKeepingCurrentDossier();
            }

            if (IsOverviewSelected)
            {
                _ = LoadOverviewAsync();
                if (IsOverviewHallOfFameTab)
                    _ = LoadHallOfFameAsync();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not update hidden state: {ex.Message}";
        }
    }

    public void OpenInstallFolderForGame(long gameId)
    {
        var item = _allGames.FirstOrDefault(g => g.Id == gameId);
        var path = item?.Game.ExePath;
        if (string.IsNullOrWhiteSpace(path))
            return;

        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusMessage = "Install folder not found on disk.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open folder: {ex.Message}";
        }
    }

    public async Task DeleteGameByIdAsync(long gameId)
    {
        var item = _allGames.FirstOrDefault(g => g.Id == gameId);
        if (item is null)
            return;

        var target = item.Game;
        var keepSelectedId = SelectedGameItem is not null && SelectedGameItem.Id != gameId
            ? SelectedGameItem.Id
            : (long?)null;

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
            await RefreshAsync(keepSelectedId);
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

        ShowToast($"Filtered library by tag: {trimmed}");
    }

    public int SelectedGamesCount => _selectedGames.Count;
    public bool HasBulkSelection => _selectedGames.Count > 1;
    public string BulkSelectionLabel => $"{_selectedGames.Count} selected";
    public bool BulkShouldUnhide => _selectedGames.Count > 0 && _selectedGames.All(static g => g.IsHidden);
    public string BulkHideActionLabel => BulkShouldUnhide ? "Unhide" : "Hide";

    public bool IsBulkTagInputVisible
    {
        get => _isBulkTagInputVisible;
        set => SetProperty(ref _isBulkTagInputVisible, value);
    }

    public string BulkTagInput
    {
        get => _bulkTagInput;
        set
        {
            if (SetProperty(ref _bulkTagInput, value))
                ApplyBulkTagCommand.RaiseCanExecuteChanged();
        }
    }

    public void UpdateSelectedGames(IReadOnlyList<GameListItemViewModel> selectedItems)
    {
        _selectedGames = selectedItems.ToList();
        if (_selectedGames.Count <= 1)
        {
            IsBulkTagInputVisible = false;
            BulkTagInput = string.Empty;
        }

        OnPropertyChanged(nameof(SelectedGamesCount));
        OnPropertyChanged(nameof(HasBulkSelection));
        OnPropertyChanged(nameof(BulkSelectionLabel));
        OnPropertyChanged(nameof(BulkShouldUnhide));
        OnPropertyChanged(nameof(BulkHideActionLabel));
        BulkSetStatusCommand.RaiseCanExecuteChanged();
        BulkToggleHiddenCommand.RaiseCanExecuteChanged();
        ToggleBulkTagInputCommand.RaiseCanExecuteChanged();
        ApplyBulkTagCommand.RaiseCanExecuteChanged();
        ClearBulkSelectionCommand.RaiseCanExecuteChanged();
    }

    private async Task BulkSetStatusParameterAsync(object? parameter)
    {
        GameStatus status;
        if (parameter is GameStatus s)
            status = s;
        else if (parameter is string raw && Enum.TryParse<GameStatus>(raw, ignoreCase: true, out var parsed))
            status = parsed;
        else
            return;

        await BulkUpdateStatusAsync(status);
    }

    public async Task BulkUpdateStatusAsync(GameStatus status)
    {
        var ids = _selectedGames.Select(static g => g.Id).Distinct().ToList();
        if (ids.Count == 0)
            return;

        IsBusy = true;
        try
        {
            var updated = await Task.Run(() => _db.BulkUpdateStatus(ids, status));
            BulkSelectionClearRequested?.Invoke(this, EventArgs.Empty);
            await RefreshAsync(SelectedGameItem?.Id);
            StatusMessage = $"Updated {updated} {(updated == 1 ? "game" : "games")}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Bulk status update failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplyBulkTagAsync()
    {
        var tag = BulkTagInput.Trim();
        var ids = _selectedGames.Select(static g => g.Id).Distinct().ToList();
        if (ids.Count == 0 || string.IsNullOrWhiteSpace(tag))
            return;

        IsBusy = true;
        try
        {
            var updated = await Task.Run(() => _db.BulkAddTag(ids, tag));
            IsBulkTagInputVisible = false;
            BulkTagInput = string.Empty;
            BulkSelectionClearRequested?.Invoke(this, EventArgs.Empty);
            await RefreshAsync(SelectedGameItem?.Id);
            StatusMessage = $"Updated {updated} {(updated == 1 ? "game" : "games")}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Bulk tag update failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task BulkToggleHiddenAsync()
    {
        var ids = _selectedGames.Select(static g => g.Id).Distinct().ToList();
        if (ids.Count == 0)
            return;

        var targetHidden = !BulkShouldUnhide;
        IsBusy = true;
        try
        {
            var updated = await Task.Run(() => _db.BulkSetHidden(ids, targetHidden));
            BulkSelectionClearRequested?.Invoke(this, EventArgs.Empty);
            await RefreshAsync(SelectedGameItem?.Id);
            StatusMessage = $"Updated {updated} {(updated == 1 ? "game" : "games")}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Bulk visibility update failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

}

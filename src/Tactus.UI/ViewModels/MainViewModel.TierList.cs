using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.ViewModels;

public sealed partial class MainViewModel
{
    public TierListOptionViewModel? SelectedTierList
    {
        get => _selectedTierList;
        set
        {
            if (SetProperty(ref _selectedTierList, value))
            {
                OnPropertyChanged(nameof(HasSelectedTierList));
                OnPropertyChanged(nameof(CanDeleteSelectedTierList));
                OnPropertyChanged(nameof(TierListSummaryText));
                if (!_suppressTierListReload && value is not null)
                    _ = LoadSelectedTierListDetailAsync(value.Id);
            }
        }
    }

    public bool HasSelectedTierList => _selectedTierList is not null;
    public bool CanDeleteSelectedTierList => _selectedTierList is not null && TierLists.Count > 1;
    public bool HasUnrankedTierGames => UnrankedTierGames.Count > 0;
    public string TierPoolEmptyMessage
    {
        get
        {
            if (_allGames.Count == 0)
                return "Add games to your library to rank them in tiers.";
            if (!string.IsNullOrWhiteSpace(_tierPoolSearchText) || _tierPoolFilterMode != TierPoolFilterMode.All)
                return "No unranked games match this filter.";
            return "All matching library games are ranked! Drag any tile back here to unrank it.";
        }
    }
    public string TierListSummaryText
    {
        get
        {
            var ranked = TierRows.Sum(static r => r.Games.Count);
            return ranked == 1 ? "1 ranked game" : $"{ranked} ranked games";
        }
    }

    public string TierPoolSearchText
    {
        get => _tierPoolSearchText;
        set
        {
            if (SetProperty(ref _tierPoolSearchText, value))
                RebuildUnrankedTierGames();
        }
    }

    public TierPoolFilterMode TierPoolFilterMode
    {
        get => _tierPoolFilterMode;
        set
        {
            if (SetProperty(ref _tierPoolFilterMode, value))
            {
                OnPropertyChanged(nameof(IsTierPoolFilterAll));
                OnPropertyChanged(nameof(IsTierPoolFilterCompleted));
                OnPropertyChanged(nameof(IsTierPoolFilterPlayed));
                RebuildUnrankedTierGames();
            }
        }
    }

    public bool IsTierPoolFilterAll => _tierPoolFilterMode == TierPoolFilterMode.All;
    public bool IsTierPoolFilterCompleted => _tierPoolFilterMode == TierPoolFilterMode.Completed;
    public bool IsTierPoolFilterPlayed => _tierPoolFilterMode == TierPoolFilterMode.Played;

    public bool TierPoolIncludeHidden
    {
        get => _tierPoolIncludeHidden;
        set
        {
            if (SetProperty(ref _tierPoolIncludeHidden, value))
                RebuildUnrankedTierGames();
        }
    }

    private void SetTierPoolFilter(object? parameter)
    {
        var mode = parameter switch
        {
            TierPoolFilterMode m => m,
            string s when s.Equals("Completed", StringComparison.OrdinalIgnoreCase) => TierPoolFilterMode.Completed,
            string s when s.Equals("Played", StringComparison.OrdinalIgnoreCase) => TierPoolFilterMode.Played,
            _ => TierPoolFilterMode.All
        };

        TierPoolFilterMode = mode;
    }

    private void NotifyTierListAutoSaved() => TierListAutoSaved?.Invoke(this, EventArgs.Empty);

    public async Task LoadTierListsAsync(long? selectListId = null)
    {
        _tierListCts?.Cancel();
        var cts = new CancellationTokenSource();
        _tierListCts = cts;
        var token = cts.Token;

        var preferredId = selectListId ?? _selectedTierList?.Id;

        try
        {
            var lists = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var existing = _db.GetAllTierLists();
                if (existing.Count == 0)
                {
                    var created = _db.CreateTierList("My Library Tier List");
                    return (IReadOnlyList<TierListRecord>)[created];
                }

                return existing;
            }, token);

            if (token.IsCancellationRequested)
                return;

            _suppressTierListReload = true;
            try
            {
                TierLists.Clear();
                TierListOptionViewModel? target = null;
                foreach (var rec in lists)
                {
                    var opt = new TierListOptionViewModel(rec);
                    TierLists.Add(opt);
                    if (preferredId.HasValue && rec.Id == preferredId.Value)
                        target = opt;
                }

                SelectedTierList = target ?? TierLists.FirstOrDefault();
                OnPropertyChanged(nameof(CanDeleteSelectedTierList));
            }
            finally
            {
                _suppressTierListReload = false;
            }

            if (SelectedTierList is not null)
                await LoadSelectedTierListDetailAsync(SelectedTierList.Id, token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading tier lists: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_tierListCts, cts))
                _tierListCts = null;
            cts.Dispose();
        }
    }

    private async Task LoadSelectedTierListDetailAsync(long tierListId, CancellationToken externalToken = default)
    {
        try
        {
            var detail = await Task.Run(() =>
            {
                externalToken.ThrowIfCancellationRequested();
                return _db.GetTierListDetail(tierListId);
            }, externalToken);

            if (externalToken.IsCancellationRequested || detail is null || SelectedTierList?.Id != tierListId)
                return;

            var gamesById = _allGames.ToDictionary(static g => g.Id);

            TierRows.Clear();
            var rowsByKey = new Dictionary<string, TierRowViewModel>(StringComparer.OrdinalIgnoreCase);
            foreach (var def in detail.List.Tiers)
            {
                var row = new TierRowViewModel(def);
                TierRows.Add(row);
                rowsByKey[def.Key] = row;
            }

            foreach (var entry in detail.Entries.OrderBy(static e => e.SortOrder).ThenBy(static e => e.Id))
            {
                if (!gamesById.TryGetValue(entry.GameId, out var gameItem))
                    continue;
                if (!rowsByKey.TryGetValue(entry.TierKey, out var row))
                    continue;

                row.Games.Add(new TierGameTileViewModel(gameItem, row.Key));
            }

            foreach (var row in TierRows)
                row.NotifyCountChanged();

            RebuildUnrankedTierGames();
            OnPropertyChanged(nameof(TierListSummaryText));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed loading tier list: {ex.Message}";
        }
    }

    public void RebuildUnrankedTierGames()
    {
        var rankedIds = new HashSet<long>();
        foreach (var row in TierRows)
        {
            foreach (var tile in row.Games)
                rankedIds.Add(tile.GameId);
        }

        var query = _tierPoolSearchText?.Trim() ?? string.Empty;
        var items = _allGames
            .Where(g => !rankedIds.Contains(g.Id))
            .Where(g => _tierPoolIncludeHidden || !g.IsHidden)
            .Where(g => _tierPoolFilterMode switch
            {
                TierPoolFilterMode.Completed => g.Status == GameStatus.Completed,
                TierPoolFilterMode.Played => g.TotalSeconds > 0,
                _ => true
            })
            .Where(g => string.IsNullOrEmpty(query) ||
                        g.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(g.Developer) && g.Developer.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(static g => g.TotalSeconds)
            .ThenBy(static g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        UnrankedTierGames.Clear();
        foreach (var game in items)
            UnrankedTierGames.Add(new TierGameTileViewModel(game, tierKey: null));

        OnPropertyChanged(nameof(HasUnrankedTierGames));
        OnPropertyChanged(nameof(TierPoolEmptyMessage));
    }

    public async Task CreateTierListAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            var created = await Task.Run(() => _db.CreateTierList(name.Trim()));
            await LoadTierListsAsync(selectListId: created.Id);
            NotifyTierListAutoSaved();
            ShowToast($"Created tier list '{created.Name}'.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to create tier list: {ex.Message}";
        }
    }

    public async Task RenameSelectedTierListAsync(string newName)
    {
        if (SelectedTierList is null || string.IsNullOrWhiteSpace(newName))
            return;

        var listId = SelectedTierList.Id;
        var trimmed = newName.Trim();
        try
        {
            var ok = await Task.Run(() => _db.RenameTierList(listId, trimmed));
            if (!ok)
                return;

            SelectedTierList.Name = trimmed;
            SelectedTierList.Record = SelectedTierList.Record with { Name = trimmed };
            NotifyTierListAutoSaved();
            ShowToast("Tier list renamed.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to rename tier list: {ex.Message}";
        }
    }

    public async Task DeleteSelectedTierListAsync()
    {
        if (SelectedTierList is null || TierLists.Count <= 1)
            return;

        var id = SelectedTierList.Id;
        var name = SelectedTierList.Name;
        try
        {
            await Task.Run(() => _db.DeleteTierList(id));
            await LoadTierListsAsync();
            ShowToast($"Deleted '{name}'.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to delete tier list: {ex.Message}";
        }
    }

    public async Task SaveTierRowLabelAsync(TierRowViewModel row, string? rawLabel)
    {
        if (SelectedTierList is null)
        {
            row.CancelEditLabel();
            return;
        }

        var cleaned = string.IsNullOrWhiteSpace(rawLabel) ? row.Key : rawLabel.Trim();
        if (cleaned.Length > 24)
            cleaned = cleaned[..24];

        if (string.Equals(cleaned, row.Label, StringComparison.Ordinal))
        {
            row.CancelEditLabel();
            return;
        }

        row.ApplyLabel(cleaned);
        var listId = SelectedTierList.Id;
        var definitions = TierRows.Select(static r => r.ToDefinition()).ToList();

        try
        {
            await Task.Run(() => _db.UpdateTierListMetadata(listId, definitions));
            if (SelectedTierList?.Id == listId)
                SelectedTierList.Record = SelectedTierList.Record with { Tiers = definitions };
            NotifyTierListAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save tier label: {ex.Message}";
        }
    }

    public async Task MoveGameToTierAsync(long gameId, string targetTierKey, long? insertBeforeGameId = null)
    {
        if (SelectedTierList is null)
            return;

        var targetRow = TierRows.FirstOrDefault(r => string.Equals(r.Key, targetTierKey, StringComparison.OrdinalIgnoreCase));
        if (targetRow is null)
            return;

        if (insertBeforeGameId.HasValue && insertBeforeGameId.Value == gameId)
            return;

        TierGameTileViewModel? tile = null;
        foreach (var row in TierRows)
        {
            var existing = row.Games.FirstOrDefault(g => g.GameId == gameId);
            if (existing is not null)
            {
                row.Games.Remove(existing);
                row.NotifyCountChanged();
                tile = existing;
                break;
            }
        }

        if (tile is null)
        {
            var unranked = UnrankedTierGames.FirstOrDefault(g => g.GameId == gameId);
            if (unranked is not null)
            {
                tile = unranked;
            }
            else
            {
                var gameVm = _allGames.FirstOrDefault(g => g.Id == gameId);
                if (gameVm is null)
                    return;
                tile = new TierGameTileViewModel(gameVm, targetRow.Key);
            }
        }

        tile.TierKey = targetRow.Key;

        int insertIndex = targetRow.Games.Count;
        if (insertBeforeGameId.HasValue)
        {
            for (int i = 0; i < targetRow.Games.Count; i++)
            {
                if (targetRow.Games[i].GameId == insertBeforeGameId.Value)
                {
                    insertIndex = i;
                    break;
                }
            }
        }

        targetRow.Games.Insert(insertIndex, tile);
        targetRow.NotifyCountChanged();
        RebuildUnrankedTierGames();
        OnPropertyChanged(nameof(TierListSummaryText));

        await PersistCurrentTierEntriesAsync();
    }

    public async Task UnrankGameFromTierAsync(long gameId)
    {
        if (SelectedTierList is null)
            return;

        bool removed = false;
        foreach (var row in TierRows)
        {
            var existing = row.Games.FirstOrDefault(g => g.GameId == gameId);
            if (existing is not null)
            {
                row.Games.Remove(existing);
                row.NotifyCountChanged();
                removed = true;
                break;
            }
        }

        if (!removed)
            return;

        RebuildUnrankedTierGames();
        OnPropertyChanged(nameof(TierListSummaryText));
        await PersistCurrentTierEntriesAsync();
    }

    private async Task PersistCurrentTierEntriesAsync()
    {
        if (SelectedTierList is null)
            return;

        var listId = SelectedTierList.Id;
        var entries = new List<(long GameId, string TierKey, int SortOrder)>();
        foreach (var row in TierRows)
        {
            for (int i = 0; i < row.Games.Count; i++)
                entries.Add((row.Games[i].GameId, row.Key, i));
        }

        try
        {
            await Task.Run(() => _db.SaveTierListEntries(listId, entries));
            NotifyTierListAutoSaved();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to save tier list: {ex.Message}";
        }
    }

    public (string ListName, IReadOnlyList<TierCardRowEntry> Rows)? BuildTierListExportData()
    {
        if (SelectedTierList is null)
            return null;

        var rows = TierRows
            .Select(r => new TierCardRowEntry(
                r.Key,
                r.Label,
                r.ColorHex,
                r.Games.Select(g => new TierCardGameEntry(g.GameId, g.DisplayName, g.Icon)).ToList()))
            .ToList();

        return (SelectedTierList.Name, rows);
    }

    public BitmapSource? RenderCurrentTierListCardBitmap()
    {
        var data = BuildTierListExportData();
        if (data is null)
            return null;

        var exporter = new TierListCardExporter();
        var emblem = IconCacheService.TryLoadAppEmblem();
        return exporter.RenderTierListBitmap(data.Value.ListName, data.Value.Rows, emblem);
    }

    public void ExportCurrentTierListPng(string targetPath)
    {
        var data = BuildTierListExportData();
        if (data is null)
            return;

        var exporter = new TierListCardExporter();
        var emblem = IconCacheService.TryLoadAppEmblem();
        exporter.ExportPng(data.Value.ListName, data.Value.Rows, emblem, targetPath);
    }

    public string GetSuggestedTierListExportFileName()
    {
        var raw = SelectedTierList?.Name ?? "Tier-List";
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(safe))
            safe = "Tier-List";

        return $"Tactus-TierList-{safe}.png";
    }
}

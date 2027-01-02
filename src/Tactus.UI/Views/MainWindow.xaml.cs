using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Tactus.UI.Helpers;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class MainWindow : Window
{
    private static readonly Duration TransitionDuration = new(TimeSpan.FromMilliseconds(110));
    private static readonly CubicEase TransitionEase = new() { EasingMode = EasingMode.EaseOut };

    private readonly MainViewModel _viewModel;
    private readonly WindowPlacementService _windowPlacementService;
    private readonly bool _autoStartDaemon;
    private bool _pendingMaximize;
    private string _lastTransitionKey = string.Empty;

    public MainWindow(MainViewModel viewModel, WindowPlacementService windowPlacementService, bool autoStartDaemon = true)
    {
        InitializeComponent();
        WindowMaximizeHelper.Attach(this);
        _viewModel = viewModel;
        _windowPlacementService = windowPlacementService;
        _autoStartDaemon = autoStartDaemon;
        DataContext = _viewModel;

        RestoreSavedPlacement();
        SourceInitialized += Window_SourceInitialized;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.BulkSelectionClearRequested += ViewModel_BulkSelectionClearRequested;
    }

    private void RestoreSavedPlacement()
    {
        var saved = _windowPlacementService.LoadValidated(MinWidth, MinHeight);
        if (saved is null)
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = saved.Width;
        Height = saved.Height;
        _pendingMaximize = saved.IsMaximized;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        SourceInitialized -= Window_SourceInitialized;
        if (_pendingMaximize)
        {
            _pendingMaximize = false;
            WindowState = WindowState.Maximized;
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateMaximizedChromePadding();
        await _viewModel.InitializeAsync(_autoStartDaemon);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _viewModel.FlushPendingDossierSavesSync();
        _windowPlacementService.Save(this);
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.BulkSelectionClearRequested -= ViewModel_BulkSelectionClearRequested;
        _viewModel.StopLiveTimer();
    }

    private void ViewModel_BulkSelectionClearRequested(object? sender, EventArgs e)
    {
        ClearLibraryMultiSelection();
    }

    private void ClearLibraryMultiSelection()
    {
        if (LibraryListBox is null)
            return;

        if (_viewModel.IsOverviewSelected)
        {
            LibraryListBox.SelectedItems.Clear();
            _viewModel.UpdateSelectedGames([]);
            return;
        }

        var current = _viewModel.SelectedGameItem;
        LibraryListBox.SelectedItems.Clear();
        if (current is not null && LibraryListBox.Items.Contains(current))
            LibraryListBox.SelectedItem = current;
        _viewModel.UpdateSelectedGames(current is not null ? [current] : []);
    }

    private void LibraryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LibraryListBox is null)
            return;

        var selected = LibraryListBox.SelectedItems.OfType<GameListItemViewModel>().ToList();
        _viewModel.UpdateSelectedGames(selected);
    }

    private void LibraryListBoxItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: GameListItemViewModel item } container)
            return;

        // Prevent ListBox from changing active navigation/selection on right-click.
        e.Handled = true;
        if (LibraryListBox.TryFindResource("SidebarGameContextMenu") is ContextMenu menu)
        {
            menu.DataContext = item;
            menu.PlacementTarget = container;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
    }

    private async void SidebarSetStatus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: GameListItemViewModel item, Tag: string rawStatus })
            return;

        if (Enum.TryParse<Tactus.Core.GameStatus>(rawStatus, ignoreCase: true, out var status))
            await _viewModel.SetGameStatusFromContextMenuAsync(item.Id, status);
    }

    private async void SidebarToggleTracking_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GameListItemViewModel item })
            await _viewModel.ToggleGameTrackingPausedFromContextMenuAsync(item.Id);
    }

    private async void SidebarToggleHidden_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GameListItemViewModel item })
            await _viewModel.ToggleGameHiddenFromContextMenuAsync(item.Id);
    }

    private async void SidebarAdjustPlaytime_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: GameListItemViewModel item })
            return;

        var recordedSeconds = Math.Max(0L, item.TotalSeconds - item.Game.ManualOffsetSeconds);
        var dialog = new AdjustPlaytimeDialog(item.DisplayName, recordedSeconds, item.Game.ManualOffsetSeconds)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            await _viewModel.AdjustGamePlaytimeAsync(item.Id, dialog.ResultManualOffsetSeconds);
    }

    private void SidebarOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GameListItemViewModel item })
            _viewModel.OpenInstallFolderForGame(item.Id);
    }

    private void SidebarExportGameCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GameListItemViewModel item })
            ExportGameCardFor(item.Id, item.DisplayName);
    }

    private void SidebarCopyGameCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GameListItemViewModel item })
            CopyGameCardFor(item.Id);
    }

    private void SidebarCompareVs_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: GameListItemViewModel item })
            OpenCompareVsDialog(item.Id);
    }

    private async void SidebarDeleteGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: GameListItemViewModel item })
            return;

        var confirmed = TactusMessageDialog.ShowConfirm(
            this,
            "Confirm Delete",
            $"Delete '{item.DisplayName}'?\n\nAll recorded playtime sessions for this game will also be permanently deleted.",
            confirmText: "Delete Game",
            cancelText: "Cancel",
            isDestructive: true);

        if (confirmed)
            await _viewModel.DeleteGameByIdAsync(item.Id);
    }

    private void BulkStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (BulkStatusButton.ContextMenu is not null)
        {
            BulkStatusButton.ContextMenu.DataContext = _viewModel;
            BulkStatusButton.ContextMenu.PlacementTarget = BulkStatusButton;
            BulkStatusButton.ContextMenu.Placement = PlacementMode.Top;
            BulkStatusButton.ContextMenu.IsOpen = true;
        }
    }

    private async void BulkTagBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await _viewModel.ApplyBulkTagAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.IsBulkTagInputVisible = false;
            _viewModel.BulkTagInput = string.Empty;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        if (e.PropertyName == nameof(MainViewModel.IsOverviewSelected) && _viewModel.IsOverviewSelected)
            ClearLibraryMultiSelection();

        if (e.PropertyName is nameof(MainViewModel.IsOverviewSelected)
            or nameof(MainViewModel.SelectedOverviewTab)
            or nameof(MainViewModel.SelectedGameItem))
        {
            TriggerActivePanelFade();
        }
    }

    private void TriggerActivePanelFade()
    {
        UIElement? target;
        string key;

        if (_viewModel.IsOverviewSelected)
        {
            if (_viewModel.IsOverviewHallOfFameTab)
            {
                target = OverviewControl.HallOfFamePanel;
                key = "overview:halloffame";
            }
            else if (_viewModel.IsOverviewCalendarTab)
            {
                target = OverviewControl.CalendarPanel;
                key = "overview:calendar";
            }
            else if (_viewModel.IsOverviewAnnualTab)
            {
                target = OverviewControl.AnnualPanel;
                key = "overview:annual";
            }
            else if (_viewModel.IsOverviewRecapTab)
            {
                target = OverviewControl.RecapPanel;
                key = "overview:recap";
            }
            else
            {
                target = OverviewControl.ActivityPanel;
                key = "overview:activity";
            }
        }
        else if (_viewModel.HasSelectedGame)
        {
            target = GameDossierControl.DossierPanel;
            key = $"dossier:{_viewModel.SelectedGameItem?.Id}";
        }
        else
        {
            return;
        }

        if (string.Equals(_lastTransitionKey, key, StringComparison.Ordinal))
            return;

        _lastTransitionKey = key;
        var anim = new DoubleAnimation(0.82, 1.0, TransitionDuration)
        {
            EasingFunction = TransitionEase
        };
        target.BeginAnimation(OpacityProperty, anim);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsActive)
            return;

        var modifiers = Keyboard.Modifiers;

        if (modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            if (_viewModel.HasGames)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && e.Key == Key.N)
        {
            e.Handled = true;
            _ = OpenAddGamesDialogAsync(0);
            return;
        }

        if (modifiers == ModifierKeys.None && e.Key == Key.F2)
        {
            if (!_viewModel.IsOverviewSelected &&
                _viewModel.HasSelectedGame &&
                Keyboard.FocusedElement is not TextBox)
            {
                GameDossierControl.BeginTitleInlineEdit();
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.None && e.Key == Key.Escape)
        {
            if (Keyboard.FocusedElement is TextBox focusedTextBox && !ReferenceEquals(focusedTextBox, SearchBox))
                return;

            if (_viewModel.HasBulkSelection)
            {
                ClearLibraryMultiSelection();
                e.Handled = true;
                return;
            }

            if (_viewModel.HasAnyActiveFilter)
            {
                _viewModel.ClearAllFilters();
                e.Handled = true;
            }

            return;
        }

        if ((modifiers == ModifierKeys.None && e.Key == Key.F5) ||
            (modifiers == ModifierKeys.Control && e.Key == Key.R))
        {
            if (_viewModel.RefreshCommand.CanExecute(null))
            {
                _viewModel.RefreshCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && (e.Key == Key.D1 || e.Key == Key.NumPad1))
        {
            if (_viewModel.HasGames)
            {
                _viewModel.OpenOverviewActivity();
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && (e.Key == Key.D2 || e.Key == Key.NumPad2))
        {
            if (_viewModel.HasGames)
            {
                _viewModel.OpenOverviewRecap();
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && (e.Key == Key.D3 || e.Key == Key.NumPad3))
        {
            if (_viewModel.HasGames)
            {
                _viewModel.OpenOverviewAnnual();
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.Control && (e.Key == Key.D4 || e.Key == Key.NumPad4))
        {
            if (_viewModel.HasGames)
            {
                _viewModel.OpenOverviewCalendar();
                e.Handled = true;
            }
        }
    }

    private void CopyExePath_Click(object sender, RoutedEventArgs e)
    {
        var path = _viewModel.RuleExePath;
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            Clipboard.SetText(path);
            _viewModel.StatusMessage = _viewModel.IsFolderRule ? "Folder path copied." : "Executable path copied.";
        }
        catch
        {
            _viewModel.StatusMessage = "Could not access clipboard.";
        }
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        UpdateMaximizedChromePadding();
    }

    private void UpdateMaximizedChromePadding()
    {
        if (WindowState == WindowState.Maximized)
        {
            RootFrameBorder.Margin = new Thickness(0);
            RootFrameBorder.BorderThickness = new Thickness(0);
            MaxRestoreButton.ToolTip = "Restore";
            MaxRestoreGlyph.Data = Geometry.Parse("M 0.5,2.5 L 7.5,2.5 L 7.5,9.5 L 0.5,9.5 Z M 2.5,2.5 L 2.5,0.5 L 9.5,0.5 L 9.5,7.5 L 7.5,7.5");
        }
        else
        {
            RootFrameBorder.Margin = new Thickness(0);
            RootFrameBorder.BorderThickness = new Thickness(1);
            MaxRestoreButton.ToolTip = "Maximize";
            MaxRestoreGlyph.Data = Geometry.Parse("M 0.5,0.5 L 9.5,0.5 L 9.5,9.5 L 0.5,9.5 Z");
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaxRestoreButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SearchQuery = string.Empty;
        SearchBox.Focus();
    }

    private void DaemonMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (DaemonMenuButton.ContextMenu is not null)
        {
            _viewModel.RefreshDaemonMenuState();
            DaemonMenuButton.ContextMenu.DataContext = _viewModel;
            DaemonMenuButton.ContextMenu.PlacementTarget = DaemonMenuButton;
            DaemonMenuButton.ContextMenu.Placement = PlacementMode.Bottom;
            DaemonMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void BackupMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (BackupMenuButton.ContextMenu is not null)
        {
            BackupMenuButton.ContextMenu.PlacementTarget = BackupMenuButton;
            BackupMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private async Task OpenAddGamesDialogAsync(int initialTabIndex)
    {
        using var vm = new AddGamesViewModel(
            _viewModel.Database,
            _viewModel.DaemonBridge,
            _viewModel.IconCacheService,
            _viewModel.FolderScanService,
            _viewModel.RunningProcessService);

        var dialog = new AddGamesWindow(vm, initialTabIndex)
        {
            Owner = this
        };
        dialog.ShowDialog();

        if (vm.GamesAdded)
            await _viewModel.RefreshAsync();
    }

    private async void AddGamesButton_Click(object sender, RoutedEventArgs e) => await OpenAddGamesDialogAsync(0);
    private async void OnboardingScanFolder_Click(object sender, RoutedEventArgs e) => await OpenAddGamesDialogAsync(0);
    private async void OnboardingRunningProcesses_Click(object sender, RoutedEventArgs e) => await OpenAddGamesDialogAsync(1);
    private async void OnboardingEmulatorRegex_Click(object sender, RoutedEventArgs e) => await OpenAddGamesDialogAsync(2);

    private async Task OpenAddGamesWithCandidatesAsync(IReadOnlyList<ScannedExeCandidate> candidates, string folderLabel)
    {
        using var vm = new AddGamesViewModel(
            _viewModel.Database,
            _viewModel.DaemonBridge,
            _viewModel.IconCacheService,
            _viewModel.FolderScanService,
            _viewModel.RunningProcessService);

        vm.LoadPreScannedCandidates(candidates, folderLabel);

        var dialog = new AddGamesWindow(vm, initialTabIndex: 0)
        {
            Owner = this
        };
        dialog.ShowDialog();

        if (vm.GamesAdded)
            await _viewModel.RefreshAsync();
    }

    private void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.TryLaunchSelectedGame(out var error) && !string.IsNullOrWhiteSpace(error))
            TactusMessageDialog.ShowError(this, "Launch Failed", $"Could not launch game:\n{error}");
    }

    private async void DiscardActiveSession_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null || !_viewModel.IsSelectedPlaying)
            return;

        var name = _viewModel.SelectedGameItem.DisplayName;
        var confirmed = TactusMessageDialog.ShowConfirm(
            this,
            "Discard Active Session",
            $"Discard the currently active session for '{name}'?\n\nNo playtime will be recorded for this run until you close and relaunch the game.",
            confirmText: "Discard Session",
            cancelText: "Cancel",
            isDestructive: true);

        if (confirmed)
            await _viewModel.DiscardActiveSessionAsync();
    }

    private async void SetCustomIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Select Custom Icon Image",
            Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.ico|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            await _viewModel.SetCustomIconAsync(dialog.FileName);
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(_viewModel, OpenAddGamesWithCandidatesAsync)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new DiagnosticsDialog(_viewModel.Database, _viewModel.DaemonBridge)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async void LogManualSession_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var dialog = new AddManualSessionDialog(_viewModel.SelectedGameItem.DisplayName)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            await _viewModel.AddManualSessionAsync(dialog.ResultStartedAt, dialog.ResultDurationSeconds, dialog.ResultNote);
    }

    private async void MergeSession_Requested(object? sender, SessionItemViewModel session)
    {
        var older = session.MergeTargetPrevious;
        if (_viewModel.SelectedGameItem is null || session.IsOpen || older is null || older.IsOpen)
            return;

        var combinedDuration = Formatters.FormatSessionDuration(session.DurationSeconds + older.DurationSeconds);
        var confirmed = TactusMessageDialog.ShowConfirm(
            this,
            "Merge Sessions",
            $"Merge {session.StartedText} ({session.DurationText}) with {older.StartedText} ({older.DurationText})?\n\nCombined duration: {combinedDuration} (played time only; any gap between sessions is excluded).",
            confirmText: "Merge Sessions",
            cancelText: "Cancel",
            isDestructive: false);

        if (confirmed)
            await _viewModel.MergeSessionWithPreviousAsync(session);
    }

    private async void TrimSplitSession_Requested(object? sender, SessionItemViewModel session)
    {
        if (_viewModel.SelectedGameItem is null || session.IsOpen)
            return;

        var dialog = new SessionTrimSplitDialog(
            _viewModel.SelectedGameItem.DisplayName,
            session.StartedAtUtc,
            session.DurationSeconds)
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true)
            return;

        if (dialog.ChosenAction == SessionTrimSplitAction.Trim)
            await _viewModel.TrimSessionEndAsync(session, dialog.TrimSeconds);
        else if (dialog.ChosenAction == SessionTrimSplitAction.Split)
            await _viewModel.SplitSessionAsync(session, dialog.SplitFirstPartSeconds);
    }

    private async void EditSession_Requested(object? sender, SessionItemViewModel session)
    {
        if (_viewModel.SelectedGameItem is null || session.IsOpen)
            return;

        var dialog = new EditSessionDialog(
            _viewModel.SelectedGameItem.DisplayName,
            session.StartedText,
            session.DurationSeconds,
            session.Note)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            await _viewModel.EditSessionAsync(session, dialog.ResultDurationSeconds, dialog.ResultNote);
    }

    private async void DeleteSession_Requested(object? sender, SessionItemViewModel session)
    {
        if (session.IsOpen)
            return;

        var dialog = new ConfirmDialog(
            title: "Delete Session",
            message: "Remove this recorded session from playtime history? Total playtime and statistics will be recalculated.",
            detail: $"{session.StartedText}  •  {session.DurationText}  ({session.StatusText})",
            confirmText: "Delete Session",
            isDestructive: true)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            await _viewModel.DeleteSessionAsync(session);
    }

    private async void EditRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var game = _viewModel.SelectedGameItem.Game;
        var dialog = new EditRuleDialog(_viewModel.Database, game.Id, game.DisplayName)
        {
            Owner = this
        };

        dialog.ShowDialog();
        if (dialog.HasChanges)
            await _viewModel.OnRulesChangedAsync();
    }

    private async void RelocateFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = $"Select New Folder for {_viewModel.SelectedGameItem.DisplayName}"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            await _viewModel.RelocateSelectedGameFolderAsync(dialog.FolderName);
    }

    private void CopyGameCard_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        CopyGameCardFor(_viewModel.SelectedGameItem.Id);
    }

    private void ExportGameCard_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        ExportGameCardFor(_viewModel.SelectedGameItem.Id, _viewModel.SelectedGameItem.DisplayName);
    }

    private void CompareVs_Click(object sender, RoutedEventArgs e)
    {
        OpenCompareVsDialog(_viewModel.SelectedGameItem?.Id);
    }

    private void CompareVsFromHallOfFame_Click(object sender, RoutedEventArgs e)
    {
        OpenCompareVsDialog(null);
    }

    private void CopyGameCardFor(long gameId)
    {
        try
        {
            var bitmap = _viewModel.RenderGameCardBitmap(gameId);
            if (bitmap is null)
                return;

            Clipboard.SetImage(bitmap);
            _viewModel.ShowToast("Game card copied to clipboard.");
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Copy Game Card", $"Could not copy card image:\n{ex.Message}");
        }
    }

    private void ExportGameCardFor(long gameId, string displayName)
    {
        var safeName = SanitizeFileName(displayName);
        var dialog = new SaveFileDialog
        {
            Title = "Export Game Dossier Card (PNG)",
            Filter = "PNG Image (*.png)|*.png",
            FileName = $"Tactus-{safeName}-Card.png"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                _viewModel.ExportGameCard(gameId, dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Game Card", $"Card export failed:\n{ex.Message}");
            }
        }
    }

    private void OpenCompareVsDialog(long? initialGameAId)
    {
        var allGames = _viewModel.GetAllGameItemsOrderedByName();
        if (allGames.Count < 2)
        {
            TactusMessageDialog.ShowInfo(this, "Head-to-Head (VS)", "Add at least 2 games to compare them head-to-head.");
            return;
        }

        var dialog = new CompareGamesDialog(_viewModel.Database, allGames, initialGameAId)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "Game" : cleaned;
    }

    private async void MergeIntoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        if (_viewModel.IsSelectedPlaying)
        {
            TactusMessageDialog.ShowWarning(this, "Merge Game", "Cannot merge while this game has an active live session.");
            return;
        }

        var data = await _viewModel.GetMergeDialogDataAsync();
        if (data is null || data.Candidates.Count == 0)
        {
            TactusMessageDialog.ShowInfo(this, "Merge Game", "There are no other games to merge into.");
            return;
        }

        var dialog = new MergeGameDialog(
            data.SourceDisplayName,
            data.SourceSessionCount,
            data.SourceRuleCount,
            data.SourceTotalSeconds,
            data.Candidates)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.SelectedTargetGame is { } target)
            await _viewModel.MergeSelectedIntoAsync(target.Id, target.DisplayName);
    }

    private async void DeleteGameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var name = _viewModel.SelectedGameItem.DisplayName;
        var confirmed = TactusMessageDialog.ShowConfirm(
            this,
            "Confirm Delete",
            $"Delete '{name}'?\n\nAll recorded playtime sessions for this game will also be permanently deleted.",
            confirmText: "Delete Game",
            cancelText: "Cancel",
            isDestructive: true);

        if (confirmed)
            await _viewModel.DeleteSelectedGameAsync();
    }

    private async void ExportCompleteBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Complete Tactus Backup (.zip)",
            Filter = "Tactus Complete Backup (*.zip)|*.zip",
            FileName = $"tactus-complete-backup-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.zip"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportCompleteBackupZipAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Complete Backup", $"Export failed:\n{ex.Message}");
            }
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        var backupsDir = _viewModel.BackupsDirectoryPath;
        var dialog = new OpenFileDialog
        {
            Title = "Restore Tactus from Backup",
            Filter = "Tactus Database Backup (*.db)|*.db|Complete Backup (*.zip)|*.zip|JSON Backup (*.json)|*.json|All Files (*.*)|*.*",
            InitialDirectory = Directory.Exists(backupsDir) ? backupsDir : string.Empty
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
        if (ext == ".db")
        {
            var validation = await Task.Run(() => Tactus.Core.BackupService.ValidateBackupFile(dialog.FileName));
            if (!validation.IsValid)
            {
                TactusMessageDialog.ShowError(
                    this,
                    "Invalid Backup File",
                    $"The selected backup file failed pre-flight validation and was not restored:\n\n{validation.ErrorMessage}");
                return;
            }

            var confirmedDb = TactusMessageDialog.ShowConfirm(
                this,
                "Confirm Database Restore",
                $"Backup verified: {validation.GameCount} games • {validation.SessionCount} sessions • schema v{validation.SchemaVersion}\n\n" +
                $"Tactus will automatically save a pre-restore safety backup, briefly restart the background Daemon, and reload your library. Continue?",
                confirmText: "Restore Backup",
                cancelText: "Cancel",
                isDestructive: true);

            if (!confirmedDb)
                return;

            try
            {
                var result = await _viewModel.RestoreRawDatabaseAsync(dialog.FileName);
                TactusMessageDialog.ShowInfo(
                    this,
                    "Restore Complete",
                    $"Restored {result.GamesCount} games and {result.SessionsCount} sessions cleanly.");
            }
            catch (InvalidDataException ex)
            {
                TactusMessageDialog.ShowError(
                    this,
                    "Restore Failed",
                    $"Invalid backup file (current database was left untouched):\n{ex.Message}");
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Restore Failed", $"Restore failed:\n{ex.Message}");
            }

            return;
        }

        var scopeLabel = ext == ".zip"
            ? "your database, custom icons, and UI layout state"
            : "all games and sessions in your database";

        var confirmed = TactusMessageDialog.ShowConfirm(
            this,
            "Confirm Backup Restore",
            $"Restoring '{Path.GetFileName(dialog.FileName)}' will REPLACE {scopeLabel}.\n\nTactus will automatically save a pre-restore safety backup, briefly restart the background Daemon, and reload your library. Continue?",
            confirmText: "Restore Backup",
            cancelText: "Cancel",
            isDestructive: true);

        if (!confirmed)
            return;

        try
        {
            if (ext == ".zip")
            {
                var result = await _viewModel.RestoreCompleteBackupZipAsync(dialog.FileName);
                TactusMessageDialog.ShowInfo(
                    this,
                    "Restore Complete",
                    $"Restored {result.GamesCount} games, {result.SessionsCount} sessions, and {result.RestoredIconCount} icon files.");
            }
            else
            {
                await _viewModel.ImportBackupAsync(dialog.FileName);
                TactusMessageDialog.ShowInfo(this, "Restore Complete", "JSON backup imported successfully.");
            }
        }
        catch (InvalidDataException ex)
        {
            TactusMessageDialog.ShowError(
                this,
                "Restore Failed",
                $"Invalid backup file (current database was left untouched):\n{ex.Message}");
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Restore Failed", $"Restore failed:\n{ex.Message}");
        }
    }

    private async void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Tactus Backup",
            Filter = "JSON Files (*.json)|*.json",
            FileName = $"tactus-backup-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportBackupAsync(dialog.FileName);
                TactusMessageDialog.ShowInfo(this, "Export Backup", "Backup exported successfully.");
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Backup", $"Export failed:\n{ex.Message}");
            }
        }
    }

    private async void ExportSessionsCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Sessions (CSV)",
            Filter = "CSV Files (*.csv)|*.csv",
            FileName = $"tactus-sessions-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.csv"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportSessionsCsvAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Sessions", $"CSV export failed:\n{ex.Message}");
            }
        }
    }

    private async void ExportSummaryMarkdown_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Summary (Markdown)",
            Filter = "Markdown Files (*.md)|*.md",
            FileName = $"tactus-summary-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.md"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportSummaryMarkdownAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Summary", $"Markdown export failed:\n{ex.Message}");
            }
        }
    }

    private async void ExportOpenSessionsCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Sessions (CSV)",
            Filter = "CSV Files (*.csv)|*.csv",
            FileName = $"tactus-sessions-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.csv"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportOpenSessionsCsvAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Sessions", $"CSV export failed:\n{ex.Message}");
            }
        }
    }

    private async void ExportOpenArchiveJson_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Full Data Archive (JSON)",
            Filter = "JSON Files (*.json)|*.json",
            FileName = $"tactus-data-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportOpenArchiveJsonAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Full Data", $"JSON export failed:\n{ex.Message}");
            }
        }
    }

    private async void ExportOpenPlayLogMarkdown_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Play Log (Markdown)",
            Filter = "Markdown Files (*.md)|*.md",
            FileName = $"tactus-play-log-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.md"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportOpenPlayLogMarkdownAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Play Log", $"Markdown export failed:\n{ex.Message}");
            }
        }
    }

    private async void ExportRecapMarkdown_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Period Recap (Markdown)",
            Filter = "Markdown Files (*.md)|*.md",
            FileName = _viewModel.RecapExportFileName
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                await _viewModel.ExportRecapMarkdownAsync(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Period Recap", $"Recap export failed:\n{ex.Message}");
            }
        }
    }

    private void ExportAnnualPoster_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.AnnualHasSessions)
        {
            TactusMessageDialog.ShowInfo(
                this,
                "Export Annual Recap Poster",
                $"No recorded sessions in {_viewModel.SelectedAnnualYear} yet. Record or log at least one session before exporting a poster.");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export Annual Recap Poster (PNG)",
            Filter = "PNG Image (*.png)|*.png",
            FileName = _viewModel.AnnualExportFileName
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                _viewModel.ExportAnnualPoster(dialog.FileName);
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Export Annual Recap Poster", $"Poster export failed:\n{ex.Message}");
            }
        }
    }

    private void ShowDialogWithBackdrop(Window dialog)
    {
        ModalBackdropScrim.Visibility = Visibility.Visible;
        try
        {
            dialog.ShowDialog();
        }
        finally
        {
            ModalBackdropScrim.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenAnnualReplayDeck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var (report, icons, emblem) = _viewModel.BuildAnnualReplayDeckContext();
            if (!report.HasData)
            {
                _viewModel.ShowToast($"No recorded sessions in {_viewModel.SelectedAnnualYear} yet.");
                return;
            }

            var dialog = new ReplayDeckDialog(report, icons, emblem) { Owner = this };
            ShowDialogWithBackdrop(dialog);
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Replay Deck", $"Could not open Replay Deck:\n{ex.Message}");
        }
    }

    private void OpenSeasonalReplayDeck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var (report, icons, emblem) = _viewModel.BuildSeasonalReplayDeckContext();
            if (!report.HasData)
            {
                _viewModel.ShowToast($"No recorded sessions in {_viewModel.RecapPeriodLabel} yet.");
                return;
            }

            var dialog = new ReplayDeckDialog(report, icons, emblem) { Owner = this };
            ShowDialogWithBackdrop(dialog);
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Replay Deck", $"Could not open Replay Deck:\n{ex.Message}");
        }
    }

    private async void ViewSessionScreenshots_Requested(object? sender, SessionItemViewModel session)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        try
        {
            var shots = await _viewModel.GetScreenshotsForSessionAsync(session.SessionId);
            if (shots.Count == 0)
            {
                _viewModel.ShowToast("No screenshots found for this session.");
                return;
            }

            var meta = $"{session.StartedDateText}  {session.StartedTimeRangeText}  •  {session.DurationText}";
            var dialog = new ScreenshotLightboxDialog(
                _viewModel.SelectedGameItem.DisplayName,
                _viewModel.DetailIcon,
                meta,
                shots,
                initialIndex: 0)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Session Screenshots", $"Could not open screenshots:\n{ex.Message}");
        }
    }

    private void OnThisDayScreenshot_Requested(object? sender, OnThisDayScreenshotThumbViewModel thumb)
    {
        try
        {
            var meta = $"On This Day • {thumb.DateLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}";
            var dialog = new ScreenshotLightboxDialog(
                thumb.GameDisplayName,
                thumb.GameIcon,
                meta,
                thumb.GroupScreenshots,
                initialIndex: thumb.IndexInGroup)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "On This Day Screenshot", $"Could not open screenshot:\n{ex.Message}");
        }
    }

    private void CalendarSessionScreenshot_Requested(object? sender, CalendarDayGameCardViewModel gameCard)
    {
        if (!gameCard.HasScreenshots)
            return;

        try
        {
            var sessionPart = gameCard.IsSingleSession && gameCard.SingleSession is not null
                ? gameCard.SingleSession.TimeRangeText
                : gameCard.SessionCountBadgeText;
            var meta = $"{gameCard.DateLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}  •  {sessionPart}  •  {gameCard.TotalDurationText}";
            var dialog = new ScreenshotLightboxDialog(
                gameCard.GameDisplayName,
                gameCard.GameIcon,
                meta,
                gameCard.MatchedScreenshots,
                initialIndex: gameCard.RepresentativeIndex)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Session Screenshots", $"Could not open screenshots:\n{ex.Message}");
        }
    }

    private void CopyRatingTiersImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bmp = _viewModel.RenderRatingTiersCardBitmap();
            if (bmp is null)
                return;

            Clipboard.SetImage(bmp);
            _viewModel.ShowToast("Rating Tiers image copied to clipboard.");
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Copy Rating Tiers Image", $"Copy failed:\n{ex.Message}");
        }
    }

    private void ExportRatingTiersPng_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.HasHallOfFameRatingShelves)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Save Rating Tiers (PNG)",
            Filter = "PNG Image (*.png)|*.png",
            FileName = $"Tactus-Rating-Tiers-{DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.png"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                _viewModel.ExportRatingTiersPng(dialog.FileName);
                _viewModel.ShowToast($"Saved {Path.GetFileName(dialog.FileName)}.");
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Save Rating Tiers PNG", $"Export failed:\n{ex.Message}");
            }
        }
    }
}

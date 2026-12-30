using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using Tactus.UI.Helpers;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly bool _autoStartDaemon;

    public MainWindow(MainViewModel viewModel, bool autoStartDaemon = true)
    {
        InitializeComponent();
        WindowMaximizeHelper.Attach(this);
        _viewModel = viewModel;
        _autoStartDaemon = autoStartDaemon;
        DataContext = _viewModel;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateMaximizedChromePadding();
        await _viewModel.InitializeAsync(_autoStartDaemon);
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _viewModel.StopLiveTimer();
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

    private void OverflowMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (OverflowMenuButton.ContextMenu is not null)
        {
            OverflowMenuButton.ContextMenu.DataContext = _viewModel;
            OverflowMenuButton.ContextMenu.PlacementTarget = OverflowMenuButton;
            OverflowMenuButton.ContextMenu.IsOpen = true;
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

    private async void ChangeIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Select Custom Icon or Executable",
            Filter = "Icon Sources (*.png;*.jpg;*.jpeg;*.ico;*.exe)|*.png;*.jpg;*.jpeg;*.ico;*.exe|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            await _viewModel.ChangeIconAsync(dialog.FileName);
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
            await _viewModel.AddManualSessionAsync(dialog.ResultStartedAt, dialog.ResultDurationSeconds);
    }

    private async void EditSession_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null ||
            sender is not FrameworkElement { DataContext: SessionItemViewModel session } ||
            session.IsOpen)
            return;

        var dialog = new EditSessionDialog(
            _viewModel.SelectedGameItem.DisplayName,
            session.StartedText,
            session.DurationSeconds)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
            await _viewModel.EditSessionDurationAsync(session, dialog.ResultDurationSeconds);
    }

    private async void DeleteSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SessionItemViewModel session } || session.IsOpen)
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

    private async void MergeIntoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var candidates = _viewModel.GetMergeTargetCandidates();
        if (candidates.Count == 0)
        {
            MessageBox.Show(this, "There are no other games to merge into.", "Merge Game", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var sourceName = _viewModel.SelectedGameItem.DisplayName;
        var dialog = new MergeGameDialog(sourceName, candidates)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true && dialog.SelectedTargetGame is not null)
        {
            var confirm = MessageBox.Show(
                this,
                $"Merge all sessions and manual offset from '{sourceName}' into '{dialog.SelectedTargetGame.DisplayName}'?\n\n'{sourceName}' will be permanently deleted.",
                "Confirm Merge",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm == MessageBoxResult.Yes)
                await _viewModel.MergeSelectedIntoAsync(dialog.SelectedTargetGame.Id);
        }
    }

    private async void DeleteGameButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var name = _viewModel.SelectedGameItem.DisplayName;
        var confirm = MessageBox.Show(
            this,
            $"Delete '{name}'?\n\nAll recorded playtime sessions for this game will also be permanently deleted.",
            "Confirm Delete",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm == MessageBoxResult.Yes)
            await _viewModel.DeleteSelectedGameAsync();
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
                MessageBox.Show(this, "Backup exported successfully.", "Export Backup", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Export failed:\n{ex.Message}", "Export Backup", MessageBoxButton.OK, MessageBoxImage.Error);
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
                MessageBox.Show(this, $"CSV export failed:\n{ex.Message}", "Export Sessions", MessageBoxButton.OK, MessageBoxImage.Error);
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
                MessageBox.Show(this, $"Markdown export failed:\n{ex.Message}", "Export Summary", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private async void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import Tactus Backup",
            Filter = "JSON Files (*.json)|*.json|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var confirm = MessageBox.Show(
            this,
            "Importing this backup will REPLACE all current games and sessions in your database.\n\nDo you want to continue?",
            "Confirm Backup Import",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            await _viewModel.ImportBackupAsync(dialog.FileName);
            MessageBox.Show(this, "Backup imported successfully.", "Import Backup", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(
                this,
                $"Invalid backup file (database was left untouched):\n{ex.Message}",
                "Import Failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Import failed:\n{ex.Message}", "Import Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

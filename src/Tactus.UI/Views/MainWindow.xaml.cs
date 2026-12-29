using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshAsync();
    }

    private void BackupMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (BackupMenuButton.ContextMenu is not null)
        {
            BackupMenuButton.ContextMenu.PlacementTarget = BackupMenuButton;
            BackupMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private async void AddGamesButton_Click(object sender, RoutedEventArgs e)
    {
        using var vm = new AddGamesViewModel(
            _viewModel.Database,
            _viewModel.DaemonBridge,
            _viewModel.IconCacheService,
            _viewModel.FolderScanService,
            _viewModel.RunningProcessService);

        var dialog = new AddGamesWindow(vm)
        {
            Owner = this
        };
        dialog.ShowDialog();

        if (vm.GamesAdded)
            await _viewModel.RefreshAsync();
    }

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

    private async void EditRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedGameItem is null)
            return;

        var game = _viewModel.SelectedGameItem.Game;
        var dialog = new EditRuleDialog(game.ExePath, game.ExeName, game.TitleRegex)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                await _viewModel.UpdateSelectedRuleAsync(dialog.ResultExePath, dialog.ResultExeName, dialog.ResultTitleRegex);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Update Rule Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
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

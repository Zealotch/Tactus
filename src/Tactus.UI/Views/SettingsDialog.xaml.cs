using System.Windows;
using Microsoft.Win32;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class SettingsDialog : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Func<IReadOnlyList<ScannedExeCandidate>, string, Task>? _openScannedCandidatesAsync;

    public SettingsDialog(
        MainViewModel viewModel,
        Func<IReadOnlyList<ScannedExeCandidate>, string, Task>? openScannedCandidatesAsync = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _openScannedCandidatesAsync = openScannedCandidatesAsync;
        _viewModel.RefreshDaemonMenuState();
        DataContext = _viewModel;
    }

    private async void AddWatchedFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose Folder to Watch for Games"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            await _viewModel.AddWatchedFolderAsync(dialog.FolderName);
    }

    private async void RescanWatchedFolders_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.HasWatchedFolders || _viewModel.IsRescanningWatchedFolders)
            return;

        RescanWatchedButton.IsEnabled = false;
        RescanWatchedButton.Content = "Scanning...";
        try
        {
            var result = await _viewModel.ScanWatchedFoldersForNewGamesAsync();
            if (result.Candidates.Count == 0)
            {
                _viewModel.StatusMessage = "No new games found in watched folders.";
                return;
            }

            var folderCount = _viewModel.WatchedFolders.Count;
            var label = folderCount == 1
                ? _viewModel.WatchedFolders[0].FolderPath
                : $"{folderCount} watched folders";

            if (_openScannedCandidatesAsync is not null)
            {
                Close();
                await _openScannedCandidatesAsync(result.Candidates, label);
            }
        }
        catch (Exception ex)
        {
            _viewModel.StatusMessage = $"Rescan failed: {ex.Message}";
        }
        finally
        {
            RescanWatchedButton.Content = "Rescan Now";
            RescanWatchedButton.IsEnabled = _viewModel.HasWatchedFolders;
        }
    }

    private async void AutoBackupNumber_LostFocus(object sender, RoutedEventArgs e)
    {
        await _viewModel.SaveAutoBackupConfigAsync();
    }

    private async void BrowseAutoBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose Auto-Backup Destination Folder"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            await _viewModel.SetAutoBackupDestinationAsync(dialog.FolderName);
    }

    private async void ResetAutoBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        await _viewModel.SetAutoBackupDestinationAsync(null);
    }

    private async void RunAutoBackupNow_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRunningAutoBackup)
            return;

        RunBackupNowButton.IsEnabled = false;
        RunBackupNowButton.Content = "Backing up...";
        try
        {
            await _viewModel.RunAutoBackupNowAsync();
        }
        finally
        {
            if (IsLoaded)
            {
                RunBackupNowButton.Content = "Run Backup Now";
                RunBackupNowButton.IsEnabled = true;
            }
        }
    }
}

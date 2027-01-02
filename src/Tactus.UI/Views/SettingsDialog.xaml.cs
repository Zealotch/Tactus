using System.IO;
using System.Windows;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Tactus.Core;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class SettingsDialog : Window
{
    private readonly MainViewModel _viewModel;
    private readonly Func<IReadOnlyList<ScannedExeCandidate>, string, Task>? _openScannedCandidatesAsync;
    private Storyboard? _savedFadeStoryboard;

    public SettingsDialog(
        MainViewModel viewModel,
        Func<IReadOnlyList<ScannedExeCandidate>, string, Task>? openScannedCandidatesAsync = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _openScannedCandidatesAsync = openScannedCandidatesAsync;
        _viewModel.RefreshDaemonMenuState();
        DataContext = _viewModel;
        _viewModel.SettingsAutoSaved += ViewModel_SettingsAutoSaved;
        Closed += SettingsDialog_Closed;
    }

    private void SettingsDialog_Closed(object? sender, EventArgs e)
    {
        _viewModel.SettingsAutoSaved -= ViewModel_SettingsAutoSaved;
        Closed -= SettingsDialog_Closed;
        _savedFadeStoryboard?.Stop(SavedIndicator);
    }

    private void ViewModel_SettingsAutoSaved(object? sender, EventArgs e)
    {
        if (!IsLoaded)
            return;

        Dispatcher.BeginInvoke(FlashSavedIndicator);
    }

    private void FlashSavedIndicator()
    {
        if (!IsLoaded)
            return;

        _savedFadeStoryboard?.Stop(SavedIndicator);

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1250))));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1600)), new KeySpline(0.2, 0.0, 0.4, 1.0)));

        Storyboard.SetTarget(anim, SavedIndicator);
        Storyboard.SetTargetProperty(anim, new PropertyPath(OpacityProperty));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        _savedFadeStoryboard = sb;
        sb.Begin(SavedIndicator, isControllable: true);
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

    private async void AddScreenshotFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose Screenshot Folder (Read-Only)"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            await _viewModel.AddScreenshotFolderAsync(dialog.FolderName);
    }

    private async void RescanScreenshots_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsScanningScreenshots)
        {
            _viewModel.CancelScreenshotScan();
            return;
        }

        if (!_viewModel.HasScreenshotFolders)
            return;

        await _viewModel.ScanScreenshotsAsync(silent: false);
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

    private async void RestoreFromBackup_Click(object sender, RoutedEventArgs e)
    {
        var initialDir = _viewModel.BackupsDirectoryPath;
        var dialog = new OpenFileDialog
        {
            Title = "Restore Tactus from Backup",
            Filter = "Tactus Database Backup (*.db)|*.db|Complete Backup (*.zip)|*.zip|JSON Backup (*.json)|*.json|All Files (*.*)|*.*",
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : string.Empty
        };

        if (dialog.ShowDialog(this) != true)
            return;

        await ExecuteSafeRestoreAsync(dialog.FileName);
    }

    private async Task ExecuteSafeRestoreAsync(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext == ".db")
        {
            var validation = await Task.Run(() => BackupService.ValidateBackupFile(fileName));
            if (!validation.IsValid)
            {
                TactusMessageDialog.ShowError(
                    this,
                    "Invalid Backup File",
                    $"The selected backup file failed pre-flight validation and was not restored:\n\n{validation.ErrorMessage}");
                return;
            }

            var confirmed = TactusMessageDialog.ShowConfirm(
                this,
                "Confirm Database Restore",
                $"Backup verified: {validation.GameCount} games • {validation.SessionCount} sessions • schema v{validation.SchemaVersion}\n\n" +
                $"Tactus will automatically save a pre-restore safety backup, briefly restart the background Daemon, and reload your library. Continue?",
                confirmText: "Restore Backup",
                cancelText: "Cancel",
                isDestructive: true);

            if (!confirmed)
                return;

            try
            {
                var result = await _viewModel.RestoreRawDatabaseAsync(fileName);
                TactusMessageDialog.ShowInfo(
                    this,
                    "Restore Complete",
                    $"Restored {result.GamesCount} games and {result.SessionsCount} sessions cleanly.");
            }
            catch (Exception ex)
            {
                TactusMessageDialog.ShowError(this, "Restore Failed", $"Restore failed (safety backup preserved):\n{ex.Message}");
            }

            return;
        }

        var scopeLabel = ext == ".zip"
            ? "your database, custom icons, and UI layout state"
            : "all games and sessions in your database";

        var confirmOther = TactusMessageDialog.ShowConfirm(
            this,
            "Confirm Backup Restore",
            $"Restoring '{Path.GetFileName(fileName)}' will REPLACE {scopeLabel}.\n\nTactus will automatically save a pre-restore safety backup first. Continue?",
            confirmText: "Restore Backup",
            cancelText: "Cancel",
            isDestructive: true);

        if (!confirmOther)
            return;

        try
        {
            if (ext == ".zip")
            {
                var result = await _viewModel.RestoreCompleteBackupZipAsync(fileName);
                TactusMessageDialog.ShowInfo(
                    this,
                    "Restore Complete",
                    $"Restored {result.GamesCount} games, {result.SessionsCount} sessions, and {result.RestoredIconCount} icon files.");
            }
            else
            {
                await _viewModel.ImportBackupAsync(fileName);
                TactusMessageDialog.ShowInfo(this, "Restore Complete", "JSON backup imported successfully.");
            }
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Restore Failed", $"Restore failed:\n{ex.Message}");
        }
    }
}

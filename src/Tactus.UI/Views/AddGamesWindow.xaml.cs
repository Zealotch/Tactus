using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Tactus.UI.Helpers;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class AddGamesWindow : Window
{
    private readonly AddGamesViewModel _viewModel;

    public AddGamesWindow(AddGamesViewModel viewModel, int initialTabIndex = 0)
    {
        InitializeComponent();
        WindowMaximizeHelper.Attach(this);
        _viewModel = viewModel;
        _viewModel.SelectedTabIndex = Math.Clamp(initialTabIndex, 0, 3);
        if (initialTabIndex == 2)
            _viewModel.IsEmulatorMode = true;
        DataContext = _viewModel;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshProcessesAsync();
        if (_viewModel.SelectedTabIndex == 3)
            await _viewModel.InitializeSteamTabAsync();
    }

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose Game Folder to Scan"
        };

        if (dialog.ShowDialog(this) == true)
            await _viewModel.ScanFolderAsync(dialog.FolderName);
    }

    private async void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Game or Emulator Executable",
            Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            await _viewModel.ApplyBrowsedExeAsync(dialog.FileName);
    }

    private void BrowseManualFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Game Folder to Track"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            _viewModel.ApplyBrowsedFolder(dialog.FolderName);
    }

    private async void BrowseSteamFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Steam Installation Folder"
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            await _viewModel.ScanSteamFromFolderAsync(dialog.FolderName);
    }

    private void PickWindow_Click(object sender, RoutedEventArgs e)
    {
        var picker = new LiveWindowPickerDialog
        {
            Owner = this
        };

        if (picker.ShowDialog() == true && picker.SelectedWindow is { } chosen)
            _viewModel.ApplyPickedWindow(chosen.ProcessName, chosen.ExecutablePath, chosen.WindowTitle);
    }

    private void ActiveTitleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox combo && combo.SelectedItem is string title)
            _viewModel.SampleWindowTitle = title;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

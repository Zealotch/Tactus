using System.Windows;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class SettingsDialog : Window
{
    public SettingsDialog(MainViewModel viewModel)
    {
        InitializeComponent();
        viewModel.RefreshDaemonMenuState();
        DataContext = viewModel;
    }
}

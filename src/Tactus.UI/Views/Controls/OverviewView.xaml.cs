using System.Windows;
using System.Windows.Controls;

namespace Tactus.UI.Views.Controls;

public partial class OverviewView : UserControl
{
    public OverviewView()
    {
        InitializeComponent();
    }

    public UIElement ActivityPanel => OverviewActivityPanel;
    public UIElement RecapPanel => OverviewRecapPanel;

    public event RoutedEventHandler? ExportRecapRequested;

    private void ExportRecapMarkdown_Click(object sender, RoutedEventArgs e)
    {
        ExportRecapRequested?.Invoke(this, e);
    }
}

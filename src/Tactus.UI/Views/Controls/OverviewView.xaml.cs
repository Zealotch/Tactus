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
    public UIElement AnnualPanel => OverviewAnnualPanel;
    public UIElement CalendarPanel => OverviewCalendarPanel;
    public UIElement HallOfFamePanel => OverviewHallOfFamePanel;

    public event RoutedEventHandler? ExportRecapRequested;
    public event RoutedEventHandler? ExportAnnualPosterRequested;
    public event RoutedEventHandler? CompareVsRequested;

    private void ExportRecapMarkdown_Click(object sender, RoutedEventArgs e)
    {
        ExportRecapRequested?.Invoke(this, e);
    }

    private void ExportAnnualPoster_Click(object sender, RoutedEventArgs e)
    {
        ExportAnnualPosterRequested?.Invoke(this, e);
    }

    private void CompareVs_Click(object sender, RoutedEventArgs e)
    {
        CompareVsRequested?.Invoke(this, e);
    }
}

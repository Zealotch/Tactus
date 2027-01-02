using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Tactus.UI.ViewModels;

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
    public event RoutedEventHandler? OpenAnnualReplayDeckRequested;
    public event RoutedEventHandler? OpenSeasonalReplayDeckRequested;
    public event RoutedEventHandler? CompareVsRequested;
    public event EventHandler<OnThisDayScreenshotThumbViewModel>? OnThisDayScreenshotRequested;
    public event EventHandler<CalendarDayGameCardViewModel>? CalendarSessionScreenshotRequested;
    public event RoutedEventHandler? CopyRatingTiersImageRequested;
    public event RoutedEventHandler? ExportRatingTiersPngRequested;

    private void HeatmapCell_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: HeatmapCellViewModel cell } &&
            cell.HasActivity &&
            DataContext is MainViewModel vm)
        {
            e.Handled = true;
            vm.JumpToCalendarDate(cell.Date);
        }
    }

    private void ExportRecapMarkdown_Click(object sender, RoutedEventArgs e) =>
        ExportRecapRequested?.Invoke(this, e);

    private void ExportAnnualPoster_Click(object sender, RoutedEventArgs e) =>
        ExportAnnualPosterRequested?.Invoke(this, e);

    private void OpenAnnualReplayDeck_Click(object sender, RoutedEventArgs e) =>
        OpenAnnualReplayDeckRequested?.Invoke(this, e);

    private void OpenSeasonalReplayDeck_Click(object sender, RoutedEventArgs e) =>
        OpenSeasonalReplayDeckRequested?.Invoke(this, e);

    private void CompareVs_Click(object sender, RoutedEventArgs e) =>
        CompareVsRequested?.Invoke(this, e);

    private void OnThisDayScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OnThisDayScreenshotThumbViewModel thumb })
            OnThisDayScreenshotRequested?.Invoke(this, thumb);
    }

    private void CalendarSessionScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarDayGameCardViewModel gameCard } && gameCard.HasScreenshots)
            CalendarSessionScreenshotRequested?.Invoke(this, gameCard);
    }

    private void CopyRatingTiersImage_Click(object sender, RoutedEventArgs e) =>
        CopyRatingTiersImageRequested?.Invoke(this, e);

    private void ExportRatingTiersPng_Click(object sender, RoutedEventArgs e) =>
        ExportRatingTiersPngRequested?.Invoke(this, e);
}

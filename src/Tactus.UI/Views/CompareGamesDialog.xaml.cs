using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class CompareGamesDialog : Window
{
    private readonly TactusDb _db;
    private readonly IReadOnlyList<GameListItemViewModel> _games;
    private bool _isInitializing;

    public CompareGamesDialog(
        TactusDb db,
        IReadOnlyList<GameListItemViewModel> games,
        long? initialGameAId = null)
    {
        InitializeComponent();
        _db = db;
        _games = games;

        _isInitializing = true;
        try
        {
            GameAComboBox.ItemsSource = _games;
            GameBComboBox.ItemsSource = _games;

            var gameA = initialGameAId.HasValue
                ? _games.FirstOrDefault(g => g.Id == initialGameAId.Value) ?? _games.FirstOrDefault()
                : _games.OrderByDescending(static g => g.TotalSeconds).FirstOrDefault();

            var gameB = _games
                .Where(g => gameA is null || g.Id != gameA.Id)
                .OrderByDescending(static g => g.TotalSeconds)
                .FirstOrDefault() ?? gameA;

            GameAComboBox.SelectedItem = gameA;
            GameBComboBox.SelectedItem = gameB;
        }
        finally
        {
            _isInitializing = false;
        }

        RefreshComparison();
    }

    private void GameSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
            RefreshComparison();
    }

    private void SwapGames_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        try
        {
            var a = GameAComboBox.SelectedItem;
            var b = GameBComboBox.SelectedItem;
            GameAComboBox.SelectedItem = b;
            GameBComboBox.SelectedItem = a;
        }
        finally
        {
            _isInitializing = false;
        }

        RefreshComparison();
    }

    private void RefreshComparison()
    {
        if (GameAComboBox.SelectedItem is not GameListItemViewModel itemA ||
            GameBComboBox.SelectedItem is not GameListItemViewModel itemB)
        {
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var gameA = _db.GetGameById(itemA.Id) ?? itemA.Game;
        var gameB = _db.GetGameById(itemB.Id) ?? itemB.Game;
        var statsA = _db.GetGameDetailStats(gameA.Id, nowUtc);
        var statsB = _db.GetGameDetailStats(gameB.Id, nowUtc);

        GameAIcon.Source = itemA.Icon;
        GameATitle.Text = gameA.DisplayName;
        GameADeveloper.Text = string.IsNullOrWhiteSpace(gameA.Developer) ? gameA.ExeName : gameA.Developer;

        GameBIcon.Source = itemB.Icon;
        GameBTitle.Text = gameB.DisplayName;
        GameBDeveloper.Text = string.IsNullOrWhiteSpace(gameB.Developer) ? gameB.ExeName : gameB.Developer;

        var totalA = statsA.RecordedSeconds + gameA.ManualOffsetSeconds;
        var totalB = statsB.RecordedSeconds + gameB.ManualOffsetSeconds;

        var accent = (Brush)FindResource("AccentPrimaryBrush");
        var primary = (Brush)FindResource("TextPrimaryBrush");
        var mutedBar = new SolidColorBrush(Color.FromRgb(0x4A, 0x49, 0x42));

        TotalPlaytimeAText.Text = Formatters.FormatDuration(totalA);
        TotalPlaytimeBText.Text = Formatters.FormatDuration(totalB);
        TotalPlaytimeAText.Foreground = totalA > totalB ? accent : primary;
        TotalPlaytimeBText.Foreground = totalB > totalA ? accent : primary;

        TotalPlaytimeASubText.Text = FormatPlaytimeBreakdown(statsA.RecordedSeconds, gameA.ManualOffsetSeconds);
        TotalPlaytimeBSubText.Text = FormatPlaytimeBreakdown(statsB.RecordedSeconds, gameB.ManualOffsetSeconds);

        var combined = totalA + totalB;
        if (combined > 0)
        {
            var ratioA = Math.Clamp((double)totalA / combined, 0.04, 0.96);
            BarColA.Width = new GridLength(ratioA, GridUnitType.Star);
            BarColB.Width = new GridLength(1.0 - ratioA, GridUnitType.Star);
            BarFillA.Background = totalA >= totalB ? accent : mutedBar;
            BarFillB.Background = totalB > totalA ? accent : mutedBar;
        }
        else
        {
            BarColA.Width = new GridLength(1, GridUnitType.Star);
            BarColB.Width = new GridLength(1, GridUnitType.Star);
            BarFillA.Background = mutedBar;
            BarFillB.Background = mutedBar;
        }

        ApplyMetricComparison(
            SessionsAText,
            SessionsBText,
            statsA.SessionCount.ToString(CultureInfo.InvariantCulture),
            statsB.SessionCount.ToString(CultureInfo.InvariantCulture),
            statsA.SessionCount,
            statsB.SessionCount,
            accent,
            primary);

        ApplyMetricComparison(
            AvgSessionAText,
            AvgSessionBText,
            statsA.SessionCount > 0 ? Formatters.FormatSessionDuration(statsA.AverageSessionSeconds) : "—",
            statsB.SessionCount > 0 ? Formatters.FormatSessionDuration(statsB.AverageSessionSeconds) : "—",
            statsA.AverageSessionSeconds,
            statsB.AverageSessionSeconds,
            accent,
            primary);

        ApplyMetricComparison(
            LongestSessionAText,
            LongestSessionBText,
            statsA.SessionCount > 0 ? Formatters.FormatSessionDuration(statsA.LongestSessionSeconds) : "—",
            statsB.SessionCount > 0 ? Formatters.FormatSessionDuration(statsB.LongestSessionSeconds) : "—",
            statsA.LongestSessionSeconds,
            statsB.LongestSessionSeconds,
            accent,
            primary);

        ApplyMetricComparison(
            RatingStatusAText,
            RatingStatusBText,
            FormatRatingAndStatus(gameA),
            FormatRatingAndStatus(gameB),
            gameA.PersonalRating ?? -1,
            gameB.PersonalRating ?? -1,
            accent,
            primary);

        FirstPlayedAText.Text = Formatters.FormatLocalDateTime(statsA.FirstPlayedUtc);
        FirstPlayedBText.Text = Formatters.FormatLocalDateTime(statsB.FirstPlayedUtc);

        LastPlayedAText.Text = Formatters.FormatLastPlayed(statsA.LastPlayedUtc);
        LastPlayedBText.Text = Formatters.FormatLastPlayed(statsB.LastPlayedUtc);
    }

    private static string FormatPlaytimeBreakdown(long recordedSeconds, long manualOffsetSeconds) =>
        manualOffsetSeconds > 0
            ? $"REC {Formatters.FormatDuration(recordedSeconds)} • PRIOR {Formatters.FormatDuration(manualOffsetSeconds)}"
            : $"REC {Formatters.FormatDuration(recordedSeconds)}";

    private static string FormatRatingAndStatus(Game game)
    {
        var status = game.Status switch
        {
            GameStatus.None => "—",
            GameStatus.OnHold => "On Hold",
            _ => game.Status.ToDbString()
        };

        return game.PersonalRating.HasValue
            ? $"{game.PersonalRating.Value}/10  •  {status}"
            : status;
    }

    private static void ApplyMetricComparison(
        TextBlock aBlock,
        TextBlock bBlock,
        string aText,
        string bText,
        long aVal,
        long bVal,
        Brush accent,
        Brush primary)
    {
        aBlock.Text = aText;
        bBlock.Text = bText;
        aBlock.Foreground = aVal > bVal ? accent : primary;
        bBlock.Foreground = bVal > aVal ? accent : primary;
    }

    private async void CopyVsCard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var widthDip = Math.Max(1.0, ComparisonCardRoot.ActualWidth);
            var heightDip = Math.Max(1.0, ComparisonCardRoot.ActualHeight);
            const double scale = 2.0;

            var rtb = new RenderTargetBitmap(
                (int)Math.Ceiling(widthDip * scale),
                (int)Math.Ceiling(heightDip * scale),
                96.0 * scale,
                96.0 * scale,
                PixelFormats.Pbgra32);
            rtb.Render(ComparisonCardRoot);
            rtb.Freeze();

            Clipboard.SetImage(rtb);
            CopyVsCardButton.Content = "Copied!";
            CopyVsCardButton.IsEnabled = false;
            await Task.Delay(1500);
            if (IsLoaded)
            {
                CopyVsCardButton.Content = "Copy VS Card";
                CopyVsCardButton.IsEnabled = true;
            }
        }
        catch
        {
            CopyVsCardButton.Content = "Copy VS Card";
            CopyVsCardButton.IsEnabled = true;
        }
    }
}

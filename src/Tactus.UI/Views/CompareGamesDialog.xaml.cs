using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Tactus.Core;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public partial class CompareGamesDialog : Window
{
    private static readonly SolidColorBrush AccentAmberBrush = Freeze(0xE0, 0xA8, 0x4B);
    private static readonly SolidColorBrush SlateTealBrush = Freeze(0x5D, 0x7A, 0x8E);

    private readonly TactusDb _db;
    private readonly IReadOnlyList<GameListItemViewModel> _games;
    private readonly VsCardExporter _exporter = new();
    private VsComparisonSummary? _currentSummary;
    private GameListItemViewModel? _currentItemA;
    private GameListItemViewModel? _currentItemB;
    private Storyboard? _feedbackStoryboard;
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

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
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
            _currentSummary = null;
            _currentItemA = null;
            _currentItemB = null;
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var gameA = _db.GetGameById(itemA.Id) ?? itemA.Game;
        var gameB = _db.GetGameById(itemB.Id) ?? itemB.Game;
        var statsA = _db.GetGameDetailStats(gameA.Id, nowUtc);
        var statsB = _db.GetGameDetailStats(gameB.Id, nowUtc);

        var summary = VsComparisonCalculator.Build(gameA, statsA, gameB, statsB, nowUtc.ToLocalTime());
        _currentSummary = summary;
        _currentItemA = itemA;
        _currentItemB = itemB;

        GameAIcon.Source = itemA.Icon;
        GameATitle.Text = gameA.DisplayName;
        GameADeveloper.Text = string.IsNullOrWhiteSpace(gameA.Developer) ? gameA.ExeName : gameA.Developer;

        GameBIcon.Source = itemB.Icon;
        GameBTitle.Text = gameB.DisplayName;
        GameBDeveloper.Text = string.IsNullOrWhiteSpace(gameB.Developer) ? gameB.ExeName : gameB.Developer;

        var accent = (Brush)FindResource("AccentPrimaryBrush");
        var primary = (Brush)FindResource("TextPrimaryBrush");
        var muted = (Brush)FindResource("TextMutedBrush");

        TotalPlaytimeAText.Text = summary.TotalPlaytimeTextA;
        TotalPlaytimeBText.Text = summary.TotalPlaytimeTextB;
        TotalPlaytimeAText.Foreground = summary.TotalWinner == VsMetricWinner.GameA ? accent : primary;
        TotalPlaytimeBText.Foreground = summary.TotalWinner == VsMetricWinner.GameB ? accent : primary;

        TotalPlaytimeASubText.Text = summary.SubPlaytimeTextA;
        TotalPlaytimeBSubText.Text = summary.SubPlaytimeTextB;

        BarColA.Width = new GridLength(summary.BarRatioA, GridUnitType.Star);
        BarColB.Width = new GridLength(summary.BarRatioB, GridUnitType.Star);
        BarFillA.Background = summary.TotalWinner == VsMetricWinner.GameB ? SlateTealBrush : AccentAmberBrush;
        BarFillB.Background = summary.TotalWinner == VsMetricWinner.GameB ? AccentAmberBrush : SlateTealBrush;

        ApplyRow(SessionsAText, SessionsBText, summary.Rows[0], accent, primary, muted);
        ApplyRow(AvgSessionAText, AvgSessionBText, summary.Rows[1], accent, primary, muted);
        ApplyRow(LongestSessionAText, LongestSessionBText, summary.Rows[2], accent, primary, muted);
        ApplyRow(RatingStatusAText, RatingStatusBText, summary.Rows[3], accent, primary, muted);
        ApplyRow(FirstPlayedAText, FirstPlayedBText, summary.Rows[4], accent, primary, muted);
        ApplyRow(LastPlayedAText, LastPlayedBText, summary.Rows[5], accent, primary, muted);
    }

    private static void ApplyRow(
        TextBlock aBlock,
        TextBlock bBlock,
        VsComparisonRow row,
        Brush accent,
        Brush primary,
        Brush muted)
    {
        aBlock.Text = row.ValueA;
        bBlock.Text = row.ValueB;
        aBlock.Foreground = row.Winner == VsMetricWinner.GameA
            ? accent
            : row.ValueA is "—" or "Never" ? muted : primary;
        bBlock.Foreground = row.Winner == VsMetricWinner.GameB
            ? accent
            : row.ValueB is "—" or "Never" ? muted : primary;
    }

    private void CopyVsCard_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSummary is null)
            return;

        try
        {
            var emblem = IconCacheService.TryLoadAppEmblem();
            var bitmap = _exporter.RenderCardBitmap(
                _currentSummary,
                _currentItemA?.Icon,
                _currentItemB?.Icon,
                emblem);
            Clipboard.SetImage(bitmap);
            FlashFeedback("Copied");
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Copy VS Card", $"Could not copy VS card image:\n{ex.Message}");
        }
    }

    private void SaveVsPng_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSummary is null)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Head-to-Head Card (PNG)",
            Filter = "PNG Image (*.png)|*.png",
            FileName = VsCardExporter.BuildDefaultFileName(
                _currentSummary.GameA.DisplayName,
                _currentSummary.GameB.DisplayName)
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var emblem = IconCacheService.TryLoadAppEmblem();
            _exporter.ExportPng(
                _currentSummary,
                _currentItemA?.Icon,
                _currentItemB?.Icon,
                emblem,
                dialog.FileName);
            FlashFeedback("Saved");
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Save VS Card", $"Could not export VS card PNG:\n{ex.Message}");
        }
    }

    private void FlashFeedback(string text)
    {
        VsExportFeedbackText.Text = text;
        _feedbackStoryboard?.Stop(VsExportFeedbackText);

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1650)), new KeySpline(0.2, 0.0, 0.4, 1.0)));

        Storyboard.SetTarget(anim, VsExportFeedbackText);
        Storyboard.SetTargetProperty(anim, new PropertyPath(OpacityProperty));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        _feedbackStoryboard = sb;
        sb.Begin(VsExportFeedbackText, isControllable: true);
    }
}

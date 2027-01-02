using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using Tactus.Core;
using Tactus.UI.Helpers;
using Tactus.UI.Services;
using Path = System.IO.Path;

namespace Tactus.UI.Views;

public partial class ReplayDeckDialog : Window
{
    private static readonly Duration SlideTransitionDuration = new(TimeSpan.FromMilliseconds(140));
    private static readonly CubicEase SlideEase = new() { EasingMode = EasingMode.EaseOut };

    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x16, 0x16, 0x19);
    private static readonly SolidColorBrush BgElevatedBrush = FreezeBrush(0x1B, 0x1B, 0x1F);
    private static readonly SolidColorBrush BgQuoteBrush = FreezeBrush(0x12, 0x12, 0x15);
    private static readonly SolidColorBrush BgTrackBrush = FreezeBrush(0x1D, 0x1D, 0x22);
    private static readonly SolidColorBrush BgIconWellBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BorderCardBrush = FreezeBrush(0x27, 0x27, 0x2C);
    private static readonly SolidColorBrush BorderFrameBrush = FreezeBrush(0x2A, 0x2A, 0x30);
    private static readonly SolidColorBrush BorderDividerBrush = FreezeBrush(0x22, 0x22, 0x26);
    private static readonly SolidColorBrush BorderAccentSoftBrush = FreezeBrush(0x55, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentMutedAmberBrush = FreezeBrush(0xB8, 0x82, 0x32);
    private static readonly SolidColorBrush AccentVisitedBrush = FreezeBrush(0x6E, 0x50, 0x21);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x1D, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF4, 0xF4, 0xF2);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0xA0, 0xA0, 0xA6);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x70, 0x70, 0x76);

    private static readonly RadialGradientBrush HeroAmberGlowBrush = CreateHeroGlowBrush();
    private static readonly LinearGradientBrush MemoryScrimBrush = CreateMemoryScrimBrush();

    private readonly ReplayDeckReport _report;
    private readonly IReadOnlyDictionary<long, BitmapSource?> _iconsByGameId;
    private readonly BitmapSource? _appEmblem;
    private readonly Dictionary<string, BitmapSource?> _momentBitmaps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ReplayDeckSlideKind> _slides;
    private readonly List<Border> _segmentBars = [];
    private int _currentIndex;
    private CancellationTokenSource? _feedbackCts;

    public ReplayDeckDialog(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId,
        BitmapSource? appEmblem)
    {
        InitializeComponent();
        WindowMaximizeHelper.Attach(this);

        _report = report ?? throw new ArgumentNullException(nameof(report));
        _iconsByGameId = iconsByGameId ?? new Dictionary<long, BitmapSource?>();
        _appEmblem = appEmblem;

        var validMoments = new List<ReplayDeckMoment>(report.CapturedMoments.Count);
        foreach (var moment in report.CapturedMoments)
        {
            var bmp = SafeImageLoader.LoadBitmapFrozen(moment.Screenshot.FilePath, decodePixelWidth: 960);
            if (bmp is not null)
            {
                _momentBitmaps[moment.Screenshot.FilePath] = bmp;
                validMoments.Add(moment);
            }
        }

        if (validMoments.Count != report.CapturedMoments.Count)
        {
            var updatedSlides = report.ActiveSlides
                .Where(s => s != ReplayDeckSlideKind.Memories || validMoments.Count > 0)
                .ToList();
            _report = report with
            {
                CapturedMoments = validMoments,
                ActiveSlides = updatedSlides
            };
        }

        _slides = _report.ActiveSlides.Count > 0
            ? _report.ActiveSlides.ToList()
            : [ReplayDeckSlideKind.Cover];

        PeriodBadgeText.Text = _report.PeriodTitle.ToUpperInvariant();
        SlideKickerText.Text = _report.Kicker;
        SlideDateSpanText.Text = $"•  {_report.DateSpanLabel}";

        BuildProgressSegments();
        ShowSlide(0, direction: 0);

        Closed += OnClosed;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _feedbackCts?.Cancel();
        _feedbackCts?.Dispose();
        _feedbackCts = null;
    }

    private void BuildProgressSegments()
    {
        ProgressSegmentsGrid.Children.Clear();
        ProgressSegmentsGrid.Columns = _slides.Count;
        _segmentBars.Clear();

        for (int i = 0; i < _slides.Count; i++)
        {
            var idx = i;
            var slideKind = _slides[i];

            var bar = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = BgTrackBrush
            };
            _segmentBars.Add(bar);

            var btn = new Button
            {
                Content = bar,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                ToolTip = $"{i + 1}. {ReplayDeckCardExporter.GetSlideBadgeTitle(slideKind)}",
                Margin = new Thickness(i == 0 ? 0 : 4, 0, i == _slides.Count - 1 ? 0 : 4, 0),
                Padding = new Thickness(0, 5, 0, 5),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };

            var template = new ControlTemplate(typeof(Button));
            var root = new FrameworkElementFactory(typeof(Border));
            root.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            root.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            root.AppendChild(cp);
            template.VisualTree = root;
            btn.Template = template;

            btn.Click += (_, _) =>
            {
                if (idx != _currentIndex)
                    ShowSlide(idx, direction: idx > _currentIndex ? 1 : -1);
            };

            ProgressSegmentsGrid.Children.Add(btn);
        }
    }

    private void ShowSlide(int index, int direction)
    {
        _currentIndex = Math.Clamp(index, 0, _slides.Count - 1);
        var slideKind = _slides[_currentIndex];

        SlideCounterText.Text = $"{_currentIndex + 1} / {_slides.Count}";
        SlideCategoryText.Text = ReplayDeckCardExporter.GetSlideBadgeTitle(slideKind);
        PrevSlideButton.IsEnabled = _currentIndex > 0;
        NextSlideButton.IsEnabled = _currentIndex < _slides.Count - 1;

        for (int i = 0; i < _segmentBars.Count; i++)
        {
            _segmentBars[i].Background = i == _currentIndex
                ? AccentAmberBrush
                : (i < _currentIndex ? AccentVisitedBrush : BgTrackBrush);
        }

        SlideBodyHost.Content = slideKind switch
        {
            ReplayDeckSlideKind.Cover => BuildCoverSlide(),
            ReplayDeckSlideKind.Headliner => BuildHeadlinerSlide(),
            ReplayDeckSlideKind.Rhythm => BuildRhythmSlide(),
            ReplayDeckSlideKind.Highlights => BuildHighlightsSlide(),
            ReplayDeckSlideKind.Memories => BuildMemoriesSlide(),
            ReplayDeckSlideKind.Summary => BuildSummarySlide(),
            _ => BuildCoverSlide()
        };

        if (direction != 0)
            AnimateSlideTransition(direction);
    }

    private void AnimateSlideTransition(int direction)
    {
        var opacityAnim = new DoubleAnimation(0.0, 1.0, SlideTransitionDuration)
        {
            EasingFunction = SlideEase
        };
        var translateAnim = new DoubleAnimation(direction > 0 ? 10.0 : -10.0, 0.0, SlideTransitionDuration)
        {
            EasingFunction = SlideEase
        };

        SlideFrame.BeginAnimation(OpacityProperty, opacityAnim);
        SlideTranslate.BeginAnimation(TranslateTransform.XProperty, translateAnim);
    }

    // Slide 1: CHRONICLE
    private UIElement BuildCoverSlide()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heroHost = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        heroHost.Children.Add(new Ellipse
        {
            Width = 420,
            Height = 190,
            Fill = HeroAmberGlowBrush,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

        var center = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        center.Children.Add(new TextBlock
        {
            Text = "TOTAL RECORDED PLAYTIME",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        center.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(_report.TotalSeconds),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 66,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 8)
        });
        center.Children.Add(new TextBlock
        {
            Text = BuildCoverContextSummary(_report),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 12,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        heroHost.Children.Add(center);
        Grid.SetRow(heroHost, 0);
        grid.Children.Add(heroHost);

        var totalPeriodDays = Math.Max(1, _report.EndDateLocal.DayNumber - _report.StartDateLocal.DayNumber + 1);
        var activePct = _report.ActiveDays > 0
            ? Math.Max(1, (int)Math.Round(_report.ActiveDays * 100.0 / totalPeriodDays))
            : 0;
        var activeSub = _report.ActiveDays > 0
            ? $"{activePct}% of period ({totalPeriodDays}d)"
            : "No active days";

        var avgPerDaySec = _report.ActiveDays > 0 ? _report.TotalSeconds / _report.ActiveDays : 0;
        var sessionsSub = _report.ActiveDays > 0
            ? $"{Formatters.FormatDuration(avgPerDaySec)} / active day"
            : "No recorded sessions";

        var topGameSub = _report.TopGames.Count > 0
            ? $"Top: {_report.TopGames[0].DisplayName}"
            : "No games recorded";

        var kpis = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
        kpis.Children.Add(BuildKpiTile("ACTIVE DAYS", _report.ActiveDays.ToString(CultureInfo.InvariantCulture), activeSub, margin: new Thickness(0, 0, 8, 0)));
        kpis.Children.Add(BuildKpiTile("SESSIONS", _report.TotalSessions.ToString(CultureInfo.InvariantCulture), sessionsSub, margin: new Thickness(4, 0, 4, 0)));
        kpis.Children.Add(BuildKpiTile("GAMES PLAYED", _report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), topGameSub, margin: new Thickness(8, 0, 0, 0)));

        Grid.SetRow(kpis, 1);
        grid.Children.Add(kpis);
        return grid;
    }

    // Slide 2: MOST PLAYED
    private UIElement BuildHeadlinerSlide()
    {
        if (_report.TopGames.Count == 0)
            return BuildCenteredMuted("No recorded playtime in this period.");

        var hasRunnerUps = _report.TopGames.Count > 1;
        var hero = _report.TopGames[0];
        _iconsByGameId.TryGetValue(hero.GameId, out var heroIcon);

        var outerStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };

        var heroCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true
        };

        var heroStripeGrid = new Grid();
        heroStripeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        heroStripeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var stripe = new Border { Background = AccentAmberBrush };
        Grid.SetColumn(stripe, 0);
        heroStripeGrid.Children.Add(stripe);

        var heroInner = new StackPanel { Margin = new Thickness(18, 15, 20, 15) };

        var heroDock = new DockPanel();
        var heroRight = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        DockPanel.SetDock(heroRight, Dock.Right);
        heroRight.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(hero.TotalSeconds),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 32,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        heroRight.Children.Add(new TextBlock
        {
            Text = $"{Math.Round(hero.SharePercent).ToString("0", CultureInfo.InvariantCulture)}% OF PERIOD  •  {hero.SessionCount.ToString(CultureInfo.InvariantCulture)} {(hero.SessionCount == 1 ? "SESSION" : "SESSIONS")}",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 10,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        heroDock.Children.Add(heroRight);

        var heroLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        heroLeft.Children.Add(BuildIconBox(heroIcon, hero.DisplayName, size: 72, cornerRadius: 10, margin: new Thickness(0, 0, 16, 0)));

        var heroMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var kickerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        kickerRow.Children.Add(new TextBlock
        {
            Text = "#1 HEADLINER",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (hero.PersonalRating.HasValue)
        {
            kickerRow.Children.Add(BuildMiniPill(DossierDisplayHelpers.FormatRatingOutOfTen(hero.PersonalRating), isAccent: true, margin: new Thickness(8, 0, 0, 0)));
        }
        if (hero.Status != GameStatus.None)
        {
            var statusLabel = hero.Status == GameStatus.OnHold ? "ON HOLD" : hero.Status.ToDbString().ToUpperInvariant();
            kickerRow.Children.Add(BuildMiniPill(statusLabel, isAccent: false, margin: new Thickness(6, 0, 0, 0)));
        }
        heroMeta.Children.Add(kickerRow);

        heroMeta.Children.Add(new TextBlock
        {
            Text = hero.DisplayName,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 415,
            Margin = new Thickness(0, 3, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(hero.Developer))
        {
            heroMeta.Children.Add(new TextBlock
            {
                Text = hero.Developer,
                FontSize = 11.5,
                Foreground = TextMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 415,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }
        heroLeft.Children.Add(heroMeta);
        heroDock.Children.Add(heroLeft);
        heroInner.Children.Add(heroDock);

        // Full-width proportional share bar for #1
        heroInner.Children.Add(BuildProportionalBar(Math.Clamp(hero.SharePercent / 100.0, 0.04, 1.0), AccentAmberBrush, height: 5, margin: new Thickness(0, 12, 0, 0)));

        Grid.SetColumn(heroInner, 1);
        heroStripeGrid.Children.Add(heroInner);
        heroCard.Child = heroStripeGrid;
        outerStack.Children.Add(heroCard);

        if (hasRunnerUps)
        {
            var listWrap = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            listWrap.Children.Add(new TextBlock
            {
                Text = "IN YOUR ROTATION",
                Style = (Style)FindResource("MicroHeaderStyle"),
                Margin = new Thickness(0, 0, 0, 7)
            });

            var card = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 4, 14, 4)
            };

            var rows = new StackPanel();
            for (int i = 1; i < _report.TopGames.Count; i++)
            {
                var entry = _report.TopGames[i];
                _iconsByGameId.TryGetValue(entry.GameId, out var icon);
                rows.Children.Add(BuildPodiumRow(entry, icon, isLast: i == _report.TopGames.Count - 1));
            }
            card.Child = rows;
            listWrap.Children.Add(card);
            outerStack.Children.Add(listWrap);
        }

        return outerStack;
    }

    private UIElement BuildPodiumRow(ReplayDeckTopGame entry, BitmapSource? icon, bool isLast)
    {
        var border = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2, 7, 2, 7)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });

        var rank = new TextBlock
        {
            Text = $"#{entry.Rank}",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(rank, 0);
        grid.Children.Add(rank);

        var iconBox = BuildIconBox(icon, entry.DisplayName, size: 28, cornerRadius: 5, margin: new Thickness(0));
        iconBox.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(iconBox, 1);
        grid.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = entry.DisplayName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{entry.SessionCount.ToString(CultureInfo.InvariantCulture)} {(entry.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(entry.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 9.5,
            Foreground = TextMutedBrush
        });
        Grid.SetColumn(titleStack, 2);
        grid.Children.Add(titleStack);

        var bar = BuildProportionalBar(Math.Clamp(entry.BarRatio, 0.04, 1.0), AccentMutedAmberBrush, height: 5, margin: new Thickness(0, 0, 12, 0));
        bar.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(bar, 3);
        grid.Children.Add(bar);

        var dur = new TextBlock
        {
            Text = Formatters.FormatDuration(entry.TotalSeconds),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(dur, 4);
        grid.Children.Add(dur);

        border.Child = grid;
        return border;
    }

    // Slide 3: TEMPO & HABITS
    private UIElement BuildRhythmSlide()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };

        var stack = new StackPanel();
        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var peakText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(_report.TimeOfDay.PeakBucketLabel)
                ? $"PEAK: {_report.TimeOfDay.PeakBucketLabel.ToUpperInvariant()}"
                : "—",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(peakText, Dock.Right);
        headerDock.Children.Add(peakText);
        headerDock.Children.Add(new TextBlock
        {
            Text = "TIME OF DAY PROFILE",
            Style = (Style)FindResource("MicroHeaderStyle"),
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(headerDock);

        var bucketsGrid = new UniformGrid { Rows = 2, Columns = 2 };
        for (int i = 0; i < _report.TimeOfDay.Buckets.Count; i++)
        {
            var bucket = _report.TimeOfDay.Buckets[i];
            var isPeak = !string.IsNullOrWhiteSpace(_report.TimeOfDay.PeakBucketLabel) &&
                         string.Equals(bucket.Label, _report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);

            var col = i % 2;
            var row = i / 2;
            var tile = new Border
            {
                Background = isPeak ? AccentSoftBgBrush : BgElevatedBrush,
                BorderBrush = isPeak ? BorderAccentSoftBrush : BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(13, 11, 13, 11),
                Margin = new Thickness(col == 0 ? 0 : 5, row == 0 ? 0 : 5, col == 0 ? 5 : 0, row == 0 ? 5 : 0)
            };

            var bStack = new StackPanel();

            var topRow = new DockPanel();
            var rightMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightMeta, Dock.Right);
            if (isPeak)
                rightMeta.Children.Add(BuildMiniPill("PEAK", isAccent: true, margin: new Thickness(0, 0, 7, 0)));
            rightMeta.Children.Add(new TextBlock
            {
                Text = bucket.RangeText,
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            topRow.Children.Add(rightMeta);
            topRow.Children.Add(new TextBlock
            {
                Text = bucket.Label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isPeak ? AccentAmberBrush : TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            bStack.Children.Add(topRow);

            var barRatio = bucket.TotalSeconds > 0 ? Math.Clamp(bucket.BarRatio, 0.04, 1.0) : 0.0;
            bStack.Children.Add(BuildProportionalBar(
                barRatio,
                isPeak ? AccentAmberBrush : AccentMutedAmberBrush,
                height: 6,
                margin: new Thickness(0, 9, 0, 8)));

            var bottomRow = new DockPanel();
            var shareStr = bucket.SharePercent <= 0 ? "0%" : (bucket.SharePercent < 0.5 ? "<1%" : $"{Math.Round(bucket.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%");
            var statsRight = new TextBlock
            {
                Text = $"{shareStr}  •  {bucket.SessionCount} {(bucket.SessionCount == 1 ? "session" : "sessions")}",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(statsRight, Dock.Right);
            bottomRow.Children.Add(statsRight);
            bottomRow.Children.Add(new TextBlock
            {
                Text = Formatters.FormatDuration(bucket.TotalSeconds),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = bucket.TotalSeconds > 0 ? TextPrimaryBrush : TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            bStack.Children.Add(bottomRow);

            tile.Child = bStack;
            bucketsGrid.Children.Add(tile);
        }

        stack.Children.Add(bucketsGrid);
        card.Child = stack;
        Grid.SetRow(card, 0);
        grid.Children.Add(card);

        var statsGrid = new UniformGrid { Rows = 1, Columns = 3 };
        var streakText = RuleHealthChecker.FormatStreakDays(_report.LongestStreakDays);
        var streakSub = _report.LongestStreakDays > 1
            ? "Consecutive active days"
            : _report.LongestStreakDays == 1
                ? "Single active day"
                : "No streak recorded";

        var activeDayVal = _report.MostActiveDayDateLocal.HasValue
            ? Formatters.FormatDuration(_report.MostActiveDaySeconds)
            : "—";
        var activeDaySub = _report.MostActiveDayDateLocal.HasValue
            ? _report.MostActiveDayDateLocal.Value.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)
            : "No activity recorded";

        var avgText = _report.TotalSessions > 0
            ? Formatters.FormatSessionDuration(_report.AverageSessionSeconds)
            : "—";
        var avgSub = _report.TotalSessions > 0
            ? $"Across {_report.TotalSessions} {(_report.TotalSessions == 1 ? "session" : "sessions")}"
            : "No sessions recorded";

        statsGrid.Children.Add(BuildKpiTile("LONGEST STREAK", streakText, streakSub, margin: new Thickness(0, 0, 8, 0)));
        statsGrid.Children.Add(BuildKpiTile("MOST ACTIVE DAY", activeDayVal, activeDaySub, margin: new Thickness(4, 0, 4, 0)));
        statsGrid.Children.Add(BuildKpiTile("AVERAGE SESSION", avgText, avgSub, margin: new Thickness(8, 0, 0, 0)));

        Grid.SetRow(statsGrid, 1);
        grid.Children.Add(statsGrid);
        return grid;
    }

    // Slide 4: HIGHLIGHTS
    private UIElement BuildHighlightsSlide()
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Top };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 18),
            MinHeight = 230
        };

        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var leftHeader = new TextBlock
        {
            Text = "LONGEST SINGLE SESSION",
            Style = (Style)FindResource("MicroHeaderStyle"),
            Margin = new Thickness(0, 0, 0, 14)
        };
        Grid.SetRow(leftHeader, 0);
        leftGrid.Children.Add(leftHeader);

        var leftBody = new StackPanel();
        if (_report.LongestSession is { } ls)
        {
            _iconsByGameId.TryGetValue(ls.GameId, out var lsIcon);
            leftBody.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(ls.DurationSeconds),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 36,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(BuildIconBox(lsIcon, ls.GameDisplayName, size: 52, cornerRadius: 8, margin: new Thickness(0, 0, 12, 0)));

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(new TextBlock
            {
                Text = ls.GameDisplayName,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 230
            });
            meta.Children.Add(new TextBlock
            {
                Text = ls.StartedAtLocal.ToString("ddd, MMM d, yyyy • HH:mm", CultureInfo.InvariantCulture),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 10.5,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 3, 0, 0)
            });
            row.Children.Add(meta);
            leftBody.Children.Add(row);

            if (!string.IsNullOrWhiteSpace(ls.Note))
            {
                var quote = new Border
                {
                    Background = BgQuoteBrush,
                    BorderBrush = BorderAccentSoftBrush,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    CornerRadius = new CornerRadius(0, 4, 4, 0),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 14, 0, 0)
                };
                quote.Child = new TextBlock
                {
                    Text = $"“{ls.Note.Trim()}”",
                    FontSize = 11.5,
                    FontStyle = FontStyles.Italic,
                    LineHeight = 16,
                    MaxHeight = 34,
                    Foreground = TextSecondaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                leftBody.Children.Add(quote);
            }
        }
        else
        {
            leftBody.Children.Add(new TextBlock
            {
                Text = "No recorded sessions.",
                FontSize = 12.5,
                Foreground = TextMutedBrush
            });
        }

        Grid.SetRow(leftBody, 1);
        leftGrid.Children.Add(leftBody);
        leftCard.Child = leftGrid;
        Grid.SetColumn(leftCard, 0);
        grid.Children.Add(leftCard);

        var rightCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 18),
            MinHeight = 230
        };

        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var compHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (_report.CompletedGames.Count > 0)
        {
            var badge = new TextBlock
            {
                Text = $"{_report.CompletedGames.Count} FINISHED",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(badge, Dock.Right);
            compHeader.Children.Add(badge);
        }
        compHeader.Children.Add(new TextBlock
        {
            Text = "COMPLETED TITLES",
            Style = (Style)FindResource("MicroHeaderStyle"),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(compHeader, 0);
        rightGrid.Children.Add(compHeader);

        if (_report.CompletedGames.Count > 0)
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            for (int i = 0; i < _report.CompletedGames.Count; i++)
            {
                var comp = _report.CompletedGames[i];
                _iconsByGameId.TryGetValue(comp.GameId, out var icon);

                var row = new Border
                {
                    BorderBrush = BorderDividerBrush,
                    BorderThickness = i == _report.CompletedGames.Count - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 8, 0, 8)
                };

                var dock = new DockPanel();
                if (comp.PersonalRating.HasValue)
                {
                    var pill = BuildMiniPill(DossierDisplayHelpers.FormatRatingOutOfTen(comp.PersonalRating), isAccent: true, margin: new Thickness(8, 0, 0, 0));
                    DockPanel.SetDock(pill, Dock.Right);
                    dock.Children.Add(pill);
                }

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(BuildIconBox(icon, comp.DisplayName, size: 32, cornerRadius: 6, margin: new Thickness(0, 0, 10, 0)));

                var cMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                cMeta.Children.Add(new TextBlock
                {
                    Text = comp.DisplayName,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 245
                });
                var sub = comp.CompletedAtLocal.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
                if (comp.YearPlaytimeSeconds > 0)
                    sub += $"  •  {Formatters.FormatDuration(comp.YearPlaytimeSeconds)}";
                cMeta.Children.Add(new TextBlock
                {
                    Text = sub,
                    FontFamily = (FontFamily)FindResource("FontMono"),
                    FontSize = 9.5,
                    Foreground = TextMutedBrush,
                    Margin = new Thickness(0, 1, 0, 0)
                });
                left.Children.Add(cMeta);
                dock.Children.Add(left);

                row.Child = dock;
                stack.Children.Add(row);
            }

            Grid.SetRow(stack, 1);
            rightGrid.Children.Add(stack);
        }
        else
        {
            var empty = new TextBlock
            {
                Text = $"No games marked Completed in {_report.PeriodTitle}.",
                FontSize = 12.5,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            };
            Grid.SetRow(empty, 1);
            rightGrid.Children.Add(empty);
        }

        rightCard.Child = rightGrid;
        Grid.SetColumn(rightCard, 2);
        grid.Children.Add(rightCard);
        return grid;
    }

    // Slide 5: MEMORIES
    private UIElement BuildMemoriesSlide()
    {
        var moments = _report.CapturedMoments;
        if (moments.Count == 0)
            return BuildCenteredMuted("No matched screenshots captured in this period.");

        var cols = moments.Count == 1 ? 1 : 2;
        var rows = moments.Count <= 2 ? 1 : 2;
        var grid = new UniformGrid { Rows = rows, Columns = cols };
        var allShots = moments.Select(static m => m.Screenshot).ToList();

        for (int i = 0; i < moments.Count; i++)
        {
            var momentIndex = i;
            var moment = moments[i];
            _momentBitmaps.TryGetValue(moment.Screenshot.FilePath, out var bmp);

            var frame = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderFrameBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                ClipToBounds = true
            };

            var inner = new Grid();
            if (bmp is not null)
            {
                inner.Children.Add(new Image
                {
                    Source = bmp,
                    Stretch = Stretch.UniformToFill
                });
            }

            var caption = new Border
            {
                Background = MemoryScrimBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(12, 22, 12, 8)
            };
            var capDock = new DockPanel();
            var dateTxt = new TextBlock
            {
                Text = moment.CapturedAtLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(dateTxt, Dock.Right);
            capDock.Children.Add(dateTxt);
            capDock.Children.Add(new TextBlock
            {
                Text = moment.GameDisplayName,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            caption.Child = capDock;
            inner.Children.Add(caption);
            frame.Child = inner;

            var btn = new Button
            {
                Content = frame,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
                Margin = new Thickness(5),
                ToolTip = $"{moment.GameDisplayName} — Click to open in Lightbox"
            };
            var tpl = new ControlTemplate(typeof(Button));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            tpl.VisualTree = cp;
            btn.Template = tpl;
            btn.MouseEnter += (_, _) => frame.BorderBrush = AccentAmberBrush;
            btn.MouseLeave += (_, _) => frame.BorderBrush = BorderFrameBrush;
            btn.Click += (_, _) => OpenMomentLightbox(moment, allShots, momentIndex);

            grid.Children.Add(btn);
        }

        return grid;
    }

    private void OpenMomentLightbox(ReplayDeckMoment moment, IReadOnlyList<CachedScreenshot> allShots, int index)
    {
        _iconsByGameId.TryGetValue(moment.GameId, out var icon);
        var meta = $"{_report.PeriodTitle}  •  Captured {moment.CapturedAtLocal.ToString("MMM d, yyyy HH:mm", CultureInfo.InvariantCulture)}";
        var dialog = new ScreenshotLightboxDialog(
            moment.GameDisplayName,
            icon,
            meta,
            allShots,
            initialIndex: index)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    // Slide 6: SUMMARY (Zero #1 duplication — Left: Composition Breakdown, Right: Ranked Top Games)
    private UIElement BuildSummarySlide()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cols = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

        var segments = ReplayDeckCompositionHelper.BuildSegments(_report);

        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 16, 20, 16)
        };

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = _report.PeriodTitle.ToUpperInvariant(),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = TextSecondaryBrush
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(_report.TotalSeconds),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 46,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            Margin = new Thickness(0, 2, 0, 14)
        });

        if (segments.Count > 0)
        {
            leftStack.Children.Add(new Border
            {
                Height = 1,
                Background = BorderDividerBrush,
                Margin = new Thickness(0, 0, 0, 12)
            });

            leftStack.Children.Add(new TextBlock
            {
                Text = "PLAYTIME COMPOSITION",
                Style = (Style)FindResource("MicroHeaderStyle"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            leftStack.Children.Add(BuildCompositionBar(segments, height: 8));

            var legend = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var seg in segments)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
                var pctText = new TextBlock
                {
                    Text = $"{Math.Round(seg.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%",
                    FontFamily = (FontFamily)FindResource("FontMono"),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                DockPanel.SetDock(pctText, Dock.Right);
                row.Children.Add(pctText);

                var leftLegend = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftLegend.Children.Add(new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(2),
                    Background = BrushFromHex(seg.HexColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                });
                leftLegend.Children.Add(new TextBlock
                {
                    Text = seg.Label,
                    FontSize = 11.5,
                    Foreground = seg.IsOthers ? TextMutedBrush : TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 225,
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(leftLegend);
                legend.Children.Add(row);
            }
            leftStack.Children.Add(legend);
        }

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        cols.Children.Add(leftCard);

        var rightCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 15, 18, 15)
        };

        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var rightHeader = new TextBlock
        {
            Text = "TOP GAMES",
            Style = (Style)FindResource("MicroHeaderStyle"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        Grid.SetRow(rightHeader, 0);
        rightGrid.Children.Add(rightHeader);

        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var topCount = Math.Min(4, _report.TopGames.Count);
        for (int i = 0; i < topCount; i++)
        {
            var g = _report.TopGames[i];
            _iconsByGameId.TryGetValue(g.GameId, out var icon);
            var barHex = i switch
            {
                0 => ReplayDeckCompositionHelper.Top1ColorHex,
                1 => ReplayDeckCompositionHelper.Top2ColorHex,
                2 => ReplayDeckCompositionHelper.Top3ColorHex,
                _ => ReplayDeckCompositionHelper.OthersColorHex
            };
            var barBrush = BrushFromHex(barHex);

            var row = new Border
            {
                BorderBrush = BorderDividerBrush,
                BorderThickness = i == topCount - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 7, 0, 7)
            };

            var rowStack = new StackPanel();
            var dock = new DockPanel();
            var dur = new TextBlock
            {
                Text = Formatters.FormatDuration(g.TotalSeconds),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = i == 0 ? AccentAmberBrush : TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(dur, Dock.Right);
            dock.Children.Add(dur);

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = $"#{g.Rank}",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = i == 0 ? AccentAmberBrush : TextMutedBrush,
                Width = 22,
                VerticalAlignment = VerticalAlignment.Center
            });
            left.Children.Add(BuildIconBox(icon, g.DisplayName, size: 28, cornerRadius: 5, margin: new Thickness(0, 0, 9, 0)));

            var gMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            gMeta.Children.Add(new TextBlock
            {
                Text = g.DisplayName,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 205
            });
            gMeta.Children.Add(new TextBlock
            {
                Text = $"{g.SessionCount.ToString(CultureInfo.InvariantCulture)} {(g.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(g.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextMutedBrush
            });
            left.Children.Add(gMeta);
            dock.Children.Add(left);

            rowStack.Children.Add(dock);
            rowStack.Children.Add(BuildProportionalBar(Math.Clamp(g.BarRatio, 0.04, 1.0), barBrush, height: 3, margin: new Thickness(22, 5, 0, 0)));

            row.Child = rowStack;
            rightStack.Children.Add(row);
        }

        Grid.SetRow(rightStack, 1);
        rightGrid.Children.Add(rightStack);
        rightCard.Child = rightGrid;
        Grid.SetColumn(rightCard, 2);
        cols.Children.Add(rightCard);

        Grid.SetRow(cols, 0);
        grid.Children.Add(cols);

        var bottomKpis = new UniformGrid { Rows = 1, Columns = 4 };
        bottomKpis.Children.Add(BuildKpiTile("ACTIVE DAYS", _report.ActiveDays.ToString(CultureInfo.InvariantCulture), margin: new Thickness(0, 0, 8, 0)));
        bottomKpis.Children.Add(BuildKpiTile("SESSIONS", _report.TotalSessions.ToString(CultureInfo.InvariantCulture), margin: new Thickness(4, 0, 4, 0)));
        bottomKpis.Children.Add(BuildKpiTile("PEAK WINDOW", _report.TimeOfDay.PeakBucketLabel ?? "—", margin: new Thickness(4, 0, 4, 0)));
        bottomKpis.Children.Add(BuildKpiTile("GAMES PLAYED", _report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), margin: new Thickness(8, 0, 0, 0)));

        Grid.SetRow(bottomKpis, 1);
        grid.Children.Add(bottomKpis);
        return grid;
    }

    private static string BuildCoverContextSummary(ReplayDeckReport report)
    {
        var parts = new List<string>(2);
        if (report.TotalSessions > 0 && report.AverageSessionSeconds > 0)
            parts.Add($"{Formatters.FormatSessionDuration(report.AverageSessionSeconds)} avg session");
        if (!string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel))
            parts.Add($"Peak: {report.TimeOfDay.PeakBucketLabel}");
        if (parts.Count == 0)
            parts.Add(report.DateSpanLabel);
        return string.Join("  •  ", parts);
    }

    private Border BuildMiniPill(string text, bool isAccent, Thickness margin) => new()
    {
        Background = isAccent ? AccentSoftBgBrush : BgElevatedBrush,
        BorderBrush = isAccent ? BorderAccentSoftBrush : BorderCardBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(3),
        Padding = new Thickness(6, 1.5, 6, 1.5),
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = isAccent ? AccentAmberBrush : TextSecondaryBrush
        }
    };

    private static Border BuildProportionalBar(double ratio, Brush fillBrush, double height, Thickness margin)
    {
        var clamped = Math.Clamp(ratio, 0.0, 1.0);
        var track = new Border
        {
            Height = height,
            Background = BgTrackBrush,
            CornerRadius = new CornerRadius(height / 2.0),
            Margin = margin,
            ClipToBounds = true
        };

        if (clamped > 0)
        {
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - clamped), GridUnitType.Star) });

            var fill = new Border
            {
                Background = fillBrush,
                CornerRadius = new CornerRadius(height / 2.0)
            };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;
        }

        return track;
    }

    private static Border BuildCompositionBar(IReadOnlyList<ReplayDeckCompositionSegment> segments, double height)
    {
        var track = new Border
        {
            Height = height,
            Background = BgTrackBrush,
            CornerRadius = new CornerRadius(height / 2.0),
            ClipToBounds = true
        };

        var grid = new Grid();
        for (int i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            var weight = Math.Max(0.02, seg.ShareRatio);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });

            var piece = new Border
            {
                Background = BrushFromHex(seg.HexColor),
                Margin = new Thickness(i == 0 ? 0 : 1, 0, 0, 0)
            };
            Grid.SetColumn(piece, i);
            grid.Children.Add(piece);
        }

        track.Child = grid;
        return track;
    }

    private Border BuildKpiTile(string label, string value, string? subtitle = null, Thickness margin = default)
    {
        var border = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(13, 10, 13, 10),
            Margin = margin
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 18.5,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        border.Child = stack;
        return border;
    }

    private Border BuildIconBox(BitmapSource? icon, string displayName, double size, double cornerRadius, Thickness margin)
    {
        var frame = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = BgIconWellBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            Margin = margin,
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (icon is not null)
        {
            var pad = Math.Max(2, Math.Round(size * 0.08));
            frame.Child = new Image
            {
                Source = icon,
                Width = size - (pad * 2),
                Height = size - (pad * 2),
                Stretch = Stretch.Uniform
            };
        }
        else
        {
            var initial = string.IsNullOrWhiteSpace(displayName) ? "?" : displayName.Trim()[0].ToString().ToUpperInvariant();
            frame.Child = new TextBlock
            {
                Text = initial,
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = Math.Max(11, Math.Round(size * 0.34)),
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return frame;
    }

    private static UIElement BuildCenteredMuted(string message) => new TextBlock
    {
        Text = message,
        FontSize = 13,
        Foreground = TextMutedBrush,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void PrevSlide_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex > 0)
            ShowSlide(_currentIndex - 1, direction: -1);
    }

    private void NextSlide_Click(object sender, RoutedEventArgs e)
    {
        if (_currentIndex < _slides.Count - 1)
            ShowSlide(_currentIndex + 1, direction: 1);
    }

    private async void CopySlide_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var slideKind = _slides[_currentIndex];
            var exporter = new ReplayDeckCardExporter();
            var bmp = exporter.RenderSlideBitmap(_report, slideKind, _iconsByGameId, _momentBitmaps, _appEmblem);
            Clipboard.SetImage(bmp);
            await FlashExportFeedbackAsync("Copied");
        }
        catch (Exception ex)
        {
            await FlashExportFeedbackAsync($"Copy failed: {ex.Message}");
        }
    }

    private async void SaveSlidePng_Click(object sender, RoutedEventArgs e)
    {
        var slideKind = _slides[_currentIndex];
        var dialog = new SaveFileDialog
        {
            Title = "Save Replay Deck Slide (PNG)",
            Filter = "PNG Image (*.png)|*.png",
            FileName = ReplayDeckCardExporter.GetSuggestedFileName(_report, slideKind)
        };

        if (dialog.ShowDialog(this) != true)
            return;

        try
        {
            var exporter = new ReplayDeckCardExporter();
            exporter.ExportSlidePng(_report, slideKind, _iconsByGameId, _momentBitmaps, _appEmblem, dialog.FileName);
            await FlashExportFeedbackAsync($"Saved {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            TactusMessageDialog.ShowError(this, "Save Replay Slide", $"Could not save PNG:\n{ex.Message}");
        }
    }

    private async Task FlashExportFeedbackAsync(string text)
    {
        _feedbackCts?.Cancel();
        _feedbackCts?.Dispose();
        var cts = new CancellationTokenSource();
        _feedbackCts = cts;
        var token = cts.Token;

        ExportFeedbackText.Text = text;
        ExportFeedbackText.Visibility = Visibility.Visible;

        try
        {
            await Task.Delay(1800, token);
            if (!token.IsCancellationRequested && IsLoaded)
                ExportFeedbackText.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (e.Key is Key.Left or Key.A)
        {
            e.Handled = true;
            if (_currentIndex > 0)
                ShowSlide(_currentIndex - 1, direction: -1);
            return;
        }

        if (e.Key is Key.Right or Key.D or Key.Space)
        {
            e.Handled = true;
            if (_currentIndex < _slides.Count - 1)
                ShowSlide(_currentIndex + 1, direction: 1);
        }
    }

    private static RadialGradientBrush CreateHeroGlowBrush()
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, 0xE0, 0x9F, 0x3E), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x09, 0xE0, 0x9F, 0x3E), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE0, 0x9F, 0x3E), 1.0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateMemoryScrimBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x0B, 0x0B, 0x0D), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 0x0B, 0x0B, 0x0D), 0.48));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xD9, 0x0B, 0x0B, 0x0D), 1.0));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush BrushFromHex(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b) =>
        FreezeBrush(255, r, g, b);

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}

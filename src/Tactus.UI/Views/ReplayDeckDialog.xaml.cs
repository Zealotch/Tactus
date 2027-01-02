using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Tactus.Core;
using Tactus.UI.Helpers;
using Tactus.UI.Services;

namespace Tactus.UI.Views;

public partial class ReplayDeckDialog : Window
{
    private static readonly Duration SlideTransitionDuration = new(TimeSpan.FromMilliseconds(140));
    private static readonly CubicEase SlideEase = new() { EasingMode = EasingMode.EaseOut };

    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x16, 0x16, 0x19);
    private static readonly SolidColorBrush BgElevatedBrush = FreezeBrush(0x1D, 0x1D, 0x21);
    private static readonly SolidColorBrush BgTrackBrush = FreezeBrush(0x24, 0x24, 0x28);
    private static readonly SolidColorBrush BgIconWellBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BorderCardBrush = FreezeBrush(0x27, 0x27, 0x2C);
    private static readonly SolidColorBrush BorderDividerBrush = FreezeBrush(0x22, 0x22, 0x26);
    private static readonly SolidColorBrush BorderAccentSoftBrush = FreezeBrush(0x55, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentMutedAmberBrush = FreezeBrush(0x9E, 0x71, 0x2C);
    private static readonly SolidColorBrush AccentVisitedBrush = FreezeBrush(0x6E, 0x50, 0x21);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x1D, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF4, 0xF4, 0xF2);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0xA0, 0xA0, 0xA6);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x70, 0x70, 0x76);
    private static readonly SolidColorBrush ScrimBgBrush = FreezeBrush(0xCC, 0x0D, 0x0D, 0x0E);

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

        // Preload matched moment bitmaps strictly via SafeImageLoader (no file locks)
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

    private UIElement BuildCoverSlide()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var center = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        center.Children.Add(new TextBlock
        {
            Text = "TOTAL RECORDED PLAYTIME",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        center.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(_report.TotalSeconds),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 68,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 8)
        });
        center.Children.Add(new TextBlock
        {
            Text = _report.DateSpanLabel,
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 12.5,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        Grid.SetRow(center, 0);
        grid.Children.Add(center);

        var kpis = new UniformGrid { Rows = 1, Columns = 3 };
        kpis.Children.Add(BuildKpiTile("ACTIVE DAYS", _report.ActiveDays.ToString(CultureInfo.InvariantCulture), margin: new Thickness(0, 0, 10, 0)));
        kpis.Children.Add(BuildKpiTile("SESSIONS", _report.TotalSessions.ToString(CultureInfo.InvariantCulture), margin: new Thickness(5, 0, 5, 0)));
        kpis.Children.Add(BuildKpiTile("GAMES PLAYED", _report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), margin: new Thickness(10, 0, 0, 0)));

        Grid.SetRow(kpis, 1);
        grid.Children.Add(kpis);
        return grid;
    }

    private UIElement BuildHeadlinerSlide()
    {
        if (_report.TopGames.Count == 0)
            return BuildCenteredMuted("No recorded playtime in this period.");

        var grid = new Grid();
        var hasRunnerUps = _report.TopGames.Count > 1;
        grid.RowDefinitions.Add(new RowDefinition { Height = hasRunnerUps ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        if (hasRunnerUps)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var hero = _report.TopGames[0];
        _iconsByGameId.TryGetValue(hero.GameId, out var heroIcon);

        var heroCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 16, 20, 16),
            VerticalAlignment = hasRunnerUps ? VerticalAlignment.Top : VerticalAlignment.Center
        };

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
            Text = $"{Math.Round(hero.SharePercent):0}% OF PERIOD  •  {hero.SessionCount} {(hero.SessionCount == 1 ? "SESSION" : "SESSIONS")}",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 10,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        heroDock.Children.Add(heroRight);

        var heroLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        heroLeft.Children.Add(BuildIconBox(heroIcon, hero.DisplayName, size: 64, cornerRadius: 9, margin: new Thickness(0, 0, 16, 0)));

        var heroMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        heroMeta.Children.Add(new TextBlock
        {
            Text = "#1 HEADLINER",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush
        });
        heroMeta.Children.Add(new TextBlock
        {
            Text = hero.DisplayName,
            FontSize = 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 440,
            Margin = new Thickness(0, 2, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(hero.Developer))
        {
            heroMeta.Children.Add(new TextBlock
            {
                Text = hero.Developer,
                FontSize = 11.5,
                Foreground = TextMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 440,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }
        heroLeft.Children.Add(heroMeta);
        heroDock.Children.Add(heroLeft);
        heroCard.Child = heroDock;

        Grid.SetRow(heroCard, 0);
        grid.Children.Add(heroCard);

        if (hasRunnerUps)
        {
            var listWrap = new StackPanel { Margin = new Thickness(0, 16, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            listWrap.Children.Add(new TextBlock
            {
                Text = "IN YOUR ROTATION",
                Style = (Style)FindResource("MicroHeaderStyle"),
                Margin = new Thickness(0, 0, 0, 8)
            });

            var card = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 6, 14, 6)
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

            Grid.SetRow(listWrap, 1);
            grid.Children.Add(listWrap);
        }

        return grid;
    }

    private UIElement BuildPodiumRow(ReplayDeckTopGame entry, BitmapSource? icon, bool isLast)
    {
        var border = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2, 8, 2, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });

        var rank = new TextBlock
        {
            Text = $"#{entry.Rank}",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 12,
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
            Text = $"{entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(entry.SharePercent):0}%",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 9.5,
            Foreground = TextMutedBrush
        });
        Grid.SetColumn(titleStack, 2);
        grid.Children.Add(titleStack);

        var barTrack = new Border
        {
            Height = 4,
            Background = BgTrackBrush,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        barTrack.Child = new Border
        {
            Width = Math.Max(6, Math.Round(148 * Math.Clamp(entry.BarRatio, 0.04, 1.0))),
            Background = AccentMutedAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2)
        };
        Grid.SetColumn(barTrack, 3);
        grid.Children.Add(barTrack);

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
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 14)
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var peakText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(_report.TimeOfDay.PeakBucketLabel)
                ? $"PEAK: {_report.TimeOfDay.PeakBucketLabel.ToUpperInvariant()}"
                : "—",
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 11,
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

        var bucketsGrid = new UniformGrid { Rows = 1, Columns = 4 };
        foreach (var bucket in _report.TimeOfDay.Buckets)
        {
            var isPeak = !string.IsNullOrWhiteSpace(_report.TimeOfDay.PeakBucketLabel) &&
                         string.Equals(bucket.Label, _report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);

            var tile = new Border
            {
                Background = isPeak ? AccentSoftBgBrush : BgElevatedBrush,
                BorderBrush = isPeak ? BorderAccentSoftBrush : BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 12, 12, 12),
                Margin = new Thickness(4, 0, 4, 0)
            };

            var bStack = new StackPanel();
            bStack.Children.Add(new TextBlock
            {
                Text = bucket.Label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isPeak ? AccentAmberBrush : TextPrimaryBrush
            });
            bStack.Children.Add(new TextBlock
            {
                Text = bucket.RangeText,
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 2, 0, 10)
            });

            var barHost = new Grid { Height = 56, Margin = new Thickness(0, 0, 0, 10) };
            barHost.Children.Add(new Border
            {
                Height = 2,
                Background = BgTrackBrush,
                VerticalAlignment = VerticalAlignment.Bottom
            });
            if (bucket.TotalSeconds > 0)
            {
                barHost.Children.Add(new Border
                {
                    Height = Math.Max(6, Math.Round(52 * Math.Clamp(bucket.BarRatio, 0.08, 1.0))),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    Background = isPeak ? AccentAmberBrush : AccentMutedAmberBrush
                });
            }
            bStack.Children.Add(barHost);

            var shareStr = bucket.SharePercent <= 0 ? "0%" : (bucket.SharePercent < 0.5 ? "<1%" : $"{Math.Round(bucket.SharePercent):0}%");
            bStack.Children.Add(new TextBlock
            {
                Text = Formatters.FormatDuration(bucket.TotalSeconds),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush
            });
            bStack.Children.Add(new TextBlock
            {
                Text = $"{shareStr} • {bucket.SessionCount} {(bucket.SessionCount == 1 ? "session" : "sessions")}",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 2, 0, 0)
            });

            tile.Child = bStack;
            bucketsGrid.Children.Add(tile);
        }

        stack.Children.Add(bucketsGrid);
        card.Child = stack;
        Grid.SetRow(card, 0);
        grid.Children.Add(card);

        var statsGrid = new UniformGrid { Rows = 1, Columns = 3 };
        var streakText = _report.LongestStreakDays > 0
            ? (_report.LongestStreakDays == 1 ? "1 day" : $"{_report.LongestStreakDays} days")
            : "—";
        var activeDayVal = _report.MostActiveDayDateLocal.HasValue
            ? Formatters.FormatDuration(_report.MostActiveDaySeconds)
            : "—";
        var activeDaySub = _report.MostActiveDayDateLocal.HasValue
            ? _report.MostActiveDayDateLocal.Value.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)
            : null;
        var avgText = _report.TotalSessions > 0
            ? Formatters.FormatSessionDuration(_report.AverageSessionSeconds)
            : "—";

        statsGrid.Children.Add(BuildKpiTile("LONGEST STREAK", streakText, margin: new Thickness(0, 0, 10, 0)));
        statsGrid.Children.Add(BuildKpiTile("MOST ACTIVE DAY", activeDayVal, activeDaySub, margin: new Thickness(5, 0, 5, 0)));
        statsGrid.Children.Add(BuildKpiTile("AVERAGE SESSION", avgText, margin: new Thickness(10, 0, 0, 0)));

        Grid.SetRow(statsGrid, 1);
        grid.Children.Add(statsGrid);
        return grid;
    }

    private UIElement BuildHighlightsSlide()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 18, 20, 18)
        };

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = "LONGEST SINGLE SESSION",
            Style = (Style)FindResource("MicroHeaderStyle"),
            Margin = new Thickness(0, 0, 0, 14)
        });

        if (_report.LongestSession is { } ls)
        {
            _iconsByGameId.TryGetValue(ls.GameId, out var lsIcon);
            leftStack.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(ls.DurationSeconds),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 38,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            row.Children.Add(BuildIconBox(lsIcon, ls.GameDisplayName, size: 42, cornerRadius: 7, margin: new Thickness(0, 0, 12, 0)));

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(new TextBlock
            {
                Text = ls.GameDisplayName,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 240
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
            leftStack.Children.Add(row);
        }
        else
        {
            leftStack.Children.Add(new TextBlock
            {
                Text = "No recorded sessions.",
                FontSize = 12.5,
                Foreground = TextMutedBrush
            });
        }

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        grid.Children.Add(leftCard);

        var rightCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 18, 20, 18)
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
            var stack = new StackPanel();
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
                    var pill = new Border
                    {
                        Background = AccentSoftBgBrush,
                        BorderBrush = BorderAccentSoftBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(6, 1.5, 6, 1.5),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0)
                    };
                    DockPanel.SetDock(pill, Dock.Right);
                    pill.Child = new TextBlock
                    {
                        Text = $"{comp.PersonalRating.Value}/10",
                        FontFamily = (FontFamily)FindResource("FontMono"),
                        FontSize = 10.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = AccentAmberBrush
                    };
                    dock.Children.Add(pill);
                }

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(BuildIconBox(icon, comp.DisplayName, size: 28, cornerRadius: 5, margin: new Thickness(0, 0, 10, 0)));

                var cMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                cMeta.Children.Add(new TextBlock
                {
                    Text = comp.DisplayName,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 250
                });
                var sub = comp.CompletedAtLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
                if (comp.YearPlaytimeSeconds > 0)
                    sub += $"  •  {Formatters.FormatDuration(comp.YearPlaytimeSeconds)}";
                cMeta.Children.Add(new TextBlock
                {
                    Text = sub,
                    FontFamily = (FontFamily)FindResource("FontMono"),
                    FontSize = 9.5,
                    Foreground = TextMutedBrush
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
                BorderBrush = BorderCardBrush,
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
                Background = ScrimBgBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(10, 6, 10, 6)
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
            btn.MouseLeave += (_, _) => frame.BorderBrush = BorderCardBrush;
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

    private UIElement BuildSummarySlide()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cols = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 18, 20, 18)
        };

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = _report.PeriodTitle.ToUpperInvariant(),
            FontFamily = (FontFamily)FindResource("FontMono"),
            FontSize = 11,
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

        if (_report.TopGames.Count > 0)
        {
            var top1 = _report.TopGames[0];
            _iconsByGameId.TryGetValue(top1.GameId, out var top1Icon);

            leftStack.Children.Add(new Border
            {
                Height = 1,
                Background = BorderDividerBrush,
                Margin = new Thickness(0, 0, 0, 14)
            });

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(BuildIconBox(top1Icon, top1.DisplayName, size: 48, cornerRadius: 7, margin: new Thickness(0, 0, 12, 0)));

            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(new TextBlock
            {
                Text = "#1 MOST PLAYED",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            });
            meta.Children.Add(new TextBlock
            {
                Text = top1.DisplayName,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 270,
                Margin = new Thickness(0, 2, 0, 0)
            });
            meta.Children.Add(new TextBlock
            {
                Text = $"{Formatters.FormatDuration(top1.TotalSeconds)}  •  {Math.Round(top1.SharePercent):0}% share",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 10.5,
                Foreground = TextSecondaryBrush
            });
            row.Children.Add(meta);
            leftStack.Children.Add(row);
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
            Padding = new Thickness(18, 16, 18, 16)
        };

        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rightStack.Children.Add(new TextBlock
        {
            Text = "TOP GAMES",
            Style = (Style)FindResource("MicroHeaderStyle"),
            Margin = new Thickness(0, 0, 0, 10)
        });

        var topCount = Math.Min(3, _report.TopGames.Count);
        for (int i = 0; i < topCount; i++)
        {
            var g = _report.TopGames[i];
            _iconsByGameId.TryGetValue(g.GameId, out var icon);

            var row = new Border
            {
                BorderBrush = BorderDividerBrush,
                BorderThickness = i == topCount - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 10, 0, 10)
            };

            var dock = new DockPanel();
            var dur = new TextBlock
            {
                Text = Formatters.FormatDuration(g.TotalSeconds),
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 12.5,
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
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = i == 0 ? AccentAmberBrush : TextMutedBrush,
                Width = 24,
                VerticalAlignment = VerticalAlignment.Center
            });
            left.Children.Add(BuildIconBox(icon, g.DisplayName, size: 30, cornerRadius: 5, margin: new Thickness(0, 0, 9, 0)));

            var gMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            gMeta.Children.Add(new TextBlock
            {
                Text = g.DisplayName,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 185
            });
            gMeta.Children.Add(new TextBlock
            {
                Text = $"{g.SessionCount} {(g.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(g.SharePercent):0}%",
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 9.5,
                Foreground = TextMutedBrush
            });
            left.Children.Add(gMeta);
            dock.Children.Add(left);

            row.Child = dock;
            rightStack.Children.Add(row);
        }

        rightCard.Child = rightStack;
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

    private Border BuildKpiTile(string label, string value, string? subtitle = null, Thickness margin = default)
    {
        var border = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(14, 11, 14, 11),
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
            FontSize = 19,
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

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b) =>
        FreezeBrush(255, r, g, b);

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}

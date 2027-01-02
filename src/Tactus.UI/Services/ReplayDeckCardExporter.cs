using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Tactus.Core;
using Path = System.IO.Path;

namespace Tactus.UI.Services;

public sealed class ReplayDeckCardExporter
{
    public const int LogicalWidth = 1040;
    public const int LogicalHeight = 580;
    public const double RenderDpi = 192.0; // 2x crisp DPI
    public const int PixelWidth = LogicalWidth * 2;
    public const int PixelHeight = LogicalHeight * 2;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0E, 0x0E, 0x10);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x15, 0x15, 0x18);
    private static readonly SolidColorBrush BgElevatedBrush = FreezeBrush(0x1B, 0x1B, 0x1F);
    private static readonly SolidColorBrush BgQuoteBrush = FreezeBrush(0x11, 0x11, 0x14);
    private static readonly SolidColorBrush BgTrackBrush = FreezeBrush(0x1D, 0x1D, 0x22);
    private static readonly SolidColorBrush BgIconWellBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BorderOuterBrush = FreezeBrush(0x27, 0x27, 0x2C);
    private static readonly SolidColorBrush BorderCardBrush = FreezeBrush(0x25, 0x25, 0x2A);
    private static readonly SolidColorBrush BorderFrameBrush = FreezeBrush(0x2A, 0x2A, 0x30);
    private static readonly SolidColorBrush BorderDividerBrush = FreezeBrush(0x22, 0x22, 0x26);
    private static readonly SolidColorBrush BorderAccentSoftBrush = FreezeBrush(0x55, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentMutedAmberBrush = FreezeBrush(0xB8, 0x82, 0x32);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x1D, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF4, 0xF4, 0xF2);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0xA0, 0xA0, 0xA6);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x70, 0x70, 0x76);

    private static readonly RadialGradientBrush HeroAmberGlowBrush = CreateHeroGlowBrush();
    private static readonly LinearGradientBrush MemoryScrimBrush = CreateMemoryScrimBrush();

    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public static string GetSlideBadgeTitle(ReplayDeckSlideKind kind) => kind switch
    {
        ReplayDeckSlideKind.Cover => "CHRONICLE",
        ReplayDeckSlideKind.Headliner => "MOST PLAYED",
        ReplayDeckSlideKind.Rhythm => "TEMPO & HABITS",
        ReplayDeckSlideKind.Highlights => "HIGHLIGHTS",
        ReplayDeckSlideKind.Memories => "MEMORIES",
        ReplayDeckSlideKind.Summary => "SUMMARY",
        _ => "REPLAY"
    };

    public static string GetSuggestedFileName(ReplayDeckReport report, ReplayDeckSlideKind kind)
    {
        var slideSlug = kind switch
        {
            ReplayDeckSlideKind.Cover => "chronicle",
            ReplayDeckSlideKind.Headliner => "most-played",
            ReplayDeckSlideKind.Rhythm => "rhythm",
            ReplayDeckSlideKind.Highlights => "highlights",
            ReplayDeckSlideKind.Memories => "memories",
            ReplayDeckSlideKind.Summary => "summary",
            _ => "slide"
        };

        var sanitizedPeriod = SanitizeSlug(report.FileSlug);
        return $"tactus-replay-{sanitizedPeriod}-{slideSlug}.png";
    }

    public void ExportSlidePng(
        ReplayDeckReport report,
        ReplayDeckSlideKind slideKind,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId,
        IReadOnlyDictionary<string, BitmapSource?> momentBitmapsByPath,
        BitmapSource? appEmblem,
        string targetPath)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var bytes = RenderSlidePngBytes(report, slideKind, iconsByGameId, momentBitmapsByPath, appEmblem);
        WriteBytesAtomically(bytes, targetPath);
    }

    public BitmapSource RenderSlideBitmap(
        ReplayDeckReport report,
        ReplayDeckSlideKind slideKind,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId,
        IReadOnlyDictionary<string, BitmapSource?> momentBitmapsByPath,
        BitmapSource? appEmblem = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var visual = BuildSlideVisual(report, slideKind, iconsByGameId, momentBitmapsByPath, appEmblem);
        visual.Measure(new Size(LogicalWidth, LogicalHeight));
        visual.Arrange(new Rect(0, 0, LogicalWidth, LogicalHeight));
        visual.UpdateLayout();

        var rtb = new RenderTargetBitmap(PixelWidth, PixelHeight, RenderDpi, RenderDpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public byte[] RenderSlidePngBytes(
        ReplayDeckReport report,
        ReplayDeckSlideKind slideKind,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId,
        IReadOnlyDictionary<string, BitmapSource?> momentBitmapsByPath,
        BitmapSource? appEmblem = null)
    {
        var rtb = RenderSlideBitmap(report, slideKind, iconsByGameId, momentBitmapsByPath, appEmblem);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static FrameworkElement BuildSlideVisual(
        ReplayDeckReport report,
        ReplayDeckSlideKind slideKind,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId,
        IReadOnlyDictionary<string, BitmapSource?> momentBitmapsByPath,
        BitmapSource? appEmblem)
    {
        var outer = new Border
        {
            Width = LogicalWidth,
            Height = LogicalHeight,
            Background = BgCanvasBrush,
            BorderBrush = BorderOuterBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(34, 26, 34, 24),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(outer, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(outer, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(outer, BitmapScalingMode.HighQuality);

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(report, slideKind);
        Grid.SetRow(header, 0);
        rootGrid.Children.Add(header);

        FrameworkElement body = slideKind switch
        {
            ReplayDeckSlideKind.Cover => BuildCoverBody(report),
            ReplayDeckSlideKind.Headliner => BuildHeadlinerBody(report, iconsByGameId),
            ReplayDeckSlideKind.Rhythm => BuildRhythmBody(report),
            ReplayDeckSlideKind.Highlights => BuildHighlightsBody(report, iconsByGameId),
            ReplayDeckSlideKind.Memories => BuildMemoriesBody(report, momentBitmapsByPath),
            ReplayDeckSlideKind.Summary => BuildSummaryBody(report, iconsByGameId),
            _ => BuildCoverBody(report)
        };
        Grid.SetRow(body, 1);
        rootGrid.Children.Add(body);

        var footer = BuildFooter(report, appEmblem);
        Grid.SetRow(footer, 2);
        rootGrid.Children.Add(footer);

        outer.Child = rootGrid;
        return outer;
    }

    private static FrameworkElement BuildHeader(ReplayDeckReport report, ReplayDeckSlideKind slideKind)
    {
        var wrap = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 12),
            Margin = new Thickness(0, 0, 0, 16)
        };

        var dock = new DockPanel();

        var tagBadge = new Border
        {
            Background = AccentSoftBgBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 3, 10, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(tagBadge, Dock.Right);
        tagBadge.Child = new TextBlock
        {
            Text = GetSlideBadgeTitle(slideKind),
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush
        };
        dock.Children.Add(tagBadge);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(1.5),
            Background = AccentAmberBrush,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        left.Children.Add(new TextBlock
        {
            Text = report.Kicker,
            FontFamily = MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        left.Children.Add(new TextBlock
        {
            Text = $"   •   {report.DateSpanLabel}",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        dock.Children.Add(left);

        wrap.Child = dock;
        return wrap;
    }

    private static FrameworkElement BuildFooter(ReplayDeckReport report, BitmapSource? appEmblem)
    {
        var wrap = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 0),
            Margin = new Thickness(0, 14, 0, 0)
        };

        var dock = new DockPanel();

        var rightText = new TextBlock
        {
            Text = $"OFFLINE PLAYTIME CHRONOGRAPH  •  {report.PeriodTitle.ToUpperInvariant()}",
            FontFamily = MonoFont,
            FontSize = 9.5,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightText, Dock.Right);
        dock.Children.Add(rightText);

        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (appEmblem is not null)
        {
            brand.Children.Add(new Image
            {
                Source = appEmblem,
                Width = 15,
                Height = 15,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        brand.Children.Add(new TextBlock
        {
            Text = "TACTUS",
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        dock.Children.Add(brand);

        wrap.Child = dock;
        return wrap;
    }

    // Slide 1: CHRONICLE
    private static FrameworkElement BuildCoverBody(ReplayDeckReport report)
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
            Width = 480,
            Height = 210,
            Fill = HeroAmberGlowBrush,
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
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        center.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(report.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 72,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 8)
        });

        center.Children.Add(new TextBlock
        {
            Text = BuildCoverContextSummary(report),
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        heroHost.Children.Add(center);
        Grid.SetRow(heroHost, 0);
        grid.Children.Add(heroHost);

        var totalPeriodDays = Math.Max(1, report.EndDateLocal.DayNumber - report.StartDateLocal.DayNumber + 1);
        var activePct = report.ActiveDays > 0
            ? Math.Max(1, (int)Math.Round(report.ActiveDays * 100.0 / totalPeriodDays))
            : 0;
        var activeSub = report.ActiveDays > 0
            ? $"{activePct}% of period ({totalPeriodDays}d)"
            : "No active days";

        var avgPerDaySec = report.ActiveDays > 0 ? report.TotalSeconds / report.ActiveDays : 0;
        var sessionsSub = report.ActiveDays > 0
            ? $"{Formatters.FormatDuration(avgPerDaySec)} / active day"
            : "No recorded sessions";

        var topGameSub = report.TopGames.Count > 0
            ? $"Top: {report.TopGames[0].DisplayName}"
            : "No games recorded";

        var kpiGrid = new UniformGrid { Rows = 1, Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
        kpiGrid.Children.Add(BuildKpiTile("ACTIVE DAYS", report.ActiveDays.ToString(CultureInfo.InvariantCulture), activeSub, margin: new Thickness(0, 0, 10, 0)));
        kpiGrid.Children.Add(BuildKpiTile("SESSIONS", report.TotalSessions.ToString(CultureInfo.InvariantCulture), sessionsSub, margin: new Thickness(5, 0, 5, 0)));
        kpiGrid.Children.Add(BuildKpiTile("GAMES PLAYED", report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), topGameSub, margin: new Thickness(10, 0, 0, 0)));

        Grid.SetRow(kpiGrid, 1);
        grid.Children.Add(kpiGrid);
        return grid;
    }

    // Slide 2: MOST PLAYED
    private static FrameworkElement BuildHeadlinerBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId)
    {
        if (report.TopGames.Count == 0)
            return BuildEmptyNote("No recorded playtime in this period.");

        var hasRunnerUps = report.TopGames.Count > 1;
        var hero = report.TopGames[0];
        iconsByGameId.TryGetValue(hero.GameId, out var heroIcon);

        var outerStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };

        var heroCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true
        };

        var stripeGrid = new Grid();
        stripeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        stripeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var stripe = new Border { Background = AccentAmberBrush };
        Grid.SetColumn(stripe, 0);
        stripeGrid.Children.Add(stripe);

        var heroInner = new StackPanel { Margin = new Thickness(22, 16, 22, 16) };

        var heroDock = new DockPanel();
        var heroRight = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 0, 0)
        };
        DockPanel.SetDock(heroRight, Dock.Right);
        heroRight.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(hero.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 36,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        heroRight.Children.Add(new TextBlock
        {
            Text = $"{Math.Round(hero.SharePercent).ToString("0", CultureInfo.InvariantCulture)}% OF PERIOD  •  {hero.SessionCount.ToString(CultureInfo.InvariantCulture)} {(hero.SessionCount == 1 ? "SESSION" : "SESSIONS")}",
            FontFamily = MonoFont,
            FontSize = 10.5,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        heroDock.Children.Add(heroRight);

        var heroLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        heroLeft.Children.Add(BuildIconBox(heroIcon, hero.DisplayName, size: 72, cornerRadius: 10, margin: new Thickness(0, 0, 18, 0)));

        var heroInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
        var kickerRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        kickerRow.Children.Add(new TextBlock
        {
            Text = "#1 HEADLINER",
            FontFamily = MonoFont,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (hero.PersonalRating.HasValue)
            kickerRow.Children.Add(BuildMiniPill(DossierDisplayHelpers.FormatRatingOutOfTen(hero.PersonalRating), isAccent: true, margin: new Thickness(8, 0, 0, 0)));
        if (hero.Status != GameStatus.None)
        {
            var statusLabel = hero.Status == GameStatus.OnHold ? "ON HOLD" : hero.Status.ToDbString().ToUpperInvariant();
            kickerRow.Children.Add(BuildMiniPill(statusLabel, isAccent: false, margin: new Thickness(6, 0, 0, 0)));
        }
        heroInfo.Children.Add(kickerRow);

        heroInfo.Children.Add(new TextBlock
        {
            Text = hero.DisplayName,
            FontFamily = UiFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(hero.Developer))
        {
            heroInfo.Children.Add(new TextBlock
            {
                Text = hero.Developer,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = TextMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }
        heroLeft.Children.Add(heroInfo);
        heroDock.Children.Add(heroLeft);
        heroInner.Children.Add(heroDock);

        heroInner.Children.Add(BuildProportionalBar(Math.Clamp(hero.SharePercent / 100.0, 0.04, 1.0), AccentAmberBrush, height: 5, margin: new Thickness(0, 14, 0, 0)));

        Grid.SetColumn(heroInner, 1);
        stripeGrid.Children.Add(heroInner);
        heroCard.Child = stripeGrid;
        outerStack.Children.Add(heroCard);

        if (hasRunnerUps)
        {
            var listWrap = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            listWrap.Children.Add(new TextBlock
            {
                Text = "IN YOUR ROTATION",
                FontFamily = MonoFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var listCard = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 6, 16, 6)
            };

            var rows = new StackPanel();
            for (int i = 1; i < report.TopGames.Count; i++)
            {
                var entry = report.TopGames[i];
                iconsByGameId.TryGetValue(entry.GameId, out var icon);
                rows.Children.Add(BuildPodiumRow(entry, icon, isLast: i == report.TopGames.Count - 1));
            }
            listCard.Child = rows;
            listWrap.Children.Add(listCard);
            outerStack.Children.Add(listWrap);
        }

        return outerStack;
    }

    private static FrameworkElement BuildPodiumRow(ReplayDeckTopGame entry, BitmapSource? icon, bool isLast)
    {
        var rowBorder = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2, 8, 2, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106) });

        var rank = new TextBlock
        {
            Text = $"#{entry.Rank}",
            FontFamily = MonoFont,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(rank, 0);
        grid.Children.Add(rank);

        var iconBox = BuildIconBox(icon, entry.DisplayName, size: 32, cornerRadius: 5, margin: new Thickness(0));
        iconBox.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(iconBox, 1);
        grid.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
        titleStack.Children.Add(new TextBlock
        {
            Text = entry.DisplayName,
            FontFamily = UiFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{entry.SessionCount.ToString(CultureInfo.InvariantCulture)} {(entry.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(entry.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%",
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(titleStack, 2);
        grid.Children.Add(titleStack);

        var bar = BuildProportionalBar(Math.Clamp(entry.BarRatio, 0.04, 1.0), AccentMutedAmberBrush, height: 5, margin: new Thickness(0, 0, 16, 0));
        bar.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(bar, 3);
        grid.Children.Add(bar);

        var dur = new TextBlock
        {
            Text = Formatters.FormatDuration(entry.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(dur, 4);
        grid.Children.Add(dur);

        rowBorder.Child = grid;
        return rowBorder;
    }

    // Slide 3: TEMPO & HABITS
    private static FrameworkElement BuildRhythmBody(ReplayDeckReport report)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var topCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 0, 14),
            VerticalAlignment = VerticalAlignment.Center
        };

        var topStack = new StackPanel();

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var peakText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel)
                ? $"PEAK WINDOW: {report.TimeOfDay.PeakBucketLabel.ToUpperInvariant()}"
                : "NO PEAK WINDOW",
            FontFamily = MonoFont,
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
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        topStack.Children.Add(headerDock);

        var bucketsGrid = new UniformGrid { Rows = 2, Columns = 2 };
        for (int i = 0; i < report.TimeOfDay.Buckets.Count; i++)
        {
            var bucket = report.TimeOfDay.Buckets[i];
            var isPeak = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel) &&
                         string.Equals(bucket.Label, report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);

            var col = i % 2;
            var row = i / 2;
            var tile = new Border
            {
                Background = isPeak ? AccentSoftBgBrush : BgElevatedBrush,
                BorderBrush = isPeak ? BorderAccentSoftBrush : BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 13, 16, 13),
                Margin = new Thickness(col == 0 ? 0 : 6, row == 0 ? 0 : 6, col == 0 ? 6 : 0, row == 0 ? 6 : 0)
            };

            var bStack = new StackPanel();
            var topRow = new DockPanel();
            var rightMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightMeta, Dock.Right);
            if (isPeak)
                rightMeta.Children.Add(BuildMiniPill("PEAK", isAccent: true, margin: new Thickness(0, 0, 8, 0)));
            rightMeta.Children.Add(new TextBlock
            {
                Text = bucket.RangeText,
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            topRow.Children.Add(rightMeta);
            topRow.Children.Add(new TextBlock
            {
                Text = bucket.Label,
                FontFamily = UiFont,
                FontSize = 13.5,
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
                margin: new Thickness(0, 10, 0, 9)));

            var bottomRow = new DockPanel();
            var shareStr = bucket.SharePercent <= 0 ? "0%" : (bucket.SharePercent < 0.5 ? "<1%" : $"{Math.Round(bucket.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%");
            var statsRight = new TextBlock
            {
                Text = $"{shareStr}  •  {bucket.SessionCount} {(bucket.SessionCount == 1 ? "session" : "sessions")}",
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(statsRight, Dock.Right);
            bottomRow.Children.Add(statsRight);
            bottomRow.Children.Add(new TextBlock
            {
                Text = Formatters.FormatDuration(bucket.TotalSeconds),
                FontFamily = MonoFont,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = bucket.TotalSeconds > 0 ? TextPrimaryBrush : TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            bStack.Children.Add(bottomRow);

            tile.Child = bStack;
            bucketsGrid.Children.Add(tile);
        }

        topStack.Children.Add(bucketsGrid);
        topCard.Child = topStack;
        Grid.SetRow(topCard, 0);
        grid.Children.Add(topCard);

        var statsGrid = new UniformGrid { Rows = 1, Columns = 3 };
        var streakText = RuleHealthChecker.FormatStreakDays(report.LongestStreakDays);
        var streakSub = report.LongestStreakDays > 1
            ? "Consecutive active days"
            : report.LongestStreakDays == 1
                ? "Single active day"
                : "No streak recorded";

        var activeDayValue = report.MostActiveDayDateLocal.HasValue
            ? Formatters.FormatDuration(report.MostActiveDaySeconds)
            : "—";
        var activeDaySub = report.MostActiveDayDateLocal.HasValue
            ? report.MostActiveDayDateLocal.Value.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)
            : "No activity recorded";

        var avgText = report.TotalSessions > 0
            ? Formatters.FormatSessionDuration(report.AverageSessionSeconds)
            : "—";
        var avgSub = report.TotalSessions > 0
            ? $"Across {report.TotalSessions} {(report.TotalSessions == 1 ? "session" : "sessions")}"
            : "No sessions recorded";

        statsGrid.Children.Add(BuildKpiTile("LONGEST STREAK", streakText, streakSub, margin: new Thickness(0, 0, 10, 0)));
        statsGrid.Children.Add(BuildKpiTile("MOST ACTIVE DAY", activeDayValue, activeDaySub, margin: new Thickness(5, 0, 5, 0)));
        statsGrid.Children.Add(BuildKpiTile("AVERAGE SESSION", avgText, avgSub, margin: new Thickness(10, 0, 0, 0)));

        Grid.SetRow(statsGrid, 1);
        grid.Children.Add(statsGrid);
        return grid;
    }

    // Slide 4: HIGHLIGHTS
    private static FrameworkElement BuildHighlightsBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId)
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Top };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 18, 22, 20),
            MinHeight = 250
        };

        var leftGrid = new Grid();
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var leftHeader = new TextBlock
        {
            Text = "LONGEST SINGLE SESSION",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 0, 0, 16)
        };
        Grid.SetRow(leftHeader, 0);
        leftGrid.Children.Add(leftHeader);

        var leftBody = new StackPanel();
        if (report.LongestSession is { } ls)
        {
            iconsByGameId.TryGetValue(ls.GameId, out var lsIcon);
            leftBody.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(ls.DurationSeconds),
                FontFamily = MonoFont,
                FontSize = 42,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            });

            var gameRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            gameRow.Children.Add(BuildIconBox(lsIcon, ls.GameDisplayName, size: 52, cornerRadius: 8, margin: new Thickness(0, 0, 14, 0)));

            var gameMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 310 };
            gameMeta.Children.Add(new TextBlock
            {
                Text = ls.GameDisplayName,
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            gameMeta.Children.Add(new TextBlock
            {
                Text = ls.StartedAtLocal.ToString("ddd, MMM d, yyyy • HH:mm", CultureInfo.InvariantCulture),
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 3, 0, 0)
            });
            gameRow.Children.Add(gameMeta);
            leftBody.Children.Add(gameRow);

            if (!string.IsNullOrWhiteSpace(ls.Note))
            {
                var quote = new Border
                {
                    Background = BgQuoteBrush,
                    BorderBrush = BorderAccentSoftBrush,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    CornerRadius = new CornerRadius(0, 4, 4, 0),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 16, 0, 0)
                };
                quote.Child = new TextBlock
                {
                    Text = $"“{ls.Note.Trim()}”",
                    FontFamily = UiFont,
                    FontSize = 12,
                    FontStyle = FontStyles.Italic,
                    LineHeight = 17,
                    MaxHeight = 36,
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
                Text = "No recorded sessions in this period.",
                FontFamily = UiFont,
                FontSize = 13,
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
            Padding = new Thickness(22, 18, 22, 20),
            MinHeight = 250
        };

        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var compHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        if (report.CompletedGames.Count > 0)
        {
            var countBadge = new TextBlock
            {
                Text = $"{report.CompletedGames.Count} FINISHED",
                FontFamily = MonoFont,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(countBadge, Dock.Right);
            compHeader.Children.Add(countBadge);
        }
        compHeader.Children.Add(new TextBlock
        {
            Text = "COMPLETED TITLES",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(compHeader, 0);
        rightGrid.Children.Add(compHeader);

        if (report.CompletedGames.Count > 0)
        {
            var compStack = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            for (int i = 0; i < report.CompletedGames.Count; i++)
            {
                var comp = report.CompletedGames[i];
                iconsByGameId.TryGetValue(comp.GameId, out var cIcon);

                var row = new Border
                {
                    BorderBrush = BorderDividerBrush,
                    BorderThickness = i == report.CompletedGames.Count - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 9, 0, 9)
                };

                var rowDock = new DockPanel();
                if (comp.PersonalRating.HasValue)
                {
                    var ratingPill = BuildMiniPill(DossierDisplayHelpers.FormatRatingOutOfTen(comp.PersonalRating), isAccent: true, margin: new Thickness(10, 0, 0, 0));
                    DockPanel.SetDock(ratingPill, Dock.Right);
                    rowDock.Children.Add(ratingPill);
                }

                var leftRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftRow.Children.Add(BuildIconBox(cIcon, comp.DisplayName, size: 32, cornerRadius: 6, margin: new Thickness(0, 0, 10, 0)));

                var cMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 310 };
                cMeta.Children.Add(new TextBlock
                {
                    Text = comp.DisplayName,
                    FontFamily = UiFont,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var subLine = comp.CompletedAtLocal.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
                if (comp.YearPlaytimeSeconds > 0)
                    subLine += $"  •  {Formatters.FormatDuration(comp.YearPlaytimeSeconds)}";
                cMeta.Children.Add(new TextBlock
                {
                    Text = subLine,
                    FontFamily = MonoFont,
                    FontSize = 10,
                    Foreground = TextMutedBrush,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                leftRow.Children.Add(cMeta);
                rowDock.Children.Add(leftRow);

                row.Child = rowDock;
                compStack.Children.Add(row);
            }

            Grid.SetRow(compStack, 1);
            rightGrid.Children.Add(compStack);
        }
        else
        {
            var emptyComp = new TextBlock
            {
                Text = $"No titles marked Completed during {report.PeriodTitle}.",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            };
            Grid.SetRow(emptyComp, 1);
            rightGrid.Children.Add(emptyComp);
        }

        rightCard.Child = rightGrid;
        Grid.SetColumn(rightCard, 2);
        grid.Children.Add(rightCard);
        return grid;
    }

    // Slide 5: MEMORIES
    private static FrameworkElement BuildMemoriesBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<string, BitmapSource?> momentBitmapsByPath)
    {
        var moments = report.CapturedMoments;
        if (moments.Count == 0)
            return BuildEmptyNote("No matched screenshots captured in this period.");

        var cols = moments.Count == 1 ? 1 : 2;
        var rows = moments.Count <= 2 ? 1 : 2;
        var grid = new UniformGrid { Rows = rows, Columns = cols };

        foreach (var moment in moments)
        {
            momentBitmapsByPath.TryGetValue(moment.Screenshot.FilePath, out var bmp);
            var frame = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderFrameBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(5),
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
            else
            {
                inner.Children.Add(new TextBlock
                {
                    Text = "Screenshot unavailable",
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = TextMutedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var caption = new Border
            {
                Background = MemoryScrimBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(14, 24, 14, 9)
            };
            var capDock = new DockPanel();
            var dateTxt = new TextBlock
            {
                Text = moment.CapturedAtLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(dateTxt, Dock.Right);
            capDock.Children.Add(dateTxt);
            capDock.Children.Add(new TextBlock
            {
                Text = moment.GameDisplayName,
                FontFamily = UiFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            caption.Child = capDock;
            inner.Children.Add(caption);

            frame.Child = inner;
            grid.Children.Add(frame);
        }

        return grid;
    }

    // Slide 6: SUMMARY
    private static FrameworkElement BuildSummaryBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var mainCols = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

        var segments = ReplayDeckCompositionHelper.BuildSegments(report);

        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(24, 18, 24, 18)
        };

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = report.PeriodTitle.ToUpperInvariant(),
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = TextSecondaryBrush
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(report.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 52,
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
                FontFamily = MonoFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 0, 0, 9)
            });

            leftStack.Children.Add(BuildCompositionBar(segments, height: 8));

            var legend = new StackPanel { Margin = new Thickness(0, 11, 0, 0) };
            foreach (var seg in segments)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var pct = new TextBlock
                {
                    Text = $"{Math.Round(seg.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%",
                    FontFamily = MonoFont,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                DockPanel.SetDock(pct, Dock.Right);
                row.Children.Add(pct);

                var leftLegend = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftLegend.Children.Add(new Border
                {
                    Width = 9,
                    Height = 9,
                    CornerRadius = new CornerRadius(2),
                    Background = BrushFromHex(seg.HexColor),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 9, 0)
                });
                leftLegend.Children.Add(new TextBlock
                {
                    Text = seg.Label,
                    FontFamily = UiFont,
                    FontSize = 12,
                    Foreground = seg.IsOthers ? TextMutedBrush : TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 285,
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(leftLegend);
                legend.Children.Add(row);
            }
            leftStack.Children.Add(legend);
        }

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        mainCols.Children.Add(leftCard);

        var rightCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(22, 18, 22, 18)
        };

        var rightGrid = new Grid();
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var rightHeader = new TextBlock
        {
            Text = "TOP GAMES",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(rightHeader, 0);
        rightGrid.Children.Add(rightHeader);

        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var topCount = Math.Min(4, report.TopGames.Count);
        for (int i = 0; i < topCount; i++)
        {
            var g = report.TopGames[i];
            iconsByGameId.TryGetValue(g.GameId, out var icon);
            var barHex = i switch
            {
                0 => ReplayDeckCompositionHelper.Top1ColorHex,
                1 => ReplayDeckCompositionHelper.Top2ColorHex,
                2 => ReplayDeckCompositionHelper.Top3ColorHex,
                _ => ReplayDeckCompositionHelper.OthersColorHex
            };

            var row = new Border
            {
                BorderBrush = BorderDividerBrush,
                BorderThickness = i == topCount - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 8, 0, 8)
            };

            var rowStack = new StackPanel();
            var rowDock = new DockPanel();
            var durText = new TextBlock
            {
                Text = Formatters.FormatDuration(g.TotalSeconds),
                FontFamily = MonoFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = i == 0 ? AccentAmberBrush : TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0)
            };
            DockPanel.SetDock(durText, Dock.Right);
            rowDock.Children.Add(durText);

            var leftInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftInfo.Children.Add(new TextBlock
            {
                Text = $"#{g.Rank}",
                FontFamily = MonoFont,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = i == 0 ? AccentAmberBrush : TextMutedBrush,
                Width = 26,
                VerticalAlignment = VerticalAlignment.Center
            });
            leftInfo.Children.Add(BuildIconBox(icon, g.DisplayName, size: 32, cornerRadius: 6, margin: new Thickness(0, 0, 10, 0)));

            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260 };
            nameStack.Children.Add(new TextBlock
            {
                Text = g.DisplayName,
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = $"{g.SessionCount.ToString(CultureInfo.InvariantCulture)} {(g.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(g.SharePercent).ToString("0", CultureInfo.InvariantCulture)}%",
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextMutedBrush
            });
            leftInfo.Children.Add(nameStack);
            rowDock.Children.Add(leftInfo);

            rowStack.Children.Add(rowDock);
            rowStack.Children.Add(BuildProportionalBar(Math.Clamp(g.BarRatio, 0.04, 1.0), BrushFromHex(barHex), height: 3, margin: new Thickness(26, 6, 0, 0)));

            row.Child = rowStack;
            rightStack.Children.Add(row);
        }

        if (topCount == 0)
        {
            rightStack.Children.Add(new TextBlock
            {
                Text = "No games played in this period.",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = TextMutedBrush
            });
        }

        Grid.SetRow(rightStack, 1);
        rightGrid.Children.Add(rightStack);
        rightCard.Child = rightGrid;
        Grid.SetColumn(rightCard, 2);
        mainCols.Children.Add(rightCard);

        Grid.SetRow(mainCols, 0);
        grid.Children.Add(mainCols);

        var bottomKpis = new UniformGrid { Rows = 1, Columns = 4 };
        bottomKpis.Children.Add(BuildKpiTile("ACTIVE DAYS", report.ActiveDays.ToString(CultureInfo.InvariantCulture), margin: new Thickness(0, 0, 10, 0)));
        bottomKpis.Children.Add(BuildKpiTile("SESSIONS", report.TotalSessions.ToString(CultureInfo.InvariantCulture), margin: new Thickness(5, 0, 5, 0)));
        bottomKpis.Children.Add(BuildKpiTile("PEAK WINDOW", report.TimeOfDay.PeakBucketLabel ?? "—", margin: new Thickness(5, 0, 5, 0)));
        bottomKpis.Children.Add(BuildKpiTile("GAMES PLAYED", report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), margin: new Thickness(10, 0, 0, 0)));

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

    private static Border BuildMiniPill(string text, bool isAccent, Thickness margin) => new()
    {
        Background = isAccent ? AccentSoftBgBrush : BgElevatedBrush,
        BorderBrush = isAccent ? BorderAccentSoftBrush : BorderCardBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(3),
        Padding = new Thickness(7, 2, 7, 2),
        Margin = margin,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontFamily = MonoFont,
            FontSize = 10,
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

    private static Border BuildKpiTile(string label, string value, string? subtitle = null, Thickness margin = default)
    {
        var border = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = margin
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontFamily = MonoFont,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = MonoFont,
            FontSize = 21,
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
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        border.Child = stack;
        return border;
    }

    private static Border BuildIconBox(BitmapSource? icon, string displayName, double size, double cornerRadius, Thickness margin)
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
            var imgPad = Math.Max(2, Math.Round(size * 0.08));
            frame.Child = new Image
            {
                Source = icon,
                Width = size - (imgPad * 2),
                Height = size - (imgPad * 2),
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            var initial = string.IsNullOrWhiteSpace(displayName) ? "?" : displayName.Trim()[0].ToString().ToUpperInvariant();
            frame.Child = new TextBlock
            {
                Text = initial,
                FontFamily = MonoFont,
                FontSize = Math.Max(12, Math.Round(size * 0.34)),
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return frame;
    }

    private static FrameworkElement BuildEmptyNote(string text) => new TextBlock
    {
        Text = text,
        FontFamily = UiFont,
        FontSize = 14,
        Foreground = TextMutedBrush,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static string SanitizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "period";

        var chars = raw.Trim().ToLowerInvariant()
            .Select(static c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var cleaned = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "period" : cleaned;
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

    private static void WriteBytesAtomically(byte[] bytes, string targetPath)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        var dir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{fullTarget}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            if (File.Exists(fullTarget))
                File.Replace(tempPath, fullTarget, null, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, fullTarget);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }
        }
    }
}

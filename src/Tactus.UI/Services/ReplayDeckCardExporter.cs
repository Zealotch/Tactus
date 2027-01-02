using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Path = System.IO.Path;

namespace Tactus.UI.Services;

public sealed class ReplayDeckCardExporter
{
    public const int LogicalWidth = 1040;
    public const int LogicalHeight = 620;
    public const double RenderDpi = 192.0; // 2x crisp DPI
    public const int PixelWidth = LogicalWidth * 2;
    public const int PixelHeight = LogicalHeight * 2;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0E, 0x0E, 0x10);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x15, 0x15, 0x18);
    private static readonly SolidColorBrush BgElevatedBrush = FreezeBrush(0x1C, 0x1C, 0x20);
    private static readonly SolidColorBrush BgTrackBrush = FreezeBrush(0x23, 0x23, 0x27);
    private static readonly SolidColorBrush BgIconWellBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BorderOuterBrush = FreezeBrush(0x27, 0x27, 0x2C);
    private static readonly SolidColorBrush BorderCardBrush = FreezeBrush(0x25, 0x25, 0x2A);
    private static readonly SolidColorBrush BorderDividerBrush = FreezeBrush(0x22, 0x22, 0x26);
    private static readonly SolidColorBrush BorderAccentSoftBrush = FreezeBrush(0x55, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentMutedAmberBrush = FreezeBrush(0x9E, 0x71, 0x2C);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x1D, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF4, 0xF4, 0xF2);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0xA0, 0xA0, 0xA6);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x70, 0x70, 0x76);
    private static readonly SolidColorBrush ScrimBgBrush = FreezeBrush(0xCC, 0x0D, 0x0D, 0x0E);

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
            Padding = new Thickness(38, 30, 38, 28),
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
            Padding = new Thickness(0, 0, 0, 14),
            Margin = new Thickness(0, 0, 0, 22)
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
            Padding = new Thickness(0, 12, 0, 0),
            Margin = new Thickness(0, 18, 0, 0)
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

    private static FrameworkElement BuildCoverBody(ReplayDeckReport report)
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
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        center.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(report.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 74,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 8)
        });

        center.Children.Add(new TextBlock
        {
            Text = report.DateSpanLabel,
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        Grid.SetRow(center, 0);
        grid.Children.Add(center);

        var kpiGrid = new UniformGrid { Rows = 1, Columns = 3 };
        kpiGrid.Children.Add(BuildKpiTile("ACTIVE DAYS", report.ActiveDays.ToString(CultureInfo.InvariantCulture), margin: new Thickness(0, 0, 12, 0)));
        kpiGrid.Children.Add(BuildKpiTile("SESSIONS", report.TotalSessions.ToString(CultureInfo.InvariantCulture), margin: new Thickness(6, 0, 6, 0)));
        kpiGrid.Children.Add(BuildKpiTile("GAMES PLAYED", report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), margin: new Thickness(12, 0, 0, 0)));

        Grid.SetRow(kpiGrid, 1);
        grid.Children.Add(kpiGrid);
        return grid;
    }

    private static FrameworkElement BuildHeadlinerBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId)
    {
        var grid = new Grid();
        var hasRunnerUps = report.TopGames.Count > 1;
        grid.RowDefinitions.Add(new RowDefinition { Height = hasRunnerUps ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        if (hasRunnerUps)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        if (report.TopGames.Count == 0)
            return BuildEmptyNote("No recorded playtime in this period.");

        var hero = report.TopGames[0];
        iconsByGameId.TryGetValue(hero.GameId, out var heroIcon);

        var heroCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(24, 20, 24, 20),
            VerticalAlignment = hasRunnerUps ? VerticalAlignment.Top : VerticalAlignment.Center
        };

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
            Text = $"{Math.Round(hero.SharePercent):0}% OF PERIOD  •  {hero.SessionCount} {(hero.SessionCount == 1 ? "SESSION" : "SESSIONS")}",
            FontFamily = MonoFont,
            FontSize = 10.5,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        });
        heroDock.Children.Add(heroRight);

        var heroLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        heroLeft.Children.Add(BuildIconBox(heroIcon, hero.DisplayName, size: 70, cornerRadius: 10, margin: new Thickness(0, 0, 18, 0)));

        var heroInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 540 };
        heroInfo.Children.Add(new TextBlock
        {
            Text = "#1 HEADLINER",
            FontFamily = MonoFont,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush
        });
        heroInfo.Children.Add(new TextBlock
        {
            Text = hero.DisplayName,
            FontFamily = UiFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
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
                Margin = new Thickness(0, 3, 0, 0)
            });
        }
        heroLeft.Children.Add(heroInfo);
        heroDock.Children.Add(heroLeft);
        heroCard.Child = heroDock;

        Grid.SetRow(heroCard, 0);
        grid.Children.Add(heroCard);

        if (hasRunnerUps)
        {
            var listWrap = new StackPanel { Margin = new Thickness(0, 18, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            listWrap.Children.Add(new TextBlock
            {
                Text = "IN YOUR ROTATION",
                FontFamily = MonoFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var listCard = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 10, 16, 10)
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

            Grid.SetRow(listWrap, 1);
            grid.Children.Add(listWrap);
        }

        return grid;
    }

    private static FrameworkElement BuildPodiumRow(ReplayDeckTopGame entry, BitmapSource? icon, bool isLast)
    {
        var rowBorder = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2, 9, 2, 9)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });

        var rank = new TextBlock
        {
            Text = $"#{entry.Rank}",
            FontFamily = MonoFont,
            FontSize = 13,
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
            Text = $"{entry.SessionCount} {(entry.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(entry.SharePercent):0}%",
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(titleStack, 2);
        grid.Children.Add(titleStack);

        var barTrack = new Border
        {
            Height = 5,
            Background = BgTrackBrush,
            CornerRadius = new CornerRadius(2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0)
        };
        var fillWidth = Math.Max(8, Math.Round(204 * Math.Clamp(entry.BarRatio, 0.04, 1.0)));
        barTrack.Child = new Border
        {
            Width = fillWidth,
            Background = AccentMutedAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2.5)
        };
        Grid.SetColumn(barTrack, 3);
        grid.Children.Add(barTrack);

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
            Padding = new Thickness(22, 18, 22, 18),
            Margin = new Thickness(0, 0, 0, 16)
        };

        var topStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        var peakText = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel)
                ? $"PEAK WINDOW: {report.TimeOfDay.PeakBucketLabel.ToUpperInvariant()}"
                : "NO PEAK WINDOW",
            FontFamily = MonoFont,
            FontSize = 11.5,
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

        var bucketsGrid = new UniformGrid { Rows = 1, Columns = 4 };
        foreach (var bucket in report.TimeOfDay.Buckets)
        {
            var isPeak = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel) &&
                         string.Equals(bucket.Label, report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);

            var tile = new Border
            {
                Background = isPeak ? AccentSoftBgBrush : BgElevatedBrush,
                BorderBrush = isPeak ? BorderAccentSoftBrush : BorderCardBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 14, 14, 14),
                Margin = new Thickness(4, 0, 4, 0)
            };

            var bStack = new StackPanel();
            bStack.Children.Add(new TextBlock
            {
                Text = bucket.Label,
                FontFamily = UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isPeak ? AccentAmberBrush : TextPrimaryBrush
            });
            bStack.Children.Add(new TextBlock
            {
                Text = bucket.RangeText,
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 2, 0, 12)
            });

            var barHost = new Grid { Height = 64, Margin = new Thickness(0, 0, 0, 10) };
            barHost.Children.Add(new Border
            {
                Height = 2,
                Background = BgTrackBrush,
                VerticalAlignment = VerticalAlignment.Bottom
            });
            if (bucket.TotalSeconds > 0)
            {
                var barH = Math.Max(6, Math.Round(60 * Math.Clamp(bucket.BarRatio, 0.08, 1.0)));
                barHost.Children.Add(new Border
                {
                    Height = barH,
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
                FontFamily = MonoFont,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush
            });
            bStack.Children.Add(new TextBlock
            {
                Text = $"{shareStr}  •  {bucket.SessionCount} {(bucket.SessionCount == 1 ? "session" : "sessions")}",
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 2, 0, 0)
            });

            tile.Child = bStack;
            bucketsGrid.Children.Add(tile);
        }

        topStack.Children.Add(bucketsGrid);
        topCard.Child = topStack;
        Grid.SetRow(topCard, 0);
        grid.Children.Add(topCard);

        var statsGrid = new UniformGrid { Rows = 1, Columns = 3 };
        var streakText = report.LongestStreakDays > 0
            ? (report.LongestStreakDays == 1 ? "1 day" : $"{report.LongestStreakDays} days")
            : "—";
        var activeDayValue = report.MostActiveDayDateLocal.HasValue
            ? Formatters.FormatDuration(report.MostActiveDaySeconds)
            : "—";
        var activeDaySub = report.MostActiveDayDateLocal.HasValue
            ? report.MostActiveDayDateLocal.Value.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)
            : null;
        var avgText = report.TotalSessions > 0
            ? Formatters.FormatSessionDuration(report.AverageSessionSeconds)
            : "—";

        statsGrid.Children.Add(BuildKpiTile("LONGEST STREAK", streakText, margin: new Thickness(0, 0, 12, 0)));
        statsGrid.Children.Add(BuildKpiTile("MOST ACTIVE DAY", activeDayValue, activeDaySub, margin: new Thickness(6, 0, 6, 0)));
        statsGrid.Children.Add(BuildKpiTile("AVERAGE SESSION", avgText, margin: new Thickness(12, 0, 0, 0)));

        Grid.SetRow(statsGrid, 1);
        grid.Children.Add(statsGrid);
        return grid;
    }

    private static FrameworkElement BuildHighlightsBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Left: Longest Single Session
        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24, 22, 24, 22)
        };

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = "LONGEST SINGLE SESSION",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 0, 0, 16)
        });

        if (report.LongestSession is { } ls)
        {
            iconsByGameId.TryGetValue(ls.GameId, out var lsIcon);
            leftStack.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(ls.DurationSeconds),
                FontFamily = MonoFont,
                FontSize = 44,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            });

            var gameRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
            gameRow.Children.Add(BuildIconBox(lsIcon, ls.GameDisplayName, size: 46, cornerRadius: 7, margin: new Thickness(0, 0, 12, 0)));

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
            leftStack.Children.Add(gameRow);
        }
        else
        {
            leftStack.Children.Add(new TextBlock
            {
                Text = "No recorded sessions in this period.",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = TextMutedBrush
            });
        }

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        grid.Children.Add(leftCard);

        // Right: Completed Titles
        var rightCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 20, 22, 20)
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
                    var ratingPill = new Border
                    {
                        Background = AccentSoftBgBrush,
                        BorderBrush = BorderAccentSoftBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 0, 0)
                    };
                    DockPanel.SetDock(ratingPill, Dock.Right);
                    ratingPill.Child = new TextBlock
                    {
                        Text = $"{comp.PersonalRating.Value}/10",
                        FontFamily = MonoFont,
                        FontSize = 11,
                        FontWeight = FontWeights.Bold,
                        Foreground = AccentAmberBrush
                    };
                    rowDock.Children.Add(ratingPill);
                }

                var leftRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftRow.Children.Add(BuildIconBox(cIcon, comp.DisplayName, size: 32, cornerRadius: 5, margin: new Thickness(0, 0, 10, 0)));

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
                var subLine = comp.CompletedAtLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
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
                BorderBrush = BorderCardBrush,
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
                Background = ScrimBgBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(12, 7, 12, 7)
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

    private static FrameworkElement BuildSummaryBody(
        ReplayDeckReport report,
        IReadOnlyDictionary<long, BitmapSource?> iconsByGameId)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var mainCols = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left: Period total + #1 spotlight
        var leftCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderAccentSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(24, 22, 24, 22)
        };

        var leftStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new TextBlock
        {
            Text = report.PeriodTitle.ToUpperInvariant(),
            FontFamily = MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = TextSecondaryBrush
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(report.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 54,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            Margin = new Thickness(0, 2, 0, 18)
        });

        if (report.TopGames.Count > 0)
        {
            var top1 = report.TopGames[0];
            iconsByGameId.TryGetValue(top1.GameId, out var top1Icon);

            leftStack.Children.Add(new Border
            {
                Height = 1,
                Background = BorderDividerBrush,
                Margin = new Thickness(0, 0, 0, 16)
            });

            var top1Row = new StackPanel { Orientation = Orientation.Horizontal };
            top1Row.Children.Add(BuildIconBox(top1Icon, top1.DisplayName, size: 52, cornerRadius: 8, margin: new Thickness(0, 0, 14, 0)));

            var top1Meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 340 };
            top1Meta.Children.Add(new TextBlock
            {
                Text = "#1 MOST PLAYED",
                FontFamily = MonoFont,
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            });
            top1Meta.Children.Add(new TextBlock
            {
                Text = top1.DisplayName,
                FontFamily = UiFont,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
            top1Meta.Children.Add(new TextBlock
            {
                Text = $"{Formatters.FormatDuration(top1.TotalSeconds)}  •  {Math.Round(top1.SharePercent):0}% share",
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 2, 0, 0)
            });
            top1Row.Children.Add(top1Meta);
            leftStack.Children.Add(top1Row);
        }

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        mainCols.Children.Add(leftCard);

        // Right: Top 3 Rotation
        var rightCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(22, 20, 22, 20)
        };

        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rightStack.Children.Add(new TextBlock
        {
            Text = "TOP GAMES",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 0, 0, 14)
        });

        var top3Count = Math.Min(3, report.TopGames.Count);
        for (int i = 0; i < top3Count; i++)
        {
            var g = report.TopGames[i];
            iconsByGameId.TryGetValue(g.GameId, out var icon);

            var row = new Border
            {
                BorderBrush = BorderDividerBrush,
                BorderThickness = i == top3Count - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 12, 0, 12)
            };

            var rowDock = new DockPanel();
            var durText = new TextBlock
            {
                Text = Formatters.FormatDuration(g.TotalSeconds),
                FontFamily = MonoFont,
                FontSize = 13.5,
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
            leftInfo.Children.Add(BuildIconBox(icon, g.DisplayName, size: 34, cornerRadius: 6, margin: new Thickness(0, 0, 10, 0)));

            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 235 };
            nameStack.Children.Add(new TextBlock
            {
                Text = g.DisplayName,
                FontFamily = UiFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = $"{g.SessionCount} {(g.SessionCount == 1 ? "session" : "sessions")} • {Math.Round(g.SharePercent):0}%",
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = TextMutedBrush
            });
            leftInfo.Children.Add(nameStack);
            rowDock.Children.Add(leftInfo);

            row.Child = rowDock;
            rightStack.Children.Add(row);
        }

        if (top3Count == 0)
        {
            rightStack.Children.Add(new TextBlock
            {
                Text = "No games played in this period.",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = TextMutedBrush
            });
        }

        rightCard.Child = rightStack;
        Grid.SetColumn(rightCard, 2);
        mainCols.Children.Add(rightCard);

        Grid.SetRow(mainCols, 0);
        grid.Children.Add(mainCols);

        // Bottom 4-KPI strip
        var bottomKpis = new UniformGrid { Rows = 1, Columns = 4 };
        bottomKpis.Children.Add(BuildKpiTile("ACTIVE DAYS", report.ActiveDays.ToString(CultureInfo.InvariantCulture), margin: new Thickness(0, 0, 10, 0)));
        bottomKpis.Children.Add(BuildKpiTile("SESSIONS", report.TotalSessions.ToString(CultureInfo.InvariantCulture), margin: new Thickness(5, 0, 5, 0)));
        bottomKpis.Children.Add(BuildKpiTile("PEAK WINDOW", report.TimeOfDay.PeakBucketLabel ?? "—", margin: new Thickness(5, 0, 5, 0)));
        bottomKpis.Children.Add(BuildKpiTile("GAMES PLAYED", report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture), margin: new Thickness(10, 0, 0, 0)));

        Grid.SetRow(bottomKpis, 1);
        grid.Children.Add(bottomKpis);
        return grid;
    }

    private static Border BuildKpiTile(string label, string value, string? subtitle = null, Thickness margin = default)
    {
        var border = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 14, 18, 14),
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
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 4, 0, 0),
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
                Margin = new Thickness(0, 3, 0, 0),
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

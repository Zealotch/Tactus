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

public sealed class GameDossierCardExporter
{
    public const int CardWidth = 1200;
    public const int CardHeight = 675;
    public const double RenderDpi = 192.0;
    public const int PixelWidth = CardWidth * 2;
    public const int PixelHeight = CardHeight * 2;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0D, 0x0D, 0x0C);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x15, 0x15, 0x14);
    private static readonly SolidColorBrush BgIconFrameBrush = FreezeBrush(0x1D, 0x1D, 0x1B);
    private static readonly SolidColorBrush BgBadgeBrush = FreezeBrush(0x1F, 0x1F, 0x1D);
    private static readonly SolidColorBrush BaselineBgBrush = FreezeBrush(0x26, 0x26, 0x24);
    private static readonly SolidColorBrush BorderHeroBrush = FreezeBrush(0x2E, 0x2E, 0x2B);
    private static readonly SolidColorBrush BorderIconFrameBrush = FreezeBrush(0x35, 0x35, 0x30);
    private static readonly SolidColorBrush BorderHairlineBrush = FreezeBrush(0x2A, 0x2A, 0x28);
    private static readonly SolidColorBrush BorderSubtleBrush = FreezeBrush(0x22, 0x22, 0x20);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberMutedBrush = FreezeBrush(0x9A, 0x6B, 0x28);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x22, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentSoftBorderBrush = FreezeBrush(0x66, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush GreenSoftBgBrush = FreezeBrush(0x20, 0x5B, 0x9E, 0x70);
    private static readonly SolidColorBrush GreenSoftBorderBrush = FreezeBrush(0x66, 0x5B, 0x9E, 0x70);
    private static readonly SolidColorBrush GreenTextBrush = FreezeBrush(0x75, 0xC8, 0x90);
    private static readonly SolidColorBrush TextHeroBrush = FreezeBrush(0xF5, 0xF5, 0xF2);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF2, 0xF2, 0xEE);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0x8E, 0x8E, 0x87);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x76, 0x76, 0x6F);

    private static readonly RadialGradientBrush IconGlowBrush = CreateGlowBrush();
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public void ExportPng(
        Game game,
        GameDetailStats stats,
        IReadOnlyList<WeeklyActivityEntry> weeklyActivity,
        BitmapSource? gameIcon,
        BitmapSource? appEmblem,
        string targetPath,
        DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(weeklyActivity);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var bytes = RenderCardPngBytes(game, stats, weeklyActivity, gameIcon, appEmblem, generatedDate);
        WriteBytesAtomically(bytes, targetPath);
    }

    public BitmapSource RenderCardBitmap(
        Game game,
        GameDetailStats stats,
        IReadOnlyList<WeeklyActivityEntry> weeklyActivity,
        BitmapSource? gameIcon,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(weeklyActivity);

        var visual = BuildCardVisual(
            game,
            stats,
            weeklyActivity,
            gameIcon,
            appEmblem,
            generatedDate ?? DateOnly.FromDateTime(DateTime.Now));

        visual.Measure(new Size(CardWidth, CardHeight));
        visual.Arrange(new Rect(0, 0, CardWidth, CardHeight));
        visual.UpdateLayout();

        var rtb = new RenderTargetBitmap(PixelWidth, PixelHeight, RenderDpi, RenderDpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public byte[] RenderCardPngBytes(
        Game game,
        GameDetailStats stats,
        IReadOnlyList<WeeklyActivityEntry> weeklyActivity,
        BitmapSource? gameIcon,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        var rtb = RenderCardBitmap(game, stats, weeklyActivity, gameIcon, appEmblem, generatedDate);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static FrameworkElement BuildCardVisual(
        Game game,
        GameDetailStats stats,
        IReadOnlyList<WeeklyActivityEntry> weeklyActivity,
        BitmapSource? gameIcon,
        BitmapSource? appEmblem,
        DateOnly generatedDate)
    {
        var canvas = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Background = BgCanvasBrush,
            Padding = new Thickness(40, 32, 40, 26),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(canvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);

        var tags = LibraryFilter.ParseTags(game.TagsCsv).Take(6).ToList();
        var hasNotes = !string.IsNullOrWhiteSpace(game.Notes);
        var hasBottomExtras = tags.Count > 0 || hasNotes;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeaderCard(game, stats, gameIcon, appEmblem);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var middle = BuildTelemetrySection(stats, weeklyActivity, spacious: !hasBottomExtras);
        middle.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(middle, 1);
        layout.Children.Add(middle);

        if (hasBottomExtras)
        {
            var bottomRow = BuildBottomExtras(tags, game.Notes);
            bottomRow.Margin = new Thickness(0, 16, 0, 0);
            Grid.SetRow(bottomRow, 2);
            layout.Children.Add(bottomRow);
        }

        var footer = BuildFooter(generatedDate);
        footer.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);

        canvas.Child = layout;
        return canvas;
    }

    private static FrameworkElement BuildHeaderCard(
        Game game,
        GameDetailStats stats,
        BitmapSource? gameIcon,
        BitmapSource? appEmblem)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHeroBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true
        };

        var outer = new Grid();
        outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var topAccent = new Border { Background = AccentAmberBrush };
        Grid.SetRow(topAccent, 0);
        outer.Children.Add(topAccent);

        var host = new Grid();
        Grid.SetRow(host, 1);

        var glow = new Ellipse
        {
            Width = 300,
            Height = 300,
            Fill = IconGlowBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-50, -40, 0, -40),
            IsHitTestVisible = false
        };
        host.Children.Add(glow);

        var headerGrid = new Grid { Margin = new Thickness(28, 22, 28, 22) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconFrame = BuildGameIconFrame(gameIcon, game.DisplayName, frameSize: 116, imageSize: 92, cornerRadius: 14);
        iconFrame.HorizontalAlignment = HorizontalAlignment.Left;
        iconFrame.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconFrame, 0);
        headerGrid.Children.Add(iconFrame);

        var titleStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 24, 0)
        };
        titleStack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = 32,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextHeroBrush,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 82,
            LineHeight = 38
        });

        if (!string.IsNullOrWhiteSpace(game.Developer))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = game.Developer,
                FontFamily = UiFont,
                FontSize = 14.5,
                Foreground = TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        var badgeRow = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (game.Status != GameStatus.None)
        {
            var statusLabel = game.Status == GameStatus.OnHold
                ? "ON HOLD"
                : game.Status.ToDbString().ToUpperInvariant();
            var isCompleted = game.Status == GameStatus.Completed;
            badgeRow.Children.Add(MakePill(
                statusLabel,
                isCompleted ? GreenSoftBgBrush : BgBadgeBrush,
                isCompleted ? GreenSoftBorderBrush : BorderIconFrameBrush,
                isCompleted ? GreenTextBrush : TextPrimaryBrush));
        }

        if (game.Status == GameStatus.Completed && game.CompletedAtUtc.HasValue)
        {
            var dateStr = DossierDisplayHelpers.FormatCompletedDateIso(game.CompletedAtUtc);
            badgeRow.Children.Add(MakePill(
                $"COMPLETED {dateStr}",
                BgBadgeBrush,
                BorderIconFrameBrush,
                TextSecondaryBrush));
        }

        if (game.PersonalRating.HasValue)
        {
            badgeRow.Children.Add(MakePill(
                DossierDisplayHelpers.FormatRatingOutOfTen(game.PersonalRating),
                AccentSoftBgBrush,
                AccentSoftBorderBrush,
                AccentAmberBrush));
        }

        if (badgeRow.Children.Count > 0)
            titleStack.Children.Add(badgeRow);

        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        var totalSeconds = stats.RecordedSeconds + game.ManualOffsetSeconds;
        var rightStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var brandRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (appEmblem is not null)
        {
            var emblemImg = new Image
            {
                Source = appEmblem,
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(emblemImg, BitmapScalingMode.HighQuality);
            brandRow.Children.Add(emblemImg);
        }

        brandRow.Children.Add(new TextBlock
        {
            Text = "TACTUS",
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentAmberBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        rightStack.Children.Add(brandRow);

        rightStack.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(totalSeconds),
            FontFamily = MonoFont,
            FontSize = 46,
            FontWeight = FontWeights.Bold,
            Foreground = totalSeconds > 0 ? AccentAmberBrush : TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            LineHeight = 48,
            Margin = new Thickness(0, 10, 0, 0)
        });

        var playtimeSubLabel = game.ManualOffsetSeconds > 0
            ? $"REC {Formatters.FormatDuration(stats.RecordedSeconds)}  •  PRIOR {Formatters.FormatDuration(game.ManualOffsetSeconds)}"
            : $"REC {Formatters.FormatDuration(stats.RecordedSeconds)}";

        rightStack.Children.Add(new TextBlock
        {
            Text = playtimeSubLabel,
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        });

        Grid.SetColumn(rightStack, 2);
        headerGrid.Children.Add(rightStack);

        host.Children.Add(headerGrid);
        outer.Children.Add(host);
        card.Child = outer;
        return card;
    }

    private static FrameworkElement BuildTelemetrySection(
        GameDetailStats stats,
        IReadOnlyList<WeeklyActivityEntry> weeklyActivity,
        bool spacious)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(28, spacious ? 26 : 20, 28, spacious ? 24 : 18)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.46, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.54, GridUnitType.Star) });

        var kpiGrid = new Grid { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        kpiGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        kpiGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(spacious ? 28 : 20) });
        kpiGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var firstPlayedText = stats.FirstPlayedUtc.HasValue
            ? stats.FirstPlayedUtc.Value.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
            : "—";

        AddKpiCell(kpiGrid, 0, 0, "SESSIONS", stats.SessionCount.ToString(CultureInfo.InvariantCulture));
        AddKpiCell(kpiGrid, 0, 2, "AVG SESSION", stats.SessionCount > 0 ? Formatters.FormatSessionDuration(stats.AverageSessionSeconds) : "—");
        AddKpiCell(kpiGrid, 2, 0, "LONGEST SESSION", stats.SessionCount > 0 ? Formatters.FormatSessionDuration(stats.LongestSessionSeconds) : "—");
        AddKpiCell(kpiGrid, 2, 2, "FIRST PLAYED", firstPlayedText);

        Grid.SetColumn(kpiGrid, 0);
        grid.Children.Add(kpiGrid);

        var divider = new Border
        {
            Background = BorderSubtleBrush,
            Margin = new Thickness(0, 4, 0, 4)
        };
        Grid.SetColumn(divider, 1);
        grid.Children.Add(divider);

        var chartPanel = new Grid { Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        chartPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chartPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        long peakSeconds = 0;
        foreach (var w in weeklyActivity)
        {
            if (w.TotalSeconds > peakSeconds)
                peakSeconds = w.TotalSeconds;
        }

        var chartHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var peakText = new TextBlock
        {
            Text = peakSeconds > 0 ? $"PEAK • {Formatters.FormatDuration(peakSeconds)}" : "NO RECENT ACTIVITY",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = peakSeconds > 0 ? AccentAmberBrush : TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(peakText, Dock.Right);
        chartHeader.Children.Add(peakText);
        chartHeader.Children.Add(MakeMicroLabel("ACTIVITY (LAST 12 WEEKS)"));
        Grid.SetRow(chartHeader, 0);
        chartPanel.Children.Add(chartHeader);

        var barAreaHeight = spacious ? 148.0 : 108.0;
        var barsCount = Math.Max(1, weeklyActivity.Count);
        var barsGrid = new UniformGrid { Rows = 1, Columns = barsCount };
        for (int i = 0; i < weeklyActivity.Count; i++)
        {
            var entry = weeklyActivity[i];
            var col = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
            var host = new Grid { Height = barAreaHeight, VerticalAlignment = VerticalAlignment.Bottom };

            host.Children.Add(new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(1),
                Background = BaselineBgBrush
            });

            if (entry.TotalSeconds > 0)
            {
                var h = Math.Max(6.0, Math.Round(entry.RelativeBarRatio * (barAreaHeight - 4.0)));
                host.Children.Add(new Border
                {
                    Height = h,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    Background = entry.IsPeak ? AccentAmberBrush : AccentAmberMutedBrush
                });
            }

            col.Children.Add(host);
            var showLabel = i == 0 || i == weeklyActivity.Count - 1 || i % 3 == 0;
            col.Children.Add(new TextBlock
            {
                Text = showLabel ? entry.WeekLabel : string.Empty,
                FontFamily = MonoFont,
                FontSize = 9.5,
                Foreground = entry.IsPeak ? AccentAmberBrush : TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
                Height = 14
            });
            barsGrid.Children.Add(col);
        }

        Grid.SetRow(barsGrid, 1);
        chartPanel.Children.Add(barsGrid);

        Grid.SetColumn(chartPanel, 2);
        grid.Children.Add(chartPanel);

        card.Child = grid;
        return card;
    }

    private static FrameworkElement BuildBottomExtras(IReadOnlyList<string> tags, string notes)
    {
        var stack = new StackPanel();

        if (tags.Count > 0)
        {
            var tagsWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, string.IsNullOrWhiteSpace(notes) ? 0 : 12) };
            foreach (var tag in tags)
            {
                tagsWrap.Children.Add(new Border
                {
                    Background = BgCardBrush,
                    BorderBrush = BorderHairlineBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 8, 4),
                    Child = new TextBlock
                    {
                        Text = $"#{tag}",
                        FontFamily = MonoFont,
                        FontSize = 11.5,
                        Foreground = TextSecondaryBrush
                    }
                });
            }

            stack.Children.Add(tagsWrap);
        }

        if (!string.IsNullOrWhiteSpace(notes))
        {
            var singleLineNotes = string.Join(" ", notes
                .Replace("\r\n", "\n")
                .Replace('\r', '\n')
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            var quoteCard = new Border
            {
                Background = BgCardBrush,
                BorderBrush = BorderHairlineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true
            };

            var dock = new DockPanel();
            var accentStrip = new Border
            {
                Width = 3,
                Background = AccentAmberBrush
            };
            DockPanel.SetDock(accentStrip, Dock.Left);
            dock.Children.Add(accentStrip);

            dock.Children.Add(new TextBlock
            {
                Text = singleLineNotes,
                FontFamily = UiFont,
                FontSize = 13.5,
                FontStyle = FontStyles.Italic,
                Foreground = TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 20,
                MaxHeight = 42,
                Margin = new Thickness(16, 11, 16, 11)
            });

            quoteCard.Child = dock;
            stack.Children.Add(quoteCard);
        }

        return stack;
    }

    private static FrameworkElement BuildFooter(DateOnly generatedDate)
    {
        var border = new Border
        {
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 0)
        };

        var dock = new DockPanel();
        var dateText = new TextBlock
        {
            Text = generatedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(dateText, Dock.Right);
        dock.Children.Add(dateText);

        dock.Children.Add(new TextBlock
        {
            Text = "TACTUS • OFFLINE GAME DOSSIER",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        border.Child = dock;
        return border;
    }

    private static void AddKpiCell(Grid grid, int row, int col, string label, string value)
    {
        var stack = new StackPanel();
        stack.Children.Add(MakeMicroLabel(label));
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = MonoFont,
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 6, 0, 0)
        });
        Grid.SetRow(stack, row);
        Grid.SetColumn(stack, col);
        grid.Children.Add(stack);
    }

    private static Border MakePill(string text, Brush background, Brush border, Brush foreground) =>
        new()
        {
            Background = background,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(0, 0, 8, 4),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground
            }
        };

    private static Border BuildGameIconFrame(
        BitmapSource? icon,
        string displayName,
        double frameSize,
        double imageSize,
        double cornerRadius)
    {
        var frame = new Border
        {
            Width = frameSize,
            Height = frameSize,
            CornerRadius = new CornerRadius(cornerRadius),
            Background = BgIconFrameBrush,
            BorderBrush = BorderIconFrameBrush,
            BorderThickness = new Thickness(1)
        };

        if (icon is not null)
        {
            var img = new Image
            {
                Source = icon,
                Width = imageSize,
                Height = imageSize,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            frame.Child = img;
        }
        else
        {
            var initial = string.IsNullOrWhiteSpace(displayName)
                ? "T"
                : char.ToUpperInvariant(displayName.Trim()[0]).ToString();
            frame.Child = new TextBlock
            {
                Text = initial,
                FontFamily = MonoFont,
                FontSize = 42,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return frame;
    }

    private static TextBlock MakeMicroLabel(string text) =>
        new()
        {
            Text = text,
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush
        };

    private static void WriteBytesAtomically(byte[] pngBytes, string targetPath)
    {
        var fullTargetPath = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullTargetPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = $"{fullTargetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(pngBytes, 0, pngBytes.Length);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullTargetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }

            throw;
        }
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush FreezeBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush CreateGlowBrush()
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x38, 0xE0, 0x9F, 0x3E), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 0xE0, 0x9F, 0x3E), 0.52));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xE0, 0x9F, 0x3E), 1.0));
        brush.Freeze();
        return brush;
    }
}

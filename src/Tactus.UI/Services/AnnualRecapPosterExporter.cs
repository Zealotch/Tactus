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

public enum PosterAspectPreset
{
    Portrait4x5,
    Story9x16,
    Landscape16x9
}

public sealed class AnnualRecapPosterExporter
{
    public const int PosterWidth = 1080;
    public const int PosterHeight = 1350;

    public static (int Width, int Height) GetDimensions(PosterAspectPreset preset) => preset switch
    {
        PosterAspectPreset.Story9x16 => (1080, 1920),
        PosterAspectPreset.Landscape16x9 => (1920, 1080),
        _ => (1080, 1350)
    };

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0D, 0x0D, 0x0C);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x15, 0x15, 0x14);
    private static readonly SolidColorBrush BgIconFrameBrush = FreezeBrush(0x1D, 0x1D, 0x1B);
    private static readonly SolidColorBrush BgBadgeBrush = FreezeBrush(0x1F, 0x1F, 0x1D);
    private static readonly SolidColorBrush TrackBgBrush = FreezeBrush(0x23, 0x23, 0x20);
    private static readonly SolidColorBrush BaselineBgBrush = FreezeBrush(0x26, 0x26, 0x24);
    private static readonly SolidColorBrush BorderHeroBrush = FreezeBrush(0x2E, 0x2E, 0x2B);
    private static readonly SolidColorBrush BorderIconFrameBrush = FreezeBrush(0x35, 0x35, 0x30);
    private static readonly SolidColorBrush BorderHairlineBrush = FreezeBrush(0x2A, 0x2A, 0x28);
    private static readonly SolidColorBrush BorderSubtleBrush = FreezeBrush(0x22, 0x22, 0x20);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberMutedBrush = FreezeBrush(0x9A, 0x6B, 0x28);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x22, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentSoftBorderBrush = FreezeBrush(0x66, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush PositiveBgBrush = FreezeBrush(0x24, 0x5B, 0x9E, 0x70);
    private static readonly SolidColorBrush PositiveBorderBrush = FreezeBrush(0x66, 0x5B, 0x9E, 0x70);
    private static readonly SolidColorBrush PositiveTextBrush = FreezeBrush(0x75, 0xC8, 0x90);
    private static readonly SolidColorBrush NegativeBgBrush = FreezeBrush(0x28, 0xE0, 0x6C, 0x6C);
    private static readonly SolidColorBrush NegativeBorderBrush = FreezeBrush(0x66, 0xE0, 0x6C, 0x6C);
    private static readonly SolidColorBrush NegativeTextBrush = FreezeBrush(0xE8, 0x8B, 0x8B);
    private static readonly SolidColorBrush TextHeroBrush = FreezeBrush(0xF5, 0xF5, 0xF2);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF2, 0xF2, 0xEE);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0x8E, 0x8E, 0x87);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x76, 0x76, 0x6F);

    private static readonly RadialGradientBrush HeroIconGlowBrush = CreateHeroGlowBrush();
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public void ExportPng(
        AnnualRecapReport report,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById,
        BitmapSource? appEmblem,
        string targetPath,
        DateOnly? generatedDate = null,
        PosterAspectPreset preset = PosterAspectPreset.Portrait4x5)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(gameIconsById);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var pngBytes = RenderPosterPngBytes(report, gameIconsById, appEmblem, generatedDate, preset);
        WriteBytesAtomically(pngBytes, targetPath);
    }

    public void ExportPng(
        AnnualRecapReport report,
        IconCacheService iconCacheService,
        string targetPath,
        IReadOnlyDictionary<long, string?>? fallbackExePathsByGameId = null,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null,
        PosterAspectPreset preset = PosterAspectPreset.Portrait4x5)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(iconCacheService);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var resolved = ResolveIcons(report, iconCacheService, fallbackExePathsByGameId);
        ExportPng(report, resolved, appEmblem ?? IconCacheService.TryLoadAppEmblem(), targetPath, generatedDate, preset);
    }

    public static IReadOnlyDictionary<long, BitmapSource?> ResolveIcons(
        AnnualRecapReport report,
        IconCacheService iconCacheService,
        IReadOnlyDictionary<long, string?>? fallbackExePathsByGameId = null,
        IReadOnlyDictionary<long, BitmapSource?>? preloadedIconsById = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(iconCacheService);

        var map = new Dictionary<long, BitmapSource?>(report.TopGames.Count);
        foreach (var game in report.TopGames)
        {
            string? fallbackExe = null;
            fallbackExePathsByGameId?.TryGetValue(game.GameId, out fallbackExe);

            var icon = iconCacheService.ResolveGameIconForDisplay(game.GameId, game.IconPath, fallbackExe);
            if (icon is null && preloadedIconsById is not null)
                preloadedIconsById.TryGetValue(game.GameId, out icon);

            map[game.GameId] = icon;
        }

        return map;
    }

    public byte[] RenderPosterPngBytes(
        AnnualRecapReport report,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null,
        PosterAspectPreset preset = PosterAspectPreset.Portrait4x5)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(gameIconsById);

        var (width, height) = GetDimensions(preset);
        var date = generatedDate ?? DateOnly.FromDateTime(DateTime.Now);
        var root = preset switch
        {
            PosterAspectPreset.Story9x16 => BuildStory9x16Visual(report, gameIconsById, appEmblem, date, width, height),
            PosterAspectPreset.Landscape16x9 => BuildLandscape16x9Visual(report, gameIconsById, appEmblem, date, width, height),
            _ => BuildPosterVisual(report, gameIconsById, appEmblem, date, width, height)
        };

        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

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

    private static FrameworkElement BuildPosterVisual(
        AnnualRecapReport report,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById,
        BitmapSource? appEmblem,
        DateOnly generatedDate,
        int width,
        int height)
    {
        var canvas = new Border
        {
            Width = width,
            Height = height,
            Background = BgCanvasBrush,
            Padding = new Thickness(48, 40, 48, 34),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(canvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);

        var topCount = report.TopGames.Count;
        var denseRotation = topCount >= 4;
        var sparseRotation = topCount <= 2;
        var hasArchetypes = report.Archetypes.Count > 0;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(report, appEmblem);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        if (hasArchetypes)
        {
            var archetypeRow = BuildArchetypeChipsRow(report, compact: denseRotation);
            archetypeRow.Margin = new Thickness(0, 14, 0, 0);
            Grid.SetRow(archetypeRow, 1);
            layout.Children.Add(archetypeRow);
        }

        var heroSection = topCount > 0
            ? BuildHeroSpotlight(report, report.TopGames[0], GetIcon(gameIconsById, report.TopGames[0].GameId), denseRotation || hasArchetypes, sparseRotation && !hasArchetypes)
            : BuildEmptySpotlight(report.Year);
        heroSection.Margin = new Thickness(0, sparseRotation ? 20 : 16, 0, 0);
        Grid.SetRow(heroSection, 2);
        layout.Children.Add(heroSection);

        var middleSection = BuildAdaptiveMiddleSection(report, gameIconsById);
        middleSection.Margin = new Thickness(0, sparseRotation ? 20 : 16, 0, 0);
        Grid.SetRow(middleSection, 3);
        layout.Children.Add(middleSection);

        var telemetryCard = BuildTelemetryCard(report, includeInlineHighlights: denseRotation, tallBars: sparseRotation);
        telemetryCard.Margin = new Thickness(0, sparseRotation ? 20 : 16, 0, 0);
        Grid.SetRow(telemetryCard, 4);
        layout.Children.Add(telemetryCard);

        var footer = BuildFooter(generatedDate);
        footer.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(footer, 5);
        layout.Children.Add(footer);

        canvas.Child = layout;
        return canvas;
    }

    private static FrameworkElement BuildStory9x16Visual(
        AnnualRecapReport report,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById,
        BitmapSource? appEmblem,
        DateOnly generatedDate,
        int width,
        int height)
    {
        var canvas = new Border
        {
            Width = width,
            Height = height,
            Background = BgCanvasBrush,
            Padding = new Thickness(48, 52, 48, 42),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(canvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);

        var topCount = report.TopGames.Count;
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(report, appEmblem);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        if (report.Archetypes.Count > 0)
        {
            var chips = BuildArchetypeChipsRow(report, compact: false);
            chips.Margin = new Thickness(0, 18, 0, 0);
            Grid.SetRow(chips, 1);
            layout.Children.Add(chips);
        }

        var hero = topCount > 0
            ? BuildHeroSpotlight(report, report.TopGames[0], GetIcon(gameIconsById, report.TopGames[0].GameId), compact: false, grand: true)
            : BuildEmptySpotlight(report.Year);
        hero.Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(hero, 2);
        layout.Children.Add(hero);

        var middle = BuildAdaptiveMiddleSection(report, gameIconsById);
        middle.Margin = new Thickness(0, 24, 0, 0);
        Grid.SetRow(middle, 3);
        layout.Children.Add(middle);

        var todCard = BuildTimeOfDayCard(report, compact: false);
        todCard.Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(todCard, 4);
        layout.Children.Add(todCard);

        var telemetry = BuildTelemetryCard(report, includeInlineHighlights: topCount >= 4, tallBars: true);
        telemetry.Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(telemetry, 5);
        layout.Children.Add(telemetry);

        var footer = BuildFooter(generatedDate);
        footer.Margin = new Thickness(0, 20, 0, 0);
        Grid.SetRow(footer, 6);
        layout.Children.Add(footer);

        canvas.Child = layout;
        return canvas;
    }

    private static FrameworkElement BuildLandscape16x9Visual(
        AnnualRecapReport report,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById,
        BitmapSource? appEmblem,
        DateOnly generatedDate,
        int width,
        int height)
    {
        var canvas = new Border
        {
            Width = width,
            Height = height,
            Background = BgCanvasBrush,
            Padding = new Thickness(52, 36, 52, 30),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(canvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(report, appEmblem);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var columns = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.06, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.94, GridUnitType.Star) });

        var leftCol = new Grid();
        leftCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        leftCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var hero = report.TopGames.Count > 0
            ? BuildHeroSpotlight(report, report.TopGames[0], GetIcon(gameIconsById, report.TopGames[0].GameId), compact: true, grand: false)
            : BuildEmptySpotlight(report.Year);
        Grid.SetRow(hero, 0);
        leftCol.Children.Add(hero);

        var runnerUps = report.TopGames.Skip(1).ToList();
        var leftBottom = runnerUps.Count > 0
            ? BuildDenseRotationCard(report, runnerUps, gameIconsById)
            : BuildSingleOrZeroGameHighlights(report);
        leftBottom.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(leftBottom, 1);
        leftCol.Children.Add(leftBottom);

        Grid.SetColumn(leftCol, 0);
        columns.Children.Add(leftCol);

        var rightCol = new Grid();
        rightCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rightCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        if (report.Archetypes.Count > 0)
        {
            var chips = BuildArchetypeChipsRow(report, compact: true);
            chips.Margin = new Thickness(0, 0, 0, 14);
            Grid.SetRow(chips, 0);
            rightCol.Children.Add(chips);
        }

        var telemetry = BuildTelemetryCard(report, includeInlineHighlights: false, tallBars: false);
        Grid.SetRow(telemetry, 1);
        rightCol.Children.Add(telemetry);

        var todCard = BuildTimeOfDayCard(report, compact: true);
        todCard.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(todCard, 2);
        rightCol.Children.Add(todCard);

        var highlightsRow = BuildHighlightsCardsRow(report);
        highlightsRow.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(highlightsRow, 3);
        rightCol.Children.Add(highlightsRow);

        Grid.SetColumn(rightCol, 2);
        columns.Children.Add(rightCol);

        Grid.SetRow(columns, 1);
        layout.Children.Add(columns);

        var footer = BuildFooter(generatedDate);
        footer.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);

        canvas.Child = layout;
        return canvas;
    }

    private static FrameworkElement BuildArchetypeChipsRow(AnnualRecapReport report, bool compact)
    {
        var dock = new DockPanel();
        var label = MakeMicroLabel("PLAYSTYLE");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(label, Dock.Left);
        dock.Children.Add(label);

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var archetype in report.Archetypes)
        {
            var chip = new Border
            {
                Background = BgCardBrush,
                BorderBrush = AccentSoftBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = compact ? new Thickness(10, 4, 10, 4) : new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 10, 0),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new Border
                        {
                            Width = 6,
                            Height = 6,
                            CornerRadius = new CornerRadius(3),
                            Background = AccentAmberBrush,
                            Margin = new Thickness(0, 0, 8, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = archetype.Title.ToUpperInvariant(),
                            FontFamily = MonoFont,
                            FontSize = compact ? 11 : 12,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = TextPrimaryBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            wrap.Children.Add(chip);
        }

        dock.Children.Add(wrap);
        return dock;
    }

    private static FrameworkElement BuildTimeOfDayCard(AnnualRecapReport report, bool compact)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = compact ? new Thickness(22, 14, 22, 14) : new Thickness(26, 18, 26, 18)
        };

        var stack = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, compact ? 10 : 12) };
        if (!string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel))
        {
            var peakTag = new TextBlock
            {
                Text = $"PEAK • {report.TimeOfDay.PeakBucketLabel.ToUpperInvariant()}",
                FontFamily = MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(peakTag, Dock.Right);
            header.Children.Add(peakTag);
        }

        header.Children.Add(MakeMicroLabel("PLAYTIME BY TIME OF DAY"));
        stack.Children.Add(header);

        var grid = new UniformGrid { Rows = 1, Columns = 4 };
        foreach (var bucket in report.TimeOfDay.Buckets)
        {
            var isPeak = !string.IsNullOrWhiteSpace(report.TimeOfDay.PeakBucketLabel) &&
                string.Equals(bucket.Label, report.TimeOfDay.PeakBucketLabel, StringComparison.OrdinalIgnoreCase);

            var cell = new Border
            {
                Background = isPeak ? AccentSoftBgBrush : BgBadgeBrush,
                BorderBrush = isPeak ? AccentSoftBorderBrush : BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = compact ? new Thickness(10, 8, 10, 8) : new Thickness(12, 10, 12, 10),
                Margin = new Thickness(4, 0, 4, 0)
            };

            var cellStack = new StackPanel();
            var topRow = new DockPanel();
            var pctText = new TextBlock
            {
                Text = FormatSharePercent(bucket.SharePercent),
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = isPeak ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = isPeak ? AccentAmberBrush : TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(pctText, Dock.Right);
            topRow.Children.Add(pctText);
            topRow.Children.Add(new TextBlock
            {
                Text = bucket.Label,
                FontFamily = UiFont,
                FontSize = compact ? 12.5 : 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            cellStack.Children.Add(topRow);

            var midRow = new DockPanel { Margin = new Thickness(0, 3, 0, 7) };
            var durText = new TextBlock
            {
                Text = Formatters.FormatDuration(bucket.TotalSeconds),
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = TextSecondaryBrush
            };
            DockPanel.SetDock(durText, Dock.Right);
            midRow.Children.Add(durText);
            midRow.Children.Add(new TextBlock
            {
                Text = bucket.RangeText,
                FontFamily = MonoFont,
                FontSize = 9.5,
                Foreground = TextMutedBrush
            });
            cellStack.Children.Add(midRow);

            cellStack.Children.Add(BuildProportionBar(bucket.BarRatio, height: 4, fillBrush: isPeak ? AccentAmberBrush : AccentAmberMutedBrush));
            cell.Child = cellStack;
            grid.Children.Add(cell);
        }

        stack.Children.Add(grid);
        card.Child = stack;
        return card;
    }

    private static FrameworkElement BuildHeader(AnnualRecapReport report, BitmapSource? appEmblem)
    {
        var border = new Border
        {
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 18)
        };

        var dock = new DockPanel { LastChildFill = true };

        var rightBlock = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightBlock.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(report.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 36,
            FontWeight = FontWeights.Bold,
            Foreground = report.TotalSeconds > 0 ? AccentAmberBrush : TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            LineHeight = 38
        });
        var subRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        };
        if (report.YearOverYear is { } yoy)
        {
            var rounded = (int)Math.Round(yoy.DeltaPercent);
            var sign = rounded > 0 ? "+" : string.Empty;
            var isPos = yoy.DeltaSeconds > 0;
            var isNeg = yoy.DeltaSeconds < 0;
            subRow.Children.Add(new Border
            {
                Background = isPos ? PositiveBgBrush : isNeg ? NegativeBgBrush : BgBadgeBrush,
                BorderBrush = isPos ? PositiveBorderBrush : isNeg ? NegativeBorderBrush : BorderHairlineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"{sign}{rounded}% VS {yoy.PreviousYear}",
                    FontFamily = MonoFont,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isPos ? PositiveTextBrush : isNeg ? NegativeTextBrush : TextSecondaryBrush
                }
            });
        }

        var gameLabel = report.PlayedGamesCount == 1 ? "GAME" : "GAMES";
        var sessLabel = report.TotalSessions == 1 ? "SESSION" : "SESSIONS";
        subRow.Children.Add(new TextBlock
        {
            Text = $"{report.PlayedGamesCount} {gameLabel} • {report.TotalSessions} {sessLabel}",
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        rightBlock.Children.Add(subRow);
        DockPanel.SetDock(rightBlock, Dock.Right);
        dock.Children.Add(rightBlock);

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        leftStack.Children.Add(BuildAppEmblemElement(appEmblem));
        leftStack.Children.Add(new Border
        {
            Width = 3,
            Height = 44,
            CornerRadius = new CornerRadius(1.5),
            Background = AccentAmberBrush,
            Margin = new Thickness(14, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "TACTUS • OFFLINE ARCHIVE",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentAmberBrush
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{report.Year} YEAR IN REVIEW",
            FontFamily = UiFont,
            FontSize = 30,
            FontWeight = FontWeights.Bold,
            Foreground = TextHeroBrush,
            Margin = new Thickness(0, 1, 0, 0)
        });
        leftStack.Children.Add(titleStack);

        dock.Children.Add(leftStack);
        border.Child = dock;
        return border;
    }

    private static FrameworkElement BuildAppEmblemElement(BitmapSource? appEmblem)
    {
        if (appEmblem is not null)
        {
            var img = new Image
            {
                Source = appEmblem,
                Width = 36,
                Height = 36,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        var fallback = new Grid
        {
            Width = 36,
            Height = 36,
            VerticalAlignment = VerticalAlignment.Center
        };
        fallback.Children.Add(new Ellipse
        {
            Width = 34,
            Height = 34,
            Stroke = AccentAmberBrush,
            StrokeThickness = 2.4,
            Fill = BgCardBrush
        });
        fallback.Children.Add(new Line
        {
            X1 = 18,
            Y1 = 18,
            X2 = 18,
            Y2 = 9,
            Stroke = TextHeroBrush,
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        fallback.Children.Add(new Line
        {
            X1 = 18,
            Y1 = 18,
            X2 = 25,
            Y2 = 14,
            Stroke = AccentAmberBrush,
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        return fallback;
    }

    private static FrameworkElement BuildHeroSpotlight(
        AnnualRecapReport report,
        AnnualTopGame top1,
        BitmapSource? icon,
        bool compact,
        bool grand)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHeroBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true
        };

        var outerGrid = new Grid();
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
        outerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var topAccent = new Border { Background = AccentAmberBrush };
        Grid.SetRow(topAccent, 0);
        outerGrid.Children.Add(topAccent);

        var bodyHost = new Grid();
        Grid.SetRow(bodyHost, 1);

        var glow = new Ellipse
        {
            Width = grand ? 400 : 340,
            Height = grand ? 400 : 340,
            Fill = HeroIconGlowBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(-58, -40, 0, -40),
            IsHitTestVisible = false
        };
        bodyHost.Children.Add(glow);

        var contentPad = compact
            ? new Thickness(30, 24, 30, 22)
            : grand
                ? new Thickness(36, 38, 36, 34)
                : new Thickness(32, 28, 32, 26);
        var contentStack = new StackPanel { Margin = contentPad };

        var mainGrid = new Grid();
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(grand ? 186 : 160) });
        mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconFrame = BuildGameIconFrame(
            icon,
            top1.DisplayName,
            frameSize: grand ? 156 : 136,
            imageSize: grand ? 124 : 108,
            cornerRadius: 16,
            monogramFontSize: grand ? 54 : 46);
        iconFrame.HorizontalAlignment = HorizontalAlignment.Left;
        iconFrame.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconFrame, 0);
        mainGrid.Children.Add(iconFrame);

        var infoStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };

        var crownBadge = new Border
        {
            Background = AccentSoftBgBrush,
            BorderBrush = AccentSoftBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 3, 9, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = $"#1 MOST PLAYED OF {report.Year}",
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush
            }
        };
        infoStack.Children.Add(crownBadge);

        infoStack.Children.Add(new TextBlock
        {
            Text = top1.DisplayName,
            FontFamily = UiFont,
            FontSize = compact ? 31 : grand ? 37 : 34,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextHeroBrush,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = compact ? 84 : 98,
            LineHeight = compact ? 38 : grand ? 45 : 42,
            Margin = new Thickness(0, 12, 0, 0)
        });

        if (!string.IsNullOrWhiteSpace(top1.Developer))
        {
            infoStack.Children.Add(new TextBlock
            {
                Text = top1.Developer,
                FontFamily = UiFont,
                FontSize = grand ? 16 : 15,
                Foreground = TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 5, 0, 0)
            });
        }

        var metricRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, compact ? 14 : grand ? 22 : 18, 0, 0)
        };
        metricRow.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(top1.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = compact ? 36 : grand ? 46 : 40,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        metricRow.Children.Add(new Border
        {
            Background = BgBadgeBrush,
            BorderBrush = BorderIconFrameBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{FormatSharePercent(top1.SharePercent)} OF YEAR",
                FontFamily = MonoFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush
            }
        });
        metricRow.Children.Add(new TextBlock
        {
            Text = top1.SessionCount == 1 ? "1 session" : $"{top1.SessionCount} sessions",
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        });
        infoStack.Children.Add(metricRow);

        Grid.SetColumn(infoStack, 1);
        mainGrid.Children.Add(infoStack);

        contentStack.Children.Add(mainGrid);

        var heroBar = BuildProportionBar(
            ratio: top1.TotalSeconds > 0 ? 1.0 : 0.0,
            height: 6,
            fillBrush: AccentAmberBrush);
        heroBar.Margin = new Thickness(0, compact ? 20 : grand ? 28 : 24, 0, 0);
        contentStack.Children.Add(heroBar);

        bodyHost.Children.Add(contentStack);
        outerGrid.Children.Add(bodyHost);
        card.Child = outerGrid;
        return card;
    }

    private static FrameworkElement BuildEmptySpotlight(int year)
    {
        return new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHeroBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(36, 48, 36, 48),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"No recorded sessions in {year}",
                        FontFamily = UiFont,
                        FontSize = 24,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = TextPrimaryBrush,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "Playtime archive is built locally from dated recorded sessions.",
                        FontFamily = UiFont,
                        FontSize = 14,
                        Foreground = TextSecondaryBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 8, 0, 0)
                    }
                }
            }
        };
    }

    private static FrameworkElement BuildAdaptiveMiddleSection(
        AnnualRecapReport report,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById)
    {
        var runnerUps = report.TopGames.Skip(1).ToList();

        if (runnerUps.Count >= 3)
            return BuildDenseRotationCard(report, runnerUps, gameIconsById);

        if (runnerUps.Count is 1 or 2)
            return BuildSpaciousRotationAndHighlights(report, runnerUps, gameIconsById);

        return BuildSingleOrZeroGameHighlights(report);
    }

    private static FrameworkElement BuildDenseRotationCard(
        AnnualRecapReport report,
        IReadOnlyList<AnnualTopGame> runnerUps,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById)
    {
        var wrapper = new Grid();
        wrapper.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        wrapper.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var rightNote = new TextBlock
        {
            Text = $"RANK #2 – #{runnerUps.Count + 1}",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightNote, Dock.Right);
        header.Children.Add(rightNote);
        header.Children.Add(MakeMicroLabel("IN YOUR ROTATION"));
        Grid.SetRow(header, 0);
        wrapper.Children.Add(header);

        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(24, 10, 24, 10)
        };

        var rowsGrid = new UniformGrid { Columns = 1, Rows = runnerUps.Count };
        for (int i = 0; i < runnerUps.Count; i++)
        {
            var game = runnerUps[i];
            var rank = i + 2;
            var rowHost = new Border
            {
                BorderBrush = BorderSubtleBrush,
                BorderThickness = i == 0 ? new Thickness(0) : new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 10, 0, 10),
                VerticalAlignment = VerticalAlignment.Stretch
            };

            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });

            var rankText = new TextBlock
            {
                Text = $"#{rank}",
                FontFamily = MonoFont,
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(rankText, 0);
            row.Children.Add(rankText);

            var iconFrame = BuildGameIconFrame(GetIcon(gameIconsById, game.GameId), game.DisplayName, frameSize: 50, imageSize: 40, cornerRadius: 9, monogramFontSize: 18);
            iconFrame.HorizontalAlignment = HorizontalAlignment.Left;
            iconFrame.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(iconFrame, 1);
            row.Children.Add(iconFrame);

            var mid = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 20, 0)
            };
            mid.Children.Add(new TextBlock
            {
                Text = game.DisplayName,
                FontFamily = UiFont,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var metaLine = string.IsNullOrWhiteSpace(game.Developer)
                ? (game.SessionCount == 1 ? "1 session" : $"{game.SessionCount} sessions")
                : $"{game.Developer} • {(game.SessionCount == 1 ? "1 session" : $"{game.SessionCount} sessions")}";
            mid.Children.Add(new TextBlock
            {
                Text = metaLine,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });

            var bar = BuildProportionBar(game.BarRatio, height: 5, fillBrush: AccentAmberMutedBrush);
            bar.Margin = new Thickness(0, 7, 0, 0);
            mid.Children.Add(bar);

            Grid.SetColumn(mid, 2);
            row.Children.Add(mid);

            var right = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            right.Children.Add(new TextBlock
            {
                Text = Formatters.FormatDuration(game.TotalSeconds),
                FontFamily = MonoFont,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right
            });
            right.Children.Add(new TextBlock
            {
                Text = $"{FormatSharePercent(game.SharePercent)} OF YEAR",
                FontFamily = MonoFont,
                FontSize = 10.5,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 3, 0, 0)
            });
            Grid.SetColumn(right, 3);
            row.Children.Add(right);

            rowHost.Child = row;
            rowsGrid.Children.Add(rowHost);
        }

        card.Child = rowsGrid;
        Grid.SetRow(card, 1);
        wrapper.Children.Add(card);
        return wrapper;
    }

    private static FrameworkElement BuildSpaciousRotationAndHighlights(
        AnnualRecapReport report,
        IReadOnlyList<AnnualTopGame> runnerUps,
        IReadOnlyDictionary<long, BitmapSource?> gameIconsById)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var subLabel = new TextBlock
        {
            Text = runnerUps.Count == 1 ? "RANK #2" : $"RANK #2 – #{runnerUps.Count + 1}",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(subLabel, Dock.Right);
        header.Children.Add(subLabel);
        header.Children.Add(MakeMicroLabel("IN YOUR ROTATION"));
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var cardsStack = new StackPanel();
        var singleRunnerUp = runnerUps.Count == 1;
        for (int i = 0; i < runnerUps.Count; i++)
        {
            var featuredCard = BuildFeaturedRunnerUpCard(
                rank: i + 2,
                game: runnerUps[i],
                icon: GetIcon(gameIconsById, runnerUps[i].GameId),
                spacious: singleRunnerUp);
            if (i > 0)
                featuredCard.Margin = new Thickness(0, 12, 0, 0);
            cardsStack.Children.Add(featuredCard);
        }

        Grid.SetRow(cardsStack, 1);
        grid.Children.Add(cardsStack);

        var highlightsRow = BuildHighlightsCardsRow(report);
        highlightsRow.Margin = new Thickness(0, singleRunnerUp ? 22 : 16, 0, 0);
        Grid.SetRow(highlightsRow, 2);
        grid.Children.Add(highlightsRow);

        return grid;
    }

    private static FrameworkElement BuildFeaturedRunnerUpCard(
        int rank,
        AnnualTopGame game,
        BitmapSource? icon,
        bool spacious)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = spacious ? new Thickness(28, 30, 28, 30) : new Thickness(24, 16, 24, 16)
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(spacious ? 108 : 84) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });

        var frameSize = spacious ? 88 : 68;
        var imgSize = spacious ? 70 : 54;
        var iconFrame = BuildGameIconFrame(icon, game.DisplayName, frameSize: frameSize, imageSize: imgSize, cornerRadius: 13, monogramFontSize: spacious ? 30 : 26);
        iconFrame.HorizontalAlignment = HorizontalAlignment.Left;
        iconFrame.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconFrame, 0);
        row.Children.Add(iconFrame);

        var mid = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 22, 0)
        };

        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleLine.Children.Add(new TextBlock
        {
            Text = $"#{rank}",
            FontFamily = MonoFont,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = AccentAmberBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        titleLine.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = spacious ? 23 : 21,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextHeroBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 560,
            VerticalAlignment = VerticalAlignment.Center
        });
        mid.Children.Add(titleLine);

        var subText = string.IsNullOrWhiteSpace(game.Developer)
            ? (game.SessionCount == 1 ? "1 session recorded" : $"{game.SessionCount} sessions recorded")
            : $"{game.Developer}  •  {(game.SessionCount == 1 ? "1 session" : $"{game.SessionCount} sessions")}";
        mid.Children.Add(new TextBlock
        {
            Text = subText,
            FontFamily = UiFont,
            FontSize = 13,
            Foreground = TextSecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 4, 0, 0)
        });

        var bar = BuildProportionBar(game.BarRatio, height: 5.5, fillBrush: AccentAmberMutedBrush);
        bar.Margin = new Thickness(0, spacious ? 12 : 10, 0, 0);
        mid.Children.Add(bar);

        Grid.SetColumn(mid, 1);
        row.Children.Add(mid);

        var right = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        right.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(game.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = spacious ? 26 : 22,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        right.Children.Add(new TextBlock
        {
            Text = $"{FormatSharePercent(game.SharePercent)} OF YEAR",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        });
        Grid.SetColumn(right, 2);
        row.Children.Add(right);

        card.Child = row;
        return card;
    }

    private static FrameworkElement BuildSingleOrZeroGameHighlights(AnnualRecapReport report)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (report.TopGames.Count == 1)
        {
            var note = new TextBlock
            {
                Text = "100% OF RECORDED TIME ON ONE TITLE",
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(note, Dock.Right);
            header.Children.Add(note);
        }

        header.Children.Add(MakeMicroLabel("YEAR HIGHLIGHTS"));
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        var highlightsRow = BuildHighlightsCardsRow(report);
        Grid.SetRow(highlightsRow, 1);
        grid.Children.Add(highlightsRow);
        return grid;
    }

    private static FrameworkElement BuildHighlightsCardsRow(AnnualRecapReport report)
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var longestCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(26, 20, 26, 20),
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var longestStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        longestStack.Children.Add(MakeMicroLabel("LONGEST SESSION"));

        if (report.LongestSession is not null)
        {
            longestStack.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(report.LongestSession.DurationSeconds),
                FontFamily = MonoFont,
                FontSize = 34,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                Margin = new Thickness(0, 12, 0, 0)
            });
            longestStack.Children.Add(new TextBlock
            {
                Text = report.LongestSession.GameDisplayName,
                FontFamily = UiFont,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 8, 0, 0)
            });
            longestStack.Children.Add(new TextBlock
            {
                Text = report.LongestSession.StartedAtLocal.ToString("MMM d, yyyy • HH:mm", CultureInfo.InvariantCulture),
                FontFamily = MonoFont,
                FontSize = 12.5,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }
        else
        {
            longestStack.Children.Add(new TextBlock
            {
                Text = "—",
                FontFamily = MonoFont,
                FontSize = 28,
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 14, 0, 0)
            });
            longestStack.Children.Add(new TextBlock
            {
                Text = "No sessions recorded in this year yet.",
                FontFamily = UiFont,
                FontSize = 13.5,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        longestCard.Child = longestStack;
        Grid.SetColumn(longestCard, 0);
        grid.Children.Add(longestCard);

        var completedCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(26, 20, 26, 20),
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var completedStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var compHeader = new DockPanel();
        if (report.CompletedGames.Count > 0)
        {
            var compBadge = new TextBlock
            {
                Text = report.CompletedGames.Count == 1 ? "1 FINISHED" : $"{report.CompletedGames.Count} FINISHED",
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(compBadge, Dock.Right);
            compHeader.Children.Add(compBadge);
        }
        else
        {
            var noneBadge = new TextBlock
            {
                Text = "NONE YET",
                FontFamily = MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(noneBadge, Dock.Right);
            compHeader.Children.Add(noneBadge);
        }

        compHeader.Children.Add(MakeMicroLabel($"COMPLETED IN {report.Year}"));
        completedStack.Children.Add(compHeader);

        if (report.CompletedGames.Count > 0)
        {
            var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            var visibleCount = Math.Min(3, report.CompletedGames.Count);
            for (int i = 0; i < visibleCount; i++)
            {
                var item = report.CompletedGames[i];
                var itemDock = new DockPanel { Margin = new Thickness(0, i == 0 ? 0 : 10, 0, 0) };

                if (item.PersonalRating.HasValue)
                {
                    var pill = BuildRatingPill(item.PersonalRating.Value);
                    DockPanel.SetDock(pill, Dock.Right);
                    itemDock.Children.Add(pill);
                }

                var titleDate = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                titleDate.Children.Add(new TextBlock
                {
                    Text = item.DisplayName,
                    FontFamily = UiFont,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                titleDate.Children.Add(new TextBlock
                {
                    Text = item.CompletedAtLocal.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = TextMutedBrush,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                itemDock.Children.Add(titleDate);
                list.Children.Add(itemDock);
            }

            if (report.CompletedGames.Count > visibleCount)
            {
                list.Children.Add(new TextBlock
                {
                    Text = $"+{report.CompletedGames.Count - visibleCount} more completed",
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = TextMutedBrush,
                    Margin = new Thickness(0, 10, 0, 0)
                });
            }

            completedStack.Children.Add(list);
        }
        else
        {
            completedStack.Children.Add(new TextBlock
            {
                Text = $"No games marked Completed in {report.Year}.",
                FontFamily = UiFont,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 16, 0, 0)
            });
            completedStack.Children.Add(new TextBlock
            {
                Text = "Set a game's status to Completed in its Dossier to log finishes here.",
                FontFamily = UiFont,
                FontSize = 12.5,
                Foreground = TextMutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        completedCard.Child = completedStack;
        Grid.SetColumn(completedCard, 2);
        grid.Children.Add(completedCard);

        return grid;
    }

    private static FrameworkElement BuildTelemetryCard(
        AnnualRecapReport report,
        bool includeInlineHighlights,
        bool tallBars)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(26, 20, 26, 18)
        };

        var stack = new StackPanel();

        var kpiGrid = new Grid();
        for (int i = 0; i < 4; i++)
        {
            if (i > 0)
                kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        AddTelemetryKpi(kpiGrid, 0, "ACTIVE DAYS", report.ActiveDays.ToString(CultureInfo.InvariantCulture), isFirst: true);
        AddTelemetryDivider(kpiGrid, 1);
        AddTelemetryKpi(kpiGrid, 2, "LONGEST STREAK", report.LongestDailyStreakDays > 0 ? $"{report.LongestDailyStreakDays}d" : "—");
        AddTelemetryDivider(kpiGrid, 3);
        AddTelemetryKpi(
            kpiGrid,
            4,
            "PEAK MONTH",
            report.PeakMonth is not null ? report.PeakMonth.MonthLabel : "—",
            subText: report.PeakMonth is not null ? Formatters.FormatDuration(report.PeakMonth.TotalSeconds) : null);
        AddTelemetryDivider(kpiGrid, 5);
        AddTelemetryKpi(kpiGrid, 6, "FAVORITE DAY", report.FavoriteDayOfWeek ?? "—");

        stack.Children.Add(kpiGrid);

        stack.Children.Add(new Border
        {
            Height = 1,
            Background = BorderSubtleBrush,
            Margin = new Thickness(0, 16, 0, 14)
        });

        var cadenceHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (report.PeakMonth is not null)
        {
            var peakTag = new TextBlock
            {
                Text = $"PEAK • {report.PeakMonth.MonthLabel.ToUpperInvariant()} ({Formatters.FormatDuration(report.PeakMonth.TotalSeconds)})",
                FontFamily = MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(peakTag, Dock.Right);
            cadenceHeader.Children.Add(peakTag);
        }

        cadenceHeader.Children.Add(MakeMicroLabel("12-MONTH CADENCE (JAN – DEC)"));
        stack.Children.Add(cadenceHeader);

        var barAreaHeight = tallBars ? 140.0 : 74.0;
        var barsGrid = new UniformGrid { Rows = 1, Columns = 12 };
        foreach (var bucket in report.MonthlyActivity)
        {
            var col = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
            var host = new Grid { Height = barAreaHeight, VerticalAlignment = VerticalAlignment.Bottom };

            host.Children.Add(new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(1),
                Background = BaselineBgBrush
            });

            if (bucket.TotalSeconds > 0)
            {
                var h = Math.Max(6.0, Math.Round(bucket.RelativeBarRatio * (barAreaHeight - 4.0)));
                host.Children.Add(new Border
                {
                    Height = h,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    Background = bucket.IsPeak ? AccentAmberBrush : AccentAmberMutedBrush
                });
            }

            col.Children.Add(host);
            col.Children.Add(new TextBlock
            {
                Text = bucket.MonthLabel,
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = bucket.IsPeak ? FontWeights.Bold : FontWeights.Normal,
                Foreground = bucket.IsPeak ? AccentAmberBrush : TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 7, 0, 0)
            });

            barsGrid.Children.Add(col);
        }

        stack.Children.Add(barsGrid);

        if (includeInlineHighlights)
        {
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = BorderSubtleBrush,
                Margin = new Thickness(0, 16, 0, 14)
            });
            stack.Children.Add(BuildInlineHighlightsStrip(report));
        }

        card.Child = stack;
        return card;
    }

    private static FrameworkElement BuildInlineHighlightsStrip(AnnualRecapReport report)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftStack = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        leftStack.Children.Add(MakeMicroLabel("LONGEST SESSION"));
        if (report.LongestSession is not null)
        {
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            line.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(report.LongestSession.DurationSeconds),
                FontFamily = MonoFont,
                FontSize = 15.5,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            line.Children.Add(new TextBlock
            {
                Text = "•",
                Foreground = TextMutedBrush,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            line.Children.Add(new TextBlock
            {
                Text = report.LongestSession.GameDisplayName,
                FontFamily = UiFont,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 280,
                VerticalAlignment = VerticalAlignment.Center
            });
            leftStack.Children.Add(line);
            leftStack.Children.Add(new TextBlock
            {
                Text = report.LongestSession.StartedAtLocal.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }
        else
        {
            leftStack.Children.Add(new TextBlock
            {
                Text = "No sessions recorded yet.",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        Grid.SetColumn(leftStack, 0);
        grid.Children.Add(leftStack);

        var divider = new Border
        {
            Background = BorderSubtleBrush,
            Margin = new Thickness(0, 2, 0, 2)
        };
        Grid.SetColumn(divider, 1);
        grid.Children.Add(divider);

        var rightStack = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
        var compHeader = new DockPanel();
        var compCount = new TextBlock
        {
            Text = report.CompletedGames.Count == 0
                ? "NONE YET"
                : report.CompletedGames.Count == 1
                    ? "1 FINISHED"
                    : $"{report.CompletedGames.Count} FINISHED",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = report.CompletedGames.Count > 0 ? AccentAmberBrush : TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(compCount, Dock.Right);
        compHeader.Children.Add(compCount);
        compHeader.Children.Add(MakeMicroLabel($"COMPLETED IN {report.Year}"));
        rightStack.Children.Add(compHeader);

        if (report.CompletedGames.Count > 0)
        {
            var visible = Math.Min(2, report.CompletedGames.Count);
            for (int i = 0; i < visible; i++)
            {
                var item = report.CompletedGames[i];
                var rowDock = new DockPanel { Margin = new Thickness(0, i == 0 ? 6 : 4, 0, 0) };
                if (item.PersonalRating.HasValue)
                {
                    var pill = BuildRatingPill(item.PersonalRating.Value);
                    DockPanel.SetDock(pill, Dock.Right);
                    rowDock.Children.Add(pill);
                }

                rowDock.Children.Add(new TextBlock
                {
                    Text = item.DisplayName,
                    FontFamily = UiFont,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                rightStack.Children.Add(rowDock);
            }
        }
        else
        {
            rightStack.Children.Add(new TextBlock
            {
                Text = $"No games marked Completed in {report.Year}.",
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 8, 0, 0)
            });
        }

        Grid.SetColumn(rightStack, 2);
        grid.Children.Add(rightStack);

        return grid;
    }

    private static void AddTelemetryKpi(Grid grid, int col, string label, string value, bool isFirst = false, string? subText = null)
    {
        var panel = new StackPanel
        {
            Margin = isFirst ? new Thickness(0, 0, 14, 0) : new Thickness(18, 0, 14, 0)
        };
        panel.Children.Add(MakeMicroLabel(label));

        var valRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 4, 0, 0),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        valRow.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = MonoFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Bottom
        });
        if (!string.IsNullOrWhiteSpace(subText))
        {
            valRow.Children.Add(new TextBlock
            {
                Text = $" {subText}",
                FontFamily = MonoFont,
                FontSize = 12,
                Foreground = TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4, 0, 0, 2)
            });
        }

        panel.Children.Add(valRow);
        Grid.SetColumn(panel, col);
        grid.Children.Add(panel);
    }

    private static void AddTelemetryDivider(Grid grid, int col)
    {
        var divider = new Border
        {
            Background = BorderSubtleBrush,
            Margin = new Thickness(0, 3, 0, 3)
        };
        Grid.SetColumn(divider, col);
        grid.Children.Add(divider);
    }

    private static FrameworkElement BuildFooter(DateOnly generatedDate)
    {
        var border = new Border
        {
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0)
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
            Text = "TACTUS • 100% OFFLINE PLAYTIME CHRONOGRAPH",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        border.Child = dock;
        return border;
    }

    private static Border BuildGameIconFrame(
        BitmapSource? icon,
        string displayName,
        double frameSize,
        double imageSize,
        double cornerRadius,
        double monogramFontSize)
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
                FontSize = monogramFontSize,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return frame;
    }

    private static Border BuildProportionBar(double ratio, double height, SolidColorBrush fillBrush)
    {
        var clamped = ratio > 0 ? Math.Clamp(ratio, 0.03, 1.0) : 0.0;
        var radius = height / 2.0;
        var track = new Border
        {
            Height = height,
            Background = TrackBgBrush,
            CornerRadius = new CornerRadius(radius)
        };

        if (clamped > 0)
        {
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(clamped, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - clamped), GridUnitType.Star) });

            var fill = new Border
            {
                Background = fillBrush,
                CornerRadius = new CornerRadius(radius)
            };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;
        }

        return track;
    }

    private static Border BuildRatingPill(double rating)
    {
        return new Border
        {
            Background = AccentSoftBgBrush,
            BorderBrush = AccentSoftBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = DossierDisplayHelpers.FormatRatingOutOfTen(rating),
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentAmberBrush
            }
        };
    }

    private static BitmapSource? GetIcon(IReadOnlyDictionary<long, BitmapSource?> map, long gameId) =>
        map.TryGetValue(gameId, out var icon) ? icon : null;

    private static string FormatSharePercent(double sharePercent) =>
        sharePercent <= 0
            ? "0%"
            : sharePercent < 0.5
                ? "<1%"
                : $"{Math.Round(sharePercent).ToString("0", CultureInfo.InvariantCulture)}%";

    private static TextBlock MakeMicroLabel(string text, HorizontalAlignment alignment = HorizontalAlignment.Left) =>
        new()
        {
            Text = text,
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = alignment
        };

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

    private static RadialGradientBrush CreateHeroGlowBrush()
    {
        var brush = new RadialGradientBrush(
            Color.FromArgb(0x16, 0xE0, 0x9F, 0x3E),
            Color.FromArgb(0x00, 0xE0, 0x9F, 0x3E))
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.Freeze();
        return brush;
    }
}

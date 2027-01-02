using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tactus.Core;
using Path = System.IO.Path;

namespace Tactus.UI.Services;

public sealed record RatingTiersCardTile(
    long GameId,
    string DisplayName,
    string PlaytimeText,
    BitmapSource? Icon,
    PrestigeStatusIconKind PrestigeStatusIcon = PrestigeStatusIconKind.None);

public sealed record RatingTiersCardShelf(
    string BadgeLabel,
    string AccentHex,
    bool IsUnrated,
    bool IsPinnacleTier,
    string TelemetryText,
    IReadOnlyList<RatingTiersCardTile> Games);

public sealed class RatingTiersCardExporter
{
    public const int LogicalWidth = 1220;
    public const double RenderDpi = 192.0; // 2x crisp DPI

    private const int OuterPadX = 36;
    private const int OuterPadY = 30;
    private const int InnerWidth = LogicalWidth - (OuterPadX * 2);
    private const int ScoreBadgeWidth = 88;
    private const int TelemetryColumnWidth = 160;
    private const int StandardTileWidth = 116;
    private const int PinnacleTileWidth = 226;
    private const int TileMargin = 8;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0E, 0x0E, 0x10);
    private static readonly SolidColorBrush BgShelfBrush = FreezeBrush(0x13, 0x13, 0x15);
    private static readonly SolidColorBrush BgPinnacleShelfBrush = FreezeBrush(0x16, 0x15, 0x12);
    private static readonly SolidColorBrush BgUnratedShelfBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BgTileBrush = FreezeBrush(0x1A, 0x1A, 0x1E);
    private static readonly SolidColorBrush BgPinnacleTileBrush = FreezeBrush(0x1B, 0x19, 0x15);
    private static readonly SolidColorBrush BgIconWellBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BorderShelfBrush = FreezeBrush(0x24, 0x24, 0x28);
    private static readonly SolidColorBrush BorderPinnacleShelfBrush = FreezeBrush(0x4A, 0x3B, 0x1B);
    private static readonly SolidColorBrush BorderPinnacleTileBrush = FreezeBrush(0x3D, 0x32, 0x1B);
    private static readonly SolidColorBrush BorderDividerBrush = FreezeBrush(0x23, 0x23, 0x27);
    private static readonly SolidColorBrush BorderTileBrush = FreezeBrush(0x2A, 0x2A, 0x30);
    private static readonly SolidColorBrush BorderIconWellBrush = FreezeBrush(0x26, 0x26, 0x2B);
    private static readonly SolidColorBrush BorderPinnacleIconWellBrush = FreezeBrush(0x34, 0x2D, 0x1E);
    private static readonly SolidColorBrush AccentGoldBrush = FreezeBrush(0xF5, 0xC4, 0x51);
    private static readonly SolidColorBrush PinnaclePlaytimeBrush = FreezeBrush(0xDF, 0xC3, 0x7E);
    private static readonly SolidColorBrush PinnacleTelemetryBrush = FreezeBrush(0xD4, 0xBD, 0x86);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF2, 0xF2, 0xF5);
    private static readonly SolidColorBrush TextTileBrush = FreezeBrush(0xD8, 0xD8, 0xDC);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0x9A, 0x9A, 0xA2);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x6E, 0x6E, 0x74);

    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public void ExportPng(
        IReadOnlyList<RatingTiersCardShelf> shelves,
        BitmapSource? appEmblem,
        string targetPath,
        DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(shelves);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var bytes = RenderPngBytes(shelves, appEmblem, generatedDate);
        WriteBytesAtomically(bytes, targetPath);
    }

    public BitmapSource RenderBitmap(
        IReadOnlyList<RatingTiersCardShelf> shelves,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(shelves);

        var visual = BuildVisual(
            shelves,
            appEmblem,
            generatedDate ?? DateOnly.FromDateTime(DateTime.Now));

        visual.Measure(new Size(LogicalWidth, double.PositiveInfinity));
        var measuredHeight = Math.Max(420, Math.Ceiling(visual.DesiredSize.Height));
        visual.Arrange(new Rect(0, 0, LogicalWidth, measuredHeight));
        visual.UpdateLayout();

        var pixelWidth = LogicalWidth * 2;
        var pixelHeight = (int)Math.Ceiling(measuredHeight * 2);

        var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, RenderDpi, RenderDpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public byte[] RenderPngBytes(
        IReadOnlyList<RatingTiersCardShelf> shelves,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        var rtb = RenderBitmap(shelves, appEmblem, generatedDate);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static FrameworkElement BuildVisual(
        IReadOnlyList<RatingTiersCardShelf> shelves,
        BitmapSource? appEmblem,
        DateOnly generatedDate)
    {
        var ratedCount = shelves.Where(static s => !s.IsUnrated).Sum(static s => s.Games.Count);
        var totalCount = shelves.Sum(static s => s.Games.Count);

        var outerCanvas = new Border
        {
            Width = LogicalWidth,
            Background = BgCanvasBrush,
            Padding = new Thickness(OuterPadX, OuterPadY, OuterPadX, 24),
            SnapsToDevicePixels = true,
            UseLayoutRounding = true
        };
        TextOptions.SetTextFormattingMode(outerCanvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(outerCanvas, TextRenderingMode.ClearType);

        var root = new StackPanel();
        root.Children.Add(BuildHeader(ratedCount, totalCount, appEmblem));

        var shelvesStack = new StackPanel { Margin = new Thickness(0, 20, 0, 18) };
        foreach (var shelf in shelves)
            shelvesStack.Children.Add(BuildShelfCard(shelf));
        root.Children.Add(shelvesStack);

        root.Children.Add(BuildFooter(generatedDate));

        outerCanvas.Child = root;
        return outerCanvas;
    }

    private static FrameworkElement BuildHeader(int ratedCount, int totalCount, BitmapSource? appEmblem)
    {
        var headerStack = new StackPanel();
        var topDock = new DockPanel { LastChildFill = true };

        var rightSummary = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        rightSummary.Children.Add(new TextBlock
        {
            Text = ratedCount == 1 ? "1 RATED TITLE" : $"{ratedCount} RATED TITLES",
            FontFamily = MonoFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentGoldBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        rightSummary.Children.Add(new TextBlock
        {
            Text = $"{totalCount} total in view • 0.5–10 scale",
            FontFamily = MonoFont,
            FontSize = 10.5,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, 0, 0)
        });
        DockPanel.SetDock(rightSummary, Dock.Right);
        topDock.Children.Add(rightSummary);

        var leftRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (appEmblem is not null)
        {
            var emblemBorder = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(7),
                Background = BgShelfBrush,
                BorderBrush = BorderShelfBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 13, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Image
                {
                    Source = appEmblem,
                    Width = 22,
                    Height = 22,
                    Stretch = Stretch.Uniform
                }
            };
            RenderOptions.SetBitmapScalingMode(emblemBorder.Child, BitmapScalingMode.HighQuality);
            leftRow.Children.Add(emblemBorder);
        }

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "TACTUS  •  HALL OF FAME",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Rating Tiers",
            FontFamily = UiFont,
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 2, 0, 0)
        });
        leftRow.Children.Add(titleStack);
        topDock.Children.Add(leftRow);

        headerStack.Children.Add(topDock);
        headerStack.Children.Add(new Border
        {
            Height = 1,
            Background = BorderDividerBrush,
            Margin = new Thickness(0, 14, 0, 0)
        });

        return headerStack;
    }

    private static FrameworkElement BuildShelfCard(RatingTiersCardShelf shelf)
    {
        var accentColor = ParseColor(shelf.AccentHex, Color.FromRgb(0xF5, 0xC4, 0x51));
        var accentBrush = FreezeBrush(accentColor);
        Brush badgeBgBrush;
        if (shelf.IsPinnacleTier)
        {
            var grad = new LinearGradientBrush(
                Color.FromArgb(0x32, accentColor.R, accentColor.G, accentColor.B),
                Color.FromArgb(0x0E, accentColor.R, accentColor.G, accentColor.B),
                new Point(0.5, 0.0),
                new Point(0.5, 1.0));
            grad.Freeze();
            badgeBgBrush = grad;
        }
        else
        {
            badgeBgBrush = FreezeBrush(Color.FromArgb(shelf.IsUnrated ? (byte)0x14 : (byte)0x1E, accentColor.R, accentColor.G, accentColor.B));
        }

        var showTelemetry = !shelf.IsUnrated && !string.IsNullOrWhiteSpace(shelf.TelemetryText);

        var card = new Border
        {
            Background = shelf.IsPinnacleTier
                ? BgPinnacleShelfBrush
                : shelf.IsUnrated ? BgUnratedShelfBrush : BgShelfBrush,
            BorderBrush = shelf.IsPinnacleTier ? BorderPinnacleShelfBrush : BorderShelfBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 10),
            ClipToBounds = true
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ScoreBadgeWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (showTelemetry)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TelemetryColumnWidth) });

        var stripe = new Border { Background = accentBrush };
        Grid.SetColumn(stripe, 0);
        grid.Children.Add(stripe);

        var badgeWell = new Border
        {
            Background = badgeBgBrush,
            Padding = new Thickness(8, 12, 8, 12)
        };
        var badgeStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        if (shelf.IsPinnacleTier)
        {
            badgeStack.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 5.5,0.5 L 6.9,4.1 L 10.5,5.5 L 6.9,6.9 L 5.5,10.5 L 4.1,6.9 L 0.5,5.5 L 4.1,4.1 Z"),
                Fill = accentBrush,
                Width = 10,
                Height = 10,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 3)
            });
        }

        badgeStack.Children.Add(new TextBlock
        {
            Text = shelf.BadgeLabel,
            FontFamily = MonoFont,
            FontSize = shelf.IsUnrated ? 12.5 : 21,
            FontWeight = FontWeights.Bold,
            Foreground = accentBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        if (!shelf.IsUnrated)
        {
            badgeStack.Children.Add(new TextBlock
            {
                Text = "/ 10",
                FontFamily = MonoFont,
                FontSize = 9.5,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }

        badgeWell.Child = badgeStack;
        Grid.SetColumn(badgeWell, 1);
        grid.Children.Add(badgeWell);

        var divider = new Border { Background = BorderDividerBrush };
        Grid.SetColumn(divider, 2);
        grid.Children.Add(divider);

        var wrapBudget = InnerWidth - 3 - ScoreBadgeWidth - 1 - (showTelemetry ? TelemetryColumnWidth : 0) - 24;
        var tilesWrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Width = Math.Max(260, wrapBudget),
            Margin = new Thickness(12, 10, 12, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var game in shelf.Games)
        {
            tilesWrap.Children.Add(shelf.IsPinnacleTier
                ? BuildPinnacleHeadlinerTile(game)
                : BuildStandardGameTile(game));
        }

        Grid.SetColumn(tilesWrap, 3);
        grid.Children.Add(tilesWrap);

        if (showTelemetry)
        {
            var telemetryText = new TextBlock
            {
                Text = shelf.TelemetryText,
                FontFamily = MonoFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = shelf.IsPinnacleTier ? PinnacleTelemetryBrush : TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 16, 0)
            };
            Grid.SetColumn(telemetryText, 4);
            grid.Children.Add(telemetryText);
        }

        card.Child = grid;
        return card;
    }

    private static FrameworkElement BuildPinnacleHeadlinerTile(RatingTiersCardTile game)
    {
        var tile = new Border
        {
            Width = PinnacleTileWidth,
            Background = BgPinnacleTileBrush,
            BorderBrush = BorderPinnacleTileBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 9, 10, 9),
            Margin = new Thickness(0, 0, 10, TileMargin)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconWell = BuildIconWell(game, 44, 38, BorderPinnacleIconWellBrush);
        iconWell.Margin = new Thickness(0, 0, 11, 0);
        iconWell.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(iconWell, 0);
        grid.Children.Add(iconWell);

        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rightStack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 15,
            MaxHeight = 30
        });

        var metaRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        if (!string.IsNullOrWhiteSpace(game.PlaytimeText))
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = game.PlaytimeText,
                FontFamily = MonoFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = PinnaclePlaytimeBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var statusGlyph = BuildPrestigeGlyph(game.PrestigeStatusIcon);
        if (statusGlyph is not null)
        {
            statusGlyph.Margin = new Thickness(6, 0, 0, 0);
            metaRow.Children.Add(statusGlyph);
        }

        rightStack.Children.Add(metaRow);
        Grid.SetColumn(rightStack, 1);
        grid.Children.Add(rightStack);

        tile.Child = grid;
        return tile;
    }

    private static FrameworkElement BuildStandardGameTile(RatingTiersCardTile game)
    {
        var tile = new Border
        {
            Width = StandardTileWidth,
            Background = BgTileBrush,
            BorderBrush = BorderTileBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 9, 8, 8),
            Margin = new Thickness(0, 0, TileMargin, TileMargin)
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

        var iconWell = BuildIconWell(game, 42, 36, BorderIconWellBrush);
        iconWell.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(iconWell);

        stack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Medium,
            Foreground = TextTileBrush,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            LineHeight = 14,
            MaxHeight = 28,
            Width = StandardTileWidth - 18,
            Margin = new Thickness(0, 6, 0, 0)
        });
        if (!string.IsNullOrWhiteSpace(game.PlaytimeText))
        {
            stack.Children.Add(new TextBlock
            {
                Text = game.PlaytimeText,
                FontFamily = MonoFont,
                FontSize = 9,
                Foreground = TextMutedBrush,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        tile.Child = stack;
        return tile;
    }

    private static Border BuildIconWell(RatingTiersCardTile game, double wellSize, double imageSize, Brush borderBrush)
    {
        var iconWell = new Border
        {
            Width = wellSize,
            Height = wellSize,
            CornerRadius = new CornerRadius(6),
            Background = BgIconWellBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true
        };

        if (game.Icon is not null)
        {
            var img = new Image
            {
                Source = game.Icon,
                Width = imageSize,
                Height = imageSize,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            iconWell.Child = img;
        }
        else
        {
            var initial = string.IsNullOrWhiteSpace(game.DisplayName)
                ? "?"
                : char.ToUpperInvariant(game.DisplayName.Trim()[0]).ToString();
            iconWell.Child = new TextBlock
            {
                Text = initial,
                FontFamily = MonoFont,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return iconWell;
    }

    private static FrameworkElement? BuildPrestigeGlyph(PrestigeStatusIconKind kind) => kind switch
    {
        PrestigeStatusIconKind.CompletedStar => new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 5.5,0.5 L 6.9,4.1 L 10.5,5.5 L 6.9,6.9 L 5.5,10.5 L 4.1,6.9 L 0.5,5.5 L 4.1,4.1 Z"),
            Fill = AccentGoldBrush,
            Width = 9,
            Height = 9,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        },
        PrestigeStatusIconKind.EndlessInfinity => new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 3.2,5.5 C 1.8,5.5 0.8,4.5 0.8,3.2 C 0.8,1.9 1.8,0.9 3.2,0.9 C 4.8,0.9 6.0,5.5 7.6,5.5 C 9.0,5.5 10.0,4.5 10.0,3.2 C 10.0,1.9 9.0,0.9 7.6,0.9 C 6.0,0.9 4.8,5.5 3.2,5.5 Z"),
            Stroke = FreezeBrush(0x5F, 0xA6, 0x96),
            StrokeThickness = 1.25,
            Width = 10,
            Height = 6.5,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        },
        PrestigeStatusIconKind.PlayingTriangle => new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 2.5,1.8 L 9.5,6.0 L 2.5,10.2 Z"),
            Fill = FreezeBrush(0x4A, 0xDE, 0x80),
            Width = 7.5,
            Height = 8.5,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        },
        PrestigeStatusIconKind.OnHoldPause => new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 3.2,1.5 L 3.2,9.5 M 7.8,1.5 L 7.8,9.5"),
            Stroke = FreezeBrush(0x8A, 0x8A, 0x94),
            StrokeThickness = 1.65,
            Width = 8.5,
            Height = 8.5,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center
        },
        _ => null
    };

    private static FrameworkElement BuildFooter(DateOnly generatedDate)
    {
        var stack = new StackPanel();
        stack.Children.Add(new Border
        {
            Height = 1,
            Background = BorderDividerBrush,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var dock = new DockPanel();
        var right = new TextBlock
        {
            Text = generatedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);

        dock.Children.Add(new TextBlock
        {
            Text = "TACTUS  •  100% OFFLINE PLAYTIME CHRONOGRAPH",
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(dock);
        return stack;
    }

    private static Color ParseColor(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && ColorConverter.ConvertFromString(hex) is Color parsed)
                return parsed;
        }
        catch
        {
        }

        return fallback;
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b) =>
        FreezeBrush(Color.FromRgb(r, g, b));

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static void WriteBytesAtomically(byte[] bytes, string targetPath)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        var dir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{fullTarget}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullTarget, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}

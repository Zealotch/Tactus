using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.IO.Path;

namespace Tactus.UI.Services;

public sealed record TierCardGameEntry(
    long GameId,
    string DisplayName,
    BitmapSource? Icon);

public sealed record TierCardRowEntry(
    string Key,
    string Label,
    string ColorHex,
    IReadOnlyList<TierCardGameEntry> Games);

public sealed class TierListCardExporter
{
    public const int LogicalWidth = 1180;
    public const double RenderDpi = 192.0; // 2x crisp DPI

    private const int OuterPadX = 36;
    private const int OuterPadY = 30;
    private const int InnerWidth = LogicalWidth - (OuterPadX * 2);
    private const int TierBadgeWidth = 66;
    private const int TileWidth = 82;
    private const int TileMargin = 8;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0E, 0x0E, 0x10);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x13, 0x13, 0x15);
    private static readonly SolidColorBrush BgTileBrush = FreezeBrush(0x1A, 0x1A, 0x1E);
    private static readonly SolidColorBrush BgIconWellBrush = FreezeBrush(0x11, 0x11, 0x13);
    private static readonly SolidColorBrush BorderCardBrush = FreezeBrush(0x24, 0x24, 0x28);
    private static readonly SolidColorBrush BorderDividerBrush = FreezeBrush(0x23, 0x23, 0x27);
    private static readonly SolidColorBrush BorderTileBrush = FreezeBrush(0x2A, 0x2A, 0x30);
    private static readonly SolidColorBrush BorderIconWellBrush = FreezeBrush(0x26, 0x26, 0x2B);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0xA8, 0x4B);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF2, 0xF2, 0xF5);
    private static readonly SolidColorBrush TextTileBrush = FreezeBrush(0xD6, 0xD6, 0xDA);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0x9A, 0x9A, 0xA2);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x6E, 0x6E, 0x74);
    private static readonly SolidColorBrush TextEmptyDashBrush = FreezeBrush(0x46, 0x46, 0x4C);

    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public void ExportPng(
        string listName,
        IReadOnlyList<TierCardRowEntry> rows,
        BitmapSource? appEmblem,
        string targetPath,
        DateOnly? generatedDate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(listName);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var bytes = RenderTierListPngBytes(listName, rows, appEmblem, generatedDate);
        WriteBytesAtomically(bytes, targetPath);
    }

    public BitmapSource RenderTierListBitmap(
        string listName,
        IReadOnlyList<TierCardRowEntry> rows,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(listName);
        ArgumentNullException.ThrowIfNull(rows);

        var visual = BuildVisual(
            listName.Trim(),
            rows,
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

    public byte[] RenderTierListPngBytes(
        string listName,
        IReadOnlyList<TierCardRowEntry> rows,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        var rtb = RenderTierListBitmap(listName, rows, appEmblem, generatedDate);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static FrameworkElement BuildVisual(
        string listName,
        IReadOnlyList<TierCardRowEntry> rows,
        BitmapSource? appEmblem,
        DateOnly generatedDate)
    {
        var totalRanked = rows.Sum(static r => r.Games.Count);

        var outerCanvas = new Border
        {
            Width = LogicalWidth,
            Background = BgCanvasBrush,
            Padding = new Thickness(OuterPadX, OuterPadY, OuterPadX, OuterPadY - 2),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(outerCanvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(outerCanvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(outerCanvas, BitmapScalingMode.HighQuality);

        var rootStack = new StackPanel();

        // Refined Matte Chronograph Header
        var headerWrap = new Border
        {
            BorderBrush = BorderDividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 16),
            Margin = new Thickness(0, 0, 0, 18)
        };

        var header = new DockPanel();

        var rightMeta = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        DockPanel.SetDock(rightMeta, Dock.Right);

        rightMeta.Children.Add(new TextBlock
        {
            Text = totalRanked == 1 ? "1 RANKED GAME" : $"{totalRanked} RANKED GAMES",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentAmberBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });

        rightMeta.Children.Add(new TextBlock
        {
            Text = generatedDate.ToString("MMM d, yyyy", CultureInfo.InvariantCulture).ToUpperInvariant(),
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        header.Children.Add(rightMeta);

        var leftTitle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftTitle.Children.Add(new TextBlock
        {
            Text = "TIER LIST",
            FontFamily = MonoFont,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush
        });
        leftTitle.Children.Add(new TextBlock
        {
            Text = listName,
            FontFamily = UiFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 820,
            Margin = new Thickness(0, 2, 0, 0)
        });
        header.Children.Add(leftTitle);

        headerWrap.Child = header;
        rootStack.Children.Add(headerWrap);

        // Separate rounded obsidian tier cards with 8px gap
        var rowsStack = new StackPanel();
        for (int i = 0; i < rows.Count; i++)
        {
            rowsStack.Children.Add(BuildTierCard(rows[i], isLast: i == rows.Count - 1));
        }

        rootStack.Children.Add(rowsStack);

        // Understated TACTUS footer watermark
        var footer = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };

        var rightTag = new TextBlock
        {
            Text = "OFFLINE PLAYTIME CHRONOGRAPH",
            FontFamily = MonoFont,
            FontSize = 9.5,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightTag, Dock.Right);
        footer.Children.Add(rightTag);

        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (appEmblem is not null)
        {
            brand.Children.Add(new Image
            {
                Source = appEmblem,
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        brand.Children.Add(new TextBlock
        {
            Text = "TACTUS",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        footer.Children.Add(brand);

        rootStack.Children.Add(footer);
        outerCanvas.Child = rootStack;
        return outerCanvas;
    }

    private static FrameworkElement BuildTierCard(TierCardRowEntry row, bool isLast)
    {
        var accentColor = ParseColor(row.ColorHex);
        var accentBrush = FreezeBrush(accentColor);
        var badgeTintBrush = BuildTintedBadgeBrush(accentColor);

        var cardBorder = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderCardBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 8),
            MinHeight = row.Games.Count == 0 ? 58 : 96,
            ClipToBounds = true
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TierBadgeWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left Tier Badge: 3px accent stripe + tinted obsidian surface + colored tier label
        var badge = new Border
        {
            Background = badgeTintBrush,
            BorderBrush = BorderDividerBrush,
            BorderThickness = new Thickness(0, 0, 1, 0)
        };

        var badgeGrid = new Grid();
        badgeGrid.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 3,
            Background = accentBrush
        });

        var labelStack = new StackPanel
        {
            Margin = new Thickness(7, 8, 5, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        labelStack.Children.Add(new TextBlock
        {
            Text = row.Label,
            FontFamily = MonoFont,
            FontSize = row.Label.Length <= 2 ? 20 : (row.Label.Length <= 6 ? 13 : 10.5),
            FontWeight = FontWeights.Bold,
            Foreground = accentBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center
        });

        if (row.Games.Count > 0)
        {
            labelStack.Children.Add(new TextBlock
            {
                Text = row.Games.Count.ToString(CultureInfo.InvariantCulture),
                FontFamily = MonoFont,
                FontSize = 9.5,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        badgeGrid.Children.Add(labelStack);
        badge.Child = badgeGrid;
        Grid.SetColumn(badge, 0);
        grid.Children.Add(badge);

        // Right Stage
        var contentCell = new Border
        {
            Padding = new Thickness(14, 10, 10, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(contentCell, 1);

        if (row.Games.Count == 0)
        {
            contentCell.Child = new TextBlock
            {
                Text = "—",
                FontFamily = MonoFont,
                FontSize = 13,
                Foreground = TextEmptyDashBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 8)
            };
        }
        else
        {
            var wrap = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                MaxWidth = InnerWidth - TierBadgeWidth - 28
            };

            foreach (var game in row.Games)
                wrap.Children.Add(BuildGameTile(game));

            contentCell.Child = wrap;
        }

        grid.Children.Add(contentCell);
        cardBorder.Child = grid;
        return cardBorder;
    }

    private static FrameworkElement BuildGameTile(TierCardGameEntry game)
    {
        var tile = new Border
        {
            Width = TileWidth,
            Margin = new Thickness(0, 0, TileMargin, TileMargin),
            Background = BgTileBrush,
            BorderBrush = BorderTileBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 7, 6, 6)
        };

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var iconFrame = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(6),
            Background = BgIconWellBrush,
            BorderBrush = BorderIconWellBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        if (game.Icon is not null)
        {
            iconFrame.Child = new Image
            {
                Source = game.Icon,
                Width = 42,
                Height = 42,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            var initial = string.IsNullOrWhiteSpace(game.DisplayName)
                ? "?"
                : game.DisplayName.Trim()[0].ToString().ToUpperInvariant();
            iconFrame.Child = new TextBlock
            {
                Text = initial,
                FontFamily = MonoFont,
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        stack.Children.Add(iconFrame);

        stack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = 10,
            FontWeight = FontWeights.Normal,
            Foreground = TextTileBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            Width = TileWidth - 14,
            Margin = new Thickness(0, 5, 0, 0)
        });

        tile.Child = stack;
        return tile;
    }

    private static Color ParseColor(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) &&
                ColorConverter.ConvertFromString(hex.Trim()) is Color color)
            {
                return color;
            }
        }
        catch
        {
        }

        return Color.FromRgb(0xE0, 0xA8, 0x4B);
    }

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b) =>
        FreezeBrush(Color.FromRgb(r, g, b));

    private static SolidColorBrush BuildTintedBadgeBrush(Color accent)
    {
        const double alpha = 0.11;
        byte r = (byte)Math.Clamp(Math.Round((0x16 * (1.0 - alpha)) + (accent.R * alpha)), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round((0x16 * (1.0 - alpha)) + (accent.G * alpha)), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round((0x18 * (1.0 - alpha)) + (accent.B * alpha)), 0, 255);
        return FreezeBrush(r, g, b);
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

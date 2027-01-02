using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Tactus.Core;
using Path = System.IO.Path;

namespace Tactus.UI.Services;

public sealed class VsCardExporter
{
    public const int CardWidth = 960;
    public const int CardHeight = 616;
    public const double RenderDpi = 192.0;
    public const int PixelWidth = CardWidth * 2;
    public const int PixelHeight = CardHeight * 2;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0E, 0x0E, 0x10);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x14, 0x14, 0x17);
    private static readonly SolidColorBrush BgRowLedgerBrush = FreezeBrush(0x11, 0x11, 0x14);
    private static readonly SolidColorBrush BgIconFrameBrush = FreezeBrush(0x19, 0x19, 0x1D);
    private static readonly SolidColorBrush BgVsBadgeBrush = FreezeBrush(0x1A, 0x1A, 0x1F);
    private static readonly SolidColorBrush BorderOuterBrush = FreezeBrush(0x25, 0x25, 0x2B);
    private static readonly SolidColorBrush BorderSubtleBrush = FreezeBrush(0x22, 0x22, 0x27);
    private static readonly SolidColorBrush BorderRowDividerBrush = FreezeBrush(0x1C, 0x1C, 0x21);
    private static readonly SolidColorBrush BorderIconBrush = FreezeBrush(0x2E, 0x2E, 0x35);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0xA8, 0x4B);
    private static readonly SolidColorBrush SlateTealBrush = FreezeBrush(0x5D, 0x7A, 0x8E);
    private static readonly SolidColorBrush TextHeroBrush = FreezeBrush(0xF5, 0xF5, 0xF2);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xEC, 0xEC, 0xE8);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0x98, 0x97, 0x92);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x72, 0x72, 0x6C);

    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public void ExportPng(
        VsComparisonSummary summary,
        BitmapSource? iconA,
        BitmapSource? iconB,
        BitmapSource? appEmblem,
        string targetPath,
        DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var bytes = RenderCardPngBytes(summary, iconA, iconB, appEmblem, generatedDate);
        WriteBytesAtomically(bytes, targetPath);
    }

    public BitmapSource RenderCardBitmap(
        VsComparisonSummary summary,
        BitmapSource? iconA,
        BitmapSource? iconB,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var visual = BuildCardVisual(
            summary,
            iconA,
            iconB,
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
        VsComparisonSummary summary,
        BitmapSource? iconA,
        BitmapSource? iconB,
        BitmapSource? appEmblem = null,
        DateOnly? generatedDate = null)
    {
        var rtb = RenderCardBitmap(summary, iconA, iconB, appEmblem, generatedDate);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static string BuildDefaultFileName(string gameAName, string gameBName)
    {
        var slugA = ToSlug(gameAName);
        var slugB = ToSlug(gameBName);
        return $"tactus-vs-{slugA}-vs-{slugB}.png";
    }

    private static string ToSlug(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "game";

        var chars = new List<char>(raw.Length);
        bool lastDash = false;
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                chars.Add(ch);
                lastDash = false;
            }
            else if (!lastDash && chars.Count > 0)
            {
                chars.Add('-');
                lastDash = true;
            }
        }

        var result = new string(chars.ToArray()).Trim('-');
        if (result.Length > 32)
            result = result[..32].TrimEnd('-');

        return string.IsNullOrWhiteSpace(result) ? "game" : result;
    }

    private static FrameworkElement BuildCardVisual(
        VsComparisonSummary summary,
        BitmapSource? iconA,
        BitmapSource? iconB,
        BitmapSource? appEmblem,
        DateOnly generatedDate)
    {
        var outerCanvas = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            Background = BgCanvasBrush,
            BorderBrush = BorderOuterBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(32),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(outerCanvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(outerCanvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(outerCanvas, BitmapScalingMode.HighQuality);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header + Matchup
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Hero Playtime Bar
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 6 Stat Rows
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Footer

        var header = BuildHeaderSection(summary, iconA, iconB);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var heroBar = BuildHeroPlaytimeSection(summary);
        heroBar.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(heroBar, 1);
        layout.Children.Add(heroBar);

        var ledger = BuildStatRowsSection(summary.Rows);
        ledger.Margin = new Thickness(0, 16, 0, 0);
        Grid.SetRow(ledger, 2);
        layout.Children.Add(ledger);

        var footer = BuildFooter(appEmblem, generatedDate);
        footer.Margin = new Thickness(0, 18, 0, 0);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);

        outerCanvas.Child = layout;
        return outerCanvas;
    }

    private static FrameworkElement BuildHeaderSection(
        VsComparisonSummary summary,
        BitmapSource? iconA,
        BitmapSource? iconB)
    {
        var stack = new StackPanel();

        // Top eyebrow row with 3px amber tick
        var eyebrow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16)
        };
        eyebrow.Children.Add(new Border
        {
            Width = 3,
            Height = 12,
            CornerRadius = new CornerRadius(1.5),
            Background = AccentAmberBrush,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = "HEAD-TO-HEAD COMPARISON",
            FontFamily = MonoFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(eyebrow);

        // Matchup row: Game A | VS | Game B
        var matchupGrid = new Grid();
        matchupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        matchupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        matchupGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftSide = BuildGameHeaderSide(summary.GameA, iconA, alignRight: false);
        Grid.SetColumn(leftSide, 0);
        matchupGrid.Children.Add(leftSide);

        var vsBadge = new Border
        {
            Width = 44,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Background = BgVsBadgeBrush,
            BorderBrush = BorderIconBrush,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "VS",
                FontFamily = MonoFont,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(vsBadge, 1);
        matchupGrid.Children.Add(vsBadge);

        var rightSide = BuildGameHeaderSide(summary.GameB, iconB, alignRight: true);
        Grid.SetColumn(rightSide, 2);
        matchupGrid.Children.Add(rightSide);

        stack.Children.Add(matchupGrid);
        return stack;
    }

    private static FrameworkElement BuildGameHeaderSide(Game game, BitmapSource? icon, bool alignRight)
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        if (alignRight)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        else
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var iconFrame = BuildIconFrame(icon, game.DisplayName);
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = alignRight ? new Thickness(0, 0, 14, 0) : new Thickness(14, 0, 0, 0)
        };

        textStack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextHeroBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = alignRight ? TextAlignment.Right : TextAlignment.Left
        });

        var subLabel = string.IsNullOrWhiteSpace(game.Developer) ? game.ExeName : game.Developer;
        textStack.Children.Add(new TextBlock
        {
            Text = subLabel,
            FontFamily = UiFont,
            FontSize = 12,
            Foreground = TextMutedBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = alignRight ? TextAlignment.Right : TextAlignment.Left,
            Margin = new Thickness(0, 3, 0, 0)
        });

        if (alignRight)
        {
            Grid.SetColumn(textStack, 0);
            Grid.SetColumn(iconFrame, 1);
        }
        else
        {
            Grid.SetColumn(iconFrame, 0);
            Grid.SetColumn(textStack, 1);
        }

        grid.Children.Add(iconFrame);
        grid.Children.Add(textStack);
        return grid;
    }

    private static Border BuildIconFrame(BitmapSource? icon, string displayName)
    {
        var frame = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(10),
            Background = BgIconFrameBrush,
            BorderBrush = BorderIconBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (icon is not null)
        {
            frame.Child = new Image
            {
                Source = icon,
                Width = 54,
                Height = 54,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            var initial = string.IsNullOrWhiteSpace(displayName)
                ? "?"
                : displayName.Trim()[0].ToString().ToUpperInvariant();
            frame.Child = new TextBlock
            {
                Text = initial,
                FontFamily = MonoFont,
                FontSize = 22,
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return frame;
    }

    private static FrameworkElement BuildHeroPlaytimeSection(VsComparisonSummary summary)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 16, 20, 16)
        };

        var stack = new StackPanel();

        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        leftCol.Children.Add(new TextBlock
        {
            Text = summary.TotalPlaytimeTextA,
            FontFamily = MonoFont,
            FontSize = 30,
            FontWeight = FontWeights.Bold,
            Foreground = summary.TotalWinner == VsMetricWinner.GameA ? AccentAmberBrush : TextHeroBrush
        });
        leftCol.Children.Add(new TextBlock
        {
            Text = summary.SubPlaytimeTextA,
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetColumn(leftCol, 0);
        headerGrid.Children.Add(leftCol);

        var centerLabel = new TextBlock
        {
            Text = "TOTAL PLAYTIME",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 16, 0)
        };
        Grid.SetColumn(centerLabel, 1);
        headerGrid.Children.Add(centerLabel);

        var rightCol = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        rightCol.Children.Add(new TextBlock
        {
            Text = summary.TotalPlaytimeTextB,
            FontFamily = MonoFont,
            FontSize = 30,
            FontWeight = FontWeights.Bold,
            Foreground = summary.TotalWinner == VsMetricWinner.GameB ? AccentAmberBrush : TextHeroBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        rightCol.Children.Add(new TextBlock
        {
            Text = summary.SubPlaytimeTextB,
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetColumn(rightCol, 2);
        headerGrid.Children.Add(rightCol);

        stack.Children.Add(headerGrid);

        // Full-width proportional dual-segment bar (#E0A84B amber vs #5D7A8E muted slate-teal)
        var barGrid = new Grid { Height = 9, ClipToBounds = true };
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(summary.BarRatioA, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(summary.BarRatioB, GridUnitType.Star) });

        var brushA = summary.TotalWinner == VsMetricWinner.GameB ? SlateTealBrush : AccentAmberBrush;
        var brushB = summary.TotalWinner == VsMetricWinner.GameB ? AccentAmberBrush : SlateTealBrush;

        var segA = new Border
        {
            CornerRadius = new CornerRadius(4, 0, 0, 4),
            Background = brushA
        };
        Grid.SetColumn(segA, 0);
        barGrid.Children.Add(segA);

        var segB = new Border
        {
            CornerRadius = new CornerRadius(0, 4, 4, 0),
            Background = brushB
        };
        Grid.SetColumn(segB, 2);
        barGrid.Children.Add(segB);

        stack.Children.Add(barGrid);
        card.Child = stack;
        return card;
    }

    private static FrameworkElement BuildStatRowsSection(IReadOnlyList<VsComparisonRow> rows)
    {
        var container = new Border
        {
            Background = BgRowLedgerBrush,
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 4, 20, 4)
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var rowBorder = new Border
            {
                BorderBrush = BorderRowDividerBrush,
                BorderThickness = i < rows.Count - 1 ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                Padding = new Thickness(0, 10, 0, 10)
            };

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var valA = new TextBlock
            {
                Text = row.ValueA,
                FontFamily = MonoFont,
                FontSize = 13.5,
                FontWeight = row.Winner == VsMetricWinner.GameA ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = ResolveRowValueBrush(row.ValueA, row.Winner == VsMetricWinner.GameA),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(valA, 0);
            rowGrid.Children.Add(valA);

            var label = new TextBlock
            {
                Text = row.Label,
                FontFamily = MonoFont,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            rowGrid.Children.Add(label);

            var valB = new TextBlock
            {
                Text = row.ValueB,
                FontFamily = MonoFont,
                FontSize = 13.5,
                FontWeight = row.Winner == VsMetricWinner.GameB ? FontWeights.Bold : FontWeights.SemiBold,
                Foreground = ResolveRowValueBrush(row.ValueB, row.Winner == VsMetricWinner.GameB),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(valB, 2);
            rowGrid.Children.Add(valB);

            rowBorder.Child = rowGrid;
            stack.Children.Add(rowBorder);
        }

        container.Child = stack;
        return container;
    }

    private static SolidColorBrush ResolveRowValueBrush(string valueText, bool isWinner)
    {
        if (isWinner)
            return AccentAmberBrush;

        if (valueText is "—" or "Never" or "")
            return TextMutedBrush;

        return TextPrimaryBrush;
    }

    private static FrameworkElement BuildFooter(BitmapSource? appEmblem, DateOnly generatedDate)
    {
        var border = new Border
        {
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 12, 0, 0)
        };

        var dock = new DockPanel();

        var rightText = new TextBlock
        {
            Text = $"OFFLINE PLAYTIME CHRONOGRAPH  •  {generatedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightText, Dock.Right);
        dock.Children.Add(rightText);

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (appEmblem is not null)
        {
            leftStack.Children.Add(new Image
            {
                Source = appEmblem,
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        else
        {
            var emblemCanvas = new Canvas
            {
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var circle = new Ellipse
            {
                Width = 12,
                Height = 12,
                Stroke = AccentAmberBrush,
                StrokeThickness = 1.4
            };
            Canvas.SetLeft(circle, 1);
            Canvas.SetTop(circle, 1);
            emblemCanvas.Children.Add(circle);
            emblemCanvas.Children.Add(new Line
            {
                X1 = 7,
                Y1 = 7,
                X2 = 10.2,
                Y2 = 3.8,
                Stroke = AccentAmberBrush,
                StrokeThickness = 1.4
            });
            leftStack.Children.Add(emblemCanvas);
        }

        leftStack.Children.Add(new TextBlock
        {
            Text = "TACTUS",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        dock.Children.Add(leftStack);
        border.Child = dock;
        return border;
    }

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static void WriteBytesAtomically(byte[] data, string targetPath)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, data);
            File.Move(tempPath, targetPath, overwrite: true);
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

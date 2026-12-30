using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tactus.Core;

namespace Tactus.UI.Services;

public sealed class AnnualRecapPosterExporter
{
    public const int PosterWidth = 1080;
    public const int PosterHeight = 1350;

    private static readonly SolidColorBrush BgCanvasBrush = FreezeBrush(0x0D, 0x0D, 0x0C);
    private static readonly SolidColorBrush BgCardBrush = FreezeBrush(0x15, 0x15, 0x14);
    private static readonly SolidColorBrush TrackBgBrush = FreezeBrush(0x23, 0x23, 0x20);
    private static readonly SolidColorBrush BorderHairlineBrush = FreezeBrush(0x2A, 0x2A, 0x28);
    private static readonly SolidColorBrush BorderSubtleBrush = FreezeBrush(0x22, 0x22, 0x20);
    private static readonly SolidColorBrush AccentAmberBrush = FreezeBrush(0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentAmberMutedBrush = FreezeBrush(0x9A, 0x6B, 0x28);
    private static readonly SolidColorBrush AccentSoftBgBrush = FreezeBrush(0x24, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush AccentSoftBorderBrush = FreezeBrush(0x66, 0xE0, 0x9F, 0x3E);
    private static readonly SolidColorBrush TextPrimaryBrush = FreezeBrush(0xF2, 0xF2, 0xEE);
    private static readonly SolidColorBrush TextSecondaryBrush = FreezeBrush(0xA6, 0xA6, 0x9E);
    private static readonly SolidColorBrush TextMutedBrush = FreezeBrush(0x78, 0x78, 0x71);

    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public void ExportPng(AnnualRecapReport report, string iconsDirectory, string targetPath, DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var pngBytes = RenderPosterPngBytes(report, iconsDirectory, generatedDate);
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

    public byte[] RenderPosterPngBytes(AnnualRecapReport report, string iconsDirectory, DateOnly? generatedDate = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var root = BuildPosterVisual(report, iconsDirectory, generatedDate ?? DateOnly.FromDateTime(DateTime.Now));
        root.Measure(new Size(PosterWidth, PosterHeight));
        root.Arrange(new Rect(0, 0, PosterWidth, PosterHeight));
        root.UpdateLayout();

        var rtb = new RenderTargetBitmap(PosterWidth, PosterHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static FrameworkElement BuildPosterVisual(AnnualRecapReport report, string iconsDirectory, DateOnly generatedDate)
    {
        var canvas = new Border
        {
            Width = PosterWidth,
            Height = PosterHeight,
            Background = BgCanvasBrush,
            Padding = new Thickness(54, 48, 54, 40),
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(canvas, TextRenderingMode.ClearType);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(report);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var heroCard = BuildHeroCard(report);
        heroCard.Margin = new Thickness(0, 24, 0, 0);
        Grid.SetRow(heroCard, 1);
        layout.Children.Add(heroCard);

        var monthlySection = BuildMonthlyCadenceSection(report);
        monthlySection.Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(monthlySection, 2);
        layout.Children.Add(monthlySection);

        var topGamesSection = BuildTopGamesSection(report, iconsDirectory);
        topGamesSection.Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(topGamesSection, 3);
        layout.Children.Add(topGamesSection);

        var highlightsRow = BuildHighlightsRow(report);
        highlightsRow.Margin = new Thickness(0, 22, 0, 0);
        Grid.SetRow(highlightsRow, 4);
        layout.Children.Add(highlightsRow);

        var footer = BuildFooter(generatedDate);
        footer.Margin = new Thickness(0, 20, 0, 0);
        Grid.SetRow(footer, 5);
        layout.Children.Add(footer);

        canvas.Child = layout;
        return canvas;
    }

    private static FrameworkElement BuildHeader(AnnualRecapReport report)
    {
        var dock = new DockPanel { LastChildFill = true };

        var rightStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightStack.Children.Add(new TextBlock
        {
            Text = "OFFLINE PLAYTIME ARCHIVE",
            FontFamily = MonoFont,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        rightStack.Children.Add(new TextBlock
        {
            Text = "DATED RECORDED SESSIONS",
            FontFamily = MonoFont,
            FontSize = 10.5,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
            Opacity = 0.8
        });
        DockPanel.SetDock(rightStack, Dock.Right);
        dock.Children.Add(rightStack);

        var leftStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(new Border
        {
            Width = 4,
            Height = 52,
            CornerRadius = new CornerRadius(2),
            Background = AccentAmberBrush,
            Margin = new Thickness(0, 0, 16, 0)
        });

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "TACTUS",
            FontFamily = MonoFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = AccentAmberBrush
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"{report.Year} ANNUAL RECAP",
            FontFamily = UiFont,
            FontSize = 31,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 1, 0, 0)
        });

        leftStack.Children.Add(titleStack);
        dock.Children.Add(leftStack);

        return dock;
    }

    private static FrameworkElement BuildHeroCard(AnnualRecapReport report)
    {
        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(30, 24, 30, 22)
        };

        var stack = new StackPanel();

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHero = new StackPanel();
        leftHero.Children.Add(MakeMicroLabel("TOTAL PLAYTIME"));
        leftHero.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(report.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 60,
            FontWeight = FontWeights.Bold,
            Foreground = report.TotalSeconds > 0 ? AccentAmberBrush : TextPrimaryBrush,
            Margin = new Thickness(0, 2, 0, 0)
        });
        Grid.SetColumn(leftHero, 0);
        topGrid.Children.Add(leftHero);

        var rightMeta = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(20, 0, 0, 6)
        };
        rightMeta.Children.Add(MakeMicroLabel("PEAK MONTH", HorizontalAlignment.Right));
        rightMeta.Children.Add(new TextBlock
        {
            Text = report.PeakMonth is not null
                ? $"{report.PeakMonth.MonthLabel} ({Formatters.FormatDuration(report.PeakMonth.TotalSeconds)})"
                : "—",
            FontFamily = MonoFont,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        rightMeta.Children.Add(new TextBlock
        {
            Text = report.FavoriteDayOfWeek is not null ? $"Favorite day: {report.FavoriteDayOfWeek}" : "Favorite day: —",
            FontFamily = UiFont,
            FontSize = 12.5,
            Foreground = TextSecondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0)
        });
        Grid.SetColumn(rightMeta, 1);
        topGrid.Children.Add(rightMeta);

        stack.Children.Add(topGrid);

        stack.Children.Add(new Border
        {
            Height = 1,
            Background = BorderSubtleBrush,
            Margin = new Thickness(0, 18, 0, 16)
        });

        var kpiGrid = new Grid();
        for (int i = 0; i < 4; i++)
        {
            if (i > 0)
                kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        AddHeroKpi(kpiGrid, 0, "SESSIONS", report.TotalSessions.ToString(CultureInfo.InvariantCulture));
        AddVerticalDivider(kpiGrid, 1);
        AddHeroKpi(kpiGrid, 2, "ACTIVE DAYS", report.ActiveDays.ToString(CultureInfo.InvariantCulture));
        AddVerticalDivider(kpiGrid, 3);
        AddHeroKpi(kpiGrid, 4, "LONGEST STREAK", report.LongestDailyStreakDays > 0 ? $"{report.LongestDailyStreakDays}d" : "—");
        AddVerticalDivider(kpiGrid, 5);
        AddHeroKpi(kpiGrid, 6, "GAMES PLAYED", report.PlayedGamesCount.ToString(CultureInfo.InvariantCulture));

        stack.Children.Add(kpiGrid);
        card.Child = stack;
        return card;
    }

    private static void AddHeroKpi(Grid grid, int col, string label, string value)
    {
        var panel = new StackPanel
        {
            Margin = col == 0 ? new Thickness(0, 0, 16, 0) : new Thickness(20, 0, 16, 0)
        };
        panel.Children.Add(MakeMicroLabel(label));
        panel.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = MonoFont,
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            Margin = new Thickness(0, 4, 0, 0)
        });
        Grid.SetColumn(panel, col);
        grid.Children.Add(panel);
    }

    private static void AddVerticalDivider(Grid grid, int col)
    {
        var divider = new Border
        {
            Background = BorderSubtleBrush,
            Margin = new Thickness(0, 4, 0, 4)
        };
        Grid.SetColumn(divider, col);
        grid.Children.Add(divider);
    }

    private static FrameworkElement BuildMonthlyCadenceSection(AnnualRecapReport report)
    {
        var wrapper = new StackPanel();

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        if (report.PeakMonth is not null)
        {
            var peakLabel = new TextBlock
            {
                Text = $"PEAK • {report.PeakMonth.MonthLabel.ToUpperInvariant()} ({Formatters.FormatDuration(report.PeakMonth.TotalSeconds)})",
                FontFamily = MonoFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = AccentAmberBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(peakLabel, Dock.Right);
            headerDock.Children.Add(peakLabel);
        }

        headerDock.Children.Add(MakeMicroLabel("MONTHLY CADENCE (JAN – DEC)"));
        wrapper.Children.Add(headerDock);

        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20, 18, 20, 14)
        };

        var barsGrid = new UniformGrid { Rows = 1, Columns = 12 };
        foreach (var bucket in report.MonthlyActivity)
        {
            var colStack = new StackPanel { Margin = new Thickness(5, 0, 5, 0) };
            var barHost = new Grid { Height = 96, VerticalAlignment = VerticalAlignment.Bottom };

            barHost.Children.Add(new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(1),
                Background = TrackBgBrush
            });

            if (bucket.TotalSeconds > 0)
            {
                var barHeight = Math.Max(6.0, Math.Round(bucket.RelativeBarRatio * 92.0));
                barHost.Children.Add(new Border
                {
                    Height = barHeight,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(3, 3, 0, 0),
                    Background = bucket.IsPeak ? AccentAmberBrush : AccentAmberMutedBrush
                });
            }

            colStack.Children.Add(barHost);
            colStack.Children.Add(new TextBlock
            {
                Text = bucket.MonthLabel,
                FontFamily = MonoFont,
                FontSize = 11.5,
                FontWeight = bucket.IsPeak ? FontWeights.Bold : FontWeights.Normal,
                Foreground = bucket.IsPeak ? AccentAmberBrush : TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 8, 0, 0)
            });

            barsGrid.Children.Add(colStack);
        }

        card.Child = barsGrid;
        wrapper.Children.Add(card);
        return wrapper;
    }

    private static FrameworkElement BuildTopGamesSection(AnnualRecapReport report, string iconsDirectory)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var countLabel = new TextBlock
        {
            Text = report.TopGames.Count > 0 ? $"TOP {report.TopGames.Count} BY RECORDED TIME" : "NO ACTIVITY",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(countLabel, Dock.Right);
        headerDock.Children.Add(countLabel);
        headerDock.Children.Add(MakeMicroLabel($"TOP GAMES OF {report.Year}"));
        Grid.SetRow(headerDock, 0);
        grid.Children.Add(headerDock);

        var card = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24, 16, 24, 16)
        };

        if (report.TopGames.Count == 0)
        {
            card.Child = new TextBlock
            {
                Text = $"No recorded sessions in {report.Year}.",
                FontFamily = UiFont,
                FontSize = 15,
                Foreground = TextMutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            var rowsStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < report.TopGames.Count; i++)
            {
                var game = report.TopGames[i];
                var row = BuildTopGameRow(i + 1, game, iconsDirectory);
                if (i > 0)
                {
                    rowsStack.Children.Add(new Border
                    {
                        Height = 1,
                        Background = BorderSubtleBrush,
                        Margin = new Thickness(0, 10, 0, 10)
                    });
                }

                rowsStack.Children.Add(row);
            }

            card.Child = rowsStack;
        }

        Grid.SetRow(card, 1);
        grid.Children.Add(card);
        return grid;
    }

    private static FrameworkElement BuildTopGameRow(int rank, AnnualTopGame game, string iconsDirectory)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });

        var rankText = new TextBlock
        {
            Text = $"#{rank}",
            FontFamily = MonoFont,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = rank == 1 ? AccentAmberBrush : TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(rankText, 0);
        row.Children.Add(rankText);

        var iconElement = BuildGameIconElement(game.GameId, game.DisplayName, game.IconPath, iconsDirectory);
        Grid.SetColumn(iconElement, 1);
        row.Children.Add(iconElement);

        var middleStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 22, 0)
        };
        middleStack.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontFamily = UiFont,
            FontSize = 16.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var barRatio = game.BarRatio > 0 ? Math.Clamp(game.BarRatio, 0.03, 1.0) : 0.0;
        var track = new Border
        {
            Height = 6,
            Background = TrackBgBrush,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 8, 0, 0)
        };

        if (barRatio > 0)
        {
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(barRatio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0, 1.0 - barRatio), GridUnitType.Star) });

            var fill = new Border
            {
                Background = rank == 1 ? AccentAmberBrush : AccentAmberMutedBrush,
                CornerRadius = new CornerRadius(3)
            };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;
        }

        middleStack.Children.Add(track);
        Grid.SetColumn(middleStack, 2);
        row.Children.Add(middleStack);

        var rightStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        rightStack.Children.Add(new TextBlock
        {
            Text = Formatters.FormatDuration(game.TotalSeconds),
            FontFamily = MonoFont,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = rank == 1 ? AccentAmberBrush : TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        });

        var shareText = game.SharePercent <= 0
            ? "0%"
            : game.SharePercent < 0.5
                ? "<1%"
                : $"{Math.Round(game.SharePercent):0}%";
        rightStack.Children.Add(new TextBlock
        {
            Text = $"{shareText} • {game.SessionCount} {(game.SessionCount == 1 ? "session" : "sessions")}",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 3, 0, 0)
        });
        Grid.SetColumn(rightStack, 3);
        row.Children.Add(rightStack);

        return row;
    }

    private static FrameworkElement BuildGameIconElement(long gameId, string displayName, string? iconCachePath, string iconsDirectory)
    {
        var frame = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(6),
            Background = BgCanvasBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };

        var bitmap = TryLoadIconNonLocking(gameId, iconCachePath, iconsDirectory);
        if (bitmap is not null)
        {
            frame.Child = new Image
            {
                Source = bitmap,
                Width = 34,
                Height = 34,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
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
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return frame;
    }

    private static BitmapSource? TryLoadIconNonLocking(long gameId, string? iconCachePath, string iconsDirectory)
    {
        if (string.IsNullOrWhiteSpace(iconsDirectory))
            return null;

        var customPath = Path.Combine(iconsDirectory, DataPaths.GetCustomIconFileName(gameId));
        if (File.Exists(customPath))
        {
            var custom = LoadBitmapBytes(customPath);
            if (custom is not null)
                return custom;
        }

        if (!string.IsNullOrWhiteSpace(iconCachePath))
        {
            var validated = PathNormalizer.ValidateIconCachePath(iconCachePath);
            if (validated is not null)
            {
                var fullPath = Path.Combine(iconsDirectory, validated);
                if (File.Exists(fullPath))
                    return LoadBitmapBytes(fullPath);
            }
        }

        return null;
    }

    private static BitmapSource? LoadBitmapBytes(string fullPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(fullPath);
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static FrameworkElement BuildHighlightsRow(AnnualRecapReport report)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var longestCard = new Border
        {
            Background = BgCardBrush,
            BorderBrush = BorderHairlineBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24, 18, 24, 18),
            MinHeight = 152
        };

        var longestStack = new StackPanel();
        longestStack.Children.Add(MakeMicroLabel("LONGEST SESSION"));

        if (report.LongestSession is not null)
        {
            longestStack.Children.Add(new TextBlock
            {
                Text = Formatters.FormatSessionDuration(report.LongestSession.DurationSeconds),
                FontFamily = MonoFont,
                FontSize = 28,
                FontWeight = FontWeights.Bold,
                Foreground = AccentAmberBrush,
                Margin = new Thickness(0, 10, 0, 0)
            });
            longestStack.Children.Add(new TextBlock
            {
                Text = report.LongestSession.GameDisplayName,
                FontFamily = UiFont,
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 6, 0, 0)
            });
            longestStack.Children.Add(new TextBlock
            {
                Text = report.LongestSession.StartedAtLocal.ToString("yyyy-MM-dd • HH:mm", CultureInfo.InvariantCulture),
                FontFamily = MonoFont,
                FontSize = 11.5,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        else
        {
            longestStack.Children.Add(new TextBlock
            {
                Text = "—",
                FontFamily = MonoFont,
                FontSize = 26,
                FontWeight = FontWeights.Bold,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 14, 0, 0)
            });
            longestStack.Children.Add(new TextBlock
            {
                Text = "No recorded sessions yet.",
                FontFamily = UiFont,
                FontSize = 13,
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
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24, 18, 24, 18),
            MinHeight = 152
        };

        var completedStack = new StackPanel();
        var compHeader = new DockPanel();
        var compBadge = new TextBlock
        {
            Text = report.CompletedGames.Count == 1
                ? "1 FINISHED"
                : $"{report.CompletedGames.Count} FINISHED",
            FontFamily = MonoFont,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = report.CompletedGames.Count > 0 ? AccentAmberBrush : TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(compBadge, Dock.Right);
        compHeader.Children.Add(compBadge);
        compHeader.Children.Add(MakeMicroLabel($"COMPLETED IN {report.Year}"));
        completedStack.Children.Add(compHeader);

        if (report.CompletedGames.Count > 0)
        {
            var listStack = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var visibleCount = Math.Min(3, report.CompletedGames.Count);
            for (int i = 0; i < visibleCount; i++)
            {
                var item = report.CompletedGames[i];
                var rowDock = new DockPanel { Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 0) };

                if (item.PersonalRating.HasValue)
                {
                    var ratingPill = new Border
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
                            Text = $"{item.PersonalRating.Value}/10",
                            FontFamily = MonoFont,
                            FontSize = 11,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = AccentAmberBrush
                        }
                    };
                    DockPanel.SetDock(ratingPill, Dock.Right);
                    rowDock.Children.Add(ratingPill);
                }

                rowDock.Children.Add(new TextBlock
                {
                    Text = item.DisplayName,
                    FontFamily = UiFont,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });

                listStack.Children.Add(rowDock);
            }

            if (report.CompletedGames.Count > visibleCount)
            {
                listStack.Children.Add(new TextBlock
                {
                    Text = $"+{report.CompletedGames.Count - visibleCount} more completed",
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = TextMutedBrush,
                    Margin = new Thickness(0, 8, 0, 0)
                });
            }

            completedStack.Children.Add(listStack);
        }
        else
        {
            completedStack.Children.Add(new TextBlock
            {
                Text = report.FavoriteDayOfWeek ?? "—",
                FontFamily = MonoFont,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimaryBrush,
                Margin = new Thickness(0, 12, 0, 0)
            });
            completedStack.Children.Add(new TextBlock
            {
                Text = report.FavoriteDayOfWeek is not null
                    ? $"Most active weekday • No games marked Completed in {report.Year}"
                    : $"No games marked Completed in {report.Year}.",
                FontFamily = UiFont,
                FontSize = 12.5,
                Foreground = TextMutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0)
            });
        }

        completedCard.Child = completedStack;
        Grid.SetColumn(completedCard, 2);
        grid.Children.Add(completedCard);

        return grid;
    }

    private static FrameworkElement BuildFooter(DateOnly generatedDate)
    {
        var border = new Border
        {
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 14, 0, 0)
        };

        var dock = new DockPanel();
        var rightDate = new TextBlock
        {
            Text = generatedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightDate, Dock.Right);
        dock.Children.Add(rightDate);

        dock.Children.Add(new TextBlock
        {
            Text = "GENERATED LOCALLY BY TACTUS • ZERO-NETWORK TELEMETRY",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        border.Child = dock;
        return border;
    }

    private static TextBlock MakeMicroLabel(string text, HorizontalAlignment alignment = HorizontalAlignment.Left) =>
        new()
        {
            Text = text,
            FontFamily = MonoFont,
            FontSize = 11,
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
}

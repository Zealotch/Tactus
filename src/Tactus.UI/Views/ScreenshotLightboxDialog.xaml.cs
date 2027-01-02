using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tactus.Core;
using Tactus.UI.Helpers;
using Tactus.UI.Services;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views;

public sealed class LightboxThumbnailItem : ObservableObject
{
    private bool _isSelected;
    private BitmapImage? _thumbnail;

    public LightboxThumbnailItem(int index, CachedScreenshot screenshot)
    {
        Index = index;
        Screenshot = screenshot;
        FileName = Path.GetFileName(screenshot.FilePath);
    }

    public int Index { get; }
    public CachedScreenshot Screenshot { get; }
    public string FileName { get; }

    public BitmapImage? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

public partial class ScreenshotLightboxDialog : Window
{
    private readonly IReadOnlyList<CachedScreenshot> _screenshots;
    private readonly ObservableCollection<LightboxThumbnailItem> _thumbnails = [];
    private int _currentIndex;
    private bool _isActualSize;
    private BitmapImage? _currentBitmap;
    private CancellationTokenSource? _thumbCts;

    public ScreenshotLightboxDialog(
        string gameDisplayName,
        BitmapSource? gameIcon,
        string sessionMetaText,
        IReadOnlyList<CachedScreenshot> screenshots,
        int initialIndex = 0)
    {
        InitializeComponent();
        WindowMaximizeHelper.Attach(this);

        _screenshots = screenshots ?? [];
        _currentIndex = _screenshots.Count == 0
            ? 0
            : Math.Clamp(initialIndex, 0, _screenshots.Count - 1);

        GameTitleText.Text = gameDisplayName;
        SessionMetaText.Text = sessionMetaText;
        if (gameIcon is not null)
        {
            GameIconImage.Source = gameIcon;
        }
        else
        {
            GameIconFrame.Visibility = Visibility.Collapsed;
        }

        FilmstripItems.ItemsSource = _thumbnails;
        for (int i = 0; i < _screenshots.Count; i++)
            _thumbnails.Add(new LightboxThumbnailItem(i, _screenshots[i]));

        var hasMultiple = _screenshots.Count > 1;
        PrevButton.Visibility = hasMultiple ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = hasMultiple ? Visibility.Visible : Visibility.Collapsed;
        FilmstripBorder.Visibility = hasMultiple ? Visibility.Visible : Visibility.Collapsed;

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ShowCurrentScreenshot();
        if (_thumbnails.Count > 1)
            _ = LoadThumbnailsAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        var cts = _thumbCts;
        _thumbCts = null;
        cts?.Cancel();
        cts?.Dispose();
    }

    private async Task LoadThumbnailsAsync()
    {
        var cts = new CancellationTokenSource();
        _thumbCts = cts;
        var token = cts.Token;

        try
        {
            foreach (var item in _thumbnails)
            {
                if (token.IsCancellationRequested)
                    return;

                var path = item.Screenshot.FilePath;
                var thumb = await Task.Run(() => SafeImageLoader.LoadBitmapFrozen(path, decodePixelWidth: 140), token);
                if (token.IsCancellationRequested)
                    return;

                item.Thumbnail = thumb;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ShowCurrentScreenshot()
    {
        ActionStatusText.Visibility = Visibility.Collapsed;
        _isActualSize = false;
        UpdateZoomVisual();

        if (_screenshots.Count == 0)
        {
            IndexText.Text = "0 / 0";
            ShowMissingState(string.Empty);
            return;
        }

        var current = _screenshots[_currentIndex];
        IndexText.Text = $"{_currentIndex + 1} / {_screenshots.Count}";
        PrevButton.IsEnabled = _screenshots.Count > 1;
        NextButton.IsEnabled = _screenshots.Count > 1;

        for (int i = 0; i < _thumbnails.Count; i++)
            _thumbnails[i].IsSelected = i == _currentIndex;

        ScrollActiveThumbnailIntoView();

        FileNameText.Text = Path.GetFileName(current.FilePath);
        var capturedLocal = current.CapturedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        var bmp = SafeImageLoader.LoadBitmapFrozen(current.FilePath);
        _currentBitmap = bmp;

        if (bmp is not null)
        {
            CaptureInfoText.Text = $"{capturedLocal}  •  {bmp.PixelWidth} × {bmp.PixelHeight}  •  {Formatters.FormatBytes(current.FileSizeBytes)}";
            FitImage.Source = bmp;
            ActualImage.Source = bmp;
            MissingPlaceholder.Visibility = Visibility.Collapsed;
            FitStage.Visibility = Visibility.Visible;
            ActualStage.Visibility = Visibility.Collapsed;
            CopyImageButton.IsEnabled = true;
            OpenExplorerButton.IsEnabled = true;
            OpenDefaultButton.IsEnabled = true;
            ZoomToggleButton.IsEnabled = true;
        }
        else
        {
            CaptureInfoText.Text = $"{capturedLocal}  •  Missing on disk";
            ShowMissingState(current.FilePath);
        }
    }

    private void ShowMissingState(string path)
    {
        _currentBitmap = null;
        FitImage.Source = null;
        ActualImage.Source = null;
        FitStage.Visibility = Visibility.Collapsed;
        ActualStage.Visibility = Visibility.Collapsed;
        MissingPathText.Text = path;
        MissingPlaceholder.Visibility = Visibility.Visible;
        CopyImageButton.IsEnabled = false;
        OpenExplorerButton.IsEnabled = !string.IsNullOrWhiteSpace(path) && Directory.Exists(Path.GetDirectoryName(path));
        OpenDefaultButton.IsEnabled = false;
        ZoomToggleButton.IsEnabled = false;
    }

    private void UpdateZoomVisual()
    {
        if (_currentBitmap is null)
            return;

        FitStage.Visibility = _isActualSize ? Visibility.Collapsed : Visibility.Visible;
        ActualStage.Visibility = _isActualSize ? Visibility.Visible : Visibility.Collapsed;
        ZoomToggleButton.Content = _isActualSize ? "Fit Window" : "1:1 Actual";
    }

    private void ToggleZoom()
    {
        if (_currentBitmap is null)
            return;

        _isActualSize = !_isActualSize;
        UpdateZoomVisual();
    }

    private void StepBy(int delta)
    {
        if (_screenshots.Count <= 1)
            return;

        _currentIndex = (_currentIndex + delta + _screenshots.Count) % _screenshots.Count;
        ShowCurrentScreenshot();
    }

    private void Prev_Click(object sender, RoutedEventArgs e) => StepBy(-1);

    private void Next_Click(object sender, RoutedEventArgs e) => StepBy(1);

    private void ZoomToggle_Click(object sender, RoutedEventArgs e) => ToggleZoom();

    private void ImageStage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => ToggleZoom();

    private void Thumbnail_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int idx } && idx >= 0 && idx < _screenshots.Count && idx != _currentIndex)
        {
            _currentIndex = idx;
            ShowCurrentScreenshot();
        }
    }

    private void ScrollActiveThumbnailIntoView()
    {
        if (_thumbnails.Count <= 1 || FilmstripBorder.Visibility != Visibility.Visible)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsLoaded || FilmstripScroll.ScrollableWidth <= 0)
                return;

            double itemCenterX;
            if (FilmstripItems.ItemContainerGenerator.ContainerFromIndex(_currentIndex) is FrameworkElement container &&
                container.ActualWidth > 0)
            {
                var pos = container.TransformToAncestor(FilmstripItems).Transform(new Point(0, 0));
                itemCenterX = pos.X + (container.ActualWidth / 2.0);
            }
            else
            {
                const double itemPitch = 99.0; // 92px width + 7px margin
                itemCenterX = (_currentIndex * itemPitch) + 46.0;
            }

            var targetOffset = itemCenterX - (FilmstripScroll.ViewportWidth / 2.0);
            var clamped = Math.Clamp(targetOffset, 0.0, FilmstripScroll.ScrollableWidth);
            FilmstripScroll.ScrollToHorizontalOffset(clamped);
        });
    }

    private void FilmstripScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (FilmstripScroll.ScrollableWidth <= 0)
            return;

        var target = Math.Clamp(
            FilmstripScroll.HorizontalOffset - (e.Delta * 0.85),
            0.0,
            FilmstripScroll.ScrollableWidth);
        FilmstripScroll.ScrollToHorizontalOffset(target);
        e.Handled = true;
    }

    private void CopyImage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentBitmap is null)
            return;

        try
        {
            Clipboard.SetImage(_currentBitmap);
            ActionStatusText.Text = "Copied";
            ActionStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ActionStatusText.Text = $"Copy failed: {ex.Message}";
            ActionStatusText.Visibility = Visibility.Visible;
        }
    }

    private void OpenExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_screenshots.Count == 0)
            return;

        var path = _screenshots[_currentIndex].FilePath;
        try
        {
            if (File.Exists(path))
            {
                using var _ = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    using var _ = Process.Start(new ProcessStartInfo
                    {
                        FileName = dir,
                        UseShellExecute = true
                    });
                }
            }
        }
        catch
        {
        }
    }

    private void OpenDefaultViewer_Click(object sender, RoutedEventArgs e)
    {
        if (_screenshots.Count == 0)
            return;

        var path = _screenshots[_currentIndex].FilePath;
        if (!File.Exists(path))
            return;

        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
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
            StepBy(-1);
            return;
        }

        if (e.Key is Key.Right or Key.D)
        {
            e.Handled = true;
            StepBy(1);
            return;
        }

        if (e.Key is Key.Z or Key.Space)
        {
            e.Handled = true;
            ToggleZoom();
        }
    }
}

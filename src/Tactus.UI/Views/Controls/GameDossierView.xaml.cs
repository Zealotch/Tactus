using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Tactus.Core;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views.Controls;

public partial class GameDossierView : UserControl
{
    private static readonly SolidColorBrush TickFilledAmberBrush = Freeze(0xE5, 0xA9, 0x3C);
    private static readonly SolidColorBrush TickPreviewAmberBrush = Freeze(0xF3, 0xC4, 0x5E);
    private static readonly SolidColorBrush TickEmptyBrush = Freeze(0x2E, 0x2E, 0x36);
    private static readonly SolidColorBrush TickEmptyMilestoneBrush = Freeze(0x46, 0x46, 0x52);
    private static readonly SolidColorBrush RatingMutedBrush = Freeze(0x76, 0x76, 0x6F);
    private static readonly SolidColorBrush ScaleLabelMutedBrush = Freeze(0x5E, 0x5E, 0x68);
    private static readonly SolidColorBrush ScaleLabelActiveBrush = Freeze(0xB8, 0x9C, 0x64);
    private static readonly SolidColorBrush TrackDefaultBorderBrush = Freeze(0x26, 0x26, 0x2C);
    private static readonly SolidColorBrush TrackHoverBorderBrush = Freeze(0x3B, 0x3B, 0x45);
    private static readonly FontFamily ScrubberMonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly DropShadowEffect NeedleHoverGlow = CreateNeedleGlow();

    private sealed record MonthOption(int Month, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record DayOption(int Day, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly MonthOption[] CompletionMonthOptions =
    [
        new(1, "01 Jan"),
        new(2, "02 Feb"),
        new(3, "03 Mar"),
        new(4, "04 Apr"),
        new(5, "05 May"),
        new(6, "06 Jun"),
        new(7, "07 Jul"),
        new(8, "08 Aug"),
        new(9, "09 Sep"),
        new(10, "10 Oct"),
        new(11, "11 Nov"),
        new(12, "12 Dec")
    ];

    private readonly Border[] _scrubberTickMarks = new Border[10];
    private readonly TextBlock[] _scrubberTickLabels = new TextBlock[3]; // 1, 5, 10
    private double? _previewRatingScore;
    private bool _isDraggingRating;
    private bool _isHoveringRatingTrack;
    private bool _suppressInlineNoteSaveOnBlur;
    private bool _isEditingTitle;
    private bool _isEditingDeveloper;
    private bool _suppressInlineHeaderBlur;
    private string _originalInlineTitle = string.Empty;
    private string _originalInlineDeveloper = string.Empty;
    private bool _suppressCompletionDateEvents;
    private bool _suppressFirstPlayedDateEvents;
    private bool _isAddPriorMode;
    private Storyboard? _savedFadeStoryboard;
    private Storyboard? _pathCopiedStoryboard;
    private MainViewModel? _subscribedVm;

    public GameDossierView()
    {
        InitializeComponent();
        InitializeRatingScrubberScale();
        CompletedDatePopup.CustomPopupPlacementCallback = PlaceCompletionDatePopup;
        FirstPlayedPopup.CustomPopupPlacementCallback = PlaceFirstPlayedDatePopup;
        CompletedMonthCombo.ItemsSource = CompletionMonthOptions;
        FirstPlayedMonthCombo.ItemsSource = CompletionMonthOptions;
        DataObject.AddPastingHandler(TitleEditBox, InlineSingleLineTextBox_OnPasting);
        DataObject.AddPastingHandler(DeveloperEditBox, InlineSingleLineTextBox_OnPasting);
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private static DropShadowEffect CreateNeedleGlow()
    {
        var effect = new DropShadowEffect
        {
            Color = Color.FromRgb(0xE5, 0xA9, 0x3C),
            BlurRadius = 8,
            ShadowDepth = 0,
            Opacity = 0.85
        };
        effect.Freeze();
        return effect;
    }

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private void InitializeRatingScrubberScale()
    {
        RatingScrubberScaleCanvas.Children.Clear();
        for (int score = 1; score <= 10; score++)
        {
            var isMilestone = score is 5 or 10;
            var tick = new Border
            {
                Width = 1,
                Height = isMilestone ? 7 : 4,
                Background = isMilestone ? TickEmptyMilestoneBrush : TickEmptyBrush,
                SnapsToDevicePixels = true
            };
            Canvas.SetTop(tick, 0);
            _scrubberTickMarks[score - 1] = tick;
            RatingScrubberScaleCanvas.Children.Add(tick);
        }

        int[] labelScores = [1, 5, 10];
        for (int i = 0; i < labelScores.Length; i++)
        {
            var tb = new TextBlock
            {
                Text = labelScores[i].ToString(CultureInfo.InvariantCulture),
                FontFamily = ScrubberMonoFont,
                FontSize = 8.5,
                Foreground = ScaleLabelMutedBrush,
                Tag = labelScores[i]
            };
            Canvas.SetTop(tb, 7);
            _scrubberTickLabels[i] = tb;
            RatingScrubberScaleCanvas.Children.Add(tb);
        }

        UpdateRatingScrubberVisuals();
    }

    private void LayoutRatingScrubberScale(double width)
    {
        if (width <= 2)
            return;

        for (int i = 0; i < _scrubberTickMarks.Length; i++)
        {
            var score = i + 1;
            var ratio = score / 10.0;
            var x = Math.Clamp(Math.Round(ratio * width) - 0.5, 0.0, Math.Max(0.0, width - 1.0));
            Canvas.SetLeft(_scrubberTickMarks[i], x);
        }

        for (int i = 0; i < _scrubberTickLabels.Length; i++)
        {
            var tb = _scrubberTickLabels[i];
            var score = (int)tb.Tag;
            var ratio = score / 10.0;
            var approxHalfWidth = score == 10 ? 11.0 : 3.5;
            var x = score == 10
                ? Math.Max(0.0, width - 12.0)
                : Math.Clamp((ratio * width) - approxHalfWidth, 0.0, Math.Max(0.0, width - 12.0));
            Canvas.SetLeft(tb, x);
        }
    }

    private double ResolveScrubberScoreFromPoint(Point pt)
    {
        var width = RatingScrubberTrackArea.ActualWidth;
        if (width <= 1)
            return DossierDisplayHelpers.MinRating;

        return DossierDisplayHelpers.ResolveScrubberScoreFromRatio(pt.X / width);
    }

    private void RatingScrubberTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutRatingScrubberScale(e.NewSize.Width);
        UpdateRatingScrubberVisuals();
    }

    private void RatingScrubberTrack_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isHoveringRatingTrack)
            return;

        _isHoveringRatingTrack = true;
        UpdateRatingScrubberVisuals();
    }

    private void RatingScrubberTrack_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        e.Handled = true;
        _isDraggingRating = true;
        RatingScrubberTrackArea.CaptureMouse();
        _previewRatingScore = ResolveScrubberScoreFromPoint(e.GetPosition(RatingScrubberTrackArea));
        UpdateRatingScrubberVisuals();
    }

    private void RatingScrubberTrack_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingRating || DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        var candidate = ResolveScrubberScoreFromPoint(e.GetPosition(RatingScrubberTrackArea));
        if (_previewRatingScore != candidate)
        {
            _previewRatingScore = candidate;
            UpdateRatingScrubberVisuals();
        }
    }

    private async void RatingScrubberTrack_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingRating)
            return;

        e.Handled = true;
        var chosen = ResolveScrubberScoreFromPoint(e.GetPosition(RatingScrubberTrackArea));
        _isDraggingRating = false;
        if (RatingScrubberTrackArea.IsMouseCaptured)
            RatingScrubberTrackArea.ReleaseMouseCapture();

        _previewRatingScore = null;
        if (DataContext is MainViewModel vm)
            await vm.SetPersonalRatingAsync(chosen);

        UpdateRatingScrubberVisuals();
    }

    private void CancelRatingDragCapture()
    {
        _isDraggingRating = false;
        _previewRatingScore = null;
        if (RatingScrubberTrackArea.IsMouseCaptured)
            RatingScrubberTrackArea.ReleaseMouseCapture();
    }

    private void RatingScrubberTrack_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDraggingRating)
        {
            CancelRatingDragCapture();
            UpdateRatingScrubberVisuals();
        }
    }

    private void RatingScrubber_MouseLeave(object sender, MouseEventArgs e)
    {
        _isHoveringRatingTrack = false;
        if (_isDraggingRating)
            return;

        _previewRatingScore = null;
        UpdateRatingScrubberVisuals();
    }

    private async void RatingScrubber_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        e.Handled = true;
        var step = e.Delta > 0 ? 1 : -1;
        var next = DossierDisplayHelpers.StepRatingByHalf(vm.EditPersonalRatingValue, step);
        if (next.HasValue)
        {
            _previewRatingScore = null;
            await vm.SetPersonalRatingAsync(next.Value);
            UpdateRatingScrubberVisuals();
        }
    }

    private async void RatingClearButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _previewRatingScore = null;
        _isDraggingRating = false;
        if (DataContext is MainViewModel vm)
            await vm.SetPersonalRatingAsync(null);
        UpdateRatingScrubberVisuals();
    }

    private void UpdateRatingScrubberVisuals()
    {
        var savedRating = _subscribedVm?.EditPersonalRatingValue;
        var isActiveDrag = _isDraggingRating && _previewRatingScore.HasValue;
        var activeValue = isActiveDrag ? _previewRatingScore : savedRating;
        var isHighlighted = isActiveDrag || _isHoveringRatingTrack;

        RatingScrubberTrack.BorderBrush = isHighlighted ? TrackHoverBorderBrush : TrackDefaultBorderBrush;

        var trackWidth = RatingScrubberTrackArea.ActualWidth;
        var innerTrackWidth = Math.Max(0.0, trackWidth - 2.0);
        var ratio = DossierDisplayHelpers.ScoreToScrubberRatio(activeValue);

        if (activeValue.HasValue && innerTrackWidth > 0)
        {
            var minFillWidth = Math.Min(4.0, innerTrackWidth);
            RatingScrubberFill.Width = Math.Clamp(innerTrackWidth * ratio, minFillWidth, innerTrackWidth);
            RatingScrubberFill.Opacity = isActiveDrag ? 0.94 : 1.0;

            var needleLeft = Math.Clamp((trackWidth * ratio) - 1.5, 0.0, Math.Max(0.0, trackWidth - 3.0));
            Canvas.SetLeft(RatingScrubberNeedle, needleLeft);
            RatingScrubberNeedle.Effect = isHighlighted ? NeedleHoverGlow : null;
            RatingScrubberNeedle.Visibility = Visibility.Visible;
        }
        else
        {
            RatingScrubberFill.Width = 0;
            RatingScrubberNeedle.Visibility = Visibility.Collapsed;
            RatingScrubberNeedle.Effect = null;
        }

        for (int i = 0; i < _scrubberTickMarks.Length; i++)
        {
            var score = i + 1;
            var isMilestone = score is 5 or 10;
            var reached = activeValue.HasValue && activeValue.Value >= score - 0.001;
            _scrubberTickMarks[i].Background = reached
                ? (isActiveDrag ? TickPreviewAmberBrush : TickFilledAmberBrush)
                : (isMilestone ? TickEmptyMilestoneBrush : TickEmptyBrush);
        }

        for (int i = 0; i < _scrubberTickLabels.Length; i++)
        {
            var score = (int)_scrubberTickLabels[i].Tag;
            var reached = activeValue.HasValue && activeValue.Value >= score - 0.001;
            _scrubberTickLabels[i].Foreground = reached ? ScaleLabelActiveBrush : ScaleLabelMutedBrush;
        }

        RatingGaugeScoreText.Text = DossierDisplayHelpers.FormatRatingScore(activeValue);
        RatingGaugeScoreText.Foreground = activeValue.HasValue
            ? (isActiveDrag ? TickPreviewAmberBrush : TickFilledAmberBrush)
            : RatingMutedBrush;
        RatingClearButton.Visibility = savedRating.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.DossierAutoSaved -= OnDossierAutoSaved;
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }

        if (e.NewValue is MainViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.DossierAutoSaved += OnDossierAutoSaved;
            _subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }

        CancelRatingDragCapture();
        UpdateRatingScrubberVisuals();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedGameItem))
        {
            if (Dispatcher.CheckAccess())
            {
                CancelRatingDragCapture();
                CloseAllInlineHeaderEdits();
            }
            else
            {
                Dispatcher.BeginInvoke(() =>
                {
                    CancelRatingDragCapture();
                    CloseAllInlineHeaderEdits();
                });
            }
        }

        if (e.PropertyName is nameof(MainViewModel.EditPersonalRatingValue)
            or nameof(MainViewModel.EditPersonalRating)
            or nameof(MainViewModel.SelectedGameItem))
        {
            _previewRatingScore = null;
            _isDraggingRating = false;
            if (Dispatcher.CheckAccess())
                UpdateRatingScrubberVisuals();
            else
                Dispatcher.BeginInvoke(UpdateRatingScrubberVisuals);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelRatingDragCapture();

        if (_subscribedVm is not null)
        {
            _subscribedVm.DossierAutoSaved -= OnDossierAutoSaved;
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }

        _savedFadeStoryboard?.Stop(DossierSavedIndicator);
        _pathCopiedStoryboard?.Stop(PathCopiedFeedback);
    }

    private void OnDossierAutoSaved(object? sender, EventArgs e)
    {
        if (!IsLoaded)
            return;

        Dispatcher.BeginInvoke(FlashSavedIndicator);
    }

    private void FlashSavedIndicator()
    {
        if (!IsLoaded)
            return;

        _savedFadeStoryboard?.Stop(DossierSavedIndicator);

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1250))));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1600)), new KeySpline(0.2, 0.0, 0.4, 1.0)));

        Storyboard.SetTarget(anim, DossierSavedIndicator);
        Storyboard.SetTargetProperty(anim, new PropertyPath(OpacityProperty));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        _savedFadeStoryboard = sb;
        sb.Begin(DossierSavedIndicator, isControllable: true);
    }

    public UIElement DossierPanel => GameDossierPanel;

    public event RoutedEventHandler? LaunchGameRequested;
    public event RoutedEventHandler? DiscardActiveSessionRequested;
    public event RoutedEventHandler? SetCustomIconRequested;
    public event RoutedEventHandler? EditRuleRequested;
    public event RoutedEventHandler? RelocateFolderRequested;
    public event RoutedEventHandler? CopyGameCardRequested;
    public event RoutedEventHandler? ExportGameCardRequested;
    public event RoutedEventHandler? CompareVsRequested;
    public event RoutedEventHandler? MergeIntoRequested;
    public event RoutedEventHandler? DeleteGameRequested;
    public event RoutedEventHandler? LogManualSessionRequested;
    public event EventHandler<SessionItemViewModel>? MergeSessionRequested;
    public event EventHandler<SessionItemViewModel>? TrimSplitSessionRequested;
    public event EventHandler<SessionItemViewModel>? EditSessionRequested;
    public event EventHandler<SessionItemViewModel>? DeleteSessionRequested;
    public event EventHandler<SessionItemViewModel>? ViewSessionScreenshotsRequested;
    public event RoutedEventHandler? CopyPathRequested;

    private void OverflowMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (OverflowMenuButton.ContextMenu is not null)
        {
            OverflowMenuButton.ContextMenu.DataContext = DataContext;
            OverflowMenuButton.ContextMenu.PlacementTarget = OverflowMenuButton;
            OverflowMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void SessionRowMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: not null, DataContext: SessionItemViewModel session } btn && session.CanEdit)
        {
            btn.ContextMenu.DataContext = session;
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.Placement = PlacementMode.Bottom;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void AddOrEditSessionNote_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && session.CanEdit)
            session.BeginEditNote();
    }

    private void SessionNoteText_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && session.CanEdit)
        {
            e.Handled = true;
            session.BeginEditNote();
        }
    }

    private void ViewSessionScreenshots_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && session.HasScreenshots)
            ViewSessionScreenshotsRequested?.Invoke(this, session);
    }

    private void InlineNoteBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox textBox || e.NewValue is not true)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!textBox.IsVisible)
                return;

            textBox.Focus();
            Keyboard.Focus(textBox);
            textBox.CaretIndex = textBox.Text.Length;
        });
    }

    private async void InlineNoteBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: SessionItemViewModel session } textBox)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _suppressInlineNoteSaveOnBlur = true;
            try
            {
                session.CancelEditNote();
            }
            finally
            {
                _suppressInlineNoteSaveOnBlur = false;
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _suppressInlineNoteSaveOnBlur = true;
            try
            {
                if (DataContext is MainViewModel vm)
                    await vm.SaveSessionInlineNoteAsync(session, textBox.Text);
                else
                    session.CancelEditNote();
            }
            finally
            {
                _suppressInlineNoteSaveOnBlur = false;
            }
        }
    }

    private async void InlineNoteBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressInlineNoteSaveOnBlur)
            return;

        if (sender is not TextBox { DataContext: SessionItemViewModel session } textBox || !session.IsEditingNote)
            return;

        if (DataContext is MainViewModel vm)
            await vm.SaveSessionInlineNoteAsync(session, textBox.Text);
        else
            session.CancelEditNote();
    }

    private void LaunchGame_Click(object sender, RoutedEventArgs e) =>
        LaunchGameRequested?.Invoke(this, e);

    private void DiscardActiveSession_Click(object sender, RoutedEventArgs e) =>
        DiscardActiveSessionRequested?.Invoke(this, e);

    private void SetCustomIcon_Click(object sender, RoutedEventArgs e) =>
        SetCustomIconRequested?.Invoke(this, e);

    private void EditRuleButton_Click(object sender, RoutedEventArgs e) =>
        EditRuleRequested?.Invoke(this, e);

    private void RelocateFolder_Click(object sender, RoutedEventArgs e) =>
        RelocateFolderRequested?.Invoke(this, e);

    private void CopyGameCard_Click(object sender, RoutedEventArgs e) =>
        CopyGameCardRequested?.Invoke(this, e);

    private void ExportGameCard_Click(object sender, RoutedEventArgs e) =>
        ExportGameCardRequested?.Invoke(this, e);

    private void CompareVs_Click(object sender, RoutedEventArgs e) =>
        CompareVsRequested?.Invoke(this, e);

    public void BeginTitleInlineEdit()
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame || _isEditingTitle)
            return;

        if (_isEditingDeveloper)
            _ = CommitDeveloperInlineEditAsync();

        _originalInlineTitle = vm.EditDisplayName;
        _isEditingTitle = true;
        TitleEditBox.Text = _originalInlineTitle;
        TitleDisplayBorder.Visibility = Visibility.Collapsed;
        TitleEditBox.Visibility = Visibility.Visible;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_isEditingTitle || TitleEditBox.Visibility != Visibility.Visible)
                return;

            TitleEditBox.Focus();
            Keyboard.Focus(TitleEditBox);
            TitleEditBox.SelectAll();
        });
    }

    private void BeginDeveloperInlineEdit()
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame || _isEditingDeveloper)
            return;

        if (_isEditingTitle)
            _ = CommitTitleInlineEditAsync();

        _originalInlineDeveloper = vm.EditDeveloper;
        _isEditingDeveloper = true;
        DeveloperEditBox.Text = _originalInlineDeveloper;
        DeveloperDisplayBorder.Visibility = Visibility.Collapsed;
        DeveloperEditBox.Visibility = Visibility.Visible;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_isEditingDeveloper || DeveloperEditBox.Visibility != Visibility.Visible)
                return;

            DeveloperEditBox.Focus();
            Keyboard.Focus(DeveloperEditBox);
            DeveloperEditBox.SelectAll();
        });
    }

    private void CloseAllInlineHeaderEdits()
    {
        _suppressInlineHeaderBlur = true;
        try
        {
            if (_isEditingTitle)
            {
                _isEditingTitle = false;
                TitleEditBox.Visibility = Visibility.Collapsed;
                TitleDisplayBorder.Visibility = Visibility.Visible;
            }

            if (_isEditingDeveloper)
            {
                _isEditingDeveloper = false;
                DeveloperEditBox.Visibility = Visibility.Collapsed;
                DeveloperDisplayBorder.Visibility = Visibility.Visible;
            }

            CompletedDatePopup.IsOpen = false;
            FirstPlayedPopup.IsOpen = false;
        }
        finally
        {
            _suppressInlineHeaderBlur = false;
        }
    }

    private void TitleDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            BeginTitleInlineEdit();
        }
    }

    private void DeveloperDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var isEmpty = DataContext is MainViewModel vm && !vm.HasDeveloperText;
        if (e.ClickCount == 2 || isEmpty)
        {
            e.Handled = true;
            BeginDeveloperInlineEdit();
        }
    }

    private void InlineEditBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is TextBox textBox && !textBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            textBox.Focus();
            Keyboard.Focus(textBox);
            textBox.SelectAll();
        }
    }

    private static void InlineSingleLineTextBox_OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox textBox)
            return;

        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText) &&
            !e.DataObject.GetDataPresent(DataFormats.Text))
            return;

        var raw = (e.DataObject.GetData(DataFormats.UnicodeText) as string)
            ?? (e.DataObject.GetData(DataFormats.Text) as string);
        if (raw is null)
            return;

        if (raw.IndexOfAny(['\r', '\n']) < 0)
            return;

        e.CancelCommand();
        var clean = DossierDisplayHelpers.SanitizeSingleLineText(raw);
        var start = textBox.SelectionStart;
        var length = textBox.SelectionLength;
        var current = textBox.Text ?? string.Empty;
        textBox.Text = current[..start] + clean + current[(start + length)..];
        textBox.CaretIndex = start + clean.Length;
    }

    private async void TitleEditBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelTitleInlineEdit();
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await CommitTitleInlineEditAsync();
        }
    }

    private async void TitleEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressInlineHeaderBlur || !_isEditingTitle)
            return;

        if (TitleEditBox.ContextMenu?.IsOpen == true || Keyboard.FocusedElement is MenuItem or System.Windows.Controls.ContextMenu)
            return;

        await CommitTitleInlineEditAsync();
    }

    private void CancelTitleInlineEdit()
    {
        _suppressInlineHeaderBlur = true;
        try
        {
            _isEditingTitle = false;
            TitleEditBox.Text = _originalInlineTitle;
            TitleEditBox.Visibility = Visibility.Collapsed;
            TitleDisplayBorder.Visibility = Visibility.Visible;
        }
        finally
        {
            _suppressInlineHeaderBlur = false;
        }
    }

    private async Task CommitTitleInlineEditAsync()
    {
        if (!_isEditingTitle)
            return;

        var raw = TitleEditBox.Text;
        _suppressInlineHeaderBlur = true;
        try
        {
            _isEditingTitle = false;
            TitleEditBox.Visibility = Visibility.Collapsed;
            TitleDisplayBorder.Visibility = Visibility.Visible;
        }
        finally
        {
            _suppressInlineHeaderBlur = false;
        }

        if (DataContext is MainViewModel vm)
            await vm.CommitInlineTitleAsync(raw);
    }

    private async void DeveloperEditBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelDeveloperInlineEdit();
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await CommitDeveloperInlineEditAsync();
        }
    }

    private async void DeveloperEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressInlineHeaderBlur || !_isEditingDeveloper)
            return;

        if (DeveloperEditBox.ContextMenu?.IsOpen == true || Keyboard.FocusedElement is MenuItem or System.Windows.Controls.ContextMenu)
            return;

        await CommitDeveloperInlineEditAsync();
    }

    private void CancelDeveloperInlineEdit()
    {
        _suppressInlineHeaderBlur = true;
        try
        {
            _isEditingDeveloper = false;
            DeveloperEditBox.Text = _originalInlineDeveloper;
            DeveloperEditBox.Visibility = Visibility.Collapsed;
            DeveloperDisplayBorder.Visibility = Visibility.Visible;
        }
        finally
        {
            _suppressInlineHeaderBlur = false;
        }
    }

    private async Task CommitDeveloperInlineEditAsync()
    {
        if (!_isEditingDeveloper)
            return;

        var raw = DeveloperEditBox.Text;
        _suppressInlineHeaderBlur = true;
        try
        {
            _isEditingDeveloper = false;
            DeveloperEditBox.Visibility = Visibility.Collapsed;
            DeveloperDisplayBorder.Visibility = Visibility.Visible;
        }
        finally
        {
            _suppressInlineHeaderBlur = false;
        }

        if (DataContext is MainViewModel vm)
            await vm.CommitInlineDeveloperAsync(raw);
    }

    private async void DossierTextField_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.FlushPendingDossierSavesAsync();
    }

    private void TotalPlaytimeTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        _isAddPriorMode = false;
        ConfigurePlaytimePopupMode(vm);
        PlaytimeAdjustPopup.IsOpen = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            PlaytimeHoursBox.Focus();
            PlaytimeHoursBox.SelectAll();
        });
    }

    private void PlaytimeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || DataContext is not MainViewModel vm)
            return;

        _isAddPriorMode = string.Equals(tag, "AddPrior", StringComparison.Ordinal);
        ConfigurePlaytimePopupMode(vm);
        PlaytimeHoursBox.Focus();
        PlaytimeHoursBox.SelectAll();
    }

    private void ConfigurePlaytimePopupMode(MainViewModel vm)
    {
        PlaytimeAdjustErrorText.Visibility = Visibility.Collapsed;
        PlaytimeAdjustErrorText.Text = string.Empty;

        var activeBg = (Brush)FindResource("AccentSoftBgBrush");
        var activeFg = (Brush)FindResource("AccentPrimaryBrush");
        var inactiveFg = (Brush)FindResource("TextSecondaryBrush");

        SetTotalModeBtn.Background = _isAddPriorMode ? Brushes.Transparent : activeBg;
        SetTotalModeBtn.Foreground = _isAddPriorMode ? inactiveFg : activeFg;
        SetTotalModeBtn.BorderBrush = Brushes.Transparent;

        AddPriorModeBtn.Background = _isAddPriorMode ? activeBg : Brushes.Transparent;
        AddPriorModeBtn.Foreground = _isAddPriorMode ? activeFg : inactiveFg;
        AddPriorModeBtn.BorderBrush = Brushes.Transparent;

        if (_isAddPriorMode)
        {
            PlaytimeAdjustHintText.Text = "Add prior playtime onto existing prior hours (e.g. console or earlier run).";
            PlaytimeHoursBox.Text = "0";
            PlaytimeMinutesBox.Text = "0";
        }
        else
        {
            var currentTotal = vm.SelectedRecordedSeconds + vm.SelectedManualOffsetSeconds;
            PlaytimeAdjustHintText.Text = "Enter target total playtime (computes Prior = Total − Recorded).";
            PlaytimeHoursBox.Text = (currentTotal / 3600).ToString(CultureInfo.InvariantCulture);
            PlaytimeMinutesBox.Text = ((currentTotal % 3600) / 60).ToString(CultureInfo.InvariantCulture);
        }

        ResetPriorZeroButton.Visibility = vm.SelectedManualOffsetSeconds > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void PlaytimePopupBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PlaytimeAdjustPopup.IsOpen = false;
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await ApplyPlaytimeAdjustCoreAsync();
        }
    }

    private void ClosePlaytimePopup_Click(object sender, RoutedEventArgs e) =>
        PlaytimeAdjustPopup.IsOpen = false;

    private async void ApplyPlaytimeAdjust_Click(object sender, RoutedEventArgs e) =>
        await ApplyPlaytimeAdjustCoreAsync();

    private async Task ApplyPlaytimeAdjustCoreAsync()
    {
        if (DataContext is not MainViewModel vm || vm.SelectedGameItem is null)
            return;

        if (!long.TryParse(PlaytimeHoursBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) ||
            !long.TryParse(PlaytimeMinutesBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            PlaytimeAdjustErrorText.Text = "Enter whole numbers for hours and minutes (0–59).";
            PlaytimeAdjustErrorText.Visibility = Visibility.Visible;
            return;
        }

        var result = _isAddPriorMode
            ? PlaytimeOffsetCalculator.ComputeAddPrior(vm.SelectedManualOffsetSeconds, hours, minutes)
            : PlaytimeOffsetCalculator.ComputeSetTotal(vm.SelectedRecordedSeconds, hours, minutes);

        if (!result.IsValid)
        {
            PlaytimeAdjustErrorText.Text = result.ErrorMessage ?? "Invalid playtime value.";
            PlaytimeAdjustErrorText.Visibility = Visibility.Visible;
            return;
        }

        PlaytimeAdjustPopup.IsOpen = false;
        await vm.AdjustGamePlaytimeAsync(vm.SelectedGameItem.Id, result.NewManualOffsetSeconds);
    }

    private async void ResetPriorToZero_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedGameItem is null)
            return;

        PlaytimeAdjustPopup.IsOpen = false;
        await vm.AdjustGamePlaytimeAsync(vm.SelectedGameItem.Id, 0);
    }

    private CustomPopupPlacement[] PlaceFirstPlayedDatePopup(Size popupSize, Size targetSize, Point offset) =>
        PlaceDatePopupRelativeTo(FirstPlayedTrigger, popupSize, targetSize);

    private void FirstPlayedTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        var initialUtc = vm.SelectedFirstPlayedOverrideUtc ?? vm.SelectedEarliestSessionUtc;
        var initialLocalDate = initialUtc.HasValue
            ? DossierDisplayHelpers.ToLocalCompletedDate(initialUtc.Value)
            : DateOnly.FromDateTime(DateTime.Today);

        PopulateFirstPlayedDateSelectors(initialLocalDate);
        FirstPlayedPopup.IsOpen = true;
    }

    private void PopulateFirstPlayedDateSelectors(DateOnly date)
    {
        _suppressFirstPlayedDateEvents = true;
        try
        {
            var maxYear = Math.Max(DateTime.Today.Year, date.Year);
            var minYear = Math.Min(DossierDisplayHelpers.MinCompletionYear, date.Year);
            var years = DossierDisplayHelpers.BuildCompletionYears(maxYear, minYear);
            FirstPlayedYearCombo.ItemsSource = years;
            FirstPlayedYearCombo.SelectedItem = date.Year;

            FirstPlayedMonthCombo.SelectedItem = CompletionMonthOptions[Math.Clamp(date.Month, 1, 12) - 1];
            RebuildFirstPlayedDayCombo(date.Year, date.Month, date.Day);
            FirstPlayedIsoPreviewText.Text = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        finally
        {
            _suppressFirstPlayedDateEvents = false;
        }
    }

    private void RebuildFirstPlayedDayCombo(int year, int month, int desiredDay)
    {
        var maxDay = DateTime.DaysInMonth(year, month);
        var clampedDay = DossierDisplayHelpers.ClampDayOfMonth(year, month, desiredDay);
        var days = new List<DayOption>(maxDay);
        for (int d = 1; d <= maxDay; d++)
            days.Add(new DayOption(d, d.ToString("D2", CultureInfo.InvariantCulture)));

        FirstPlayedDayCombo.ItemsSource = days;
        FirstPlayedDayCombo.SelectedItem = days[clampedDay - 1];
    }

    private async void FirstPlayedDatePart_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFirstPlayedDateEvents || DataContext is not MainViewModel vm)
            return;

        if (FirstPlayedYearCombo.SelectedItem is not int year ||
            FirstPlayedMonthCombo.SelectedItem is not MonthOption monthOpt)
            return;

        var currentDay = FirstPlayedDayCombo.SelectedItem is DayOption dayOpt ? dayOpt.Day : 1;
        var clampedDate = DossierDisplayHelpers.ClampCompletionDate(year, monthOpt.Month, currentDay);

        if (ReferenceEquals(sender, FirstPlayedYearCombo) || ReferenceEquals(sender, FirstPlayedMonthCombo))
        {
            _suppressFirstPlayedDateEvents = true;
            try
            {
                RebuildFirstPlayedDayCombo(clampedDate.Year, clampedDate.Month, clampedDate.Day);
            }
            finally
            {
                _suppressFirstPlayedDateEvents = false;
            }
        }

        FirstPlayedIsoPreviewText.Text = clampedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var utc = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(clampedDate);
        await vm.SetSelectedFirstPlayedOverrideAsync(utc);
    }

    private async void FirstPlayedToday_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var today = DateOnly.FromDateTime(DateTime.Today);
        PopulateFirstPlayedDateSelectors(today);
        var utc = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(today);
        await vm.SetSelectedFirstPlayedOverrideAsync(utc);
    }

    private async void FirstPlayedFirstSession_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var firstSessionDate = DossierDisplayHelpers.ResolveLastSessionLocalDate(vm.SelectedEarliestSessionUtc);
        if (!firstSessionDate.HasValue)
            return;

        PopulateFirstPlayedDateSelectors(firstSessionDate.Value);
        var utc = DossierDisplayHelpers.CreateCompletedAtUtcFromLocalDate(firstSessionDate.Value);
        await vm.SetSelectedFirstPlayedOverrideAsync(utc);
    }

    private void CloseFirstPlayedPopup_Click(object sender, RoutedEventArgs e) =>
        FirstPlayedPopup.IsOpen = false;

    private void FirstPlayedPopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FirstPlayedPopup.IsOpen = false;
        }
    }

    private async void ResetFirstPlayedDate_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        FirstPlayedPopup.IsOpen = false;
        await vm.SetSelectedFirstPlayedOverrideAsync(null);
    }

    private void MergeIntoButton_Click(object sender, RoutedEventArgs e) =>
        MergeIntoRequested?.Invoke(this, e);

    private void DeleteGameButton_Click(object sender, RoutedEventArgs e) =>
        DeleteGameRequested?.Invoke(this, e);

    private void LogManualSession_Click(object sender, RoutedEventArgs e) =>
        LogManualSessionRequested?.Invoke(this, e);

    private void MergeSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && session.CanMergeWithPrevious)
            MergeSessionRequested?.Invoke(this, session);
    }

    private void TrimSplitSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && !session.IsOpen)
            TrimSplitSessionRequested?.Invoke(this, session);
    }

    private void EditSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && !session.IsOpen)
            EditSessionRequested?.Invoke(this, session);
    }

    private void DeleteSession_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SessionItemViewModel session } && !session.IsOpen)
            DeleteSessionRequested?.Invoke(this, session);
    }

    private CustomPopupPlacement[] PlaceCompletionDatePopup(Size popupSize, Size targetSize, Point offset) =>
        PlaceDatePopupRelativeTo(CompletedDateTrigger, popupSize, targetSize);

    private static CustomPopupPlacement[] PlaceDatePopupRelativeTo(FrameworkElement trigger, Size popupSize, Size targetSize)
    {
        double x = 0;
        double yBelow = targetSize.Height + 4;
        double yAbove = -(popupSize.Height + 4);

        var window = Window.GetWindow(trigger);
        if (window is not null)
        {
            var topLeftInWindow = trigger.TranslatePoint(new Point(0, 0), window);
            var availableRight = window.ActualWidth - topLeftInWindow.X - 12;
            if (popupSize.Width > availableRight)
                x = Math.Min(0, availableRight - popupSize.Width);

            var availableBelow = window.ActualHeight - (topLeftInWindow.Y + targetSize.Height) - 16;
            if (popupSize.Height > availableBelow && topLeftInWindow.Y > popupSize.Height + 12)
            {
                return
                [
                    new CustomPopupPlacement(new Point(x, yAbove), PopupPrimaryAxis.Horizontal),
                    new CustomPopupPlacement(new Point(x, yBelow), PopupPrimaryAxis.Horizontal)
                ];
            }
        }

        return
        [
            new CustomPopupPlacement(new Point(x, yBelow), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(x, yAbove), PopupPrimaryAxis.Horizontal)
        ];
    }

    private void CompletedDateTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        var initialLocalDate = vm.SelectedCompletedAtUtc.HasValue
            ? DossierDisplayHelpers.ToLocalCompletedDate(vm.SelectedCompletedAtUtc.Value)
            : DateOnly.FromDateTime(DateTime.Today);

        PopulateCompletionDateSelectors(initialLocalDate);
        CompletedDatePopup.IsOpen = true;
    }

    private void PopulateCompletionDateSelectors(DateOnly date)
    {
        _suppressCompletionDateEvents = true;
        try
        {
            var maxYear = Math.Max(DateTime.Today.Year, date.Year);
            var minYear = Math.Min(DossierDisplayHelpers.MinCompletionYear, date.Year);
            var years = DossierDisplayHelpers.BuildCompletionYears(maxYear, minYear);
            CompletedYearCombo.ItemsSource = years;
            CompletedYearCombo.SelectedItem = date.Year;

            CompletedMonthCombo.SelectedItem = CompletionMonthOptions[Math.Clamp(date.Month, 1, 12) - 1];
            RebuildCompletionDayCombo(date.Year, date.Month, date.Day);
        }
        finally
        {
            _suppressCompletionDateEvents = false;
        }
    }

    private void RebuildCompletionDayCombo(int year, int month, int desiredDay)
    {
        var maxDay = DateTime.DaysInMonth(year, month);
        var clampedDay = DossierDisplayHelpers.ClampDayOfMonth(year, month, desiredDay);
        var days = new List<DayOption>(maxDay);
        for (int d = 1; d <= maxDay; d++)
            days.Add(new DayOption(d, d.ToString("D2", CultureInfo.InvariantCulture)));

        CompletedDayCombo.ItemsSource = days;
        CompletedDayCombo.SelectedItem = days[clampedDay - 1];
    }

    private async void CompletedDatePart_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCompletionDateEvents || DataContext is not MainViewModel vm)
            return;

        if (CompletedYearCombo.SelectedItem is not int year ||
            CompletedMonthCombo.SelectedItem is not MonthOption monthOpt)
            return;

        var currentDay = CompletedDayCombo.SelectedItem is DayOption dayOpt ? dayOpt.Day : 1;
        var clampedDate = DossierDisplayHelpers.ClampCompletionDate(year, monthOpt.Month, currentDay);

        if (ReferenceEquals(sender, CompletedYearCombo) || ReferenceEquals(sender, CompletedMonthCombo))
        {
            _suppressCompletionDateEvents = true;
            try
            {
                RebuildCompletionDayCombo(clampedDate.Year, clampedDate.Month, clampedDate.Day);
            }
            finally
            {
                _suppressCompletionDateEvents = false;
            }
        }

        await vm.SetSelectedCompletedDateAsync(clampedDate);
    }

    private async void CompletedDateToday_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var today = DateOnly.FromDateTime(DateTime.Today);
        PopulateCompletionDateSelectors(today);
        await vm.SetSelectedCompletedDateAsync(today);
    }

    private async void CompletedDateLastSession_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        var lastSessionDate = DossierDisplayHelpers.ResolveLastSessionLocalDate(vm.SelectedLatestSessionUtc);
        if (!lastSessionDate.HasValue)
            return;

        PopulateCompletionDateSelectors(lastSessionDate.Value);
        await vm.SetSelectedCompletedDateAsync(lastSessionDate.Value);
    }

    private async void CompletedDateClear_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        CompletedDatePopup.IsOpen = false;
        await vm.ClearSelectedCompletedDateAsync();
    }

    private void CloseCompletedDatePopup_Click(object sender, RoutedEventArgs e) =>
        CompletedDatePopup.IsOpen = false;

    private void CompletedDatePopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CompletedDatePopup.IsOpen = false;
        }
    }

    private void CopyExePath_Click(object sender, MouseButtonEventArgs e)
    {
        CopyPathRequested?.Invoke(this, e);
        FlashPathCopiedFeedback();
    }

    private void CopyPathButton_Click(object sender, RoutedEventArgs e)
    {
        CopyPathRequested?.Invoke(this, e);
        FlashPathCopiedFeedback();
    }

    private void FlashPathCopiedFeedback()
    {
        if (!IsLoaded)
            return;

        _pathCopiedStoryboard?.Stop(PathCopiedFeedback);

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1150))));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500)), new KeySpline(0.2, 0.0, 0.4, 1.0)));

        Storyboard.SetTarget(anim, PathCopiedFeedback);
        Storyboard.SetTargetProperty(anim, new PropertyPath(OpacityProperty));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        _pathCopiedStoryboard = sb;
        sb.Begin(PathCopiedFeedback, isControllable: true);
    }

    private void TagInputBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsTagInputFocused = true;
    }

    private void TagInputBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsTagInputFocused = false;
    }

    private void SuggestedTag_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { CommandParameter: string tag } && DataContext is MainViewModel vm)
        {
            e.Handled = true;
            vm.AddSuggestedTagCommand.Execute(tag);
        }
    }

    private void TagInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        if (e.Key is Key.Enter or Key.OemComma)
        {
            e.Handled = true;
            vm.CommitNewTagInput();
            return;
        }

        if (e.Key == Key.Back && string.IsNullOrEmpty(TagInputBox.Text))
        {
            e.Handled = true;
            vm.RemoveLastTag();
        }
    }

    private void TagInputBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !string.IsNullOrWhiteSpace(TagInputBox.Text))
            vm.CommitNewTagInput();
    }
}

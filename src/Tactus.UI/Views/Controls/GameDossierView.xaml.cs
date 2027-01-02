using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Tactus.Core;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views.Controls;

public partial class GameDossierView : UserControl
{
    private bool _suppressInlineNoteSaveOnBlur;
    private bool _isAddPriorMode;
    private Storyboard? _savedFadeStoryboard;
    private MainViewModel? _subscribedVm;

    public GameDossierView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.DossierAutoSaved -= OnDossierAutoSaved;
            _subscribedVm = null;
        }

        if (e.NewValue is MainViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.DossierAutoSaved += OnDossierAutoSaved;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.DossierAutoSaved -= OnDossierAutoSaved;
            _subscribedVm = null;
        }

        _savedFadeStoryboard?.Stop(DossierSavedIndicator);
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

    private void FirstPlayedTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || !vm.HasSelectedGame)
            return;

        var initialUtc = vm.SelectedFirstPlayedOverrideUtc ?? vm.SelectedEarliestSessionUtc ?? DateTimeOffset.UtcNow;
        FirstPlayedDatePicker.SelectedDate = initialUtc.ToLocalTime().Date;
        FirstPlayedPopup.IsOpen = true;
    }

    private void CloseFirstPlayedPopup_Click(object sender, RoutedEventArgs e) =>
        FirstPlayedPopup.IsOpen = false;

    private async void SaveFirstPlayedDate_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || FirstPlayedDatePicker.SelectedDate is not DateTime chosenLocalDate)
            return;

        var localMidnight = new DateTimeOffset(DateTime.SpecifyKind(chosenLocalDate.Date, DateTimeKind.Local));
        FirstPlayedPopup.IsOpen = false;
        await vm.SetSelectedFirstPlayedOverrideAsync(localMidnight.ToUniversalTime());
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

    private void CopyExePath_Click(object sender, MouseButtonEventArgs e) =>
        CopyPathRequested?.Invoke(this, e);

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

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views.Controls;

public partial class OverviewView : UserControl
{
    private const string TierDragFormat = "Tactus.TierGameId";

    private Point _dragStartPoint;
    private bool _isDraggingTierTile;
    private long? _pendingDragGameId;
    private bool _isRenameListPopupMode;
    private bool _suppressTierLabelSaveOnBlur;
    private MainViewModel? _subscribedVm;
    private Storyboard? _tierSavedFadeStoryboard;

    public OverviewView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    public UIElement ActivityPanel => OverviewActivityPanel;
    public UIElement RecapPanel => OverviewRecapPanel;
    public UIElement AnnualPanel => OverviewAnnualPanel;
    public UIElement CalendarPanel => OverviewCalendarPanel;
    public UIElement HallOfFamePanel => OverviewHallOfFamePanel;
    public UIElement TierListPanel => OverviewTierListPanel;

    public event RoutedEventHandler? ExportRecapRequested;
    public event RoutedEventHandler? ExportAnnualPosterRequested;
    public event RoutedEventHandler? OpenAnnualReplayDeckRequested;
    public event RoutedEventHandler? OpenSeasonalReplayDeckRequested;
    public event RoutedEventHandler? CompareVsRequested;
    public event EventHandler<OnThisDayScreenshotThumbViewModel>? OnThisDayScreenshotRequested;
    public event RoutedEventHandler? CopyTierListImageRequested;
    public event RoutedEventHandler? ExportTierListPngRequested;
    public event RoutedEventHandler? DeleteTierListRequested;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.TierListAutoSaved -= OnTierListAutoSaved;
            _subscribedVm = null;
        }

        if (e.NewValue is MainViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.TierListAutoSaved += OnTierListAutoSaved;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.TierListAutoSaved -= OnTierListAutoSaved;
            _subscribedVm = null;
        }

        _tierSavedFadeStoryboard?.Stop(TierListSavedIndicator);
    }

    private void OnTierListAutoSaved(object? sender, EventArgs e)
    {
        if (!IsLoaded)
            return;

        Dispatcher.BeginInvoke(FlashTierListSavedIndicator);
    }

    private void FlashTierListSavedIndicator()
    {
        if (!IsLoaded)
            return;

        _tierSavedFadeStoryboard?.Stop(TierListSavedIndicator);

        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1250))));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1600)), new KeySpline(0.2, 0.0, 0.4, 1.0)));

        Storyboard.SetTarget(anim, TierListSavedIndicator);
        Storyboard.SetTargetProperty(anim, new PropertyPath(OpacityProperty));

        var sb = new Storyboard();
        sb.Children.Add(anim);
        _tierSavedFadeStoryboard = sb;
        sb.Begin(TierListSavedIndicator, isControllable: true);
    }

    private void ExportRecapMarkdown_Click(object sender, RoutedEventArgs e)
    {
        ExportRecapRequested?.Invoke(this, e);
    }

    private void ExportAnnualPoster_Click(object sender, RoutedEventArgs e)
    {
        ExportAnnualPosterRequested?.Invoke(this, e);
    }

    private void OpenAnnualReplayDeck_Click(object sender, RoutedEventArgs e)
    {
        OpenAnnualReplayDeckRequested?.Invoke(this, e);
    }

    private void OpenSeasonalReplayDeck_Click(object sender, RoutedEventArgs e)
    {
        OpenSeasonalReplayDeckRequested?.Invoke(this, e);
    }

    private void CompareVs_Click(object sender, RoutedEventArgs e)
    {
        CompareVsRequested?.Invoke(this, e);
    }

    private void OnThisDayScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OnThisDayScreenshotThumbViewModel thumb })
            OnThisDayScreenshotRequested?.Invoke(this, thumb);
    }

    private void CopyTierListImage_Click(object sender, RoutedEventArgs e)
    {
        CopyTierListImageRequested?.Invoke(this, e);
    }

    private void ExportTierListPng_Click(object sender, RoutedEventArgs e)
    {
        ExportTierListPngRequested?.Invoke(this, e);
    }

    private void DeleteTierList_Click(object sender, RoutedEventArgs e)
    {
        DeleteTierListRequested?.Invoke(this, e);
    }

    private void NewTierList_Click(object sender, RoutedEventArgs e)
    {
        _isRenameListPopupMode = false;
        TierListNamePopupHeader.Text = "NEW TIER LIST";
        TierListNameConfirmButton.Content = "Create";
        TierListNameBox.Text = string.Empty;
        TierListNamePopup.PlacementTarget = NewTierListButton;
        TierListNamePopup.IsOpen = true;
        FocusTierListNameBox();
    }

    private void RenameTierList_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedTierList is null)
            return;

        _isRenameListPopupMode = true;
        TierListNamePopupHeader.Text = "RENAME TIER LIST";
        TierListNameConfirmButton.Content = "Save";
        TierListNameBox.Text = vm.SelectedTierList.Name;
        TierListNamePopup.PlacementTarget = RenameTierListButton;
        TierListNamePopup.IsOpen = true;
        FocusTierListNameBox();
    }

    private void FocusTierListNameBox()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            TierListNameBox.Focus();
            TierListNameBox.SelectAll();
        });
    }

    private void CloseTierListNamePopup_Click(object sender, RoutedEventArgs e)
    {
        TierListNamePopup.IsOpen = false;
    }

    private async void ConfirmTierListName_Click(object sender, RoutedEventArgs e)
    {
        await CommitTierListNamePopupAsync();
    }

    private async void TierListNameBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TierListNamePopup.IsOpen = false;
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await CommitTierListNamePopupAsync();
        }
    }

    private async Task CommitTierListNamePopupAsync()
    {
        var name = TierListNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            return;

        TierListNamePopup.IsOpen = false;
        if (DataContext is not MainViewModel vm)
            return;

        if (_isRenameListPopupMode)
            await vm.RenameSelectedTierListAsync(name);
        else
            await vm.CreateTierListAsync(name);
    }

    // Inline tier row label editing
    private void TierLabelBadge_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: TierRowViewModel row })
        {
            e.Handled = true;
            row.BeginEditLabel();
        }
    }

    private void TierLabelEditBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox textBox || e.NewValue is not true)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!textBox.IsVisible)
                return;

            textBox.Focus();
            Keyboard.Focus(textBox);
            textBox.SelectAll();
        });
    }

    private async void TierLabelEditBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: TierRowViewModel row } textBox)
            return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _suppressTierLabelSaveOnBlur = true;
            try
            {
                row.CancelEditLabel();
            }
            finally
            {
                _suppressTierLabelSaveOnBlur = false;
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _suppressTierLabelSaveOnBlur = true;
            try
            {
                if (DataContext is MainViewModel vm)
                    await vm.SaveTierRowLabelAsync(row, textBox.Text);
                else
                    row.CancelEditLabel();
            }
            finally
            {
                _suppressTierLabelSaveOnBlur = false;
            }
        }
    }

    private async void TierLabelEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressTierLabelSaveOnBlur)
            return;

        if (sender is not TextBox { DataContext: TierRowViewModel row } textBox || !row.IsEditingLabel)
            return;

        if (DataContext is MainViewModel vm)
            await vm.SaveTierRowLabelAsync(row, textBox.Text);
        else
            row.CancelEditLabel();
    }

    // Drag & Drop for Tier Tiles
    private void TierTile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TierGameTileViewModel tile })
        {
            _dragStartPoint = e.GetPosition(this);
            _pendingDragGameId = tile.GameId;
        }
    }

    private void TierTile_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _isDraggingTierTile || !_pendingDragGameId.HasValue)
            return;

        var currentPos = e.GetPosition(this);
        var diff = currentPos - _dragStartPoint;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is not DependencyObject source)
            return;

        var gameId = _pendingDragGameId.Value;
        _isDraggingTierTile = true;
        try
        {
            var data = new DataObject(TierDragFormat, gameId);
            DragDrop.DoDragDrop(source, data, DragDropEffects.Move);
        }
        finally
        {
            _isDraggingTierTile = false;
            _pendingDragGameId = null;
            ClearAllDropHighlights();
        }
    }

    private void TierRow_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(TierDragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Move;
        if (sender is FrameworkElement { DataContext: TierRowViewModel row })
            row.IsDropTarget = true;
        e.Handled = true;
    }

    private void TierRow_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TierDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void TierRow_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TierRowViewModel row })
            row.IsDropTarget = false;
    }

    private async void TierRow_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TierRowViewModel row })
            return;

        row.IsDropTarget = false;
        if (!e.Data.GetDataPresent(TierDragFormat) || DataContext is not MainViewModel vm)
            return;

        if (e.Data.GetData(TierDragFormat) is long gameId)
        {
            e.Handled = true;
            await vm.MoveGameToTierAsync(gameId, row.Key);
        }
    }

    private void TierTile_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TierDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void TierTile_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TierGameTileViewModel targetTile } ||
            string.IsNullOrEmpty(targetTile.TierKey))
        {
            return;
        }

        ClearAllDropHighlights();
        if (!e.Data.GetDataPresent(TierDragFormat) || DataContext is not MainViewModel vm)
            return;

        if (e.Data.GetData(TierDragFormat) is long draggedGameId)
        {
            e.Handled = true;
            await vm.MoveGameToTierAsync(draggedGameId, targetTile.TierKey, insertBeforeGameId: targetTile.GameId);
        }
    }

    private void UnrankedPool_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(TierDragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Move;
        UnrankedPoolDropBorder.BorderBrush = (Brush)FindResource("AccentPrimaryBrush");
        e.Handled = true;
    }

    private void UnrankedPool_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TierDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void UnrankedPool_DragLeave(object sender, DragEventArgs e)
    {
        UnrankedPoolDropBorder.BorderBrush = (Brush)FindResource("BorderSubtleBrush");
    }

    private async void UnrankedPool_Drop(object sender, DragEventArgs e)
    {
        UnrankedPoolDropBorder.BorderBrush = (Brush)FindResource("BorderSubtleBrush");
        if (!e.Data.GetDataPresent(TierDragFormat) || DataContext is not MainViewModel vm)
            return;

        if (e.Data.GetData(TierDragFormat) is long gameId)
        {
            e.Handled = true;
            await vm.UnrankGameFromTierAsync(gameId);
        }
    }

    private void ClearAllDropHighlights()
    {
        if (DataContext is MainViewModel vm)
        {
            foreach (var row in vm.TierRows)
                row.IsDropTarget = false;
        }

        if (UnrankedPoolDropBorder is not null)
            UnrankedPoolDropBorder.BorderBrush = (Brush)FindResource("BorderSubtleBrush");
    }

    // Quick-Assign Right-Click ContextMenu for Tier & Unranked Tiles
    private void TierTile_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TierGameTileViewModel tile } target ||
            DataContext is not MainViewModel vm)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu
        {
            PlacementTarget = target,
            Placement = PlacementMode.MousePoint
        };

        foreach (var row in vm.TierRows)
        {
            var tierKey = row.Key;
            var isCurrent = string.Equals(tile.TierKey, tierKey, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem
            {
                Header = row.MoveMenuHeader,
                IsEnabled = !isCurrent
            };
            item.Click += async (_, _) => await vm.MoveGameToTierAsync(tile.GameId, tierKey);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        var unrankItem = new MenuItem
        {
            Header = "Remove from Tier (Unranked)",
            IsEnabled = tile.IsRanked
        };
        unrankItem.Click += async (_, _) => await vm.UnrankGameFromTierAsync(tile.GameId);
        menu.Items.Add(unrankItem);

        var openDossierItem = new MenuItem
        {
            Header = "Open Game Dossier"
        };
        openDossierItem.Click += (_, _) => vm.JumpToGame(tile.GameId);
        menu.Items.Add(openDossierItem);

        menu.IsOpen = true;
    }
}

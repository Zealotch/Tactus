using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Tactus.UI.ViewModels;

namespace Tactus.UI.Views.Controls;

public partial class GameDossierView : UserControl
{
    public GameDossierView()
    {
        InitializeComponent();
    }

    public UIElement DossierPanel => GameDossierPanel;

    public event RoutedEventHandler? LaunchGameRequested;
    public event RoutedEventHandler? DiscardActiveSessionRequested;
    public event RoutedEventHandler? SetCustomIconRequested;
    public event RoutedEventHandler? EditRuleRequested;
    public event RoutedEventHandler? RelocateFolderRequested;
    public event RoutedEventHandler? ExportGameCardRequested;
    public event RoutedEventHandler? MergeIntoRequested;
    public event RoutedEventHandler? DeleteGameRequested;
    public event RoutedEventHandler? LogManualSessionRequested;
    public event EventHandler<SessionItemViewModel>? MergeSessionRequested;
    public event EventHandler<SessionItemViewModel>? TrimSplitSessionRequested;
    public event EventHandler<SessionItemViewModel>? EditSessionRequested;
    public event EventHandler<SessionItemViewModel>? DeleteSessionRequested;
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

    private void ExportGameCard_Click(object sender, RoutedEventArgs e) =>
        ExportGameCardRequested?.Invoke(this, e);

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

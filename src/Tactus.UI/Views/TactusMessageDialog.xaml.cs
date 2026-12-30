using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Tactus.UI.Views;

public enum TactusDialogKind
{
    Info,
    Warning,
    Error,
    Confirm
}

public partial class TactusMessageDialog : Window
{
    private readonly bool _focusCancelOnLoad;

    public TactusMessageDialog(
        TactusDialogKind kind,
        string title,
        string message,
        string primaryText = "OK",
        string? cancelText = null,
        bool isDestructive = false)
    {
        InitializeComponent();

        Title = title;
        TitleHeaderText.Text = title.ToUpperInvariant();
        MessageText.Text = message;

        PrimaryButton.Content = primaryText;

        var hasCancel = kind == TactusDialogKind.Confirm || !string.IsNullOrWhiteSpace(cancelText);
        if (hasCancel)
        {
            CancelButton.Content = string.IsNullOrWhiteSpace(cancelText) ? "Cancel" : cancelText;
            CancelButton.Visibility = Visibility.Visible;
            CancelButton.IsCancel = true;
        }
        else
        {
            CancelButton.Visibility = Visibility.Collapsed;
        }

        if (isDestructive)
        {
            PrimaryButton.Style = (Style)Resources["DestructiveConfirmButtonStyle"];
            PrimaryButton.IsDefault = false;
            _focusCancelOnLoad = hasCancel;
        }
        else
        {
            PrimaryButton.Style = (Style)FindResource("PrimaryButtonStyle");
            PrimaryButton.IsDefault = true;
            _focusCancelOnLoad = false;
        }

        ApplyKindVisual(kind, isDestructive);
    }

    private void ApplyKindVisual(TactusDialogKind kind, bool isDestructive)
    {
        if (isDestructive || kind == TactusDialogKind.Error)
        {
            KindGlyphText.Text = "!";
            var brush = isDestructive
                ? new SolidColorBrush(Color.FromRgb(0xC8, 0x4B, 0x31))
                : (Brush)FindResource("SignalDangerBrush");
            KindGlyphText.Foreground = brush;
            KindBadgeBorder.BorderBrush = brush;
            return;
        }

        if (kind == TactusDialogKind.Warning)
        {
            KindGlyphText.Text = "!";
            var brush = (Brush)FindResource("SignalWarnBrush");
            KindGlyphText.Foreground = brush;
            KindBadgeBorder.BorderBrush = brush;
            return;
        }

        KindGlyphText.Text = kind == TactusDialogKind.Confirm ? "?" : "i";
        var accent = (Brush)FindResource("AccentPrimaryBrush");
        KindGlyphText.Foreground = accent;
        KindBadgeBorder.BorderBrush = accent;
    }

    public static void ShowInfo(Window? owner, string title, string message)
    {
        var dialog = CreateOwned(owner, TactusDialogKind.Info, title, message, primaryText: "OK");
        dialog.ShowDialog();
    }

    public static void ShowWarning(Window? owner, string title, string message)
    {
        var dialog = CreateOwned(owner, TactusDialogKind.Warning, title, message, primaryText: "OK");
        dialog.ShowDialog();
    }

    public static void ShowError(Window? owner, string title, string message)
    {
        var dialog = CreateOwned(owner, TactusDialogKind.Error, title, message, primaryText: "OK");
        dialog.ShowDialog();
    }

    public static bool ShowConfirm(
        Window? owner,
        string title,
        string message,
        string confirmText = "Confirm",
        string cancelText = "Cancel",
        bool isDestructive = false)
    {
        var dialog = CreateOwned(owner, TactusDialogKind.Confirm, title, message, confirmText, cancelText, isDestructive);
        return dialog.ShowDialog() == true;
    }

    private static TactusMessageDialog CreateOwned(
        Window? owner,
        TactusDialogKind kind,
        string title,
        string message,
        string primaryText,
        string? cancelText = null,
        bool isDestructive = false)
    {
        var dialog = new TactusMessageDialog(kind, title, message, primaryText, cancelText, isDestructive);
        if (owner is not null && owner.IsLoaded)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_focusCancelOnLoad && CancelButton.Visibility == Visibility.Visible)
            CancelButton.Focus();
        else
            PrimaryButton.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}

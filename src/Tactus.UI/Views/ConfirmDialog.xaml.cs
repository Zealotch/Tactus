using System.Windows;

namespace Tactus.UI.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(
        string title,
        string message,
        string? detail = null,
        string confirmText = "Confirm",
        bool isDestructive = false)
    {
        InitializeComponent();
        Title = title;
        TitleHeaderText.Text = title.ToUpperInvariant();
        MessageText.Text = message;

        if (!string.IsNullOrWhiteSpace(detail))
        {
            DetailText.Text = detail;
            DetailBorder.Visibility = Visibility.Visible;
        }

        ConfirmButton.Content = confirmText;
        ConfirmButton.Style = (Style)FindResource(isDestructive ? "DangerButtonStyle" : "PrimaryButtonStyle");
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}

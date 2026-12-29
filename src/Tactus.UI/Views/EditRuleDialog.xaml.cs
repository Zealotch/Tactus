using System.IO;
using System.Windows;
using Microsoft.Win32;
using Tactus.Core;

namespace Tactus.UI.Views;

public partial class EditRuleDialog : Window
{
    public EditRuleDialog(string? exePath, string exeName, string? titleRegex)
    {
        InitializeComponent();
        ExePathBox.Text = exePath ?? string.Empty;
        ExeNameBox.Text = exeName;
        TitleRegexBox.Text = titleRegex ?? string.Empty;
    }

    public string? ResultExePath { get; private set; }
    public string ResultExeName { get; private set; } = string.Empty;
    public string? ResultTitleRegex { get; private set; }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Executable",
            Filter = "Executables (*.exe)|*.exe|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
            ExePathBox.Text = dialog.FileName;
    }

    private void ExePathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        var path = ExePathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(path))
        {
            var fileName = Path.GetFileName(path);
            if (!string.IsNullOrWhiteSpace(fileName))
                ExeNameBox.Text = fileName.ToLowerInvariant();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var exePath = string.IsNullOrWhiteSpace(ExePathBox.Text) ? null : ExePathBox.Text.Trim();
        var exeName = ExeNameBox.Text.Trim();
        var titleRegex = string.IsNullOrWhiteSpace(TitleRegexBox.Text) ? null : TitleRegexBox.Text;

        if (exePath is null && titleRegex is null)
        {
            ShowError("Specify either an Executable Path or a Title Regex.");
            return;
        }

        if (titleRegex is not null)
        {
            if (string.IsNullOrWhiteSpace(exeName))
            {
                ShowError("Executable Name is required when using Title Regex.");
                return;
            }

            try
            {
                RegexValidator.Validate(titleRegex);
            }
            catch (ArgumentException ex)
            {
                ShowError($"Invalid regex: {ex.Message}");
                return;
            }
        }
        else if (string.IsNullOrWhiteSpace(exeName) && exePath is not null)
        {
            exeName = Path.GetFileName(exePath);
        }

        ResultExePath = exePath;
        ResultExeName = exeName;
        ResultTitleRegex = titleRegex;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}

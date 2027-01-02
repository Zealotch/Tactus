using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.Views;

public partial class AdjustPlaytimeDialog : Window
{
    private readonly long _recordedSeconds;
    private readonly long _currentManualOffsetSeconds;
    private bool _isAddPriorMode;

    public AdjustPlaytimeDialog(string gameDisplayName, long recordedSeconds, long currentManualOffsetSeconds)
    {
        InitializeComponent();
        _recordedSeconds = Math.Max(0, recordedSeconds);
        _currentManualOffsetSeconds = Math.Max(0, currentManualOffsetSeconds);

        GameTitleText.Text = gameDisplayName;
        var priorPart = _currentManualOffsetSeconds > 0
            ? $"  •  PRIOR {Formatters.FormatDuration(_currentManualOffsetSeconds)}"
            : string.Empty;
        CurrentSummaryText.Text = $"REC {Formatters.FormatDuration(_recordedSeconds)}{priorPart}";

        ConfigureMode();
    }

    public long ResultManualOffsetSeconds { get; private set; }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        HoursBox.Focus();
        HoursBox.SelectAll();
    }

    private void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;

        _isAddPriorMode = string.Equals(tag, "AddPrior", StringComparison.Ordinal);
        ConfigureMode();
        HoursBox.Focus();
        HoursBox.SelectAll();
    }

    private void ConfigureMode()
    {
        ErrorText.Visibility = Visibility.Collapsed;
        ErrorText.Text = string.Empty;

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
            HintText.Text = "Add prior playtime onto existing prior hours (e.g. console or earlier run).";
            HoursBox.Text = "0";
            MinutesBox.Text = "0";
        }
        else
        {
            var currentTotal = _recordedSeconds + _currentManualOffsetSeconds;
            HintText.Text = "Enter target total playtime (computes Prior = Total − Recorded).";
            HoursBox.Text = (currentTotal / 3600).ToString(CultureInfo.InvariantCulture);
            MinutesBox.Text = ((currentTotal % 3600) / 60).ToString(CultureInfo.InvariantCulture);
        }

        ResetPriorButton.Visibility = _currentManualOffsetSeconds > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryApply();
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => TryApply();

    private void TryApply()
    {
        if (!long.TryParse(HoursBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) ||
            !long.TryParse(MinutesBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            ErrorText.Text = "Enter whole numbers for hours and minutes (0–59).";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var result = _isAddPriorMode
            ? PlaytimeOffsetCalculator.ComputeAddPrior(_currentManualOffsetSeconds, hours, minutes)
            : PlaytimeOffsetCalculator.ComputeSetTotal(_recordedSeconds, hours, minutes);

        if (!result.IsValid)
        {
            ErrorText.Text = result.ErrorMessage ?? "Invalid playtime value.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        ResultManualOffsetSeconds = result.NewManualOffsetSeconds;
        DialogResult = true;
    }

    private void ResetPrior_Click(object sender, RoutedEventArgs e)
    {
        ResultManualOffsetSeconds = 0;
        DialogResult = true;
    }
}

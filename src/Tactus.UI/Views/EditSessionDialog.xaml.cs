using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.Views;

public partial class EditSessionDialog : Window
{
    private bool _updatingBoxes;

    public EditSessionDialog(string gameDisplayName, string startedText, long originalDurationSeconds, string? originalNote = null)
    {
        InitializeComponent();
        GameNameText.Text = gameDisplayName;
        StartedText.Text = startedText;
        OriginalDurationText.Text = Formatters.FormatLiveSessionDuration(originalDurationSeconds);
        NoteBox.Text = originalNote ?? string.Empty;

        SetBoxesFromSeconds(originalDurationSeconds);
        UpdateQuickTrimButtons();
    }

    public long ResultDurationSeconds { get; private set; }
    public string? ResultNote { get; private set; }

    private void SetBoxesFromSeconds(long totalSeconds)
    {
        var clamped = Math.Max(0, totalSeconds);
        _updatingBoxes = true;
        try
        {
            HoursBox.Text = (clamped / 3600).ToString(CultureInfo.InvariantCulture);
            MinutesBox.Text = ((clamped % 3600) / 60).ToString(CultureInfo.InvariantCulture);
            SecondsBox.Text = (clamped % 60).ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _updatingBoxes = false;
        }
    }

    private bool TryParseCurrentSeconds(out long totalSeconds, out string? error)
    {
        totalSeconds = 0;
        error = null;

        if (!long.TryParse(HoursBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !long.TryParse(MinutesBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
            !long.TryParse(SecondsBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            error = "Hours, minutes, and seconds must be non-negative whole numbers.";
            return false;
        }

        if (hours > 24 || minutes > 59 || seconds > 59)
        {
            error = "Hours must be 0–24, minutes 0–59, and seconds 0–59.";
            return false;
        }

        totalSeconds = (hours * 3600L) + (minutes * 60L) + seconds;
        if (totalSeconds <= 0)
        {
            error = "Duration must be at least 1 second.";
            return false;
        }

        if (totalSeconds > TactusDb.MaxManualSessionDurationSeconds)
        {
            error = "Duration cannot exceed 24 hours (86,400 seconds).";
            return false;
        }

        return true;
    }

    private void UpdateQuickTrimButtons()
    {
        if (Trim15Button is null || Trim30Button is null || Trim60Button is null)
            return;

        var valid = TryParseCurrentSeconds(out var currentSeconds, out _);
        Trim15Button.IsEnabled = valid && currentSeconds > 900;
        Trim30Button.IsEnabled = valid && currentSeconds > 1800;
        Trim60Button.IsEnabled = valid && currentSeconds > 3600;
    }

    private void DurationBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingBoxes)
            return;

        ErrorText.Visibility = Visibility.Collapsed;
        UpdateQuickTrimButtons();
    }

    private void ApplyTrim(long subtractSeconds)
    {
        if (!TryParseCurrentSeconds(out var currentSeconds, out _))
            return;

        var updated = currentSeconds - subtractSeconds;
        if (updated <= 0)
            return;

        SetBoxesFromSeconds(updated);
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateQuickTrimButtons();
    }

    private void Trim15_Click(object sender, RoutedEventArgs e) => ApplyTrim(900);
    private void Trim30_Click(object sender, RoutedEventArgs e) => ApplyTrim(1800);
    private void Trim60_Click(object sender, RoutedEventArgs e) => ApplyTrim(3600);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseCurrentSeconds(out var totalSeconds, out var error))
        {
            ErrorText.Text = error ?? "Invalid duration.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var trimmedNote = NoteBox.Text.Trim();
        ResultDurationSeconds = totalSeconds;
        ResultNote = string.IsNullOrWhiteSpace(trimmedNote) ? null : trimmedNote;
        DialogResult = true;
    }
}

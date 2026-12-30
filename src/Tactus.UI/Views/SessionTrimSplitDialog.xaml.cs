using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Tactus.UI.Services;

namespace Tactus.UI.Views;

public enum SessionTrimSplitAction
{
    None,
    Trim,
    Split
}

public partial class SessionTrimSplitDialog : Window
{
    private readonly long _originalDurationSeconds;
    private readonly DateTimeOffset _startedAtUtc;
    private bool _updatingSplitControls;

    public SessionTrimSplitDialog(string gameDisplayName, DateTimeOffset startedAtUtc, long originalDurationSeconds)
    {
        InitializeComponent();
        _originalDurationSeconds = Math.Max(0, originalDurationSeconds);
        _startedAtUtc = startedAtUtc;

        GameNameText.Text = gameDisplayName;
        StartedText.Text = Formatters.FormatLocalDateTime(startedAtUtc);
        OriginalDurationText.Text = Formatters.FormatLiveSessionDuration(_originalDurationSeconds);
        TrimBeforeText.Text = Formatters.FormatLiveSessionDuration(_originalDurationSeconds);

        var defaultTrimSeconds = _originalDurationSeconds > 300 ? 300 : (_originalDurationSeconds > 60 ? 60 : (_originalDurationSeconds > 1 ? 1 : 0));
        TrimMinutesBox.Text = (defaultTrimSeconds / 60).ToString(CultureInfo.InvariantCulture);
        TrimSecondsBox.Text = (defaultTrimSeconds % 60).ToString(CultureInfo.InvariantCulture);

        QuickTrim5Btn.IsEnabled = _originalDurationSeconds > 300;
        QuickTrim15Btn.IsEnabled = _originalDurationSeconds > 900;
        QuickTrim30Btn.IsEnabled = _originalDurationSeconds > 1800;
        QuickTrim60Btn.IsEnabled = _originalDurationSeconds > 3600;

        if (_originalDurationSeconds < 2)
        {
            SplitTooShortText.Visibility = Visibility.Visible;
            SplitControlsPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            var maxSplit = (int)Math.Min(int.MaxValue, _originalDurationSeconds - 1);
            SplitSlider.Minimum = 1;
            SplitSlider.Maximum = maxSplit;
            var midpoint = Math.Max(1, maxSplit / 2);
            SetSplitValue(midpoint);
        }

        UpdateTrimPreview();
        UpdateSplitPreview();
        UpdateConfirmButtonState();
    }

    public SessionTrimSplitAction ChosenAction { get; private set; } = SessionTrimSplitAction.None;
    public int TrimSeconds { get; private set; }
    public int SplitFirstPartSeconds { get; private set; }

    private bool IsTrimTabSelected => ModeTabs.SelectedIndex == 0;

    private bool TryParseTrimSeconds(out int trimSeconds, out string? error)
    {
        trimSeconds = 0;
        error = null;

        if (!int.TryParse(TrimMinutesBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ||
            !int.TryParse(TrimSecondsBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var secs))
        {
            error = "Minutes and seconds must be non-negative whole numbers.";
            return false;
        }

        if (secs > 59)
        {
            error = "Seconds must be 0–59.";
            return false;
        }

        long total = ((long)mins * 60L) + secs;
        if (total <= 0)
        {
            error = "Trim amount must be at least 1 second.";
            return false;
        }

        if (total >= _originalDurationSeconds || total > int.MaxValue)
        {
            error = "Trim amount must leave at least 1 second of playtime.";
            return false;
        }

        trimSeconds = (int)total;
        return true;
    }

    private bool TryParseSplitSeconds(out int firstPartSeconds, out string? error)
    {
        firstPartSeconds = 0;
        error = null;

        if (_originalDurationSeconds < 2)
        {
            error = "Session must be at least 2 seconds long to split.";
            return false;
        }

        if (!int.TryParse(SplitHoursBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hrs) ||
            !int.TryParse(SplitMinutesBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var mins) ||
            !int.TryParse(SplitSecondsBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var secs))
        {
            error = "Hours, minutes, and seconds must be non-negative whole numbers.";
            return false;
        }

        if (mins > 59 || secs > 59)
        {
            error = "Minutes and seconds must be 0–59.";
            return false;
        }

        long total = ((long)hrs * 3600L) + ((long)mins * 60L) + secs;
        if (total < 1 || total >= _originalDurationSeconds || total > int.MaxValue)
        {
            error = $"Split point must be between 1s and {Formatters.FormatLiveSessionDuration(_originalDurationSeconds - 1)}.";
            return false;
        }

        firstPartSeconds = (int)total;
        return true;
    }

    private void SetSplitValue(int firstPartSeconds)
    {
        _updatingSplitControls = true;
        try
        {
            var clamped = Math.Clamp(firstPartSeconds, 1, (int)Math.Min(int.MaxValue, Math.Max(1, _originalDurationSeconds - 1)));
            SplitSlider.Value = clamped;
            SplitHoursBox.Text = (clamped / 3600).ToString(CultureInfo.InvariantCulture);
            SplitMinutesBox.Text = ((clamped % 3600) / 60).ToString(CultureInfo.InvariantCulture);
            SplitSecondsBox.Text = (clamped % 60).ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _updatingSplitControls = false;
        }
    }

    private void UpdateTrimPreview()
    {
        if (TrimAfterText is null)
            return;

        if (TryParseTrimSeconds(out var trimSec, out var err))
        {
            TrimAfterText.Text = Formatters.FormatLiveSessionDuration(_originalDurationSeconds - trimSec);
            if (IsTrimTabSelected)
                HideError();
        }
        else
        {
            TrimAfterText.Text = "—";
            if (IsTrimTabSelected && err is not null)
                ShowError(err);
        }
    }

    private void UpdateSplitPreview()
    {
        if (SplitPart1DurationText is null || _originalDurationSeconds < 2)
            return;

        if (TryParseSplitSeconds(out var part1Sec, out var err))
        {
            var part2Sec = _originalDurationSeconds - part1Sec;
            SplitPart1DurationText.Text = Formatters.FormatLiveSessionDuration(part1Sec);
            SplitPart1StartText.Text = Formatters.FormatLocalDateTime(_startedAtUtc);
            SplitPart2DurationText.Text = Formatters.FormatLiveSessionDuration(part2Sec);
            SplitPart2StartText.Text = Formatters.FormatLocalDateTime(_startedAtUtc.AddSeconds(part1Sec));
            if (!IsTrimTabSelected)
                HideError();
        }
        else
        {
            SplitPart1DurationText.Text = "—";
            SplitPart2DurationText.Text = "—";
            if (!IsTrimTabSelected && err is not null)
                ShowError(err);
        }
    }

    private void UpdateConfirmButtonState()
    {
        if (ConfirmButton is null)
            return;

        if (IsTrimTabSelected)
        {
            ConfirmButton.Content = "Apply Trim";
            ConfirmButton.IsEnabled = TryParseTrimSeconds(out _, out _);
        }
        else
        {
            ConfirmButton.Content = "Split Session";
            ConfirmButton.IsEnabled = TryParseSplitSeconds(out _, out _);
        }
    }

    private void ShowError(string message)
    {
        if (ErrorText is null)
            return;
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        if (ErrorText is null)
            return;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void ModeTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        HideError();
        if (IsTrimTabSelected)
            UpdateTrimPreview();
        else
            UpdateSplitPreview();
        UpdateConfirmButtonState();
    }

    private void TrimInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
            return;

        UpdateTrimPreview();
        UpdateConfirmButtonState();
    }

    private void QuickTrim_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw } || !int.TryParse(raw, CultureInfo.InvariantCulture, out var seconds))
            return;

        TrimMinutesBox.Text = (seconds / 60).ToString(CultureInfo.InvariantCulture);
        TrimSecondsBox.Text = (seconds % 60).ToString(CultureInfo.InvariantCulture);
        UpdateTrimPreview();
        UpdateConfirmButtonState();
    }

    private void SplitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSplitControls || !IsLoaded)
            return;

        SetSplitValue((int)Math.Round(e.NewValue));
        UpdateSplitPreview();
        UpdateConfirmButtonState();
    }

    private void SplitInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updatingSplitControls || !IsLoaded)
            return;

        if (TryParseSplitSeconds(out var firstPart, out _))
        {
            _updatingSplitControls = true;
            try
            {
                SplitSlider.Value = firstPart;
            }
            finally
            {
                _updatingSplitControls = false;
            }
        }

        UpdateSplitPreview();
        UpdateConfirmButtonState();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (IsTrimTabSelected)
        {
            if (!TryParseTrimSeconds(out var trimSec, out var err))
            {
                ShowError(err ?? "Invalid trim amount.");
                return;
            }

            ChosenAction = SessionTrimSplitAction.Trim;
            TrimSeconds = trimSec;
            DialogResult = true;
        }
        else
        {
            if (!TryParseSplitSeconds(out var firstPartSec, out var err))
            {
                ShowError(err ?? "Invalid split point.");
                return;
            }

            ChosenAction = SessionTrimSplitAction.Split;
            SplitFirstPartSeconds = firstPartSec;
            DialogResult = true;
        }
    }
}

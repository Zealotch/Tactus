using System.Globalization;
using System.Windows;
using Tactus.Core;

namespace Tactus.UI.Views;

public partial class AddManualSessionDialog : Window
{
    private static readonly string[] TimeFormats = ["HH:mm", "H:mm"];

    public AddManualSessionDialog(string gameDisplayName)
    {
        InitializeComponent();
        GameNameText.Text = gameDisplayName;

        var nowLocal = DateTime.Now;
        DateBox.Text = nowLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        TimeBox.Text = nowLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        HoursBox.Text = "0";
        MinutesBox.Text = "30";
    }

    public DateTimeOffset ResultStartedAt { get; private set; }
    public long ResultDurationSeconds { get; private set; }
    public string? ResultNote { get; private set; }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!DateOnly.TryParseExact(DateBox.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            ShowError("Invalid date. Use YYYY-MM-DD format (e.g. 2026-12-30).");
            return;
        }

        if (!TimeOnly.TryParseExact(TimeBox.Text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            ShowError("Invalid start time. Use 24-hour HH:mm format (e.g. 19:30).");
            return;
        }

        if (!int.TryParse(HoursBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(MinutesBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            ShowError("Hours and minutes must be whole non-negative numbers.");
            return;
        }

        if (hours > 24 || minutes > 59)
        {
            ShowError("Hours must be 0–24 and minutes must be 0–59.");
            return;
        }

        var durationSeconds = (hours * 3600L) + (minutes * 60L);
        if (durationSeconds <= 0)
        {
            ShowError("Duration must be greater than 0 minutes.");
            return;
        }

        if (durationSeconds > TactusDb.MaxManualSessionDurationSeconds)
        {
            ShowError("Duration cannot exceed 24 hours per session.");
            return;
        }

        var localStartUnspecified = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (TimeZoneInfo.Local.IsInvalidTime(localStartUnspecified))
        {
            ShowError("Start time falls inside a Daylight Saving Time gap and does not exist locally. Choose another time.");
            return;
        }

        var localEndUnspecified = localStartUnspecified.AddSeconds(durationSeconds);
        if (TimeZoneInfo.Local.IsInvalidTime(localEndUnspecified))
        {
            ShowError("Computed end time falls inside a Daylight Saving Time gap. Adjust the start time or duration.");
            return;
        }

        DateTimeOffset startedAt;
        try
        {
            var startOffset = TimeZoneInfo.Local.GetUtcOffset(localStartUnspecified);
            startedAt = new DateTimeOffset(localStartUnspecified, startOffset);
        }
        catch (ArgumentException)
        {
            ShowError("Invalid local date/time combination.");
            return;
        }

        if (startedAt.ToUniversalTime() > DateTimeOffset.UtcNow.Add(TactusDb.ManualSessionFutureTolerance))
        {
            ShowError("Start time cannot be in the future.");
            return;
        }

        var trimmedNote = NoteBox.Text.Trim();
        ResultStartedAt = startedAt;
        ResultDurationSeconds = durationSeconds;
        ResultNote = string.IsNullOrWhiteSpace(trimmedNote) ? null : trimmedNote;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Tactus.UI.Helpers;

public static class IsoDatePickerBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(IsoDatePickerBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DatePicker dp)
            return;

        if ((bool)e.NewValue)
        {
            dp.Loaded += OnLoaded;
            dp.SelectedDateChanged += OnSelectedDateChanged;
            dp.CalendarClosed += OnCalendarClosed;
            dp.DateValidationError += OnDateValidationError;
            dp.LostKeyboardFocus += OnLostKeyboardFocus;
            dp.PreviewKeyDown += OnPreviewKeyDown;
        }
        else
        {
            dp.Loaded -= OnLoaded;
            dp.SelectedDateChanged -= OnSelectedDateChanged;
            dp.CalendarClosed -= OnCalendarClosed;
            dp.DateValidationError -= OnDateValidationError;
            dp.LostKeyboardFocus -= OnLostKeyboardFocus;
            dp.PreviewKeyDown -= OnPreviewKeyDown;
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is DatePicker dp)
            ScheduleFormat(dp);
    }

    private static void OnSelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is DatePicker dp)
            ScheduleFormat(dp);
    }

    private static void OnCalendarClosed(object sender, RoutedEventArgs e)
    {
        if (sender is DatePicker dp)
            ScheduleFormat(dp);
    }

    private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DatePicker dp && !dp.IsKeyboardFocusWithin)
        {
            TryCommitIsoText(dp);
            ScheduleFormat(dp);
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is DatePicker dp)
        {
            if (TryCommitIsoText(dp))
            {
                ScheduleFormat(dp);
                e.Handled = true;
            }
        }
    }

    private static void OnDateValidationError(object? sender, DatePickerDateValidationErrorEventArgs e)
    {
        if (sender is not DatePicker dp)
            return;

        if (DateTime.TryParseExact(
            e.Text?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed))
        {
            dp.SelectedDate = parsed;
            e.ThrowException = false;
            ScheduleFormat(dp);
        }
    }

    private static bool TryCommitIsoText(DatePicker dp)
    {
        dp.ApplyTemplate();
        if (dp.Template?.FindName("PART_TextBox", dp) is not DatePickerTextBox tb)
            return false;

        var raw = tb.Text?.Trim();
        if (string.IsNullOrEmpty(raw))
            return false;

        if (DateTime.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            if (dp.SelectedDate?.Date != parsed.Date)
                dp.SelectedDate = parsed;
            return true;
        }

        return false;
    }

    private static void ScheduleFormat(DatePicker dp)
    {
        dp.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!dp.IsLoaded)
                return;

            dp.ApplyTemplate();
            if (dp.Template?.FindName("PART_TextBox", dp) is not DatePickerTextBox tb)
                return;

            if (dp.SelectedDate is { } dt)
            {
                var iso = dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (!string.Equals(tb.Text, iso, StringComparison.Ordinal))
                    tb.Text = iso;
            }
        });
    }
}

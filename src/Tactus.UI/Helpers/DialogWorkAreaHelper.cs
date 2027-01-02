using System.Windows;

namespace Tactus.UI.Helpers;

public static class DialogWorkAreaHelper
{
    public static readonly DependencyProperty ClampToWorkAreaProperty =
        DependencyProperty.RegisterAttached(
            "ClampToWorkArea",
            typeof(bool),
            typeof(DialogWorkAreaHelper),
            new PropertyMetadata(false, OnClampToWorkAreaChanged));

    public static bool GetClampToWorkArea(DependencyObject obj) => (bool)obj.GetValue(ClampToWorkAreaProperty);
    public static void SetClampToWorkArea(DependencyObject obj, bool value) => obj.SetValue(ClampToWorkAreaProperty, value);

    private static void OnClampToWorkAreaChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window)
            return;

        if ((bool)e.NewValue)
        {
            ApplyClamp(window);
            window.SourceInitialized += OnWindowHook;
            window.Loaded += OnWindowLoaded;
        }
        else
        {
            window.SourceInitialized -= OnWindowHook;
            window.Loaded -= OnWindowLoaded;
        }
    }

    private static void OnWindowHook(object? sender, EventArgs e)
    {
        if (sender is Window w)
            ApplyClamp(w);
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window w)
            ApplyClamp(w);
    }

    public static void ApplyClamp(Window window)
    {
        var workArea = SystemParameters.WorkArea;
        if (workArea.Height > 0)
            window.MaxHeight = Math.Max(360.0, workArea.Height - 24.0);
        if (workArea.Width > 0)
            window.MaxWidth = Math.Max(360.0, workArea.Width - 24.0);
    }
}

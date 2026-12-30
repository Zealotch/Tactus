using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.Views;

public partial class DiagnosticsDialog : Window
{
    private readonly DaemonBridge _daemonBridge;
    private readonly string _errorLogPath;
    private readonly string _plainReport;

    public DiagnosticsDialog(TactusDb db, DaemonBridge daemonBridge)
    {
        InitializeComponent();
        _daemonBridge = daemonBridge;

        var dbDiag = db.GetDatabaseDiagnostics();
        var runtime = daemonBridge.GetDaemonRuntimeInfo();
        _errorLogPath = runtime.ErrorLogPath;

        DaemonStatusValue.Text = runtime.IsRunning ? "Live" : "Stopped";
        DaemonStatusValue.Foreground = (Brush)FindResource(runtime.IsRunning ? "SignalLiveBrush" : "SignalWarnBrush");
        DaemonPidValue.Text = runtime.ProcessId.HasValue ? runtime.ProcessId.Value.ToString(CultureInfo.InvariantCulture) : "—";
        DaemonMemoryValue.Text = runtime.PrivateMemoryBytes.HasValue
            ? $"{(runtime.PrivateMemoryBytes.Value / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture)} MB"
            : "—";
        DaemonUptimeValue.Text = runtime.Uptime.HasValue ? Formatters.FormatUptime(runtime.Uptime.Value) : "—";
        DaemonStartupValue.Text = runtime.IsWindowsStartupEnabled ? "Enabled" : "Disabled";

        DbSizeValue.Text = Formatters.FormatBytes(dbDiag.DatabaseSizeBytes);
        WalShmValue.Text = $"{Formatters.FormatBytes(dbDiag.WalSizeBytes)} / {Formatters.FormatBytes(dbDiag.ShmSizeBytes)}";
        SchemaVersionValue.Text = $"v{dbDiag.SchemaVersion}";
        JournalModeValue.Text = dbDiag.JournalMode.ToUpperInvariant();
        DataDirValue.Text = runtime.DataDirectory;

        TotalGamesValue.Text = dbDiag.TotalGames.ToString(CultureInfo.InvariantCulture);
        ActiveTrackedValue.Text = dbDiag.ActiveTrackedGames.ToString(CultureInfo.InvariantCulture);
        PausedGamesValue.Text = dbDiag.PausedGames.ToString(CultureInfo.InvariantCulture);
        HiddenGamesValue.Text = dbDiag.HiddenGames.ToString(CultureInfo.InvariantCulture);
        TotalSessionsValue.Text = dbDiag.TotalSessions.ToString(CultureInfo.InvariantCulture);
        OpenSessionsValue.Text = dbDiag.OpenSessions.ToString(CultureInfo.InvariantCulture);

        if (runtime.ErrorLogExists)
        {
            ErrorLogStatusValue.Text = $"{Formatters.FormatBytes(runtime.ErrorLogSizeBytes)}  •  Modified {Formatters.FormatLocalDateTime(runtime.ErrorLogLastModifiedUtc)}";
            ErrorLogStatusValue.Foreground = (Brush)FindResource("SignalWarnBrush");
            OpenLogButton.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorLogStatusValue.Text = "Clean / None";
            ErrorLogStatusValue.Foreground = (Brush)FindResource("SignalLiveBrush");
            OpenLogButton.Visibility = Visibility.Collapsed;
        }

        _plainReport = BuildPlainReport(dbDiag, runtime);
    }

    private static string BuildPlainReport(DatabaseDiagnostics dbDiag, DaemonRuntimeInfo runtime)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Tactus Diagnostics Report");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();
        sb.AppendLine("[Daemon]");
        sb.AppendLine($"Status: {(runtime.IsRunning ? "Live" : "Stopped")}");
        sb.AppendLine($"PID: {(runtime.ProcessId.HasValue ? runtime.ProcessId.Value.ToString(CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Private Memory: {(runtime.PrivateMemoryBytes.HasValue ? $"{runtime.PrivateMemoryBytes.Value / (1024.0 * 1024.0):0.00} MB" : "N/A")}");
        sb.AppendLine($"Uptime: {(runtime.Uptime.HasValue ? Formatters.FormatUptime(runtime.Uptime.Value) : "N/A")}");
        sb.AppendLine($"Windows Startup: {(runtime.IsWindowsStartupEnabled ? "Enabled" : "Disabled")}");
        sb.AppendLine();
        sb.AppendLine("[Storage]");
        sb.AppendLine($"Database Path: {dbDiag.DatabasePath}");
        sb.AppendLine($"Database Size: {Formatters.FormatBytes(dbDiag.DatabaseSizeBytes)}");
        sb.AppendLine($"WAL Size: {Formatters.FormatBytes(dbDiag.WalSizeBytes)}");
        sb.AppendLine($"SHM Size: {Formatters.FormatBytes(dbDiag.ShmSizeBytes)}");
        sb.AppendLine($"Schema Version: v{dbDiag.SchemaVersion}");
        sb.AppendLine($"Journal Mode: {dbDiag.JournalMode}");
        sb.AppendLine();
        sb.AppendLine("[Library]");
        sb.AppendLine($"Total Games: {dbDiag.TotalGames}");
        sb.AppendLine($"Active Tracked Games: {dbDiag.ActiveTrackedGames}");
        sb.AppendLine($"Paused Games: {dbDiag.PausedGames}");
        sb.AppendLine($"Hidden Games: {dbDiag.HiddenGames}");
        sb.AppendLine($"Total Sessions: {dbDiag.TotalSessions}");
        sb.AppendLine($"Open Sessions: {dbDiag.OpenSessions}");
        sb.AppendLine();
        sb.AppendLine("[Error Log]");
        sb.AppendLine(runtime.ErrorLogExists
            ? $"daemon-error.log: {Formatters.FormatBytes(runtime.ErrorLogSizeBytes)} (Modified {Formatters.FormatLocalDateTime(runtime.ErrorLogLastModifiedUtc)})"
            : "daemon-error.log: Clean / None");
        return sb.ToString();
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        _daemonBridge.TryOpenErrorLog(_errorLogPath);
    }

    private async void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_plainReport);
            CopyReportButton.Content = "Copied";
            CopyReportButton.IsEnabled = false;
            await Task.Delay(1800);
            if (IsLoaded)
            {
                CopyReportButton.Content = "Copy Report";
                CopyReportButton.IsEnabled = true;
            }
        }
        catch
        {
            CopyReportButton.Content = "Copy Report";
            CopyReportButton.IsEnabled = true;
        }
    }
}

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Tactus.Core;
using Tactus.UI.Services;

namespace Tactus.UI.Views;

public partial class DiagnosticsDialog : Window
{
    private readonly TactusDb _db;
    private readonly DaemonBridge _daemonBridge;
    private string _errorLogPath = string.Empty;
    private string _plainReport = string.Empty;

    public DiagnosticsDialog(TactusDb db, DaemonBridge daemonBridge)
    {
        InitializeComponent();
        _db = db;
        _daemonBridge = daemonBridge;
        RefreshMetrics();
    }

    private void RefreshMetrics()
    {
        var appVersion = GetAppVersionDisplay();
        var dbDiag = _db.GetDatabaseDiagnostics();
        var globalPaused = _db.IsGlobalTrackingPaused();
        var overlaySummary = OverlayTextFormatter.FormatDiagnosticsSummary(
            _db.IsTrackingOverlayEnabled(),
            _db.IsSessionEndOverlayEnabled(),
            _db.GetOverlayCorner());
        var runtime = _daemonBridge.GetDaemonRuntimeInfo();
        var backupStatus = AutoBackupService.GetStatus(runtime.DataDirectory);
        _errorLogPath = runtime.ErrorLogPath;

        AppVersionValue.Text = appVersion;

        DaemonStatusValue.Text = runtime.IsRunning ? "Live" : "Stopped";
        DaemonStatusValue.Foreground = (Brush)FindResource(runtime.IsRunning ? "SignalLiveBrush" : "SignalDangerBrush");
        TrackingStateValue.Text = globalPaused ? "Paused (Global)" : "Active";
        TrackingStateValue.Foreground = (Brush)FindResource(globalPaused ? "AccentPrimaryBrush" : "SignalLiveBrush");
        TrackingOverlayValue.Text = overlaySummary;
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
        AutoBackupsValue.Text = FormatAutoBackupSummary(backupStatus);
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

        _plainReport = BuildPlainReport(appVersion, dbDiag, runtime, backupStatus, globalPaused, overlaySummary);
    }

    private static string GetAppVersionDisplay()
    {
        var assembly = typeof(DiagnosticsDialog).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+');
            var clean = (plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion).Trim();
            if (!string.IsNullOrWhiteSpace(clean))
                return clean.StartsWith('v') || clean.StartsWith('V') ? clean : $"v{clean}";
        }

        var version = assembly.GetName().Version;
        return version is not null ? $"v{version.Major}.{version.Minor}.{version.Build}" : "v0.0.0";
    }

    private static string FormatAutoBackupSummary(AutoBackupResult status)
    {
        if (status.SnapshotCount == 0 || !status.LatestBackupAtUtc.HasValue)
            return "None yet";

        var label = status.SnapshotCount == 1 ? "snapshot" : "snapshots";
        var latestDate = status.LatestBackupAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return $"{status.SnapshotCount} {label} • Latest: {latestDate}";
    }

    private static string BuildPlainReport(string appVersion, DatabaseDiagnostics dbDiag, DaemonRuntimeInfo runtime, AutoBackupResult backupStatus, bool globalPaused, string overlaySummary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Tactus Diagnostics Report");
        sb.AppendLine($"App Version: {appVersion}");
        sb.AppendLine($"Generated: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();
        sb.AppendLine("[Daemon]");
        sb.AppendLine($"Status: {(runtime.IsRunning ? "Live" : "Stopped")}");
        sb.AppendLine($"Tracking State: {(globalPaused ? "Paused (Global)" : "Active")}");
        sb.AppendLine($"Tracking Overlay: {overlaySummary}");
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
        sb.AppendLine($"Auto-Backups: {FormatAutoBackupSummary(backupStatus)}");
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

    private async void OptimizeDb_Click(object sender, RoutedEventArgs e)
    {
        OptimizeDbButton.IsEnabled = false;
        OptimizeFeedbackText.Text = "Optimizing...";
        OptimizeFeedbackText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        OptimizeFeedbackText.Visibility = Visibility.Visible;

        try
        {
            var result = await Task.Run(() => _db.OptimizeDatabase());
            if (!IsLoaded)
                return;

            RefreshMetrics();
            OptimizeFeedbackText.Text = result.Message;
            OptimizeFeedbackText.ToolTip = result.Message;
            OptimizeFeedbackText.Foreground = (Brush)FindResource(result.Success ? "SignalLiveBrush" : "SignalWarnBrush");
            OptimizeFeedbackText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                OptimizeFeedbackText.Text = $"Failed: {ex.Message}";
                OptimizeFeedbackText.ToolTip = ex.Message;
                OptimizeFeedbackText.Foreground = (Brush)FindResource("SignalWarnBrush");
                OptimizeFeedbackText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (IsLoaded)
                OptimizeDbButton.IsEnabled = true;
        }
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

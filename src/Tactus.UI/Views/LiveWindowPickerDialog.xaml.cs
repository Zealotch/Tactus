using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Tactus.UI.Views;

public sealed record PickedWindowInfo(string ProcessName, string? ExecutablePath, string WindowTitle)
{
    public string ShortPath => string.IsNullOrWhiteSpace(ExecutablePath)
        ? "(path unavailable — elevated process)"
        : ShortenPath(ExecutablePath);

    private static string ShortenPath(string fullPath)
    {
        if (fullPath.Length <= 72)
            return fullPath;

        var fileName = Path.GetFileName(fullPath);
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var parentDir = Path.GetFileName(Path.GetDirectoryName(fullPath) ?? string.Empty);
        return string.IsNullOrEmpty(parentDir)
            ? $"{root}...\\{fileName}"
            : $"{root}...\\{parentDir}\\{fileName}";
    }
}

public partial class LiveWindowPickerDialog : Window
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private static readonly HashSet<string> ExcludedShellTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Manager",
        "Windows Input Experience",
        "Settings",
        "Microsoft Text Input Application"
    };

    private static readonly HashSet<string> ExcludedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "tactus.ui.exe",
        "tactus.daemon.exe",
        "textinputhost.exe",
        "applicationframehost.exe",
        "shellexperiencehost.exe",
        "searchhost.exe",
        "startmenuexperiencehost.exe"
    };

    private readonly ObservableCollection<PickedWindowInfo> _filtered = [];
    private List<PickedWindowInfo> _allWindows = [];

    public LiveWindowPickerDialog()
    {
        InitializeComponent();
        WindowsListBox.ItemsSource = _filtered;
        Loaded += (_, _) =>
        {
            RefreshWindows();
            FilterBox.Focus();
        };
    }

    public PickedWindowInfo? SelectedWindow { get; private set; }

    private void RefreshWindows()
    {
        _allWindows = EnumerateVisibleWindows();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = FilterBox.Text.Trim();
        FilterPlaceholder.Visibility = string.IsNullOrEmpty(FilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        _filtered.Clear();
        foreach (var item in _allWindows)
        {
            if (string.IsNullOrEmpty(query) ||
                item.WindowTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _filtered.Add(item);
            }
        }

        EmptyText.Visibility = _filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = _filtered.Count == 1 ? "1 visible window" : $"{_filtered.Count} visible windows";
        SelectButton.IsEnabled = WindowsListBox.SelectedItem is PickedWindowInfo;
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshWindows();

    private void WindowsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        SelectButton.IsEnabled = WindowsListBox.SelectedItem is PickedWindowInfo;

    private void WindowsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WindowsListBox.SelectedItem is PickedWindowInfo chosen)
        {
            SelectedWindow = chosen;
            DialogResult = true;
        }
    }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        if (WindowsListBox.SelectedItem is PickedWindowInfo chosen)
        {
            SelectedWindow = chosen;
            DialogResult = true;
        }
    }

    private static unsafe List<PickedWindowInfo> EnumerateVisibleWindows()
    {
        var currentPid = GetCurrentProcessId();
        var rawWindows = new List<(uint Pid, string Title)>();
        var gcHandle = GCHandle.Alloc(rawWindows);
        try
        {
            EnumWindows(&EnumWindowsCallback, GCHandle.ToIntPtr(gcHandle));
        }
        finally
        {
            gcHandle.Free();
        }

        var pathCache = new Dictionary<uint, (string ProcessName, string? ExePath)>();
        var pathBuffer = new char[1024];
        var results = new List<PickedWindowInfo>();
        var dedup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pid, title) in rawWindows)
        {
            if (pid == 0 || pid == currentPid || ExcludedShellTitles.Contains(title))
                continue;

            if (!pathCache.TryGetValue(pid, out var info))
            {
                var exePath = TryQueryProcessPath(pid, ref pathBuffer);
                var procName = !string.IsNullOrWhiteSpace(exePath)
                    ? Path.GetFileName(exePath)
                    : TryGetProcessNameFallback(pid);

                info = (procName, exePath);
                pathCache[pid] = info;
            }

            if (string.IsNullOrWhiteSpace(info.ProcessName) || ExcludedProcessNames.Contains(info.ProcessName))
                continue;

            var key = $"{info.ProcessName}\0{title}";
            if (!dedup.Add(key))
                continue;

            results.Add(new PickedWindowInfo(info.ProcessName.ToLowerInvariant(), info.ExePath, title));
        }

        results.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.WindowTitle, b.WindowTitle));
        return results;
    }

    private static string TryGetProcessNameFallback(uint pid)
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            return string.IsNullOrWhiteSpace(name) ? string.Empty : $"{name}.exe";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static unsafe string? TryQueryProcessPath(uint pid, ref char[] buffer)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
            return null;

        try
        {
            uint size = (uint)buffer.Length;
            fixed (char* ptr = buffer)
            {
                if (QueryFullProcessImageNameW(handle, 0, ptr, &size))
                    return new string(ptr, 0, (int)size);
            }

            if (Marshal.GetLastWin32Error() == ERROR_INSUFFICIENT_BUFFER)
            {
                buffer = new char[4096];
                size = (uint)buffer.Length;
                fixed (char* ptr = buffer)
                {
                    if (QueryFullProcessImageNameW(handle, 0, ptr, &size))
                        return new string(ptr, 0, (int)size);
                }
            }

            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int EnumWindowsCallback(nint hwnd, nint lParam)
    {
        try
        {
            if (GCHandle.FromIntPtr(lParam).Target is not List<(uint Pid, string Title)> list)
                return 0;

            if (!IsWindowVisible(hwnd))
                return 1;

            int length = GetWindowTextLengthW(hwnd);
            if (length <= 0)
                return 1;

            int bufLen = Math.Min(length + 1, 512);
            char* buffer = stackalloc char[bufLen];
            int copied = GetWindowTextW(hwnd, buffer, bufLen);
            if (copied <= 0)
                return 1;

            var title = new string(buffer, 0, copied).Trim();
            if (string.IsNullOrWhiteSpace(title))
                return 1;

            uint pid = 0;
            GetWindowThreadProcessId(hwnd, &pid);
            if (pid != 0)
                list.Add((pid, title));
        }
        catch
        {
        }

        return 1;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentProcessId();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, char* lpExeName, uint* lpdwSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hWnd);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetWindowThreadProcessId(nint hWnd, uint* lpdwProcessId);
}

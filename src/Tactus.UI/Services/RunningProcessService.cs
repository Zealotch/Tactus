using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tactus.Core;

namespace Tactus.UI.Services;

public sealed record RunningProcessCandidate
{
    public required string ExeName { get; init; }
    public required string ExePath { get; init; }
    public required IReadOnlyList<string> WindowTitles { get; init; }
    public bool IsSystemPath { get; init; }
    public bool IsSteamPath { get; init; }
    public string PrimaryWindowTitle => WindowTitles.Count > 0 ? WindowTitles[0] : string.Empty;
}

public sealed partial class RunningProcessService
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private static readonly nint INVALID_HANDLE_VALUE = -1;

    public Task<IReadOnlyList<RunningProcessCandidate>> GetRunningProcessesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => GetRunningProcessesCore(cancellationToken), cancellationToken);
    }

    private static unsafe IReadOnlyList<RunningProcessCandidate> GetRunningProcessesCore(CancellationToken cancellationToken)
    {
        var currentPid = GetCurrentProcessId();
        var pidToInfo = new Dictionary<uint, (string ExeName, string ExePath)>();
        var pathBuffer = new char[1024];

        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE)
            return [];

        try
        {
            PROCESSENTRY32W entry = default;
            entry.dwSize = (uint)sizeof(PROCESSENTRY32W);

            if (!Process32FirstW(snapshot, &entry))
                return [];

            do
            {
                cancellationToken.ThrowIfCancellationRequested();

                var pid = entry.th32ProcessID;
                if (pid == 0 || pid == currentPid)
                    continue;

                var exeName = ExtractNullTerminatedString(entry.szExeFile, 260);
                if (string.IsNullOrWhiteSpace(exeName))
                    continue;

                var exePath = TryQueryProcessPath(pid, ref pathBuffer);
                if (string.IsNullOrWhiteSpace(exePath))
                    continue;

                pidToInfo[pid] = (exeName, exePath);
            }
            while (Process32NextW(snapshot, &entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        if (pidToInfo.Count == 0)
            return [];

        var titlesByPid = CollectVisibleWindowTitles(pidToInfo.Keys);

        var grouped = new Dictionary<string, (string ExeName, string ExePath, List<string> Titles)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, info) in pidToInfo)
        {
            var normalizedKey = PathNormalizer.NormalizeExePath(info.ExePath);
            if (normalizedKey is null)
                continue;

            if (!grouped.TryGetValue(normalizedKey, out var bucket))
            {
                bucket = (info.ExeName, info.ExePath, new List<string>());
                grouped[normalizedKey] = bucket;
            }

            if (titlesByPid.TryGetValue(pid, out var pidTitles))
            {
                foreach (var title in pidTitles)
                {
                    if (!bucket.Titles.Contains(title, StringComparer.Ordinal))
                        bucket.Titles.Add(title);
                }
            }
        }

        var results = new List<RunningProcessCandidate>(grouped.Count);
        foreach (var bucket in grouped.Values)
        {
            var isSystem = IsSystemExecutable(bucket.ExeName, bucket.ExePath);
            var isSteam = bucket.ExePath.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);

            results.Add(new RunningProcessCandidate
            {
                ExeName = bucket.ExeName,
                ExePath = bucket.ExePath,
                WindowTitles = bucket.Titles,
                IsSystemPath = isSystem,
                IsSteamPath = isSteam
            });
        }

        results.Sort((a, b) =>
        {
            var titleCmp = (b.WindowTitles.Count > 0).CompareTo(a.WindowTitles.Count > 0);
            return titleCmp != 0 ? titleCmp : StringComparer.OrdinalIgnoreCase.Compare(a.ExeName, b.ExeName);
        });

        return results;
    }

    private static bool IsSystemExecutable(string exeName, string exePath)
    {
        if (string.Equals(exeName, "Tactus.Daemon.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(exeName, "Tactus.UI.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        return exePath.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) ||
               exePath.Contains(@"\Program Files\WindowsApps\", StringComparison.OrdinalIgnoreCase);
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

    private static unsafe Dictionary<uint, List<string>> CollectVisibleWindowTitles(IEnumerable<uint> targetPids)
    {
        var context = new EnumContext(new HashSet<uint>(targetPids));
        var gcHandle = GCHandle.Alloc(context);
        try
        {
            EnumWindows(&EnumWindowsCallback, GCHandle.ToIntPtr(gcHandle));
        }
        finally
        {
            gcHandle.Free();
        }

        return context.TitlesByPid;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe int EnumWindowsCallback(nint hwnd, nint lParam)
    {
        try
        {
            var context = (EnumContext?)GCHandle.FromIntPtr(lParam).Target;
            if (context is null)
                return 0;

            uint windowPid = 0;
            GetWindowThreadProcessId(hwnd, &windowPid);
            if (!context.TargetPids.Contains(windowPid))
                return 1;

            if (!IsWindowVisible(hwnd))
                return 1;

            var length = GetWindowTextLengthW(hwnd);
            if (length <= 0)
                return 1;

            char* buf = stackalloc char[512];
            var copied = GetWindowTextW(hwnd, buf, 512);
            if (copied > 0)
            {
                var title = new string(buf, 0, copied);
                if (!context.TitlesByPid.TryGetValue(windowPid, out var list))
                {
                    list = new List<string>(2);
                    context.TitlesByPid[windowPid] = list;
                }

                list.Add(title);
            }
        }
        catch
        {
        }

        return 1;
    }

    private static unsafe string ExtractNullTerminatedString(char* buffer, int maxLen)
    {
        int len = 0;
        while (len < maxLen && buffer[len] != '\0')
            len++;
        return new string(buffer, 0, len);
    }

    private sealed class EnumContext(HashSet<uint> targetPids)
    {
        public HashSet<uint> TargetPids { get; } = targetPids;
        public Dictionary<uint, List<string>> TitlesByPid { get; } = new();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentProcessId();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32FirstW(nint hSnapshot, PROCESSENTRY32W* lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32NextW(nint hSnapshot, PROCESSENTRY32W* lppe);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, char* lpExeName, uint* lpdwSize);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint hObject);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> lpEnumFunc, nint lParam);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetWindowThreadProcessId(nint hWnd, uint* lpdwProcessId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(nint hWnd);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);
}

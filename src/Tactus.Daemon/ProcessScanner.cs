using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tactus.Core;

namespace Tactus.Daemon;

internal sealed unsafe class ProcessScanner
{
    private static readonly HashSet<string> WindowsCoreProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe",
        "csrss.exe",
        "smss.exe",
        "lsass.exe",
        "services.exe",
        "wininit.exe",
        "winlogon.exe",
        "dwm.exe",
        "conhost.exe",
        "fontdrvhost.exe",
        "runtimebroker.exe",
        "searchindexer.exe",
        "audiodg.exe",
        "spoolsv.exe",
        "sihost.exe",
        "ctfmon.exe",
        "taskhostw.exe",
        "explorer.exe",
        "system",
        "registry",
        "memory compression"
    };

    private readonly uint _currentProcessId = NativeMethods.GetCurrentProcessId();
    private readonly HashSet<long> _activeGameIds = [];
    private readonly Dictionary<long, uint> _activePidByGameId = [];
    private readonly Dictionary<long, List<int>> _activePidsByGameId = [];
    private readonly Stack<List<int>> _pidListPool = [];
    private readonly HashSet<int> _runningPids = [];
    private readonly List<CandidateProcess> _candidates = [];
    private readonly HashSet<uint> _regexTargetPids = [];
    private readonly Dictionary<uint, List<string>> _titlesByPid = [];
    private readonly Stack<List<string>> _titleListPool = [];
    private readonly char[] _pathBuffer = new char[1024];
    private readonly char[] _largePathBuffer = new char[4096];
    private readonly char[] _titleBuffer = new char[512];

    public bool TryGetActivePid(long gameId, out uint pid) =>
        _activePidByGameId.TryGetValue(gameId, out pid);

    public IReadOnlyDictionary<long, List<int>> ActivePidsByGameId => _activePidsByGameId;
    public IReadOnlySet<int> RunningPids => _runningPids;

    public IReadOnlyList<int> GetActivePids(long gameId) =>
        _activePidsByGameId.TryGetValue(gameId, out var list) ? list : [];

    public HashSet<long> ScanActiveGames(RuleMatcher matcher)
    {
        _activeGameIds.Clear();
        _activePidByGameId.Clear();
        foreach (var list in _activePidsByGameId.Values)
        {
            list.Clear();
            _pidListPool.Push(list);
        }
        _activePidsByGameId.Clear();
        _runningPids.Clear();

        var trackedExeNames = matcher.TrackedExeNames;
        var hasFolderRules = matcher.HasFolderRules;
        if (trackedExeNames.Count == 0 && !hasFolderRules)
            return _activeGameIds;

        try
        {
            nint snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (snapshot == NativeMethods.INVALID_HANDLE_VALUE)
                return _activeGameIds;

            try
            {
                var titleRegexExeNames = matcher.TitleRegexExeNames;
                var hasSpanLookup = trackedExeNames is HashSet<string> trackedSet && trackedSet.TryGetAlternateLookup<ReadOnlySpan<char>>(out _);
                var spanLookup = hasSpanLookup ? ((HashSet<string>)trackedExeNames).GetAlternateLookup<ReadOnlySpan<char>>() : default;

                NativeMethods.PROCESSENTRY32W entry = default;
                entry.dwSize = (uint)sizeof(NativeMethods.PROCESSENTRY32W);

                if (NativeMethods.Process32FirstW(snapshot, ref entry))
                {
                    do
                    {
                        uint pid = entry.th32ProcessID;
                        if (pid == _currentProcessId || pid == 0)
                            continue;

                        if (pid <= int.MaxValue)
                            _runningPids.Add((int)pid);

                        ReadOnlySpan<char> fullSpan = new(entry.szExeFile, 260);
                        int nullIdx = fullSpan.IndexOf('\0');
                        ReadOnlySpan<char> exeSpan = nullIdx >= 0 ? fullSpan[..nullIdx] : fullSpan;
                        if (exeSpan.IsEmpty)
                            continue;

                        bool isTrackedExe;
                        string? exeName = null;
                        if (hasSpanLookup)
                        {
                            isTrackedExe = spanLookup.Contains(exeSpan);
                            if (isTrackedExe)
                                exeName = new string(exeSpan);
                        }
                        else
                        {
                            exeName = new string(exeSpan);
                            isTrackedExe = trackedExeNames.Contains(exeName);
                        }

                        if (!isTrackedExe)
                        {
                            if (!hasFolderRules)
                                continue;

                            exeName ??= new string(exeSpan);
                            if (WindowsCoreProcesses.Contains(exeName) || RuleMatcher.IsIgnoredFolderHelper(exeName))
                                continue;
                        }

                        bool isRegexTarget = isTrackedExe && titleRegexExeNames.Contains(exeName!);
                        string? exePath = null;
                        nint hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                        if (hProcess == 0)
                        {
                            if (!isRegexTarget)
                                continue;
                        }
                        else
                        {
                            try
                            {
                                exePath = TryQueryProcessImageName(hProcess);
                            }
                            finally
                            {
                                NativeMethods.CloseHandle(hProcess);
                            }
                        }

                        if (!isTrackedExe && string.IsNullOrWhiteSpace(exePath))
                            continue;

                        _candidates.Add(new CandidateProcess(pid, exeName!, exePath));
                        if (isRegexTarget)
                            _regexTargetPids.Add(pid);
                    }
                    while (NativeMethods.Process32NextW(snapshot, ref entry));
                }
            }
            finally
            {
                NativeMethods.CloseHandle(snapshot);
            }

            if (_regexTargetPids.Count > 0)
            {
                var gcHandle = GCHandle.Alloc(this);
                try
                {
                    NativeMethods.EnumWindows(&EnumWindowsCallback, GCHandle.ToIntPtr(gcHandle));
                }
                finally
                {
                    gcHandle.Free();
                }
            }

            foreach (var candidate in _candidates)
            {
                long? matchedGameId;
                try
                {
                    _titlesByPid.TryGetValue(candidate.Pid, out var windowTitles);
                    matchedGameId = matcher.Match(candidate.ExeName, candidate.ExePath, windowTitles);
                }
                catch
                {
                    continue;
                }

                if (matchedGameId.HasValue)
                {
                    _activeGameIds.Add(matchedGameId.Value);
                    _activePidByGameId.TryAdd(matchedGameId.Value, candidate.Pid);
                    if (candidate.Pid <= int.MaxValue)
                    {
                        if (!_activePidsByGameId.TryGetValue(matchedGameId.Value, out var pidList))
                        {
                            pidList = _pidListPool.Count > 0 ? _pidListPool.Pop() : [];
                            _activePidsByGameId[matchedGameId.Value] = pidList;
                        }

                        pidList.Add((int)candidate.Pid);
                    }
                }
            }
        }
        finally
        {
            _candidates.Clear();
            _regexTargetPids.Clear();
            foreach (var list in _titlesByPid.Values)
            {
                list.Clear();
                _titleListPool.Push(list);
            }
            _titlesByPid.Clear();
        }

        return _activeGameIds;
    }

    private string? TryQueryProcessImageName(nint hProcess)
    {
        fixed (char* pBuf = _pathBuffer)
        {
            uint size = (uint)_pathBuffer.Length;
            if (NativeMethods.QueryFullProcessImageNameW(hProcess, 0, pBuf, ref size))
                return new string(pBuf, 0, (int)size);
        }

        if (Marshal.GetLastPInvokeError() == NativeMethods.ERROR_INSUFFICIENT_BUFFER)
        {
            fixed (char* pLarge = _largePathBuffer)
            {
                uint size = (uint)_largePathBuffer.Length;
                if (NativeMethods.QueryFullProcessImageNameW(hProcess, 0, pLarge, ref size))
                    return new string(pLarge, 0, (int)size);
            }
        }

        return null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumWindowsCallback(nint hwnd, nint lParam)
    {
        try
        {
            if (GCHandle.FromIntPtr(lParam).Target is not ProcessScanner scanner)
                return 0;

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (!scanner._regexTargetPids.Contains(pid))
                return 1;

            if (!NativeMethods.IsWindowVisible(hwnd))
                return 1;

            if (NativeMethods.GetWindowTextLengthW(hwnd) <= 0)
                return 1;

            int copied;
            fixed (char* pBuf = scanner._titleBuffer)
            {
                copied = NativeMethods.GetWindowTextW(hwnd, pBuf, scanner._titleBuffer.Length);
                if (copied > 0)
                {
                    if (!scanner._titlesByPid.TryGetValue(pid, out var titles))
                    {
                        titles = scanner._titleListPool.Count > 0 ? scanner._titleListPool.Pop() : [];
                        scanner._titlesByPid[pid] = titles;
                    }

                    titles.Add(new string(pBuf, 0, copied));
                }
            }
        }
        catch
        {
        }

        return 1;
    }

    private readonly record struct CandidateProcess(uint Pid, string ExeName, string? ExePath);
}

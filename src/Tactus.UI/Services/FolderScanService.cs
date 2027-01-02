using System.IO;
using Tactus.Core;

namespace Tactus.UI.Services;

public sealed record ScannedExeCandidate
{
    public required string DisplayName { get; init; }
    public string? Developer { get; init; }
    public required string ExePath { get; init; }
    public required string ExeName { get; init; }
    public bool IsSteamPath { get; init; }
}

public readonly record struct DirectorySizeResult(string RootDirectory, string FolderName, long TotalBytes);

public readonly record struct FolderScanResult(
    IReadOnlyList<ScannedExeCandidate> Candidates,
    int SkippedDirectoryCount,
    int SkippedDuplicateCount = 0);

public sealed class FolderScanService
{
    private const int MaxDepth = 5;

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly HashSet<string> SkipDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "rbx-storage",
        "cache",
        "caches",
        "shadercache",
        "shader_cache",
        "logs",
        "crashdumps",
        "node_modules",
        ".git",
        "__pycache__",
        "temp",
        "tmp"
    };

    private static readonly string[] BlacklistSubstrings =
    [
        "unins",
        "setup",
        "install",
        "crashhandler",
        "crashreport",
        "crashpad",
        "crashdump",
        "bugsplat",
        "redist",
        "updater",
        "vc_redist",
        "dxsetup"
    ];

    private static readonly string[] BlacklistPrefixes =
    [
        "UnityCrashHandler",
        "UE4Prereq",
        "UE5Prereq",
        "UEPrereq",
        "CrashReportClient",
        "UnrealCEFSubProcess",
        "EpicWebHelper",
        "BsSndRpt"
    ];

    private static readonly HashSet<string> GenericBinarySubfolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin32", "bin64", "x64", "x86", "binaries", "win64", "win32",
        "shipping", "engine", "game", "release", "retail", "system", "launcher", "client"
    };

    private static readonly HashSet<string> ContainerStopFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Games", "GOG Games", "Program Files", "Program Files (x86)",
        "Users", "Desktop", "Downloads", "Steam", "common"
    };

    private readonly LocalMetadataExtractor _metadataExtractor = new();

    public static string? ResolveGameRootDirectory(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return null;

        var fullPath = Path.GetFullPath(exePath.Trim());
        if (Directory.Exists(fullPath))
            return Path.TrimEndingDirectorySeparator(fullPath);

        var current = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(current))
            return null;

        current = Path.TrimEndingDirectorySeparator(current);

        while (true)
        {
            var folderName = Path.GetFileName(current);
            if (string.IsNullOrWhiteSpace(folderName) || !GenericBinarySubfolders.Contains(folderName))
                break;

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent))
                break;

            var trimmedParent = Path.TrimEndingDirectorySeparator(parent);
            var parentName = Path.GetFileName(trimmedParent);
            if (string.IsNullOrWhiteSpace(parentName) || ContainerStopFolders.Contains(parentName))
                break;

            current = trimmedParent;
        }

        return current;
    }

    public Task<FolderScanResult> ScanFolderAsync(
        string rootFolder,
        IReadOnlySet<string> existingNormalizedExePaths,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ScanFolderCore(rootFolder, existingNormalizedExePaths, existingRules: null, driveLetterFallback: false, cancellationToken), cancellationToken);
    }

    public Task<FolderScanResult> ScanFolderAsync(
        string rootFolder,
        IReadOnlyList<GameRule> existingRules,
        CancellationToken cancellationToken = default,
        bool driveLetterFallback = false)
    {
        return Task.Run(() => ScanFolderCore(rootFolder, existingNormalizedExePaths: null, existingRules, driveLetterFallback, cancellationToken), cancellationToken);
    }

    public Task<FolderScanResult> ScanWatchedFoldersAsync(
        IReadOnlyList<string> watchedFolders,
        IReadOnlyList<GameRule> existingRules,
        CancellationToken cancellationToken = default,
        bool driveLetterFallback = false)
    {
        return Task.Run(() =>
        {
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenRelPaths = driveLetterFallback ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            var combined = new List<ScannedExeCandidate>();
            int totalSkipped = 0;
            int totalDuplicates = 0;

            foreach (var folder in watchedFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    continue;

                var result = ScanFolderCore(folder, existingNormalizedExePaths: null, existingRules, driveLetterFallback, cancellationToken);
                totalSkipped += result.SkippedDirectoryCount;
                totalDuplicates += result.SkippedDuplicateCount;
                foreach (var candidate in result.Candidates)
                {
                    var norm = PathNormalizer.NormalizeExePath(candidate.ExePath);
                    if (norm is null || !seenPaths.Add(norm))
                    {
                        totalDuplicates++;
                        continue;
                    }

                    if (seenRelPaths is not null)
                    {
                        var rel = PathNormalizer.StripDriveLetter(norm);
                        if (rel is not null && !seenRelPaths.Add(rel))
                        {
                            totalDuplicates++;
                            continue;
                        }
                    }

                    combined.Add(candidate);
                }
            }

            combined.Sort(static (a, b) =>
            {
                var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
                if (nameCmp != 0)
                    return nameCmp;

                var shippingCmp = GetUnrealShippingPriority(b.ExePath).CompareTo(GetUnrealShippingPriority(a.ExePath));
                if (shippingCmp != 0)
                    return shippingCmp;

                return StringComparer.OrdinalIgnoreCase.Compare(a.ExePath, b.ExePath);
            });

            return new FolderScanResult(combined, totalSkipped, totalDuplicates);
        }, cancellationToken);
    }

    public Task<DirectorySizeResult> CalculateDirectorySizeAsync(string exePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var dir = ResolveGameRootDirectory(exePath);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return new DirectorySizeResult(dir ?? string.Empty, string.Empty, 0L);

            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(dir));
            if (string.IsNullOrWhiteSpace(folderName))
                folderName = dir;

            long totalBytes = 0;
            var stack = new Stack<string>();
            var fileBuffer = new List<string>();
            var dirBuffer = new List<string>();
            stack.Push(dir);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = stack.Pop();

                TryEnumerateEntries(
                    () => Directory.EnumerateFiles(current, "*", SafeEnumOptions),
                    cancellationToken,
                    fileBuffer);

                foreach (var file in fileBuffer)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        totalBytes += new FileInfo(file).Length;
                    }
                    catch (Exception ex) when (IsRecoverableDirectoryException(ex))
                    {
                    }
                }

                TryEnumerateEntries(
                    () => Directory.EnumerateDirectories(current, "*", SafeEnumOptions),
                    cancellationToken,
                    dirBuffer);

                foreach (var subDir in dirBuffer)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stack.Push(subDir);
                }
            }

            return new DirectorySizeResult(dir, folderName, totalBytes);
        }, cancellationToken);
    }

    private FolderScanResult ScanFolderCore(
        string rootFolder,
        IReadOnlySet<string>? existingNormalizedExePaths,
        IReadOnlyList<GameRule>? existingRules,
        bool driveLetterFallback,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
            return new FolderScanResult([], 0, 0);

        var results = new List<ScannedExeCandidate>();
        var queue = new Queue<(string Dir, int Depth)>();
        var fileBuffer = new List<string>();
        var dirBuffer = new List<string>();
        var skippedDirectories = 0;
        var skippedDuplicates = 0;

        queue.Enqueue((Path.GetFullPath(rootFolder), 0));

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (currentDir, depth) = queue.Dequeue();
            var dirHadError = false;

            if (!TryEnumerateEntries(
                    () => Directory.EnumerateFiles(currentDir, "*.exe", SafeEnumOptions),
                    cancellationToken,
                    fileBuffer))
            {
                dirHadError = true;
            }

            foreach (var exePath in fileBuffer)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var fileName = Path.GetFileName(exePath);
                if (IsBlacklisted(fileName))
                    continue;

                string? normalized;
                try
                {
                    normalized = PathNormalizer.NormalizeExePath(exePath);
                }
                catch (Exception ex) when (IsRecoverableDirectoryException(ex))
                {
                    continue;
                }

                if (normalized is null)
                    continue;
                if (existingNormalizedExePaths is not null && existingNormalizedExePaths.Contains(normalized))
                {
                    skippedDuplicates++;
                    continue;
                }
                if (existingRules is not null && LibraryFilter.IsExecutableTrackedByRules(normalized, existingRules, driveLetterFallback))
                {
                    skippedDuplicates++;
                    continue;
                }

                string displayName;
                string? developer = null;
                try
                {
                    var metadata = _metadataExtractor.Extract(exePath);
                    displayName = metadata.DisplayName;
                    developer = metadata.Developer;
                }
                catch (Exception ex) when (IsRecoverableDirectoryException(ex))
                {
                    displayName = Path.GetFileNameWithoutExtension(fileName);
                }

                var isSteam = exePath.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);

                results.Add(new ScannedExeCandidate
                {
                    DisplayName = displayName,
                    Developer = developer,
                    ExePath = exePath,
                    ExeName = fileName.ToLowerInvariant(),
                    IsSteamPath = isSteam
                });
            }

            if (depth < MaxDepth)
            {
                if (!TryEnumerateEntries(
                        () => Directory.EnumerateDirectories(currentDir, "*", SafeEnumOptions),
                        cancellationToken,
                        dirBuffer))
                {
                    dirHadError = true;
                }

                foreach (var subDir in dirBuffer)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var subDirName = Path.GetFileName(Path.TrimEndingDirectorySeparator(subDir));
                    if (string.IsNullOrWhiteSpace(subDirName) || SkipDirectoryNames.Contains(subDirName))
                        continue;

                    queue.Enqueue((subDir, depth + 1));
                }
            }

            if (dirHadError)
                skippedDirectories++;
        }

        results.Sort(static (a, b) =>
        {
            var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (nameCmp != 0)
                return nameCmp;

            var shippingCmp = GetUnrealShippingPriority(b.ExePath).CompareTo(GetUnrealShippingPriority(a.ExePath));
            if (shippingCmp != 0)
                return shippingCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.ExePath, b.ExePath);
        });
        return new FolderScanResult(results, skippedDirectories, skippedDuplicates);
    }

    public static bool IsUnrealShippingExecutable(string exePath) => GetUnrealShippingPriority(exePath) > 0;

    private static int GetUnrealShippingPriority(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return 0;

        var stem = Path.GetFileNameWithoutExtension(exePath);
        var normalized = exePath.Replace('/', '\\');
        var priority = 0;

        if (stem.Contains("win64-shipping", StringComparison.OrdinalIgnoreCase))
            priority += 4;
        else if (stem.Contains("win32-shipping", StringComparison.OrdinalIgnoreCase) ||
                 stem.EndsWith("-shipping", StringComparison.OrdinalIgnoreCase))
            priority += 3;

        if (normalized.Contains(@"\binaries\win64\", StringComparison.OrdinalIgnoreCase))
            priority += 2;
        else if (normalized.Contains(@"\binaries\win32\", StringComparison.OrdinalIgnoreCase))
            priority += 1;

        return priority;
    }

    private static bool TryEnumerateEntries(
        Func<IEnumerable<string>> factory,
        CancellationToken cancellationToken,
        List<string> destination)
    {
        destination.Clear();
        var hadError = false;
        IEnumerator<string>? enumerator = null;
        try
        {
            enumerator = factory().GetEnumerator();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool moved;
                try
                {
                    moved = enumerator.MoveNext();
                }
                catch (Exception ex) when (IsRecoverableDirectoryException(ex))
                {
                    hadError = true;
                    break;
                }

                if (!moved)
                    break;

                try
                {
                    destination.Add(enumerator.Current);
                }
                catch (Exception ex) when (IsRecoverableDirectoryException(ex))
                {
                    hadError = true;
                }
            }
        }
        catch (Exception ex) when (IsRecoverableDirectoryException(ex))
        {
            hadError = true;
        }
        finally
        {
            if (enumerator is not null)
            {
                try
                {
                    enumerator.Dispose();
                }
                catch (Exception ex) when (IsRecoverableDirectoryException(ex))
                {
                    hadError = true;
                }
            }
        }

        return !hadError;
    }

    private static bool IsRecoverableDirectoryException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException;

    public static bool IsBlacklisted(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        if (string.Equals(fileName, "Tactus.Daemon.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "Tactus.UI.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var prefix in BlacklistPrefixes)
        {
            if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var sub in BlacklistSubstrings)
        {
            if (fileName.Contains(sub, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

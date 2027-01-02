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

    private readonly LocalMetadataExtractor _metadataExtractor = new();

    public static string? ResolveGameRootDirectory(string exePath) =>
        GameInstallPathHelper.ResolveGameInstallRoot(exePath);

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
            var res = GameInstallPathHelper.CalculateDirectorySize(exePath, cancellationToken);
            return new DirectorySizeResult(res.RootDirectory, res.FolderName, res.TotalBytes);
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

        var prioritized = PrioritizeCandidatesByGameRoot(results);

        prioritized.Sort(static (a, b) =>
        {
            var nameCmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
            if (nameCmp != 0)
                return nameCmp;

            var shippingCmp = GetUnrealShippingPriority(b.ExePath).CompareTo(GetUnrealShippingPriority(a.ExePath));
            if (shippingCmp != 0)
                return shippingCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.ExePath, b.ExePath);
        });
        return new FolderScanResult(prioritized, skippedDirectories, skippedDuplicates);
    }

    private static List<ScannedExeCandidate> PrioritizeCandidatesByGameRoot(List<ScannedExeCandidate> discovered)
    {
        if (discovered.Count == 0)
            return discovered;

        var byRoot = new Dictionary<string, List<ScannedExeCandidate>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in discovered)
        {
            var root = GameInstallPathHelper.ResolveGameInstallRoot(item.ExePath)
                ?? Path.GetDirectoryName(item.ExePath)
                ?? item.ExePath;
            if (!byRoot.TryGetValue(root, out var list))
            {
                list = [];
                byRoot[root] = list;
            }

            list.Add(item);
        }

        var output = new List<ScannedExeCandidate>(discovered.Count);
        foreach (var (root, group) in byRoot)
        {
            if (group.Count == 1)
            {
                output.Add(RefineGenericShippingDisplayName(group[0], root, fallbackGroup: null));
                continue;
            }

            var hasShipping = group.Any(static c => GameInstallPathHelper.IsUnrealShippingExecutable(c.ExePath));
            var hasNonLauncher = group.Any(static c => !GameInstallPathHelper.IsLauncherOrBootstrapperName(c.ExePath));

            if (hasShipping)
            {
                var bestPath = GameInstallPathHelper.SelectBestExecutable(
                    root,
                    group.Select(static c => c.ExePath).ToList());
                var winner = group.FirstOrDefault(c => string.Equals(c.ExePath, bestPath, StringComparison.OrdinalIgnoreCase))
                    ?? group[0];
                output.Add(RefineGenericShippingDisplayName(winner, root, group));
                continue;
            }

            foreach (var item in group)
            {
                if (hasNonLauncher && GameInstallPathHelper.IsLauncherOrBootstrapperName(item.ExePath))
                    continue;

                output.Add(item);
            }
        }

        return output;
    }

    private static ScannedExeCandidate RefineGenericShippingDisplayName(
        ScannedExeCandidate candidate,
        string resolvedRoot,
        List<ScannedExeCandidate>? fallbackGroup)
    {
        if (!GameInstallPathHelper.IsGenericExecutableDisplayName(candidate.DisplayName))
            return candidate;

        string? betterName = null;
        string? betterDev = candidate.Developer;

        if (fallbackGroup is not null)
        {
            foreach (var sibling in fallbackGroup)
            {
                if (ReferenceEquals(sibling, candidate))
                    continue;

                if (string.IsNullOrWhiteSpace(betterDev) && !string.IsNullOrWhiteSpace(sibling.Developer))
                    betterDev = sibling.Developer;

                if (betterName is null &&
                    !GameInstallPathHelper.IsGenericExecutableDisplayName(sibling.DisplayName) &&
                    !GameInstallPathHelper.IsLauncherOrBootstrapperName(sibling.ExePath))
                {
                    betterName = sibling.DisplayName;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(betterName) &&
            !GameInstallPathHelper.IsUnsafeDirectoryForSizeWalk(resolvedRoot))
        {
            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(resolvedRoot));
            if (!string.IsNullOrWhiteSpace(folderName))
                betterName = folderName;
        }

        return string.IsNullOrWhiteSpace(betterName)
            ? candidate
            : candidate with { DisplayName = betterName, Developer = betterDev };
    }

    public static bool IsUnrealShippingExecutable(string exePath) =>
        GameInstallPathHelper.IsUnrealShippingExecutable(exePath);

    private static int GetUnrealShippingPriority(string exePath) =>
        GameInstallPathHelper.GetUnrealShippingPriority(exePath);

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

    public static bool IsBlacklisted(string fileName) =>
        GameInstallPathHelper.IsIgnoredExecutableName(fileName);
}

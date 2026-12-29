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

public sealed class FolderScanService
{
    private const int MaxDepth = 4;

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
        "CrashReportClient",
        "UnrealCEFSubProcess",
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

        var fullExePath = Path.GetFullPath(exePath.Trim());
        var current = Path.GetDirectoryName(fullExePath);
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

    public Task<IReadOnlyList<ScannedExeCandidate>> ScanFolderAsync(
        string rootFolder,
        IReadOnlySet<string> existingNormalizedExePaths,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ScanFolderCore(rootFolder, existingNormalizedExePaths, cancellationToken), cancellationToken);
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
            stack.Push(dir);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = stack.Pop();

                try
                {
                    foreach (var file in Directory.EnumerateFiles(current))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            totalBytes += new FileInfo(file).Length;
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }
                    }

                    foreach (var subDir in Directory.EnumerateDirectories(current))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            var attrs = File.GetAttributes(subDir);
                            if ((attrs & FileAttributes.ReparsePoint) != 0)
                                continue;
                            stack.Push(subDir);
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return new DirectorySizeResult(dir, folderName, totalBytes);
        }, cancellationToken);
    }

    private IReadOnlyList<ScannedExeCandidate> ScanFolderCore(
        string rootFolder,
        IReadOnlySet<string> existingNormalizedExePaths,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
            return [];

        var results = new List<ScannedExeCandidate>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((Path.GetFullPath(rootFolder), 0));

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (currentDir, depth) = queue.Dequeue();

            IEnumerable<string> exeFiles;
            try
            {
                exeFiles = Directory.EnumerateFiles(currentDir, "*.exe", SearchOption.TopDirectoryOnly);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var exePath in exeFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var fileName = Path.GetFileName(exePath);
                if (IsBlacklisted(fileName))
                    continue;

                var normalized = PathNormalizer.NormalizeExePath(exePath);
                if (normalized is null || existingNormalizedExePaths.Contains(normalized))
                    continue;

                var metadata = _metadataExtractor.Extract(exePath);
                var isSteam = exePath.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase);

                results.Add(new ScannedExeCandidate
                {
                    DisplayName = metadata.DisplayName,
                    Developer = metadata.Developer,
                    ExePath = exePath,
                    ExeName = fileName.ToLowerInvariant(),
                    IsSteamPath = isSteam
                });
            }

            if (depth >= MaxDepth)
                continue;

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var attrs = File.GetAttributes(subDir);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        continue;
                    queue.Enqueue((subDir, depth + 1));
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (IOException)
                {
                }
            }
        }

        results.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
        return results;
    }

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

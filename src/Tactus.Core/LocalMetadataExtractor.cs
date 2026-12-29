using System.Diagnostics;
using System.Text.Json;

namespace Tactus.Core;

public readonly record struct PeVersionMetadata(string? ProductName, string? CompanyName);

public readonly record struct ExtractedGameMetadata(string DisplayName, string? Developer);

public interface IMetadataFileSystem
{
    bool DirectoryExists(string path);
    IReadOnlyList<string> EnumerateFiles(string directoryPath, string searchPattern);
    string ReadAllText(string filePath);
    PeVersionMetadata? GetVersionMetadata(string exePath);
}

public sealed class PhysicalMetadataFileSystem : IMetadataFileSystem
{
    public static readonly PhysicalMetadataFileSystem Instance = new();

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> EnumerateFiles(string directoryPath, string searchPattern)
    {
        if (!Directory.Exists(directoryPath))
            return [];

        var files = Directory.GetFiles(directoryPath, searchPattern, SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        return files;
    }

    public string ReadAllText(string filePath) => File.ReadAllText(filePath);

    public PeVersionMetadata? GetVersionMetadata(string exePath)
    {
        if (!File.Exists(exePath))
            return null;

        var info = FileVersionInfo.GetVersionInfo(exePath);
        return new PeVersionMetadata(info.ProductName, info.CompanyName);
    }
}

public sealed class LocalMetadataExtractor
{
    private static readonly HashSet<string> GenericSubfolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin32", "bin64", "x64", "x86", "binaries", "win64", "win32",
        "shipping", "engine", "game", "release", "retail", "system", "launcher", "data"
    };

    private static readonly HashSet<string> ContainerStopFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "games", "gog games", "program files", "program files (x86)",
        "programs", "apps", "downloads", "desktop", "temp", "tmp", "users"
    };

    private static readonly HashSet<string> GenericVersionValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "UnrealEngine",
        "Unreal Engine",
        "UnityPlayer",
        "Unity",
        "Unity Technologies",
        "Godot Engine",
        "Microsoft Corporation",
        "Valve",
        "Valve Corporation",
        "Epic Games",
        "Epic Games, Inc.",
        "BootstrapPackagedGame"
    };

    private static readonly string[] ExeSuffixesToStrip =
    [
        "-Win64-Shipping",
        "-Win32-Shipping",
        "_Win64_Shipping",
        "-x64",
        "_x64",
        "-x86",
        "_x86"
    ];

    private readonly IMetadataFileSystem _fs;

    public LocalMetadataExtractor(IMetadataFileSystem? fileSystem = null)
    {
        _fs = fileSystem ?? PhysicalMetadataFileSystem.Instance;
    }

    public ExtractedGameMetadata Extract(string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);

        var fullExePath = Path.GetFullPath(exePath.Trim());
        var exeDir = Path.GetDirectoryName(fullExePath);

        var (folderTitle, candidateGameDir) = ResolveParentFolderTitle(exeDir);
        var gogManifest = TryReadGogManifest(exeDir, candidateGameDir);
        var peInfo = _fs.GetVersionMetadata(fullExePath);

        var peProduct = FilterGenericVersion(peInfo?.ProductName);
        var peCompany = FilterGenericVersion(peInfo?.CompanyName);

        var gogTitle = CleanText(gogManifest?.Name);
        var gogDeveloper = CleanText(gogManifest?.Developer);

        var displayName = gogTitle
            ?? folderTitle
            ?? peProduct
            ?? CleanExecutableName(fullExePath);

        var developer = gogDeveloper ?? peCompany;

        return new ExtractedGameMetadata(displayName, developer);
    }

    private GogGameManifest? TryReadGogManifest(string? exeDir, string? resolvedGameDir)
    {
        var checkedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in EnumerateCandidateGogDirs(exeDir, resolvedGameDir))
        {
            if (string.IsNullOrWhiteSpace(dir) || !checkedDirs.Add(dir) || !_fs.DirectoryExists(dir))
                continue;

            var files = _fs.EnumerateFiles(dir, "goggame-*.info");
            foreach (var file in files)
            {
                try
                {
                    var json = _fs.ReadAllText(file);
                    var manifest = JsonSerializer.Deserialize(json, TactusJsonContext.Default.GogGameManifest);
                    if (!string.IsNullOrWhiteSpace(manifest?.Name))
                        return manifest;
                }
                catch (JsonException)
                {
                }
                catch (IOException)
                {
                }
            }
        }

        return null;
    }

    private static IEnumerable<string?> EnumerateCandidateGogDirs(string? exeDir, string? resolvedGameDir)
    {
        if (!string.IsNullOrWhiteSpace(exeDir))
        {
            yield return exeDir;
            yield return Path.GetDirectoryName(exeDir);
        }

        if (!string.IsNullOrWhiteSpace(resolvedGameDir))
            yield return resolvedGameDir;
    }

    private static (string? Title, string? DirectoryPath) ResolveParentFolderTitle(string? startDir)
    {
        var current = startDir;
        while (!string.IsNullOrWhiteSpace(current))
        {
            var trimmed = Path.TrimEndingDirectorySeparator(current);
            var folderName = Path.GetFileName(trimmed);

            if (string.IsNullOrWhiteSpace(folderName))
                return (null, null);

            if (GenericSubfolders.Contains(folderName))
            {
                current = Path.GetDirectoryName(trimmed);
                continue;
            }

            if (ContainerStopFolders.Contains(folderName))
                return (null, null);

            return (folderName.Trim(), trimmed);
        }

        return (null, null);
    }

    private static string? FilterGenericVersion(string? raw)
    {
        var cleaned = CleanText(raw);
        if (cleaned is null || GenericVersionValues.Contains(cleaned))
            return null;

        return cleaned;
    }

    private static string CleanExecutableName(string fullExePath)
    {
        var name = Path.GetFileNameWithoutExtension(fullExePath).Trim();
        foreach (var suffix in ExeSuffixesToStrip)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        var normalized = name.Replace('_', ' ').Replace('.', ' ').Trim();
        normalized = string.Join(' ', normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(normalized) ? name : normalized;
    }

    private static string? CleanText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

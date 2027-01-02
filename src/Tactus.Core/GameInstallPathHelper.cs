using System.Text;

namespace Tactus.Core;

public readonly record struct GameDirectorySizeResult(string RootDirectory, string FolderName, long TotalBytes);

public static class GameInstallPathHelper
{
    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly string[] IgnoredExeSubstrings =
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
        "vcredist",
        "dxsetup",
        "anticheat",
        "easyanticheat",
        "battleye",
        "prereq"
    ];

    private static readonly string[] IgnoredExePrefixes =
    [
        "UnityCrashHandler",
        "UE4Prereq",
        "UE5Prereq",
        "UEPrereq",
        "CrashReportClient",
        "UnrealCEFSubProcess",
        "EpicWebHelper",
        "BsSndRpt",
        "BEService",
        "EasyAntiCheat"
    ];

    private static readonly string[] BootstrapperSubstrings =
    [
        "bootstrap",
        "start_protected_game",
        "preloader",
        "patcher",
        "downloader",
        "repair",
        "benchmark",
        "dedicatedserver"
    ];

    private static readonly string[] UtilitySubstrings =
    [
        "config",
        "settings",
        "editor",
        "modmanager"
    ];

    private static readonly HashSet<string> GenericBinarySubfolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin32", "bin64", "x64", "x86", "binaries", "win64", "win32", "wingdk",
        "shipping", "engine", "game", "release", "retail", "system", "launcher", "client",
        "windowsnoeditor", "windows", "dx11", "dx12"
    };

    private static readonly HashSet<string> GenericLibraryStopRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "Games", "Game", "GOG Games", "Epic Games", "XboxGames", "Steam", "SteamLibrary",
        "steamapps", "common", "Program Files", "Program Files (x86)", "Users",
        "Desktop", "Downloads", "Documents", "Apps", "ProgramData", "Riot Games",
        "Origin Games", "EA Games", "Ubisoft Game Launcher", "Battle.net"
    };

    private static readonly HashSet<string> GenericExecutableDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "client",
        "game",
        "shipping",
        "unrealgame",
        "ue4game",
        "ue5game",
        "bootstrappackagedgame",
        "win64-shipping",
        "client-win64-shipping",
        "launcher"
    };

    public static bool IsIgnoredExecutableName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        var name = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrWhiteSpace(name))
            return true;

        if (string.Equals(name, "Tactus.Daemon.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "Tactus.UI.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        if (RuleMatcher.IsIgnoredFolderHelper(name))
            return true;

        foreach (var prefix in IgnoredExePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var sub in IgnoredExeSubstrings)
        {
            if (name.Contains(sub, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsGenericExecutableDisplayName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return true;

        var trimmed = displayName.Trim();
        return GenericExecutableDisplayNames.Contains(trimmed) ||
               trimmed.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith("-Win32-Shipping", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUnrealShippingExecutable(string? exePath) => GetUnrealShippingPriority(exePath) > 0;

    public static int GetUnrealShippingPriority(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return 0;

        var stem = Path.GetFileNameWithoutExtension(exePath);
        var normalized = exePath.Replace('/', '\\');
        var priority = 0;

        if (stem.Contains("win64-shipping", StringComparison.OrdinalIgnoreCase) ||
            stem.Contains("wingdk-shipping", StringComparison.OrdinalIgnoreCase))
        {
            priority += 4;
        }
        else if (stem.Contains("win32-shipping", StringComparison.OrdinalIgnoreCase) ||
                 stem.EndsWith("-shipping", StringComparison.OrdinalIgnoreCase))
        {
            priority += 3;
        }

        if (normalized.Contains(@"\binaries\win64\", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\binaries\wingdk\", StringComparison.OrdinalIgnoreCase))
        {
            priority += 2;
        }
        else if (normalized.Contains(@"\binaries\win32\", StringComparison.OrdinalIgnoreCase))
        {
            priority += 1;
        }

        return priority;
    }

    public static bool IsLauncherOrBootstrapperName(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        var stem = Path.GetFileNameWithoutExtension(exePath);
        if (string.IsNullOrWhiteSpace(stem))
            return false;

        if (stem.Contains("launcher", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var token in BootstrapperSubstrings)
        {
            if (stem.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static int ScoreExecutableCandidate(
        string exePath,
        string gameRootDirectory,
        long fileSizeBytes = 0,
        string? gameNameHint = null)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return int.MinValue / 2;

        var fileName = Path.GetFileName(exePath);
        if (IsIgnoredExecutableName(fileName))
            return int.MinValue / 2;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var stemSlug = NormalizeAlnum(stem);
        var normalized = exePath.Replace('/', '\\');
        var score = 0;

        var isWin64Shipping = stem.Contains("win64-shipping", StringComparison.OrdinalIgnoreCase) ||
                              stem.Contains("wingdk-shipping", StringComparison.OrdinalIgnoreCase);
        var isWin32Shipping = stem.Contains("win32-shipping", StringComparison.OrdinalIgnoreCase) ||
                              stem.EndsWith("-shipping", StringComparison.OrdinalIgnoreCase);
        var isShipping = isWin64Shipping || isWin32Shipping;

        if (isWin64Shipping)
            score += 320;
        else if (isWin32Shipping)
            score += 260;

        var inEngineBinaries = normalized.Contains(@"\engine\binaries\", StringComparison.OrdinalIgnoreCase);
        var inWin64Binaries = normalized.Contains(@"\binaries\win64\", StringComparison.OrdinalIgnoreCase) ||
                              normalized.Contains(@"\binaries\wingdk\", StringComparison.OrdinalIgnoreCase);
        var inWin32Binaries = normalized.Contains(@"\binaries\win32\", StringComparison.OrdinalIgnoreCase);

        if (inEngineBinaries)
            score -= 400;
        else if (inWin64Binaries)
            score += 120;
        else if (inWin32Binaries)
            score += 90;
        else if (normalized.Contains(@"\bin\x64\", StringComparison.OrdinalIgnoreCase) ||
                 normalized.Contains(@"\bin64\", StringComparison.OrdinalIgnoreCase))
            score += 35;

        if (stem.Contains("launcher", StringComparison.OrdinalIgnoreCase))
            score -= 220;

        foreach (var token in BootstrapperSubstrings)
        {
            if (stem.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score -= 180;
                break;
            }
        }

        foreach (var token in UtilitySubstrings)
        {
            if (stem.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score -= 110;
                break;
            }
        }

        var folderName = !string.IsNullOrWhiteSpace(gameRootDirectory)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(gameRootDirectory))
            : string.Empty;
        var gameSlug = NormalizeAlnum(gameNameHint ?? string.Empty);
        var folderSlug = NormalizeAlnum(folderName);

        if (!string.IsNullOrEmpty(gameSlug) && string.Equals(stemSlug, gameSlug, StringComparison.Ordinal))
            score += 70;
        else if (!string.IsNullOrEmpty(folderSlug) && string.Equals(stemSlug, folderSlug, StringComparison.Ordinal))
            score += 60;
        else if (!string.IsNullOrEmpty(gameSlug) &&
                 (stemSlug.Contains(gameSlug, StringComparison.Ordinal) ||
                  (stemSlug.Length >= 4 && gameSlug.Contains(stemSlug, StringComparison.Ordinal))))
            score += 40;
        else if (!string.IsNullOrEmpty(folderSlug) &&
                 (stemSlug.Contains(folderSlug, StringComparison.Ordinal) ||
                  (stemSlug.Length >= 4 && folderSlug.Contains(stemSlug, StringComparison.Ordinal))))
            score += 35;

        var depth = ComputeRelativeDepth(gameRootDirectory, exePath);
        if (depth == 0)
            score += 15;
        else if (depth == 1)
            score += 8;

        if (fileSizeBytes >= 10L * 1024 * 1024)
            score += 30;
        else if (fileSizeBytes >= 2L * 1024 * 1024)
            score += 15;
        else if (fileSizeBytes > 0 && fileSizeBytes < 512 * 1024)
            score -= 10;

        return score;
    }

    public static string? SelectBestExecutable(
        string gameRootDirectory,
        IReadOnlyList<string> candidateExePaths,
        string? gameNameHint = null)
    {
        ArgumentNullException.ThrowIfNull(candidateExePaths);
        if (candidateExePaths.Count == 0)
            return null;

        var scored = new List<(string Path, int Score, int ShippingPriority, long SizeBytes)>(candidateExePaths.Count);
        foreach (var candidate in candidateExePaths)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            var fileName = Path.GetFileName(candidate);
            if (IsIgnoredExecutableName(fileName))
                continue;

            long sizeBytes = 0;
            try
            {
                if (File.Exists(candidate))
                    sizeBytes = new FileInfo(candidate).Length;
            }
            catch (Exception ex) when (IsRecoverableDirectoryException(ex))
            {
            }

            var score = ScoreExecutableCandidate(candidate, gameRootDirectory, sizeBytes, gameNameHint);
            var shippingPriority = GetUnrealShippingPriority(candidate);
            scored.Add((candidate, score, shippingPriority, sizeBytes));
        }

        if (scored.Count == 0)
            return null;

        scored.Sort(static (a, b) =>
        {
            var scoreCmp = b.Score.CompareTo(a.Score);
            if (scoreCmp != 0)
                return scoreCmp;

            var shippingCmp = b.ShippingPriority.CompareTo(a.ShippingPriority);
            if (shippingCmp != 0)
                return shippingCmp;

            var sizeCmp = b.SizeBytes.CompareTo(a.SizeBytes);
            if (sizeCmp != 0)
                return sizeCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
        });

        return scored[0].Path;
    }

    public static string? ResolveGameInstallRoot(string? exeOrDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(exeOrDirectoryPath))
            return null;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(exeOrDirectoryPath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        string? current;
        if (Directory.Exists(fullPath))
        {
            current = TrimNonRootTrailingSeparator(fullPath);
        }
        else if (Path.HasExtension(fullPath) &&
                 string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            current = Path.GetDirectoryName(fullPath);
        }
        else if (File.Exists(fullPath))
        {
            current = Path.GetDirectoryName(fullPath);
        }
        else
        {
            current = TrimNonRootTrailingSeparator(fullPath);
        }

        if (string.IsNullOrWhiteSpace(current))
            return null;

        current = TrimNonRootTrailingSeparator(current);
        var climbedUnrealBinaries = false;

        while (true)
        {
            var folderName = Path.GetFileName(current);
            if (string.IsNullOrWhiteSpace(folderName) || !GenericBinarySubfolders.Contains(folderName))
                break;

            var parent = Path.GetDirectoryName(current);
            if (!CanSafelyClimbTo(parent))
                break;

            if (string.Equals(folderName, "binaries", StringComparison.OrdinalIgnoreCase))
                climbedUnrealBinaries = true;

            current = TrimNonRootTrailingSeparator(parent!);
        }

        // Handle Unreal Engine custom project subfolder (e.g. "<GameRoot>\SB\Binaries\Win64\SB-Win64-Shipping.exe")
        // where the project folder sits alongside an "Engine" directory inside the true game install root.
        if (climbedUnrealBinaries)
        {
            var parent = Path.GetDirectoryName(current);
            if (CanSafelyClimbTo(parent))
            {
                var trimmedParent = TrimNonRootTrailingSeparator(parent!);
                if (Directory.Exists(Path.Combine(trimmedParent, "Engine")))
                    current = trimmedParent;
            }
        }

        return current;
    }

    public static bool IsUnsafeDirectoryForSizeWalk(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return true;

        string fullPath;
        try
        {
            fullPath = TrimNonRootTrailingSeparator(Path.GetFullPath(directoryPath.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        var pathRoot = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrWhiteSpace(pathRoot) &&
            string.Equals(
                Path.TrimEndingDirectorySeparator(fullPath),
                Path.TrimEndingDirectorySeparator(pathRoot),
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var folderName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(folderName))
            return true;

        if (GenericLibraryStopRoots.Contains(folderName) ||
            string.Equals(folderName, "Windows", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folderName, "System32", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        ReadOnlySpan<Environment.SpecialFolder> protectedRoots =
        [
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.Windows
        ];

        foreach (var special in protectedRoots)
        {
            try
            {
                var specialPath = Environment.GetFolderPath(special);
                if (!string.IsNullOrWhiteSpace(specialPath) &&
                    string.Equals(
                        fullPath,
                        TrimNonRootTrailingSeparator(Path.GetFullPath(specialPath)),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
            }
        }

        return false;
    }

    public static GameDirectorySizeResult CalculateDirectorySize(
        string exeOrDirectoryPath,
        CancellationToken cancellationToken = default)
    {
        var dir = ResolveGameInstallRoot(exeOrDirectoryPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || IsUnsafeDirectoryForSizeWalk(dir))
            return new GameDirectorySizeResult(dir ?? string.Empty, string.Empty, 0L);

        var folderName = Path.GetFileName(TrimNonRootTrailingSeparator(dir));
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

        return new GameDirectorySizeResult(dir, folderName, totalBytes);
    }

    private static bool CanSafelyClimbTo(string? candidateParent)
    {
        if (string.IsNullOrWhiteSpace(candidateParent))
            return false;

        var trimmed = TrimNonRootTrailingSeparator(candidateParent);
        var pathRoot = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrWhiteSpace(pathRoot) &&
            string.Equals(
                Path.TrimEndingDirectorySeparator(trimmed),
                Path.TrimEndingDirectorySeparator(pathRoot),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parentName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(parentName))
            return false;

        if (GenericLibraryStopRoots.Contains(parentName))
            return false;

        return true;
    }

    private static string TrimNonRootTrailingSeparator(string path)
    {
        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrWhiteSpace(root) &&
            string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return Path.TrimEndingDirectorySeparator(path);
    }

    private static int ComputeRelativeDepth(string? rootDirectory, string exePath)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            return 0;

        try
        {
            var rel = Path.GetRelativePath(rootDirectory, exePath);
            if (rel.StartsWith("..", StringComparison.Ordinal))
                return 0;

            var depth = 0;
            foreach (var ch in rel)
            {
                if (ch is '\\' or '/')
                    depth++;
            }

            return depth;
        }
        catch
        {
            return 0;
        }
    }

    private static string NormalizeAlnum(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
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
}

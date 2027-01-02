namespace Tactus.Core;

public sealed class DataPaths
{
    public const string DaemonMutexName = @"Local\Tactus_DaemonMutex";
    public const string ConfigReloadEventName = @"Local\Tactus_ConfigReload";
    public const string PortableFlagFileName = "portable.flag";
    public const string DatabaseFileName = "tactus.db";
    public const string IconsFolderName = "icons";
    public const string BackupsFolderName = "backups";

    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string IconsDirectory { get; }
    public string BackupsDirectory { get; }
    public bool IsPortable { get; }

    public DataPaths(string? overrideDirectory = null)
        : this(
            overrideDirectory,
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
    {
    }

    public DataPaths(string? overrideDirectory, string baseDirectory, string localAppDataDirectory)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            DataDirectory = Path.GetFullPath(overrideDirectory);
            IsPortable = false;
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
            var flagPath = Path.Combine(baseDirectory, PortableFlagFileName);
            if (File.Exists(flagPath))
            {
                DataDirectory = Path.GetFullPath(baseDirectory);
                IsPortable = true;
            }
            else
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(localAppDataDirectory);
                DataDirectory = Path.GetFullPath(Path.Combine(localAppDataDirectory, "Tactus"));
                IsPortable = false;
            }
        }

        DatabasePath = Path.Combine(DataDirectory, DatabaseFileName);
        IconsDirectory = Path.Combine(DataDirectory, IconsFolderName);
        BackupsDirectory = Path.Combine(DataDirectory, BackupsFolderName);
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(IconsDirectory);
    }

    public static string GetCustomIconFileName(long gameId) => $"custom-{gameId}.png";

    public string GetCustomIconPath(long gameId) => Path.Combine(IconsDirectory, GetCustomIconFileName(gameId));
}

public static class PathNormalizer
{
    public static string? NormalizeExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return null;

        try
        {
            var trimmed = exePath.Trim();
            if (trimmed.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return null;

            return Path.GetFullPath(trimmed).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Strips ONLY a leading Windows drive letter (e.g. <c>c:\games\title\game.exe</c> -> <c>\games\title\game.exe</c>).
    /// Returns <see langword="null"/> for UNC, relative, or malformed paths.
    /// </summary>
    public static string? StripDriveLetter(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string normalized;
        try
        {
            normalized = Path.GetFullPath(path.Trim()).ToLowerInvariant();
        }
        catch
        {
            return null;
        }

        if (normalized.Length >= 3 &&
            char.IsAsciiLetter(normalized[0]) &&
            normalized[1] == ':' &&
            normalized[2] == '\\')
        {
            return normalized[2..];
        }

        return null;
    }

    public static string? NormalizeFolderPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return null;

        var full = Path.GetFullPath(folderPath.Trim());
        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = Path.TrimEndingDirectorySeparator(full);

        return full.ToLowerInvariant();
    }

    public static string NormalizeFolderPrefix(string folderPath)
    {
        var normalized = NormalizeFolderPath(folderPath)
            ?? throw new ArgumentException("Folder path cannot be empty.", nameof(folderPath));

        return normalized.EndsWith(Path.DirectorySeparatorChar)
            ? normalized
            : normalized + Path.DirectorySeparatorChar;
    }

    public static string NormalizeFolderDisplayName(string folderPath)
    {
        var normalized = NormalizeFolderPath(folderPath)
            ?? throw new ArgumentException("Folder path cannot be empty.", nameof(folderPath));

        var trimmed = Path.TrimEndingDirectorySeparator(normalized);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? normalized : name;
    }

    public static string NormalizeExeName(string exeNameOrPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exeNameOrPath);
        var fileName = Path.GetFileName(exeNameOrPath.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("Invalid executable name.", nameof(exeNameOrPath));

        return fileName.ToLowerInvariant();
    }

    public static string? ValidateIconCachePath(string? iconCachePath)
    {
        if (iconCachePath is null)
            return null;

        if (string.IsNullOrWhiteSpace(iconCachePath) ||
            Path.IsPathRooted(iconCachePath) ||
            iconCachePath.Contains('\\') ||
            iconCachePath.Contains('/') ||
            iconCachePath.Contains(':') ||
            iconCachePath.Contains("..", StringComparison.Ordinal) ||
            iconCachePath == "." ||
            !string.Equals(Path.GetFileName(iconCachePath), iconCachePath, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "IconCachePath must be a relative filename without path root, directory separators, or '..'.",
                nameof(iconCachePath));
        }

        return iconCachePath;
    }
}

namespace Tactus.Core;

public sealed class DataPaths
{
    public const string DaemonMutexName = @"Local\Tactus_DaemonMutex";
    public const string ConfigReloadEventName = @"Local\Tactus_ConfigReload";
    public const string PortableFlagFileName = "portable.flag";
    public const string DatabaseFileName = "tactus.db";
    public const string IconsFolderName = "icons";

    public string DataDirectory { get; }
    public string DatabasePath { get; }
    public string IconsDirectory { get; }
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
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(IconsDirectory);
    }
}

public static class PathNormalizer
{
    public static string? NormalizeExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return null;

        return Path.GetFullPath(exePath.Trim()).ToLowerInvariant();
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

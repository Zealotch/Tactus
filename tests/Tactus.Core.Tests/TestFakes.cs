namespace Tactus.Core.Tests;

public sealed class FakeUnbiasedClock(TimeSpan initial = default) : IUnbiasedClock
{
    private TimeSpan _current = initial;

    public TimeSpan GetUnbiasedTime() => _current;

    public void Advance(TimeSpan delta) => _current += delta;

    public void Set(TimeSpan value) => _current = value;
}

public sealed class FakeSystemClock(DateTimeOffset? initialUtc = null) : ISystemClock
{
    public DateTimeOffset UtcNow { get; private set; } =
        (initialUtc ?? new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero)).ToUniversalTime();

    public void Advance(TimeSpan delta) => UtcNow = UtcNow.Add(delta);

    public void Set(DateTimeOffset value) => UtcNow = value.ToUniversalTime();
}

public sealed class FakeMetadataFileSystem : IMetadataFileSystem
{
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PeVersionMetadata> _versionMetadata = new(StringComparer.OrdinalIgnoreCase);

    public void AddFile(string path, string content)
    {
        var full = Path.GetFullPath(path);
        _files[full] = content;
        AddDirectoryChain(Path.GetDirectoryName(full));
    }

    public void SetExeMetadata(string exePath, string? productName, string? companyName)
    {
        var full = Path.GetFullPath(exePath);
        _versionMetadata[full] = new PeVersionMetadata(productName, companyName);
        AddDirectoryChain(Path.GetDirectoryName(full));
    }

    public void AddDirectoryChain(string? dir)
    {
        var current = dir;
        while (!string.IsNullOrWhiteSpace(current))
        {
            var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
            if (!_directories.Add(trimmed))
                break;
            current = Path.GetDirectoryName(trimmed);
        }
    }

    public bool DirectoryExists(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return _directories.Contains(trimmed);
    }

    public IReadOnlyList<string> EnumerateFiles(string directoryPath, string searchPattern)
    {
        var targetDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        var prefix = searchPattern.StartsWith("goggame-", StringComparison.OrdinalIgnoreCase) ? "goggame-" : string.Empty;
        var suffix = searchPattern.EndsWith(".info", StringComparison.OrdinalIgnoreCase) ? ".info" : string.Empty;

        var matches = new List<string>();
        foreach (var filePath in _files.Keys)
        {
            var dir = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(filePath) ?? string.Empty);
            if (!string.Equals(dir, targetDir, StringComparison.OrdinalIgnoreCase))
                continue;

            var fileName = Path.GetFileName(filePath);
            if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(filePath);
            }
        }

        matches.Sort(StringComparer.OrdinalIgnoreCase);
        return matches;
    }

    public string ReadAllText(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        if (!_files.TryGetValue(full, out var content))
            throw new FileNotFoundException("Fake file not found.", full);

        return content;
    }

    public PeVersionMetadata? GetVersionMetadata(string exePath)
    {
        var full = Path.GetFullPath(exePath);
        return _versionMetadata.TryGetValue(full, out var meta) ? meta : null;
    }
}

public sealed class TempDbScope : IDisposable
{
    public string TempDirectory { get; }
    public DataPaths Paths { get; }
    public TactusDb Db { get; }

    public TempDbScope()
    {
        TempDirectory = Path.Combine(Path.GetTempPath(), "TactusCoreTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TempDirectory);
        Paths = new DataPaths(overrideDirectory: TempDirectory);
        Paths.EnsureDirectoriesExist();
        Db = new TactusDb(Paths.DatabasePath);
        Db.Initialize();
    }

    public void Dispose()
    {
        Db.Dispose();
        try
        {
            if (Directory.Exists(TempDirectory))
                Directory.Delete(TempDirectory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

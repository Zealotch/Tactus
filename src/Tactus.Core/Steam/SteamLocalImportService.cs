using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace Tactus.Core.Steam;

public sealed record SteamAccountInfo
{
    public required string AccountId { get; init; }
    public required string PersonaName { get; init; }
    public required string LocalConfigPath { get; init; }
    public required IReadOnlyDictionary<string, int> PlaytimeMinutesByAppId { get; init; }

    public string DisplayLabel => string.Equals(PersonaName, AccountId, StringComparison.OrdinalIgnoreCase)
        ? AccountId
        : $"{PersonaName} ({AccountId})";

    public override string ToString() => DisplayLabel;
}

public sealed record SteamInstalledGameCandidate
{
    public required string AppId { get; init; }
    public required string DisplayName { get; init; }
    public required string InstallDirectory { get; init; }
    public required string LibraryPath { get; init; }
    public string? DetectedExePath { get; init; }
    public string? RelativeExePath { get; init; }
    public bool UseFolderRuleFallback { get; init; }
    public long SizeOnDiskBytes { get; init; }
    public int SteamPlaytimeMinutes { get; init; }
    public long SteamPlaytimeSeconds => SteamPlaytimeMinutes * 60L;
    public bool AlreadyInTactus { get; init; }
    public long? ExistingGameId { get; init; }
    public long ExistingRecordedSeconds { get; init; }
    public long ExistingManualOffsetSeconds { get; init; }
}

public sealed record SteamGameImportRequest
{
    public required SteamInstalledGameCandidate Candidate { get; init; }
    public bool UpdateExistingOffsetIfPresent { get; init; } = true;
}

public readonly record struct SteamImportedExecutable(long GameId, string ExePath);

public sealed record SteamImportResult
{
    public int ImportedCount { get; init; }
    public int UpdatedCount { get; init; }
    public int SkippedCount { get; init; }
    public IReadOnlyList<SteamImportedExecutable> ImportedExecutables { get; init; } = [];
}

public static class SteamLocalImportService
{
    private const int MaxExeScanDepth = 5;

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly HashSet<string> IgnoredRuntimeAppIds = new(StringComparer.Ordinal)
    {
        "228980",
        "858280",
        "930400",
        "961940",
        "1054830",
        "1070560",
        "1113280",
        "1245040",
        "1391110",
        "1420170",
        "1493710",
        "1580130",
        "1628350",
        "1887720",
        "2180100",
        "2348590",
        "2805730"
    };

    private static readonly HashSet<string> SkipSubdirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "_commonredist",
        "redist",
        "directx",
        "vcredist",
        "dotnet",
        "support",
        "extras",
        "soundtrack",
        "artbook",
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
        "vcredist",
        "vc_redist",
        "dxsetup",
        "dotnet",
        "updater",
        "ueprereq",
        "ue4prereq",
        "ue5prereq",
        "epicwebhelper",
        "unrealcefsubprocess",
        "bssndrpt",
        "easyanticheat",
        "battleye",
        "beservice",
        "webview2",
        "cefsubprocess",
        "benchmark",
        "dedicatedserver",
        "_server",
        "-server",
        "gameserver"
    ];

    private static readonly HashSet<string> IgnoredExactExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "7z.exe",
        "7za.exe",
        "ffmpeg.exe",
        "ffprobe.exe",
        "python.exe",
        "pythonw.exe",
        "node.exe",
        "java.exe",
        "javaw.exe",
        "cmd.exe",
        "powershell.exe",
        "config.exe",
        "settings.exe",
        "register.exe",
        "activate.exe"
    };

    public static string? DetectSteamInstallPath()
    {
        var candidates = new List<string?>();

        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            candidates.Add(hkcu?.GetValue("SteamPath") as string);
        }
        catch
        {
        }

        try
        {
            using var hklmWow = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            candidates.Add(hklmWow?.GetValue("InstallPath") as string);
        }
        catch
        {
        }

        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            candidates.Add(hklm?.GetValue("InstallPath") as string);
        }
        catch
        {
        }

        candidates.Add(@"C:\Program Files (x86)\Steam");
        candidates.Add(@"C:\Program Files\Steam");

        foreach (var raw in candidates)
        {
            var normalized = TryNormalizeExistingDirectory(raw);
            if (normalized is not null)
                return normalized;
        }

        return null;
    }

    public static IReadOnlyList<SteamAccountInfo> DiscoverAccounts(string steamRoot)
    {
        var normalizedRoot = TryNormalizeExistingDirectory(steamRoot);
        if (normalizedRoot is null)
            return [];

        var userdataDir = Path.Combine(normalizedRoot, "userdata");
        if (!Directory.Exists(userdataDir))
            return [];

        var accounts = new List<SteamAccountInfo>();
        IEnumerable<string> accountDirs;
        try
        {
            accountDirs = Directory.EnumerateDirectories(userdataDir, "*", SafeEnumOptions);
        }
        catch (Exception ex) when (IsRecoverableIo(ex))
        {
            return [];
        }

        foreach (var accountDir in accountDirs)
        {
            var accountId = Path.GetFileName(Path.TrimEndingDirectorySeparator(accountDir));
            if (string.IsNullOrWhiteSpace(accountId))
                continue;

            var localConfigPath = Path.Combine(accountDir, "config", "localconfig.vdf");
            if (!File.Exists(localConfigPath))
                continue;

            var parsed = ValveVdfParser.ParseFile(localConfigPath);
            var store = parsed.Root.GetChild("UserLocalConfigStore");

            var persona = store?.GetStringByPath("friends", "PersonaName")
                ?? store?.GetStringByPath("System", "PersonaName");
            if (string.IsNullOrWhiteSpace(persona))
                persona = accountId;
            else
                persona = persona.Trim();

            var playtimeByApp = new Dictionary<string, int>(StringComparer.Ordinal);
            var appsNode = store?.GetByPath("Software", "Valve", "Steam", "apps");
            if (appsNode is { IsObject: true })
            {
                foreach (var appNode in appsNode.Children)
                {
                    if (!appNode.IsObject || string.IsNullOrWhiteSpace(appNode.Name))
                        continue;

                    var playtimeRaw = appNode.GetString("Playtime");
                    if (int.TryParse(playtimeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
                        playtimeByApp[appNode.Name.Trim()] = minutes;
                }
            }

            accounts.Add(new SteamAccountInfo
            {
                AccountId = accountId,
                PersonaName = persona,
                LocalConfigPath = localConfigPath,
                PlaytimeMinutesByAppId = playtimeByApp
            });
        }

        accounts.Sort(static (a, b) =>
        {
            var countCmp = b.PlaytimeMinutesByAppId.Count.CompareTo(a.PlaytimeMinutesByAppId.Count);
            if (countCmp != 0)
                return countCmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.PersonaName, b.PersonaName);
        });

        return accounts;
    }

    public static IReadOnlyList<string> DiscoverLibraryFolders(string steamRoot)
    {
        var normalizedRoot = TryNormalizeExistingDirectory(steamRoot);
        if (normalizedRoot is null)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libraries = new List<string>();

        void TryAddLibrary(string? rawPath)
        {
            var dir = TryNormalizeExistingDirectory(rawPath);
            if (dir is not null && seen.Add(dir))
                libraries.Add(dir);
        }

        TryAddLibrary(normalizedRoot);

        var vdfPath = Path.Combine(normalizedRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            var parsed = ValveVdfParser.ParseFile(vdfPath);
            var rootNode = parsed.Root.GetChild("libraryfolders");
            if (rootNode is { IsObject: true })
            {
                foreach (var entry in rootNode.Children)
                {
                    if (entry.IsObject)
                    {
                        TryAddLibrary(entry.GetString("path"));
                    }
                    else if (!string.IsNullOrWhiteSpace(entry.Value) &&
                             int.TryParse(entry.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    {
                        TryAddLibrary(entry.Value);
                    }
                }
            }
        }

        return libraries;
    }

    public static IReadOnlyList<SteamInstalledGameCandidate> ScanInstalledGames(
        string steamRoot,
        SteamAccountInfo? account,
        TactusDb db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var libraries = DiscoverLibraryFolders(steamRoot);
        if (libraries.Count == 0)
            return [];

        var existingIndex = BuildExistingGameIndex(db);
        var seenAppIds = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<SteamInstalledGameCandidate>();

        foreach (var library in libraries)
        {
            var steamappsDir = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamappsDir))
                continue;

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamappsDir, "appmanifest_*.acf", SafeEnumOptions);
            }
            catch (Exception ex) when (IsRecoverableIo(ex))
            {
                continue;
            }

            foreach (var manifestPath in manifests)
            {
                var parsed = ValveVdfParser.ParseFile(manifestPath);
                var appState = parsed.Root.GetChild("AppState");
                if (appState is null || !appState.IsObject)
                    continue;

                var appId = appState.GetString("appid")?.Trim();
                var name = appState.GetString("name")?.Trim();
                var installDirName = appState.GetString("installdir")?.Trim();

                if (string.IsNullOrWhiteSpace(appId) ||
                    string.IsNullOrWhiteSpace(name) ||
                    string.IsNullOrWhiteSpace(installDirName))
                {
                    continue;
                }

                if (IgnoredRuntimeAppIds.Contains(appId) || !seenAppIds.Add(appId))
                    continue;

                var installDir = TryNormalizeExistingDirectory(Path.Combine(steamappsDir, "common", installDirName));
                if (installDir is null)
                    continue;

                long sizeOnDisk = 0;
                var sizeRaw = appState.GetString("SizeOnDisk");
                if (long.TryParse(sizeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSize) && parsedSize > 0)
                    sizeOnDisk = parsedSize;

                var detectedExe = DetectMainExecutable(installDir, name);
                string? relativeExe = null;
                bool useFolderFallback;
                if (detectedExe is not null)
                {
                    useFolderFallback = false;
                    relativeExe = Path.GetRelativePath(installDir, detectedExe);
                }
                else
                {
                    useFolderFallback = true;
                }

                var minutes = 0;
                if (account is not null && account.PlaytimeMinutesByAppId.TryGetValue(appId, out var acctMinutes) && acctMinutes > 0)
                    minutes = acctMinutes;

                var existing = existingIndex.FindMatch(detectedExe, installDir, name);

                candidates.Add(new SteamInstalledGameCandidate
                {
                    AppId = appId,
                    DisplayName = name,
                    InstallDirectory = installDir,
                    LibraryPath = library,
                    DetectedExePath = detectedExe,
                    RelativeExePath = relativeExe,
                    UseFolderRuleFallback = useFolderFallback,
                    SizeOnDiskBytes = sizeOnDisk,
                    SteamPlaytimeMinutes = minutes,
                    AlreadyInTactus = existing is not null,
                    ExistingGameId = existing?.Game.Id,
                    ExistingRecordedSeconds = existing?.RecordedSeconds ?? 0,
                    ExistingManualOffsetSeconds = existing?.Game.ManualOffsetSeconds ?? 0
                });
            }
        }

        candidates.Sort(static (a, b) =>
        {
            var existingCmp = a.AlreadyInTactus.CompareTo(b.AlreadyInTactus);
            if (existingCmp != 0)
                return existingCmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName);
        });

        return candidates;
    }

    public static SteamImportResult ImportSelectedGames(
        TactusDb db,
        IReadOnlyList<SteamGameImportRequest> items,
        bool importPlaytimeAsOffset,
        bool addSteamTag)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(items);

        var importedCount = 0;
        var updatedCount = 0;
        var skippedCount = 0;
        var importedExecutables = new List<SteamImportedExecutable>();
        var metadataExtractor = new LocalMetadataExtractor();
        var nowUtc = DateTimeOffset.UtcNow;

        foreach (var request in items)
        {
            var candidate = request.Candidate;
            var existingIndex = BuildExistingGameIndex(db);
            var existingSummary = existingIndex.FindMatch(candidate.DetectedExePath, candidate.InstallDirectory, candidate.DisplayName);

            if (existingSummary is null && candidate.ExistingGameId.HasValue)
            {
                var existingById = db.GetGameById(candidate.ExistingGameId.Value);
                if (existingById is not null)
                {
                    var stats = db.GetGameDetailStats(existingById.Id, nowUtc);
                    existingSummary = new GameSummary
                    {
                        Game = existingById,
                        RecordedSeconds = stats.RecordedSeconds
                    };
                }
            }

            if (existingSummary is not null)
            {
                if (importPlaytimeAsOffset &&
                    request.UpdateExistingOffsetIfPresent &&
                    candidate.SteamPlaytimeSeconds > 0)
                {
                    long adjustedOffset = Math.Max(0L, candidate.SteamPlaytimeSeconds - Math.Max(0L, existingSummary.RecordedSeconds));
                    if (existingSummary.Game.ManualOffsetSeconds != adjustedOffset)
                    {
                        var updated = existingSummary.Game with
                        {
                            ManualOffsetSeconds = adjustedOffset
                        };
                        if (db.UpdateGame(updated))
                            updatedCount++;
                        else
                            skippedCount++;
                    }
                    else
                    {
                        skippedCount++;
                    }
                }
                else
                {
                    skippedCount++;
                }

                continue;
            }

            RuleMatchMode mode;
            string exePath;
            string exeName;
            string? developer = null;

            if (!candidate.UseFolderRuleFallback && !string.IsNullOrWhiteSpace(candidate.DetectedExePath))
            {
                mode = RuleMatchMode.Executable;
                exePath = candidate.DetectedExePath;
                exeName = Path.GetFileName(candidate.DetectedExePath);
                try
                {
                    if (File.Exists(candidate.DetectedExePath))
                        developer = metadataExtractor.Extract(candidate.DetectedExePath).Developer;
                }
                catch
                {
                }
            }
            else
            {
                mode = RuleMatchMode.Folder;
                exePath = candidate.InstallDirectory;
                exeName = PathNormalizer.NormalizeFolderDisplayName(candidate.InstallDirectory);
            }

            var newGame = new Game
            {
                DisplayName = candidate.DisplayName.Trim(),
                Developer = developer,
                ExePath = exePath,
                ExeName = exeName,
                MatchMode = mode,
                ManualOffsetSeconds = importPlaytimeAsOffset ? Math.Max(0L, candidate.SteamPlaytimeSeconds) : 0L,
                TagsCsv = addSteamTag ? "Steam" : string.Empty,
                InstallSizeBytes = candidate.SizeOnDiskBytes > 0 ? candidate.SizeOnDiskBytes : null,
                InstallSizeUpdatedAtUtc = candidate.SizeOnDiskBytes > 0 ? nowUtc : null,
                CreatedAtUtc = nowUtc
            };

            try
            {
                var gameId = db.InsertGame(newGame);
                importedCount++;

                if (mode == RuleMatchMode.Executable && File.Exists(exePath))
                    importedExecutables.Add(new SteamImportedExecutable(gameId, exePath));
            }
            catch
            {
                skippedCount++;
            }
        }

        return new SteamImportResult
        {
            ImportedCount = importedCount,
            UpdatedCount = updatedCount,
            SkippedCount = skippedCount,
            ImportedExecutables = importedExecutables
        };
    }

    internal static string? DetectMainExecutable(string installDir, string gameName)
    {
        var discovered = new List<(string FullPath, string FileName, int Depth, long SizeBytes)>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((installDir, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();

            try
            {
                foreach (var file in Directory.EnumerateFiles(currentDir, "*.exe", SafeEnumOptions))
                {
                    var fileName = Path.GetFileName(file);
                    if (IsIgnoredSteamExe(fileName))
                        continue;

                    long sizeBytes = 0;
                    try
                    {
                        sizeBytes = new FileInfo(file).Length;
                    }
                    catch (Exception ex) when (IsRecoverableIo(ex))
                    {
                    }

                    discovered.Add((file, fileName, depth, sizeBytes));
                }
            }
            catch (Exception ex) when (IsRecoverableIo(ex))
            {
            }

            if (depth >= MaxExeScanDepth)
                continue;

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(currentDir, "*", SafeEnumOptions))
                {
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(subDir));
                    if (string.IsNullOrWhiteSpace(name) || SkipSubdirectories.Contains(name))
                        continue;

                    queue.Enqueue((subDir, depth + 1));
                }
            }
            catch (Exception ex) when (IsRecoverableIo(ex))
            {
            }
        }

        if (discovered.Count == 0)
            return null;

        if (discovered.Count == 1)
            return discovered[0].FullPath;

        var gameSlug = NormalizeAlnum(gameName);
        var folderSlug = NormalizeAlnum(Path.GetFileName(Path.TrimEndingDirectorySeparator(installDir)));
        var gameTokens = TokenizeName(gameName);
        var maxSize = discovered.Max(static d => d.SizeBytes);

        var scored = new List<(string FullPath, int Score, int Depth, long SizeBytes)>(discovered.Count);
        foreach (var item in discovered)
        {
            var stem = Path.GetFileNameWithoutExtension(item.FileName);
            var stemSlug = NormalizeAlnum(stem);
            var score = 0;

            if (!string.IsNullOrEmpty(gameSlug) && string.Equals(stemSlug, gameSlug, StringComparison.Ordinal))
                score += 100;
            else if (!string.IsNullOrEmpty(folderSlug) && string.Equals(stemSlug, folderSlug, StringComparison.Ordinal))
                score += 90;
            else if (!string.IsNullOrEmpty(gameSlug) &&
                     (stemSlug.Contains(gameSlug, StringComparison.Ordinal) ||
                      (stemSlug.Length >= 4 && gameSlug.Contains(stemSlug, StringComparison.Ordinal))))
                score += 55;
            else if (!string.IsNullOrEmpty(folderSlug) &&
                     (stemSlug.Contains(folderSlug, StringComparison.Ordinal) ||
                      (stemSlug.Length >= 4 && folderSlug.Contains(stemSlug, StringComparison.Ordinal))))
                score += 45;
            else if (gameTokens.Count > 0)
            {
                var matchedTokens = gameTokens.Count(t => stemSlug.Contains(t, StringComparison.Ordinal));
                if (matchedTokens > 0)
                    score += Math.Min(40, matchedTokens * 18);
            }

            var isWin64Shipping = stem.Contains("win64-shipping", StringComparison.OrdinalIgnoreCase);
            var isWin32Shipping = stem.Contains("win32-shipping", StringComparison.OrdinalIgnoreCase);
            var isGenericShipping = stem.EndsWith("-shipping", StringComparison.OrdinalIgnoreCase);
            if (isWin64Shipping || isWin32Shipping || isGenericShipping)
            {
                score += 160;
                if (isWin64Shipping)
                    score += 20;
            }

            var normalizedDirPath = item.FullPath.Replace('/', '\\');
            var inEngineBinaries = normalizedDirPath.Contains(@"\engine\binaries\", StringComparison.OrdinalIgnoreCase);
            var inWin64Binaries = normalizedDirPath.Contains(@"\binaries\win64\", StringComparison.OrdinalIgnoreCase);
            var inWin32Binaries = normalizedDirPath.Contains(@"\binaries\win32\", StringComparison.OrdinalIgnoreCase);
            if (inEngineBinaries)
                score -= 400;
            else if (inWin64Binaries)
                score += 55;
            else if (inWin32Binaries)
                score += 45;

            if (item.Depth == 0)
                score += 25;
            else if (item.Depth == 1)
                score += 10;

            if (stem.Contains("launcher", StringComparison.OrdinalIgnoreCase))
                score -= 120;

            if (GameInstallPathHelper.IsLauncherOrBootstrapperName(item.FullPath))
                score -= 60;

            if (item.SizeBytes >= 2 * 1024 * 1024)
                score += 15;
            if (maxSize > 0 && item.SizeBytes == maxSize && item.SizeBytes >= 512 * 1024)
                score += 10;

            scored.Add((item.FullPath, score, item.Depth, item.SizeBytes));
        }

        scored.Sort(static (a, b) =>
        {
            var scoreCmp = b.Score.CompareTo(a.Score);
            if (scoreCmp != 0)
                return scoreCmp;
            var depthCmp = a.Depth.CompareTo(b.Depth);
            if (depthCmp != 0)
                return depthCmp;
            var sizeCmp = b.SizeBytes.CompareTo(a.SizeBytes);
            if (sizeCmp != 0)
                return sizeCmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath);
        });

        var best = scored[0];
        var second = scored[1];
        if (best.Score >= 40 && best.Score - second.Score >= 15)
            return best.FullPath;

        return null;
    }

    private static bool IsIgnoredSteamExe(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        if (RuleMatcher.IsIgnoredFolderHelper(fileName))
            return true;

        if (IgnoredExactExeNames.Contains(fileName))
            return true;

        foreach (var token in IgnoredExeSubstrings)
        {
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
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

    private static List<string> TokenizeName(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                current.Append(char.ToLowerInvariant(ch));
            }
            else if (current.Length > 0)
            {
                if (current.Length >= 3)
                    result.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length >= 3)
            result.Add(current.ToString());

        return result;
    }

    private static string? TryNormalizeExistingDirectory(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return null;

        try
        {
            var cleaned = rawPath.Trim().Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(cleaned);
            var root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                full = Path.TrimEndingDirectorySeparator(full);

            return Directory.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return null;
        }
    }

    private static bool IsRecoverableIo(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException;

    private static ExistingGameIndex BuildExistingGameIndex(TactusDb db)
    {
        var summaries = db.GetGameSummaries(includeHidden: true);
        var rules = db.GetAllRules();
        return new ExistingGameIndex(summaries, rules);
    }

    private sealed class ExistingGameIndex
    {
        private readonly Dictionary<string, GameSummary> _byExePath = new(StringComparer.Ordinal);
        private readonly Dictionary<string, GameSummary> _byFolderPath = new(StringComparer.Ordinal);
        private readonly Dictionary<string, GameSummary> _byDisplayName = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string NormalizedExePath, GameSummary Summary)> _allExeRules = [];

        public ExistingGameIndex(IReadOnlyList<GameSummary> summaries, IReadOnlyList<GameRule> rules)
        {
            var byId = new Dictionary<long, GameSummary>(summaries.Count);
            foreach (var summary in summaries)
            {
                byId[summary.Game.Id] = summary;
                var nameKey = summary.Game.DisplayName.Trim();
                if (!string.IsNullOrEmpty(nameKey))
                    _byDisplayName.TryAdd(nameKey, summary);
            }

            foreach (var rule in rules)
            {
                if (!byId.TryGetValue(rule.GameId, out var summary) || string.IsNullOrWhiteSpace(rule.ExePath))
                    continue;

                if (rule.MatchMode == RuleMatchMode.Folder)
                {
                    var normFolder = PathNormalizer.NormalizeFolderPath(rule.ExePath);
                    if (normFolder is not null)
                        _byFolderPath.TryAdd(normFolder, summary);
                }
                else if (rule.MatchMode == RuleMatchMode.Executable)
                {
                    var normExe = PathNormalizer.NormalizeExePath(rule.ExePath);
                    if (normExe is not null)
                    {
                        _byExePath.TryAdd(normExe, summary);
                        _allExeRules.Add((normExe, summary));
                    }
                }
            }
        }

        public GameSummary? FindMatch(string? detectedExePath, string installDir, string displayName)
        {
            if (!string.IsNullOrWhiteSpace(detectedExePath))
            {
                var normExe = PathNormalizer.NormalizeExePath(detectedExePath);
                if (normExe is not null && _byExePath.TryGetValue(normExe, out var exeMatch))
                    return exeMatch;
            }

            var normFolder = PathNormalizer.NormalizeFolderPath(installDir);
            if (normFolder is not null)
            {
                if (_byFolderPath.TryGetValue(normFolder, out var folderMatch))
                    return folderMatch;

                var prefix = PathNormalizer.NormalizeFolderPrefix(installDir);
                foreach (var (ruleExePath, summary) in _allExeRules)
                {
                    if (ruleExePath.StartsWith(prefix, StringComparison.Ordinal))
                        return summary;
                }
            }

            var trimmedName = displayName.Trim();
            if (!string.IsNullOrEmpty(trimmedName) && _byDisplayName.TryGetValue(trimmedName, out var nameMatch))
                return nameMatch;

            return null;
        }
    }
}

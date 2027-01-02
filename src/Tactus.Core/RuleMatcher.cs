using System.Text.RegularExpressions;

namespace Tactus.Core;

public static class RegexValidator
{
    public static readonly RegexOptions RuleOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(100);

    public static void Validate(string pattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        _ = new Regex(pattern, RuleOptions, DefaultTimeout);
    }
}

public sealed class RuleMatcher
{
    private readonly TactusDb? _db;
    private volatile RuleSnapshot _snapshot = RuleSnapshot.Empty;

    public RuleMatcher(TactusDb? db = null)
    {
        _db = db;
        if (_db is not null)
            Reload();
    }

    public IReadOnlySet<string> TrackedExeNames => _snapshot.TrackedExeNames;
    public IReadOnlySet<string> TitleRegexExeNames => _snapshot.TitleRegexExeNames;
    public bool HasFolderRules => _snapshot.FolderRules.Count > 0;
    public bool HasPreservedPausedRules => _snapshot.HasPreservedPausedRules;
    public bool IsDriveLetterFallbackEnabled => _snapshot.DriveLetterFallbackEnabled;
    public int TrackedGameCount => _snapshot.TrackedGameCount;

    public string? GetGameDisplayName(long gameId) =>
        _snapshot.GameNamesById.TryGetValue(gameId, out var name) ? name : null;

    private static readonly string[] IgnoredFolderHelperTokens =
    [
        "crashreporter",
        "crashreportclient",
        "crashhandler",
        "unitycrashhandler",
        "ue4prereq",
        "ue5prereq",
        "ueprereq",
        "unins000",
        "uninstall",
        "redist",
        "vcredist",
        "vc_redist",
        "dxsetup",
        "dotnetfx",
        "easyanticheat_setup",
        "beservice",
        "webview2",
        "msedgewebview2",
        "cefsubprocess",
        "launcher_updater",
        "updater"
    ];

    public static bool IsIgnoredFolderHelper(string exeName)
    {
        if (string.IsNullOrWhiteSpace(exeName))
            return true;

        var fileName = Path.GetFileName(exeName.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
            return true;

        if (string.Equals(fileName, "tactus.daemon.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "tactus.ui.exe", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var token in IgnoredFolderHelperTokens)
        {
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Reloads all game rules from the attached database, intentionally passing <c>includeHidden: true</c>
    /// because <see cref="Game.IsHidden"/> only hides entries from the main UI view without stopping tracking.
    /// Paused games are excluded unless their ID is present in <paramref name="preserveActiveGameIds"/>.
    /// </summary>
    public void Reload(IReadOnlySet<long>? preserveActiveGameIds = null)
    {
        if (_db is null)
            throw new InvalidOperationException("No database attached to RuleMatcher.");

        LoadRules(
            _db.GetAllGames(includeHidden: true),
            _db.GetAllRules(),
            preserveActiveGameIds,
            driveLetterFallbackEnabled: _db.IsDriveLetterFallbackEnabled());
    }

    public void LoadRules(
        IEnumerable<Game> games,
        IReadOnlySet<long>? preserveActiveGameIds = null,
        bool driveLetterFallbackEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(games);
        var gameList = games as IReadOnlyList<Game> ?? games.ToList();
        var synthesizedRules = new List<GameRule>(gameList.Count);
        foreach (var game in gameList)
        {
            synthesizedRules.Add(new GameRule
            {
                Id = game.Id,
                GameId = game.Id,
                ExePath = game.ExePath,
                ExeName = game.ExeName,
                TitleRegex = game.TitleRegex,
                MatchMode = game.MatchMode
            });
        }

        LoadRules(gameList, synthesizedRules, preserveActiveGameIds, driveLetterFallbackEnabled);
    }

    public void LoadRules(
        IEnumerable<Game> games,
        IEnumerable<GameRule> rules,
        IReadOnlySet<long>? preserveActiveGameIds = null,
        bool driveLetterFallbackEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(games);
        ArgumentNullException.ThrowIfNull(rules);

        var allowedGameIds = new HashSet<long>();
        var gameNamesById = new Dictionary<long, string>();
        var hasPreservedPaused = false;

        foreach (var game in games)
        {
            gameNamesById[game.Id] = game.DisplayName;

            if (game.IsTrackingPaused)
            {
                if (preserveActiveGameIds is null || !preserveActiveGameIds.Contains(game.Id))
                    continue;
                hasPreservedPaused = true;
            }

            allowedGameIds.Add(game.Id);
        }

        var trackedExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var regexExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var regexRulesByExe = new Dictionary<string, List<CompiledRegexRule>>(StringComparer.OrdinalIgnoreCase);
        var directRulesByPath = new Dictionary<string, DirectRule>(StringComparer.Ordinal);
        var directRulesByRelativePath = new Dictionary<string, DirectRule>(StringComparer.Ordinal);
        var folderRules = new List<FolderRule>();
        var activeMatchedGameIds = new HashSet<long>();

        foreach (var rule in rules.OrderBy(static r => r.GameId).ThenBy(static r => r.Id))
        {
            if (!allowedGameIds.Contains(rule.GameId))
                continue;

            if (rule.MatchMode == RuleMatchMode.Folder)
            {
                if (string.IsNullOrWhiteSpace(rule.ExePath))
                    continue;

                try
                {
                    var prefix = PathNormalizer.NormalizeFolderPrefix(rule.ExePath);
                    var relativePrefix = PathNormalizer.StripDriveLetter(prefix);
                    if (relativePrefix is not null && !relativePrefix.EndsWith('\\'))
                        relativePrefix += '\\';
                    folderRules.Add(new FolderRule(rule.GameId, prefix, relativePrefix));
                    activeMatchedGameIds.Add(rule.GameId);
                }
                catch (ArgumentException)
                {
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(rule.ExeName))
                continue;

            var exeName = PathNormalizer.NormalizeExeName(rule.ExeName);

            if (!string.IsNullOrWhiteSpace(rule.TitleRegex))
            {
                Regex compiled;
                try
                {
                    compiled = new Regex(
                        rule.TitleRegex,
                        RegexValidator.RuleOptions,
                        RegexValidator.DefaultTimeout);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (!regexRulesByExe.TryGetValue(exeName, out var list))
                {
                    list = [];
                    regexRulesByExe[exeName] = list;
                }

                list.Add(new CompiledRegexRule(rule.GameId, compiled));
                trackedExes.Add(exeName);
                regexExes.Add(exeName);
                activeMatchedGameIds.Add(rule.GameId);
            }
            else if (!string.IsNullOrWhiteSpace(rule.ExePath))
            {
                var normalizedPath = PathNormalizer.NormalizeExePath(rule.ExePath);
                if (normalizedPath is null)
                    continue;

                var directRule = new DirectRule(rule.GameId, exeName);
                directRulesByPath[normalizedPath] = directRule;

                var relPath = PathNormalizer.StripDriveLetter(normalizedPath);
                if (relPath is not null)
                    directRulesByRelativePath.TryAdd(relPath, directRule);

                trackedExes.Add(exeName);
                activeMatchedGameIds.Add(rule.GameId);
            }
        }

        folderRules.Sort(static (a, b) =>
        {
            var lenCmp = b.NormalizedFolderPrefix.Length.CompareTo(a.NormalizedFolderPrefix.Length);
            return lenCmp != 0 ? lenCmp : a.GameId.CompareTo(b.GameId);
        });

        _snapshot = new RuleSnapshot(
            trackedExes,
            regexExes,
            regexRulesByExe,
            directRulesByPath,
            directRulesByRelativePath,
            folderRules,
            hasPreservedPaused,
            driveLetterFallbackEnabled,
            activeMatchedGameIds.Count,
            gameNamesById);
    }

    public long? Match(string exeName, string? exePath, IReadOnlyList<string>? windowTitles)
    {
        if (string.IsNullOrWhiteSpace(exeName))
            return null;

        var normalizedExeName = PathNormalizer.NormalizeExeName(exeName);
        var snapshot = _snapshot;
        var hasTrackedExe = snapshot.TrackedExeNames.Contains(normalizedExeName);
        var hasFolderRules = snapshot.FolderRules.Count > 0;

        if (!hasTrackedExe && !hasFolderRules)
            return null;

        if (hasTrackedExe &&
            windowTitles is { Count: > 0 } &&
            snapshot.RegexRulesByExe.TryGetValue(normalizedExeName, out var regexRules))
        {
            foreach (var rule in regexRules)
            {
                foreach (var title in windowTitles)
                {
                    if (string.IsNullOrEmpty(title))
                        continue;

                    try
                    {
                        if (rule.Pattern.IsMatch(title))
                            return rule.GameId;
                    }
                    catch (RegexMatchTimeoutException)
                    {
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var normalizedPath = PathNormalizer.NormalizeExePath(exePath);
            if (normalizedPath is null)
                return null;

            // Step 1 (Always First): exact normalized full-path match.
            if (hasTrackedExe &&
                snapshot.DirectRulesByPath.TryGetValue(normalizedPath, out var directRule) &&
                string.Equals(directRule.ExeName, normalizedExeName, StringComparison.OrdinalIgnoreCase))
            {
                return directRule.GameId;
            }

            // Step 2 (Opt-In Only): deterministic relative-path match stripping ONLY the drive letter.
            if (snapshot.DriveLetterFallbackEnabled && hasTrackedExe)
            {
                var relativePath = PathNormalizer.StripDriveLetter(normalizedPath);
                if (relativePath is not null &&
                    snapshot.DirectRulesByRelativePath.TryGetValue(relativePath, out var fallbackRule) &&
                    string.Equals(fallbackRule.ExeName, normalizedExeName, StringComparison.OrdinalIgnoreCase))
                {
                    return fallbackRule.GameId;
                }
            }

            if (hasFolderRules && !IsIgnoredFolderHelper(normalizedExeName))
            {
                foreach (var folderRule in snapshot.FolderRules)
                {
                    if (normalizedPath.StartsWith(folderRule.NormalizedFolderPrefix, StringComparison.Ordinal))
                        return folderRule.GameId;
                }

                if (snapshot.DriveLetterFallbackEnabled)
                {
                    var relativePath = PathNormalizer.StripDriveLetter(normalizedPath);
                    if (relativePath is not null)
                    {
                        foreach (var folderRule in snapshot.FolderRules)
                        {
                            if (folderRule.RelativeFolderPrefix is not null &&
                                relativePath.StartsWith(folderRule.RelativeFolderPrefix, StringComparison.Ordinal))
                            {
                                return folderRule.GameId;
                            }
                        }
                    }
                }
            }
        }

        return null;
    }

    private readonly record struct CompiledRegexRule(long GameId, Regex Pattern);
    private readonly record struct DirectRule(long GameId, string ExeName);
    private readonly record struct FolderRule(long GameId, string NormalizedFolderPrefix, string? RelativeFolderPrefix);

    private sealed class RuleSnapshot(
        HashSet<string> trackedExeNames,
        HashSet<string> titleRegexExeNames,
        Dictionary<string, List<CompiledRegexRule>> regexRulesByExe,
        Dictionary<string, DirectRule> directRulesByPath,
        Dictionary<string, DirectRule> directRulesByRelativePath,
        List<FolderRule> folderRules,
        bool hasPreservedPausedRules,
        bool driveLetterFallbackEnabled,
        int trackedGameCount,
        Dictionary<long, string> gameNamesById)
    {
        public static readonly RuleSnapshot Empty = new(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, List<CompiledRegexRule>>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, DirectRule>(StringComparer.Ordinal),
            new Dictionary<string, DirectRule>(StringComparer.Ordinal),
            [],
            false,
            false,
            0,
            []);

        public HashSet<string> TrackedExeNames { get; } = trackedExeNames;
        public HashSet<string> TitleRegexExeNames { get; } = titleRegexExeNames;
        public Dictionary<string, List<CompiledRegexRule>> RegexRulesByExe { get; } = regexRulesByExe;
        public Dictionary<string, DirectRule> DirectRulesByPath { get; } = directRulesByPath;
        public Dictionary<string, DirectRule> DirectRulesByRelativePath { get; } = directRulesByRelativePath;
        public List<FolderRule> FolderRules { get; } = folderRules;
        public bool HasPreservedPausedRules { get; } = hasPreservedPausedRules;
        public bool DriveLetterFallbackEnabled { get; } = driveLetterFallbackEnabled;
        public int TrackedGameCount { get; } = trackedGameCount;
        public Dictionary<long, string> GameNamesById { get; } = gameNamesById;
    }
}

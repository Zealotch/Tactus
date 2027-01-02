using System.Globalization;

namespace Tactus.Core;

public readonly record struct LibraryFilterCriteria(
    string? SearchQuery = null,
    GameStatus? StatusFilter = null,
    string? TagFilter = null,
    bool IncludeHidden = false)
{
    public bool HasActiveCriteria =>
        !string.IsNullOrWhiteSpace(SearchQuery) ||
        StatusFilter.HasValue ||
        !string.IsNullOrWhiteSpace(TagFilter);
}

public static class LibraryFilter
{
    public static IReadOnlyList<string> ParseTags(string? rawTags)
    {
        if (string.IsNullOrWhiteSpace(rawTags))
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var segment in rawTags.Split(','))
        {
            var trimmed = segment.Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
                result.Add(trimmed);
        }

        return result;
    }

    public static IReadOnlyList<string> ExtractDistinctTags(IEnumerable<string?> rawTagSets)
    {
        ArgumentNullException.ThrowIfNull(rawTagSets);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (var raw in rawTagSets)
        {
            foreach (var tag in ParseTags(raw))
            {
                if (seen.Add(tag))
                    result.Add(tag);
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public static string AddTag(string? existingTags, string? candidateTag)
    {
        var tags = new List<string>(ParseTags(existingTags));
        var seen = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(candidateTag))
        {
            foreach (var segment in candidateTag.Split(','))
            {
                var trimmed = segment.Trim();
                if (trimmed.Length > 0 && seen.Add(trimmed))
                    tags.Add(trimmed);
            }
        }

        return string.Join(", ", tags);
    }

    public static string RemoveTag(string? existingTags, string? tagToRemove)
    {
        var tags = ParseTags(existingTags);
        if (tags.Count == 0)
            return string.Empty;

        var target = tagToRemove?.Trim();
        if (string.IsNullOrEmpty(target))
            return string.Join(", ", tags);

        var remaining = new List<string>(tags.Count);
        foreach (var tag in tags)
        {
            if (!string.Equals(tag, target, StringComparison.OrdinalIgnoreCase))
                remaining.Add(tag);
        }

        return string.Join(", ", remaining);
    }

    public static IReadOnlyList<string> GetSuggestedTags(
        IEnumerable<string?> allLibraryTagStrings,
        string? currentGameTags,
        int maxCount = 8)
    {
        ArgumentNullException.ThrowIfNull(allLibraryTagStrings);
        if (maxCount <= 0)
            return [];

        var excluded = new HashSet<string>(ParseTags(currentGameTags), StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, (string Label, int Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in allLibraryTagStrings)
        {
            foreach (var tag in ParseTags(raw))
            {
                if (excluded.Contains(tag))
                    continue;

                if (counts.TryGetValue(tag, out var acc))
                    counts[tag] = (acc.Label, acc.Count + 1);
                else
                    counts[tag] = (tag, 1);
            }
        }

        return counts.Values
            .OrderByDescending(static x => x.Count)
            .ThenBy(static x => x.Label, StringComparer.OrdinalIgnoreCase)
            .Take(maxCount)
            .Select(static x => x.Label)
            .ToList();
    }

    public static bool Matches(
        string displayName,
        string? developer,
        string? rawTags,
        GameStatus status,
        bool isHidden,
        LibraryFilterCriteria criteria,
        string? exeName = null)
    {
        if (!criteria.IncludeHidden && isHidden)
            return false;

        if (criteria.StatusFilter.HasValue && status != criteria.StatusFilter.Value)
            return false;

        IReadOnlyList<string>? parsedTags = null;
        IReadOnlyList<string> GetTags() => parsedTags ??= ParseTags(rawTags);

        if (!string.IsNullOrWhiteSpace(criteria.TagFilter))
        {
            var expectedTag = criteria.TagFilter.Trim();
            var matchedExactTag = false;
            foreach (var tag in GetTags())
            {
                if (string.Equals(tag, expectedTag, StringComparison.OrdinalIgnoreCase))
                {
                    matchedExactTag = true;
                    break;
                }
            }

            if (!matchedExactTag)
                return false;
        }

        var query = criteria.SearchQuery?.Trim();
        if (string.IsNullOrEmpty(query))
            return true;

        if (query.StartsWith("tag:", StringComparison.OrdinalIgnoreCase))
        {
            var tagQuery = query[4..].Trim();
            if (tagQuery.Length == 0)
                return GetTags().Count > 0;

            foreach (var tag in GetTags())
            {
                if (tag.Contains(tagQuery, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        if (!string.IsNullOrEmpty(displayName) &&
            displayName.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(developer) &&
            developer.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(exeName) &&
            exeName.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var tag in GetTags())
        {
            if (tag.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsExecutableTrackedByRules(
        string? exePath,
        IReadOnlyList<GameRule> existingRules,
        bool driveLetterFallback = false)
    {
        var normalizedExe = PathNormalizer.NormalizeExePath(exePath);
        if (normalizedExe is null || existingRules.Count == 0)
            return false;

        var candidateRel = driveLetterFallback ? PathNormalizer.StripDriveLetter(normalizedExe) : null;

        foreach (var rule in existingRules)
        {
            if (rule.MatchMode == RuleMatchMode.Folder && !string.IsNullOrWhiteSpace(rule.ExePath))
            {
                var folder = PathNormalizer.NormalizeFolderPath(rule.ExePath);
                if (folder is not null)
                {
                    var prefix = folder.EndsWith('\\') ? folder : folder + '\\';
                    if (normalizedExe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return true;

                    if (candidateRel is not null)
                    {
                        var relPrefix = PathNormalizer.StripDriveLetter(prefix);
                        if (relPrefix is not null)
                        {
                            if (!relPrefix.EndsWith('\\'))
                                relPrefix += '\\';
                            if (candidateRel.StartsWith(relPrefix, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                }
            }
            else if (rule.TitleRegex is null && !string.IsNullOrWhiteSpace(rule.ExePath))
            {
                var ruleExe = PathNormalizer.NormalizeExePath(rule.ExePath);
                if (ruleExe is not null)
                {
                    if (string.Equals(normalizedExe, ruleExe, StringComparison.OrdinalIgnoreCase))
                        return true;

                    if (candidateRel is not null)
                    {
                        var ruleRel = PathNormalizer.StripDriveLetter(ruleExe);
                        if (ruleRel is not null && string.Equals(candidateRel, ruleRel, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
        }

        return false;
    }

    public static IReadOnlyList<string> FilterUntrackedExecutablePaths(
        IEnumerable<string> discoveredExePaths,
        IReadOnlyList<GameRule> existingRules,
        bool driveLetterFallback = false)
    {
        ArgumentNullException.ThrowIfNull(discoveredExePaths);
        ArgumentNullException.ThrowIfNull(existingRules);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenRel = driveLetterFallback ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        var untracked = new List<string>();
        foreach (var path in discoveredExePaths)
        {
            var normalized = PathNormalizer.NormalizeExePath(path);
            if (normalized is null || !seen.Add(normalized))
                continue;

            if (seenRel is not null)
            {
                var rel = PathNormalizer.StripDriveLetter(normalized);
                if (rel is not null && !seenRel.Add(rel))
                    continue;
            }

            if (!IsExecutableTrackedByRules(normalized, existingRules, driveLetterFallback))
                untracked.Add(path);
        }

        return untracked;
    }
}

public readonly record struct SessionLedgerFilterCriteria(
    int? YearLocal = null,
    bool HasNotesOnly = false)
{
    public bool IsActive => YearLocal.HasValue || HasNotesOnly;
}

public sealed record SessionLedgerEntry(
    Session Session,
    bool CanMergeWithPrevious,
    Session? MergeTargetPrevious);

public static class SessionLedgerFilter
{
    public static IReadOnlyList<int> ExtractAvailableYearsLocal(
        IEnumerable<Session> sessions,
        TimeZoneInfo? localTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var years = new HashSet<int>();
        foreach (var session in sessions)
        {
            var localDt = TimeZoneInfo.ConvertTime(session.StartedAtUtc, tz).DateTime;
            years.Add(localDt.Year);
        }

        return years.OrderByDescending(static y => y).ToList();
    }

    public static IReadOnlyList<SessionLedgerEntry> FilterAndEvaluateMerge(
        IReadOnlyList<Session> orderedSessions,
        SessionLedgerFilterCriteria criteria,
        TimeZoneInfo? localTimeZone = null)
    {
        ArgumentNullException.ThrowIfNull(orderedSessions);
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var filtered = new List<Session>(orderedSessions.Count);

        foreach (var session in orderedSessions)
        {
            if (criteria.YearLocal.HasValue)
            {
                var localYear = TimeZoneInfo.ConvertTime(session.StartedAtUtc, tz).Year;
                if (localYear != criteria.YearLocal.Value)
                    continue;
            }

            if (criteria.HasNotesOnly && string.IsNullOrWhiteSpace(session.Note))
                continue;

            filtered.Add(session);
        }

        var allowMerge = !criteria.IsActive;
        var result = new List<SessionLedgerEntry>(filtered.Count);
        for (int i = 0; i < filtered.Count; i++)
        {
            var current = filtered[i];
            Session? targetPrevious = null;
            if (allowMerge && !current.IsOpen && i + 1 < filtered.Count && !filtered[i + 1].IsOpen)
                targetPrevious = filtered[i + 1];

            result.Add(new SessionLedgerEntry(
                current,
                CanMergeWithPrevious: targetPrevious is not null,
                MergeTargetPrevious: targetPrevious));
        }

        return result;
    }

    public static int CountSessionsWithNotes(IEnumerable<Session> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        int count = 0;
        foreach (var session in sessions)
        {
            if (!string.IsNullOrWhiteSpace(session.Note))
                count++;
        }

        return count;
    }

    public static bool ShouldShowHasNotesFilter(int notedSessionCount) => notedSessionCount > 0;

    public static string FormatNotesFilterLabel(int notedSessionCount) =>
        $"Notes ({Math.Max(0, notedSessionCount).ToString(CultureInfo.InvariantCulture)})";

    public static bool ShouldAutoResetHasNotesFilter(bool isHasNotesFilterActive, int remainingNotedSessionCount) =>
        isHasNotesFilterActive && remainingNotedSessionCount <= 0;

    public static (string DateText, string TimeRangeText) FormatSessionStartedRange(
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        bool isOpen,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;
        var startLocal = TimeZoneInfo.ConvertTime(startedAtUtc, tz);
        var dateText = startLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (isOpen)
            return (dateText, $"{startLocal.ToString("HH:mm", CultureInfo.InvariantCulture)}\u2013now");

        var endLocal = TimeZoneInfo.ConvertTime(endedAtUtc, tz);
        if (endLocal < startLocal)
            endLocal = startLocal;

        var startTime = startLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        var endTime = endLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
        var dayDiff = (endLocal.Date - startLocal.Date).Days;

        var rangeText = dayDiff > 0
            ? $"{startTime}\u2013{endTime} (+{dayDiff}d)"
            : $"{startTime}\u2013{endTime}";

        return (dateText, rangeText);
    }
}

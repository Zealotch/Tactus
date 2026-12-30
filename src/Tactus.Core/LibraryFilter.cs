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
}

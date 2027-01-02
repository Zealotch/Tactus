namespace Tactus.Core;

public sealed record CalendarDayGameGroup
{
    public long GameId { get; init; }
    public required string GameDisplayName { get; init; }
    public string? IconCachePath { get; init; }
    public long TotalDurationSeconds { get; init; }
    public int SessionCount => Sessions.Count;
    public required IReadOnlyList<CalendarDaySessionEntry> Sessions { get; init; }
}

public static class CalendarChronicleHelper
{
    public static IReadOnlyList<CalendarDayGameGroup> GroupDaySessionsByGame(
        IReadOnlyList<CalendarDaySessionEntry> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count == 0)
            return [];

        var groups = new Dictionary<long, (long TotalSeconds, string Name, string? IconCachePath, List<CalendarDaySessionEntry> Items)>();
        foreach (var session in sessions)
        {
            if (groups.TryGetValue(session.GameId, out var group))
            {
                group.Items.Add(session);
                var iconPath = !string.IsNullOrWhiteSpace(group.IconCachePath)
                    ? group.IconCachePath
                    : session.IconCachePath;
                groups[session.GameId] = (group.TotalSeconds + session.DurationSeconds, group.Name, iconPath, group.Items);
            }
            else
            {
                groups[session.GameId] = (session.DurationSeconds, session.GameDisplayName, session.IconCachePath, [session]);
            }
        }

        var result = new List<CalendarDayGameGroup>(groups.Count);
        foreach (var kvp in groups
                     .OrderByDescending(static g => g.Value.TotalSeconds)
                     .ThenByDescending(static g => g.Value.Items.Count)
                     .ThenBy(static g => g.Value.Name, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static g => g.Key))
        {
            kvp.Value.Items.Sort(static (a, b) =>
            {
                var cmp = a.StartedAtLocal.CompareTo(b.StartedAtLocal);
                return cmp != 0 ? cmp : a.SessionId.CompareTo(b.SessionId);
            });

            result.Add(new CalendarDayGameGroup
            {
                GameId = kvp.Key,
                GameDisplayName = kvp.Value.Name,
                IconCachePath = kvp.Value.IconCachePath,
                TotalDurationSeconds = kvp.Value.TotalSeconds,
                Sessions = kvp.Value.Items
            });
        }

        return result;
    }

    public static IReadOnlyList<CalendarDaySessionEntry> OrderDaySessionsPlaytimeFirst(
        IReadOnlyList<CalendarDaySessionEntry> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count <= 1)
            return sessions.Count == 0 ? [] : [sessions[0]];

        var grouped = GroupDaySessionsByGame(sessions);
        var ordered = new List<CalendarDaySessionEntry>(sessions.Count);
        foreach (var group in grouped)
            ordered.AddRange(group.Sessions);

        return ordered;
    }

    public static int SelectRepresentativeScreenshotIndex(IReadOnlyList<CachedScreenshot>? screenshots)
    {
        if (screenshots is null || screenshots.Count == 0)
            return -1;

        return screenshots.Count / 2;
    }
}

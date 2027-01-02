namespace Tactus.Core;

public static class CalendarChronicleHelper
{
    public static IReadOnlyList<CalendarDaySessionEntry> OrderDaySessionsPlaytimeFirst(
        IReadOnlyList<CalendarDaySessionEntry> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count <= 1)
            return sessions.Count == 0 ? [] : [sessions[0]];

        var groups = new Dictionary<long, (long TotalSeconds, string Name, List<CalendarDaySessionEntry> Items)>();
        foreach (var session in sessions)
        {
            if (groups.TryGetValue(session.GameId, out var group))
            {
                group.Items.Add(session);
                groups[session.GameId] = (group.TotalSeconds + session.DurationSeconds, group.Name, group.Items);
            }
            else
            {
                groups[session.GameId] = (session.DurationSeconds, session.GameDisplayName, [session]);
            }
        }

        var ordered = new List<CalendarDaySessionEntry>(sessions.Count);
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
            ordered.AddRange(kvp.Value.Items);
        }

        return ordered;
    }

    public static int SelectRepresentativeScreenshotIndex(IReadOnlyList<CachedScreenshot>? screenshots)
    {
        if (screenshots is null || screenshots.Count == 0)
            return -1;

        return screenshots.Count / 2;
    }
}

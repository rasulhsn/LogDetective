using LogDetective.Domain.Logs;

namespace LogDetective.Application.Search;

/// <summary>
/// Puts the records of several files or servers into one order of time. Each origin delivers its own records in order, but
/// one origin after the other.
/// </summary>
public static class TimeOrder
{
    /// <summary>
    /// Returns the records in order of time, or null when they need no change. The order inside a single origin is the
    /// order of that file or server and is kept. A record without a timestamp stays behind the record it follows.
    /// </summary>
    public static LogEntry[]? Merge(IReadOnlyList<LogEntry> entries)
    {
        var last = new Dictionary<(string Source, string? File), long>();
        var keys = new long[entries.Count];
        var isOrdered = true;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var origin = (entry.SourceId, entry.Resource.GetValueOrDefault("log.file.path") as string);
            keys[i] = last[origin] = entry.Timestamp?.UtcTicks ?? last.GetValueOrDefault(origin);
            isOrdered &= i == 0 || keys[i] >= keys[i - 1];
        }

        if (isOrdered || last.Count < 2)
        {
            return null;
        }

        // The position as the second key keeps records of the same time in the order in which they arrived.
        var order = Enumerable.Range(0, entries.Count).ToArray();
        Array.Sort(order, (a, b) => keys[a] != keys[b] ? keys[a].CompareTo(keys[b]) : a.CompareTo(b));
        return Array.ConvertAll(order, i => entries[i]);
    }
}

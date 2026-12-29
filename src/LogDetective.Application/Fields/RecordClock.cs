using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Fields;

/// <summary>
/// The only place that applies clock corrections. It always starts from the original timestamp of the record, which never
/// changes, so asking twice cannot apply a correction twice.
/// </summary>
public sealed class RecordClock
{
    /// <summary>Returns original timestamps.</summary>
    public static readonly RecordClock Original = new([], null);

    private readonly Dictionary<string, TimeSpan> _corrections;
    private readonly IReadOnlyDictionary<string, string>? _sourceNames;

    private RecordClock(IEnumerable<ClockCorrection> corrections, IReadOnlyDictionary<string, string>? sourceNames)
    {
        _corrections = corrections.Where(c => c.Correction != TimeSpan.Zero).GroupBy(c => c.Origin, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Correction, StringComparer.OrdinalIgnoreCase);
        _sourceNames = sourceNames;
    }

    /// <param name="sourceNames">Source names by id. Corrections name a source the way the user sees it.</param>
    public static RecordClock Create(RelationshipSettings settings, IReadOnlyDictionary<string, string>? sourceNames) =>
        settings.UseClockCorrections && settings.ClockCorrections.Count > 0 ? new(settings.ClockCorrections, sourceNames) : Original;

    /// <summary>True when at least one correction is in use.</summary>
    public bool IsCorrecting => _corrections.Count > 0;

    /// <summary>The timestamp with the correction of its clock, or null when the record has no timestamp.</summary>
    public DateTimeOffset? TimeOf(LogEntry entry) => entry.Timestamp is { } time ? time + CorrectionOf(entry) : null;

    /// <summary>
    /// The correction of a record. The names of its service, its source and its host are tried in this order and only the
    /// first match counts; corrections are never added up.
    /// </summary>
    public TimeSpan CorrectionOf(LogEntry entry)
    {
        if (_corrections.Count == 0)
        {
            return TimeSpan.Zero;
        }

        return (entry.ServiceName is { } service && _corrections.TryGetValue(service, out var correction)) ||
               _corrections.TryGetValue(_sourceNames?.GetValueOrDefault(entry.SourceId) ?? entry.SourceId, out correction) ||
               (entry.HostName is { } host && _corrections.TryGetValue(host, out correction))
            ? correction
            : TimeSpan.Zero;
    }
}

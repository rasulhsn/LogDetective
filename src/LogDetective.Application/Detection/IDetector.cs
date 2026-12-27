using System.Globalization;
using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Detection;

public enum DetectorSettingKind
{
    Number = 0,
    Duration = 1,

    /// <summary>An LDQL expression evaluated for each record.</summary>
    Expression = 2,
}

/// <summary>A threshold, window or grouping that the user can change.</summary>
public sealed record DetectorSetting(string Key, string Name, DetectorSettingKind Kind, string Default, string Help, double Minimum = 0);

/// <summary>Settings of one run. Missing values have their default; invalid ones are reported before the detector starts.</summary>
public sealed class DetectorValues
{
    private readonly Dictionary<string, string> _values;

    /// <exception cref="FormatException">A value is not valid.</exception>
    public DetectorValues(IDetector detector, IReadOnlyDictionary<string, string>? changed)
    {
        _values = detector.Settings.ToDictionary(s => s.Key, s => changed?.GetValueOrDefault(s.Key) is { Length: > 0 } own ? own : s.Default);
        foreach (var setting in detector.Settings)
        {
            if (setting.Kind == DetectorSettingKind.Number &&
                (!double.TryParse(_values[setting.Key], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || number < setting.Minimum))
            {
                throw new FormatException($"'{setting.Name}' must be a number of at least {setting.Minimum.ToString(CultureInfo.InvariantCulture)}.");
            }

            if (setting.Kind == DetectorSettingKind.Duration && (!DurationText.TryParse(_values[setting.Key], out var duration) || duration <= TimeSpan.Zero))
            {
                throw new FormatException($"'{setting.Name}' must be a duration such as 30s or 5m.");
            }
        }
    }

    public double Number(string key) => double.Parse(_values[key], CultureInfo.InvariantCulture);

    public int Count(string key) => (int)Math.Min(int.MaxValue, Number(key));

    public TimeSpan Duration(string key) => DurationText.TryParse(_values[key], out var value) ? value : throw new FormatException(key);

    public string Text(string key) => _values[key];
}

/// <summary>The records under analysis, with everything several detectors need computed once.</summary>
public sealed class DetectionInput(IReadOnlyCollection<LogEntry> entries, Func<RelationshipResult> relate, Func<string, Func<LogEntry, object?>> compile)
{
    private readonly Lazy<RelationshipResult> _relationships = new(relate);

    public IReadOnlyCollection<LogEntry> Entries => entries;

    /// <summary>Records with a timestamp, in time order.</summary>
    public IReadOnlyList<LogEntry> Dated { get; } = entries.Where(e => e.Timestamp is not null).OrderBy(e => e.Timestamp).ToList();

    public IReadOnlyList<Transaction> Transactions => _relationships.Value.Transactions;

    /// <exception cref="FormatException">The expression is not valid.</exception>
    public Func<LogEntry, object?> Compile(string expression) => compile(expression);

    public static bool IsError(LogEntry entry) => entry.Severity is LogSeverity.Error or LogSeverity.Critical;

    public static string ServiceOf(LogEntry entry) => entry.ServiceName ?? entry.SourceId;
}

/// <summary>
/// Finds one kind of problem. Detectors are deterministic, do not know each other, and are registered in the service
/// container; plugins can add their own.
/// </summary>
public interface IDetector
{
    string Id { get; }

    string Name { get; }

    string Description { get; }

    IReadOnlyList<DetectorSetting> Settings { get; }

    IEnumerable<Finding> Detect(DetectionInput input, DetectorValues values, CancellationToken cancellationToken);
}

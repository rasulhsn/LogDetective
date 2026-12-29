using System.Globalization;
using LogDetective.Application.Common;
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

    /// <summary>A regular expression.</summary>
    Pattern = 3,

    /// <summary>Several values, separated by commas.</summary>
    List = 4,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    Switch = 5,
}

/// <summary>A threshold, window or grouping that the user can change.</summary>
public sealed record DetectorSetting(string Key, string Name, DetectorSettingKind Kind, string Default, string Help, double Minimum = 0)
{
    public double Maximum { get; init; } = double.PositiveInfinity;

    /// <summary>Shown after the value, for example <c>%</c>.</summary>
    public string? Unit { get; init; }
}

/// <summary>Settings of one run. Missing values have their default; invalid ones are reported before the detector starts.</summary>
public sealed class DetectorValues
{
    private readonly Dictionary<string, string> _values;

    /// <exception cref="FormatException">A value is not valid.</exception>
    public DetectorValues(IDetector detector, IReadOnlyDictionary<string, string>? changed)
        : this(detector.Settings, changed)
    {
    }

    /// <exception cref="FormatException">A value is not valid.</exception>
    public DetectorValues(IReadOnlyList<DetectorSetting> settings, IReadOnlyDictionary<string, string>? changed)
    {
        _values = settings.ToDictionary(s => s.Key, s => changed?.GetValueOrDefault(s.Key) is { Length: > 0 } own ? own : s.Default);
        foreach (var setting in settings)
        {
            if (Check(setting, _values[setting.Key]) is { } problem)
            {
                throw new FormatException(problem);
            }
        }
    }

    /// <summary>What is wrong with a value, or null.</summary>
    public static string? Check(DetectorSetting setting, string value)
    {
        switch (setting.Kind)
        {
            case DetectorSettingKind.Number:
                var isNumber = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);
                return isNumber && number >= setting.Minimum && number <= setting.Maximum ? null
                    : double.IsPositiveInfinity(setting.Maximum) ? $"'{setting.Name}' must be a number of at least {setting.Minimum.ToString(CultureInfo.InvariantCulture)}."
                    : $"'{setting.Name}' must be a number from {setting.Minimum.ToString(CultureInfo.InvariantCulture)} to {setting.Maximum.ToString(CultureInfo.InvariantCulture)}.";
            case DetectorSettingKind.Duration:
                return DurationText.TryParse(value, out var duration) && duration > TimeSpan.Zero ? null : $"'{setting.Name}' must be a duration such as 30s or 5m.";
            case DetectorSettingKind.Pattern:
                return SafeRegex.Validate(value) is { } problem ? $"'{setting.Name}' is not a valid pattern. {problem}" : null;
            case DetectorSettingKind.Switch:
                return bool.TryParse(value, out _) ? null : $"'{setting.Name}' must be true or false.";
            default:
                return null;
        }
    }

    public double Number(string key) => double.Parse(_values[key], CultureInfo.InvariantCulture);

    public int Count(string key) => (int)Math.Min(int.MaxValue, Number(key));

    public TimeSpan Duration(string key) => DurationText.TryParse(_values[key], out var value) ? value : throw new FormatException(key);

    public string Text(string key) => _values[key];

    public bool IsOn(string key) => bool.Parse(_values[key]);

    public IReadOnlyList<string> List(string key) => _values[key].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public SafeRegex Pattern(string key) => SafeRegex.Create(_values[key], ignoreCase: true);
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

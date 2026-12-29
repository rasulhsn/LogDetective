using System.Globalization;
using System.Text;
using LogDetective.Application.Common;
using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Application.Masking;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Records;

/// <summary>What is known about all records of one analysis: names, words and the meaning of levels.</summary>
internal sealed class RecordReading
{
    public RecordReading(QualityProfile profile, IReadOnlyDictionary<string, string> sourceNames)
    {
        Profile = profile;
        SourceNames = sourceNames;
        Scanner = new SensitiveValueScanner(new SensitiveScanOptions
        {
            AllowedValues = profile.AllowedValues, SecretFields = profile.SensitiveFields, PersonalFields = profile.PersonalFields, UncheckedFields = profile.UncheckedFields,
            Patterns = profile.SensitivePatterns.Select(p => (p.Name, p.Pattern, p.IsPersonal)).ToList(),
        });
        ExpectedFields = profile.ExpectedFields.Where(f => FieldRoles.Find(f.Name) is null).DistinctBy(f => f.Name, FieldNameComparer.Instance).Take(64).ToList();
        Tree = new FieldTree(profile.FieldAliases, ExpectedFields.Select(f => f.Name).ToList(), Scanner);
        Fields = new FieldReader(Tree);
        Severities = new Dictionary<string, LogSeverity>(profile.SeverityMappings, StringComparer.OrdinalIgnoreCase);
        Lifecycle = SafeRegex.Create(profile.Vocabulary.Lifecycle, ignoreCase: true);
        Start = SafeRegex.Create(profile.Vocabulary.Start, ignoreCase: true);
        Success = SafeRegex.Create(profile.Vocabulary.Success, ignoreCase: true);
        Failure = SafeRegex.Create(profile.Vocabulary.Failure, ignoreCase: true);
        Retry = SafeRegex.Create(profile.Vocabulary.Retry, ignoreCase: true);
        HealthCheck = SafeRegex.Create(profile.Vocabulary.HealthCheck, ignoreCase: true);
    }

    public QualityProfile Profile { get; }

    public IReadOnlyDictionary<string, string> SourceNames { get; }

    public SensitiveValueScanner Scanner { get; }

    /// <summary>Expected fields without a role, in the order of the bits of <see cref="RecordFields.Expected"/>.</summary>
    public IReadOnlyList<ExpectedField> ExpectedFields { get; }

    public FieldTree Tree { get; }

    public FieldReader Fields { get; }

    public Dictionary<string, LogSeverity> Severities { get; }

    public SafeRegex Lifecycle { get; }

    public SafeRegex Start { get; }

    public SafeRegex Success { get; }

    public SafeRegex Failure { get; }

    public SafeRegex Retry { get; }

    public SafeRegex HealthCheck { get; }

    public long Timeouts => Scanner.Timeouts + new[] { Lifecycle, Start, Success, Failure, Retry, HealthCheck }.Sum(r => r.Timeouts);
}

/// <summary>
/// A record with everything that rules ask about it. Most facts are determined when the first rule needs them. Several threads
/// can ask at once: at worst they determine the same fact twice.
/// </summary>
public sealed class QualityRecord
{
    private readonly RecordReading _reading;
    private readonly RecordFields _fields;
    private IReadOnlyList<SensitiveMatch>? _sensitive;

    /// <summary>0: not known yet, 1: no, 2: yes. One byte is always written as a whole, unlike a nullable value.</summary>
    private byte _isLifecycle, _isStart, _isSuccess, _isFailure, _isRetry, _isHealthCheck;
    private string? _firstLine;

    internal QualityRecord(LogEntry entry, RecordReading reading)
    {
        Entry = entry;
        _reading = reading;
        _fields = reading.Fields.Read(entry);
        Set(FieldRole.Service, entry.ServiceName);
        Set(FieldRole.Host, entry.HostName);
        Set(FieldRole.Environment, entry.Environment);
        Set(FieldRole.TraceId, entry.TraceId);
        Set(FieldRole.SpanId, entry.SpanId);
        if (this[FieldRole.RequestId] is null)
        {
            // Request IDs are correlation IDs for the parsers; without a field of that name the kind is not known.
            Set(FieldRole.CorrelationId, entry.CorrelationId);
        }

        Source = reading.SourceNames.GetValueOrDefault(entry.SourceId, entry.SourceId);
        Service = this[FieldRole.Service] ?? Source;
        Level = entry.SeverityText is { } text && reading.Severities.TryGetValue(text.Trim(), out var mapped) ? mapped : entry.Severity;
        Time = RecordTime.Read(entry, this[FieldRole.Timestamp]);
        IsSizeEstimated = entry.RawRecord is null;
        Size = Encoding.UTF8.GetByteCount(entry.RawRecord ?? entry.Body) + (IsSizeEstimated ? _fields.Values.Count * 24 : 0);

        void Set(FieldRole role, string? value) => _fields.Roles[(int)role] = string.IsNullOrEmpty(value) ? _fields.Roles[(int)role] : value;
    }

    public LogEntry Entry { get; }

    /// <summary>Name of the service, or of the source when the record does not name a service.</summary>
    public string Service { get; }

    public string Source { get; }

    /// <summary>Severity with the mappings of the profile.</summary>
    public LogSeverity Level { get; }

    /// <summary>Bytes of the original record in UTF-8.</summary>
    public int Size { get; }

    /// <summary>The source does not deliver the original text, so the size is derived from the fields.</summary>
    public bool IsSizeEstimated { get; }

    /// <summary>The value of a field with this meaning, whatever its name is.</summary>
    public string? this[FieldRole role] => _fields.Roles[(int)role];

    public RecordShape Shape => _fields.Shape;

    public bool IsJson => _fields.IsJson;

    /// <summary>All fields as they were written, nested ones after the object that contains them.</summary>
    public IReadOnlyList<FieldValue> Fields => _fields.Values;

    public FieldNode? DuplicateField => _fields.Duplicate;

    public FieldNode? EmbeddedJson => _fields.EmbeddedJson;

    internal ulong ExpectedFound => _fields.Expected;

    internal IReadOnlyList<ExpectedField> ExpectedFields => _reading.ExpectedFields;

    /// <summary>
    /// The record was not understood as a whole, because it is damaged or because of a limit of this application. Rules about
    /// its content do not apply: they would report the same defect again.
    /// </summary>
    public bool IsUnreadable => Entry.ParseProblem is ParseProblem.InvalidContent or ParseProblem.OtherFormat;

    public RecordTime Time { get; }

    public string FirstLine => _firstLine ??= Entry.Body.AsSpan().IndexOfAny('\r', '\n') is >= 0 and var end ? Entry.Body[..end] : Entry.Body;

    public bool IsError => Level is LogSeverity.Error or LogSeverity.Critical;

    /// <summary>A number from 100 to 599. Fields called "status" often contain something else.</summary>
    public int? HttpStatus => int.TryParse(this[FieldRole.HttpStatus], NumberStyles.None, CultureInfo.InvariantCulture, out var status) && status is >= 100 and < 600 ? status : null;

    public bool IsHttp => this[FieldRole.HttpMethod] is { Length: > 2 and < 8 } method && method.All(char.IsAsciiLetter) || (HttpStatus is not null && this[FieldRole.Endpoint] is not null);

    public bool IsMessaging => this[FieldRole.Messaging] is not null || this[FieldRole.MessageId] is not null;

    /// <summary>An identifier that connects the record with others of the same operation.</summary>
    public string? OperationId => this[FieldRole.TraceId] ?? this[FieldRole.CorrelationId] ?? this[FieldRole.RequestId] ?? this[FieldRole.MessageId] ?? this[FieldRole.CausationId];

    /// <summary>
    /// The record shows that it belongs to a request, a message or a job. Records of a starting application and of background
    /// maintenance do not, so nobody expects an identifier there.
    /// </summary>
    public bool BelongsToOperation => !IsUnreadable && !IsLifecycle &&
        (_reading.Profile.EveryRecordIsOperation || OperationId is not null || this[FieldRole.SpanId] is not null || IsHttp || IsMessaging || this[FieldRole.Operation] is not null);

    public bool IsLifecycle => Matches(ref _isLifecycle, _reading.Lifecycle, FirstLine);

    public bool SaysStart => Matches(ref _isStart, _reading.Start, FirstLine);

    public bool SaysSuccess => Matches(ref _isSuccess, _reading.Success, FirstLine);

    public bool SaysFailure => Matches(ref _isFailure, _reading.Failure, FirstLine);

    public bool SaysRetry => Matches(ref _isRetry, _reading.Retry, FirstLine);

    public bool IsHealthCheck => Matches(ref _isHealthCheck, _reading.HealthCheck, this[FieldRole.Endpoint] ?? FirstLine);

    /// <summary>Confidential values in the original text.</summary>
    public IReadOnlyList<SensitiveMatch> Sensitive => _sensitive ??= _reading.Scanner.Scan(Entry.RawRecord ?? Entry.Body);

    /// <summary>The pattern of the message. Only known to collectors, because it depends on the records before.</summary>
    public MessageTemplate? Template { get; internal set; }

    /// <summary>Position in the analysis, from 0. Only known to collectors.</summary>
    public long Index { get; internal set; }

    private static bool Matches(ref byte known, SafeRegex pattern, string text)
    {
        if (known == 0)
        {
            known = pattern.IsMatch(text) ? (byte)2 : (byte)1;
        }

        return known == 2;
    }
}

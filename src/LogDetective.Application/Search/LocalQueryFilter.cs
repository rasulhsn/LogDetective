using System.Globalization;
using System.Text.RegularExpressions;
using LogDetective.Application.Common;
using LogDetective.Application.Correlation;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;

namespace LogDetective.Application.Search;

/// <summary>
/// Executes a <see cref="LogQuery"/> against normalized records on this machine. Used for local sources
/// and for client-side post-filtering of conditions a remote source cannot execute.
/// </summary>
public sealed class LocalQueryFilter
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private readonly List<Func<LogEntry, bool>> _predicates = [];
    private readonly List<string> _descriptions = [];

    private LocalQueryFilter()
    {
    }

    public bool IsEmpty => _predicates.Count == 0;

    /// <summary>Human-readable description of each condition applied.</summary>
    public IReadOnlyList<string> Conditions => _descriptions;

    /// <summary>Highlight pattern for the UI, or null when there is no free-text search.</summary>
    public Regex? HighlightPattern { get; private set; }

    public static IReadOnlyList<string> Validate(LogQuery query)
    {
        var errors = new List<string>();
        if (query.From is not null && query.To is not null && query.From > query.To)
        {
            errors.Add("The start of the time range is after its end.");
        }

        if (query.MaxResults <= 0)
        {
            errors.Add("Maximum result count must be greater than zero.");
        }

        if (query.PageSize <= 0)
        {
            errors.Add("Page size must be greater than zero.");
        }

        if (query.SearchMode == SearchMode.Regex && !string.IsNullOrEmpty(query.SearchText))
        {
            AddRegexError(query.SearchText, "Search", errors);
        }

        foreach (var filter in query.Filters)
        {
            if (string.IsNullOrWhiteSpace(filter.Field))
            {
                errors.Add("A filter has no field.");
            }

            if (filter.Operator == FilterOperator.Regex && filter.Value is not null)
            {
                AddRegexError(filter.Value, filter.Field, errors);
            }
        }

        return errors;
    }

    public static LocalQueryFilter Compile(LogQuery query, CorrelationEngine? correlationEngine = null)
    {
        var errors = Validate(query);
        if (errors.Count > 0)
        {
            throw new QueryValidationException(errors);
        }

        var filter = new LocalQueryFilter();
        var comparison = query.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        if (query.From is { } from)
        {
            filter.Add($"Timestamp >= {from.UtcDateTime:O}", e => e.Timestamp is { } t && t >= from);
        }

        if (query.To is { } to)
        {
            filter.Add($"Timestamp <= {to.UtcDateTime:O}", e => e.Timestamp is { } t && t <= to);
        }

        if (query.Severities.Count > 0)
        {
            var severities = query.Severities.ToHashSet();
            filter.Add($"Severity IN ({string.Join(", ", severities.Order())})", e => severities.Contains(e.Severity));
        }

        if (!string.IsNullOrEmpty(query.SearchText))
        {
            filter.AddTextSearch(query.SearchText, query.SearchMode, query.CaseSensitive);
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationValue))
        {
            var engine = correlationEngine ?? new CorrelationEngine();
            var identifier = query.CorrelationValue.Trim();
            filter.Add($"TraceId | CorrelationId | SpanId = \"{identifier}\"", e => engine.IsMatch(e, identifier));
        }

        foreach (var condition in query.Filters)
        {
            filter.Add(condition.ToString(), CompileFilter(condition, comparison));
        }

        if (query.OnlyMalformed)
        {
            filter.Add("Malformed records only", e => e.IsMalformed);
        }

        return filter;
    }

    public bool Matches(LogEntry entry)
    {
        foreach (var predicate in _predicates)
        {
            if (!predicate(entry))
            {
                return false;
            }
        }

        return true;
    }

    private void Add(string description, Func<LogEntry, bool> predicate)
    {
        _descriptions.Add(description);
        _predicates.Add(predicate);
    }

    private void AddTextSearch(string text, SearchMode mode, bool caseSensitive)
    {
        var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        if (mode == SearchMode.Regex)
        {
            var regex = new Regex(text, options | RegexOptions.Compiled, RegexTimeout);
            HighlightPattern = regex;
            Add($"Text MATCHES /{text}/{(caseSensitive ? string.Empty : "i")}", e => AnyText(e, s => SafeIsMatch(regex, s)));
        }
        else
        {
            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            HighlightPattern = new Regex(Regex.Escape(text), options, RegexTimeout);
            Add($"Text CONTAINS \"{text}\"{(caseSensitive ? " (case-sensitive)" : string.Empty)}",
                e => AnyText(e, s => s.Contains(text, comparison)));
        }
    }

    /// <summary>Searches the body, exception, identifiers, text attributes and finally the raw record.</summary>
    private static bool AnyText(LogEntry e, Func<string, bool> test)
    {
        if (test(e.Body) ||
            (e.ExceptionType is not null && test(e.ExceptionType)) ||
            (e.ExceptionMessage is not null && test(e.ExceptionMessage)) ||
            (e.StackTrace is not null && test(e.StackTrace)) ||
            (e.CorrelationId is not null && test(e.CorrelationId)) ||
            (e.TraceId is not null && test(e.TraceId)) ||
            (e.ServiceName is not null && test(e.ServiceName)) ||
            (e.HostName is not null && test(e.HostName)))
        {
            return true;
        }

        foreach (var value in e.Attributes.Values)
        {
            if (value is string s && test(s))
            {
                return true;
            }
        }

        return e.RawRecord is not null && !ReferenceEquals(e.RawRecord, e.Body) && test(e.RawRecord);
    }

    private static bool SafeIsMatch(Regex regex, string input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static Func<LogEntry, bool> CompileFilter(LogFilter filter, StringComparison comparison)
    {
        var field = filter.Field;
        var expected = filter.Value ?? string.Empty;

        if (field == WellKnownFields.Severity)
        {
            return CompileSeverityFilter(filter);
        }

        if (field == WellKnownFields.Timestamp &&
            DateTimeOffset.TryParse(expected, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
        {
            return filter.Operator switch
            {
                FilterOperator.GreaterThanOrEqual => e => e.Timestamp >= time,
                FilterOperator.LessThanOrEqual => e => e.Timestamp <= time,
                FilterOperator.Equals => e => e.Timestamp == time,
                FilterOperator.NotEquals => e => e.Timestamp != time,
                FilterOperator.Exists => e => e.Timestamp is not null,
                FilterOperator.NotExists => e => e.Timestamp is null,
                _ => throw new QueryValidationException([$"Operator {filter.Operator.ToSymbol()} is not valid for Timestamp."]),
            };
        }

        Regex? regex = filter.Operator == FilterOperator.Regex
            ? new Regex(expected, RegexOptions.CultureInvariant | (comparison == StringComparison.Ordinal ? RegexOptions.None : RegexOptions.IgnoreCase), RegexTimeout)
            : null;

        return entry =>
        {
            var raw = WellKnownFields.GetValue(entry, field);
            var actual = ToText(raw);
            return filter.Operator switch
            {
                FilterOperator.Exists => actual is not null,
                FilterOperator.NotExists => actual is null,
                FilterOperator.Equals => actual is not null && string.Equals(actual, expected, comparison),
                FilterOperator.NotEquals => actual is null || !string.Equals(actual, expected, comparison),
                FilterOperator.Contains => actual is not null && actual.Contains(expected, comparison),
                FilterOperator.NotContains => actual is null || !actual.Contains(expected, comparison),
                FilterOperator.StartsWith => actual is not null && actual.StartsWith(expected, comparison),
                FilterOperator.Regex => actual is not null && SafeIsMatch(regex!, actual),
                FilterOperator.GreaterThanOrEqual => actual is not null && Compare(actual, expected) >= 0,
                FilterOperator.LessThanOrEqual => actual is not null && Compare(actual, expected) <= 0,
                _ => false,
            };
        };
    }

    private static Func<LogEntry, bool> CompileSeverityFilter(LogFilter filter)
    {
        var target = Enum.TryParse<LogSeverity>(filter.Value, ignoreCase: true, out var parsed)
            ? parsed
            : SeverityMapper.FromText(filter.Value);

        return filter.Operator switch
        {
            FilterOperator.Equals => e => e.Severity == target,
            FilterOperator.NotEquals => e => e.Severity != target,
            FilterOperator.GreaterThanOrEqual => e => e.Severity != LogSeverity.Unknown && e.Severity >= target,
            FilterOperator.LessThanOrEqual => e => e.Severity != LogSeverity.Unknown && e.Severity <= target,
            _ => throw new QueryValidationException([$"Operator {filter.Operator.ToSymbol()} is not valid for Severity."]),
        };
    }

    private static int Compare(string actual, string expected)
    {
        if (double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
            double.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
        {
            return a.CompareTo(b);
        }

        return string.CompareOrdinal(actual, expected);
    }

    private static string? ToText(object? value) => value switch
    {
        null => null,
        string s => s,
        DateTimeOffset d => d.ToString("O", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static void AddRegexError(string pattern, string context, List<string> errors)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            errors.Add($"{context}: invalid regular expression - {ex.Message}");
        }
    }
}

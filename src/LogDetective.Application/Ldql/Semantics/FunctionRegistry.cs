using System.Text.Json;
using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Semantics;

/// <param name="Type">Accepted type; <see cref="FieldType.Any"/> accepts everything.</param>
/// <param name="MustBeConstant">The argument is needed before the first record is read, such as a pattern.</param>
public sealed record FunctionParameter(string Name, FieldType Type, bool IsOptional = false, bool MustBeConstant = false);

/// <param name="ReturnType">Result type for the argument types.</param>
/// <param name="Prepare">
/// Receives the constant arguments (null for the others) and returns the evaluator. Throws
/// <see cref="ArgumentException"/> when a constant is not usable.
/// </param>
public sealed record FunctionDefinition(
    string Name,
    string Description,
    IReadOnlyList<FunctionParameter> Parameters,
    Func<IReadOnlyList<FieldType>, FieldType> ReturnType,
    Func<IReadOnlyList<object?>, RunState, Func<object?[], object?>> Prepare)
{
    /// <summary>The last parameter may be repeated.</summary>
    public bool IsVariadic { get; init; }

    public string Signature =>
        $"{Name}({string.Join(", ", Parameters.Select(p => p.IsOptional ? $"[{p.Name}]" : p.Name))}{(IsVariadic ? ", …" : string.Empty)})";
}

/// <summary>Scalar functions. Every function is pure: it only reads its arguments. Add an entry to add a function.</summary>
public static class FunctionRegistry
{
    private static readonly FunctionParameter TextValue = new("text", FieldType.Text);

    public static readonly IReadOnlyDictionary<string, FunctionDefinition> All = new[]
    {
        Text("lower", "Lower-case text", s => s.ToLowerInvariant()),
        Text("upper", "Upper-case text", s => s.ToUpperInvariant()),
        Text("trim", "Text without surrounding spaces", s => s.Trim()),
        Simple("length", "Number of characters", [TextValue], FieldType.Number, a => a[0] is { } v ? (long)Values.ToText(v)!.Length : null),
        Simple("substring", "Part of a text, starting at 0", [TextValue, new("start", FieldType.Number), new("length", FieldType.Number, IsOptional: true)], FieldType.Text, Substring),
        Simple("replace", "Replace text", [TextValue, new("old", FieldType.Text), new("new", FieldType.Text)], FieldType.Text,
            a => a[0] is { } v && Values.ToText(a[1]) is { Length: > 0 } old ? Values.ToText(v)!.Replace(old, Values.ToText(a[2]) ?? string.Empty, StringComparison.OrdinalIgnoreCase) : a[0]),
        Simple("concat", "Join values into one text", [new("value", FieldType.Any)], FieldType.Text, a => string.Concat(a.Select(Values.ToText))) with { IsVariadic = true },
        new("coalesce", "First value that is not missing", [new("value", FieldType.Any)], Common, (_, _) => a => Array.Find(a, v => v is not null)) { IsVariadic = true },
        new("if", "One of two values, depending on a condition", [new("condition", FieldType.Boolean), new("then", FieldType.Any), new("else", FieldType.Any, IsOptional: true)],
            t => Common(t.Skip(1).ToList()), (_, _) => a => a[0] is true ? a[1] : a.Length > 2 ? a[2] : null),
        new("regex_extract", "Value of the group named 'value', or of the first group", [TextValue, new("pattern", FieldType.Text, MustBeConstant: true)], _ => FieldType.Text,
            (constants, state) =>
            {
                var regex = state.Compile(Values.ToText(constants[1]) ?? string.Empty, ignoreCase: false);
                return a => a[0] is { } v ? regex.Extract(Values.ToText(v)!) : null;
            }),
        new("json_extract", "Value at a JSON path", [new("json", FieldType.Any), new("path", FieldType.Text, MustBeConstant: true)], _ => FieldType.Any, JsonExtract),
        Simple("text", "Convert to text", [new("value", FieldType.Any)], FieldType.Text, a => Values.ToText(a[0])),
        Simple("number", "Convert to a number", [new("value", FieldType.Any)], FieldType.Number, a => Number(a[0])),
        Simple("time", "Convert to a time", [new("value", FieldType.Any)], FieldType.Time, a => Values.Convert(a[0], FieldType.Time)),
        Unit("ms", "milliseconds", 1),
        Unit("seconds", "seconds", 1000),
        Unit("minutes", "minutes", 60_000),
        Simple("to_ms", "A duration as a number of milliseconds", [new("duration", FieldType.Duration)], FieldType.Number,
            a => Values.Convert(a[0], FieldType.Duration) is TimeSpan t ? t.TotalMilliseconds : null),
        Simple("abs", "Absolute value", [new("number", FieldType.Number)], FieldType.Number, a => Number(a[0]) switch { long and > long.MinValue and var l => Math.Abs(l), double d => Math.Abs(d), _ => null }),
        Simple("round", "Round to a number of decimals", [new("number", FieldType.Number), new("decimals", FieldType.Number, IsOptional: true)], FieldType.Number,
            a => Number(a[0]) is { } n ? Math.Round(Values.ToDouble(n), a.Length > 1 && Number(a[1]) is { } d ? (int)Math.Clamp(Values.ToDouble(d), 0, 15) : 0, MidpointRounding.AwayFromZero) : null),
        new("bucket", "Start of the time interval that contains a time", [new("time", FieldType.Time), new("size", FieldType.Duration, MustBeConstant: true)], _ => FieldType.Time, Bucket),
        Simple("hour", "Hour of the day, 0-23, local time", [new("time", FieldType.Time)], FieldType.Number, a => Values.Convert(a[0], FieldType.Time) is DateTimeOffset t ? (long)t.ToLocalTime().Hour : null),
        Simple("weekday", "Name of the day, local time", [new("time", FieldType.Time)], FieldType.Text, a => Values.Convert(a[0], FieldType.Time) is DateTimeOffset t ? t.ToLocalTime().DayOfWeek.ToString() : null),
        new("now", "Time at which the query started", [], _ => FieldType.Time, (_, state) => _ => state.Now),
    }.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

    private static FunctionDefinition Simple(string name, string description, IReadOnlyList<FunctionParameter> parameters, FieldType type, Func<object?[], object?> evaluate) =>
        new(name, description, parameters, _ => type, (_, _) => evaluate);

    private static FunctionDefinition Text(string name, string description, Func<string, string> evaluate) =>
        Simple(name, description, [TextValue], FieldType.Text, a => a[0] is { } v ? evaluate(Values.ToText(v)!) : null);

    private static FunctionDefinition Unit(string name, string unit, double milliseconds) =>
        Simple(name, $"A number of {unit} as a duration", [new("number", FieldType.Number)], FieldType.Duration,
            a => Number(a[0]) is { } n && Math.Abs(Values.ToDouble(n) * milliseconds) < TimeSpan.MaxValue.TotalMilliseconds ? TimeSpan.FromMilliseconds(Values.ToDouble(n) * milliseconds) : null);

    private static object? Number(object? value) => Values.ToNumber(value);

    private static FieldType Common(IReadOnlyList<FieldType> types) => types.Distinct().Count() == 1 ? types[0] : FieldType.Any;

    private static object? Substring(object?[] a)
    {
        if (Values.ToText(a[0]) is not { } text || Number(a[1]) is not { } from)
        {
            return null;
        }

        var start = (int)Math.Clamp(Values.ToDouble(from), 0, text.Length);
        var length = a.Length > 2 && Number(a[2]) is { } l ? (int)Math.Clamp(Values.ToDouble(l), 0, text.Length - start) : text.Length - start;
        return text.Substring(start, length);
    }

    private static Func<object?[], object?> JsonExtract(IReadOnlyList<object?> constants, RunState state)
    {
        FieldPath path;
        try
        {
            path = FieldPath.Parse(Values.ToText(constants[1]) ?? string.Empty);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException(ex.Message, ex);
        }

        return a =>
        {
            if (a[0] is not string text)
            {
                return Values.Normalize(FieldPath.Walk(a[0], path.Segments));
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                return path.TryRead(document.RootElement, out var value) ? FromJson(value) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        };
    }

    private static object? FromJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.TryGetInt64(out var l) ? (object)l : value.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => value.GetRawText(),
    };

    private static Func<object?[], object?> Bucket(IReadOnlyList<object?> constants, RunState state)
    {
        if (Values.Convert(constants[1], FieldType.Duration) is not TimeSpan { Ticks: > 0 } size)
        {
            throw new ArgumentException("The bucket size must be greater than zero.");
        }

        return a => Values.Convert(a[0], FieldType.Time) is DateTimeOffset time
            ? new DateTimeOffset(time.UtcTicks - (time.UtcTicks % size.Ticks), TimeSpan.Zero).ToOffset(time.Offset)
            : null;
    }
}

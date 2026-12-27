using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Semantics;

/// <summary>What an operator means: which types it accepts, what it returns and how it is evaluated.</summary>
/// <param name="ResultType">The result type for the operand types, or null when the combination is not allowed.</param>
/// <param name="Evaluate">Receives operands that are never null.</param>
/// <param name="WhenMissing">Result when an operand has no value.</param>
/// <param name="Prepare">Builds a faster evaluator when the right side is constant, for example a compiled regex.</param>
public sealed record OperatorSemantics(
    string Name,
    Func<FieldType, FieldType, FieldType?> ResultType,
    Func<object, object, RunState, object?> Evaluate,
    object? WhenMissing,
    Func<object, RunState, Func<object, object?>>? Prepare = null);

public static class OperatorRegistry
{
    public static readonly IReadOnlyDictionary<string, OperatorSemantics> All = new OperatorSemantics[]
    {
        new("=", Comparable, (a, b, _) => Values.Compare(a, b) == 0, false),
        new("==", Comparable, (a, b, _) => a is string x && b is string y ? string.Equals(x, y, StringComparison.Ordinal) : Values.Compare(a, b) == 0, false),
        new("!=", Comparable, (a, b, _) => Values.Compare(a, b) != 0, true),
        Ordering("<", c => c < 0),
        Ordering("<=", c => c <= 0),
        Ordering(">", c => c > 0),
        Ordering(">=", c => c >= 0),
        Text("CONTAINS", (a, b) => a.Contains(b, StringComparison.OrdinalIgnoreCase)),
        Text("STARTS WITH", (a, b) => a.StartsWith(b, StringComparison.OrdinalIgnoreCase)),
        Text("ENDS WITH", (a, b) => a.EndsWith(b, StringComparison.OrdinalIgnoreCase)),
        new("MATCHES", TextOperands, (_, _, _) => throw new InvalidOperationException("The pattern must be constant."), false,
            (pattern, state) =>
            {
                var regex = state.Compile(Values.ToText(pattern)!, ignoreCase: true);
                return value => regex.IsMatch(Values.ToText(value)!);
            }),
        new("+", Sum, (a, b, _) => (a, b) switch
        {
            (DateTimeOffset t, TimeSpan d) => Guard(() => t + d),
            (TimeSpan d, DateTimeOffset t) => Guard(() => t + d),
            (TimeSpan x, TimeSpan y) => Guard(() => x + y),
            _ => Arithmetic(a, b, (x, y) => checked(x + y), (x, y) => x + y),
        }, null),
        new("-", Difference, (a, b, _) => (a, b) switch
        {
            (DateTimeOffset x, DateTimeOffset y) => x - y,
            (DateTimeOffset t, TimeSpan d) => Guard(() => t - d),
            (TimeSpan x, TimeSpan y) => Guard(() => x - y),
            _ => Arithmetic(a, b, (x, y) => checked(x - y), (x, y) => x - y),
        }, null),
        new("*", Product, (a, b, _) => (a, b) switch
        {
            (TimeSpan d, long or double) => Guard(() => d * Values.ToDouble(b)),
            (long or double, TimeSpan d) => Guard(() => d * Values.ToDouble(a)),
            _ => Arithmetic(a, b, (x, y) => checked(x * y), (x, y) => x * y),
        }, null),
        new("/", Quotient, (a, b, _) => (a, b) switch
        {
            (TimeSpan x, TimeSpan y) => y == TimeSpan.Zero ? null : x / y,
            (TimeSpan d, long or double) => Values.ToDouble(b) == 0 ? null : Guard(() => d / Values.ToDouble(b)),
            _ => Arithmetic(a, b, null, (x, y) => y == 0 ? double.NaN : x / y),
        }, null),
        new("%", NumbersOnly, (a, b, _) => Arithmetic(a, b, (x, y) => y == 0 ? null : x % y, (x, y) => y == 0 ? double.NaN : x % y), null),
    }.ToDictionary(o => o.Name);

    private static OperatorSemantics Ordering(string name, Func<int, bool> test) => new(name, Comparable, (a, b, state) =>
    {
        if (Values.Compare(a, b) is { } order)
        {
            return test(order);
        }

        state.Incomparable++;
        return false;
    }, false);

    private static OperatorSemantics Text(string name, Func<string, string, bool> test) =>
        new(name, TextOperands, (a, b, _) => test(Values.ToText(a)!, Values.ToText(b)!), false);

    private static FieldType? Comparable(FieldType left, FieldType right) =>
        left == right || left is FieldType.Any || right is FieldType.Any || left is FieldType.Text || right is FieldType.Text ? FieldType.Boolean : null;

    private static FieldType? TextOperands(FieldType left, FieldType right) =>
        right is FieldType.Text or FieldType.Any && left is not (FieldType.Boolean or FieldType.Time or FieldType.Duration) ? FieldType.Boolean : null;

    private static bool IsNumeric(FieldType type) => type is FieldType.Number or FieldType.Any or FieldType.Text;

    private static FieldType? NumbersOnly(FieldType left, FieldType right) => IsNumeric(left) && IsNumeric(right) ? FieldType.Number : null;

    private static FieldType? Sum(FieldType left, FieldType right) => (left, right) switch
    {
        (FieldType.Any, _) or (_, FieldType.Any) => FieldType.Any,
        (FieldType.Time, FieldType.Duration) or (FieldType.Duration, FieldType.Time) => FieldType.Time,
        (FieldType.Duration, FieldType.Duration) => FieldType.Duration,
        _ => NumbersOnly(left, right),
    };

    private static FieldType? Difference(FieldType left, FieldType right) => (left, right) switch
    {
        (FieldType.Any, _) or (_, FieldType.Any) => FieldType.Any,
        (FieldType.Time, FieldType.Time) or (FieldType.Duration, FieldType.Duration) => FieldType.Duration,
        (FieldType.Time, FieldType.Duration) => FieldType.Time,
        _ => NumbersOnly(left, right),
    };

    private static FieldType? Product(FieldType left, FieldType right) => (left, right) switch
    {
        (FieldType.Any, _) or (_, FieldType.Any) => FieldType.Any,
        (FieldType.Duration, FieldType.Number) or (FieldType.Number, FieldType.Duration) => FieldType.Duration,
        _ => NumbersOnly(left, right),
    };

    private static FieldType? Quotient(FieldType left, FieldType right) => (left, right) switch
    {
        (FieldType.Any, _) or (_, FieldType.Any) => FieldType.Any,
        (FieldType.Duration, FieldType.Duration) => FieldType.Number,
        (FieldType.Duration, FieldType.Number) => FieldType.Duration,
        _ => NumbersOnly(left, right),
    };

    /// <summary>Whole numbers stay whole unless the result does not fit. Anything that is not a number gives no value.</summary>
    private static object? Arithmetic(object a, object b, Func<long, long, long?>? whole, Func<double, double, double> real)
    {
        a = Values.Convert(a, FieldType.Number) ?? a;
        b = Values.Convert(b, FieldType.Number) ?? b;
        if (a is not (long or double) || b is not (long or double))
        {
            return null;
        }

        if (whole is not null && a is long x && b is long y)
        {
            try
            {
                return whole(x, y);
            }
            catch (OverflowException)
            {
            }
        }

        var result = real(Values.ToDouble(a), Values.ToDouble(b));
        return double.IsFinite(result) ? result : null;
    }

    private static object? Guard<T>(Func<T> calculate)
        where T : struct
    {
        try
        {
            return calculate();
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

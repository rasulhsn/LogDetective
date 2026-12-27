using LogDetective.Application.Fields;

namespace LogDetective.Application.Ldql.Semantics;

public interface IAccumulator
{
    /// <param name="value">The argument's value; null when it is missing.</param>
    void Add(object? value);

    object? Result { get; }
}

/// <param name="Create">Receives the constant arguments after the first one.</param>
public sealed record AggregateDefinition(
    string Name,
    string Description,
    IReadOnlyList<FunctionParameter> Parameters,
    Func<FieldType, FieldType> ReturnType,
    Func<IReadOnlyList<object?>, RunState, Func<IAccumulator>> Create)
{
    public string Signature => $"{Name}({string.Join(", ", Parameters.Select(p => p.IsOptional ? $"[{p.Name}]" : p.Name))})";
}

/// <summary>Aggregates for GROUP BY. Missing values are ignored by all of them.</summary>
public static class AggregateRegistry
{
    private const int MaxValuesPerRun = 2_000_000;
    private static readonly FunctionParameter Any = new("value", FieldType.Any);
    private static readonly FunctionParameter Number = new("number", FieldType.Any);

    public static readonly IReadOnlyDictionary<string, AggregateDefinition> All = new AggregateDefinition[]
    {
        new("count", "Number of rows, or of rows that have a value", [Any with { IsOptional = true }], _ => FieldType.Number, (_, _) => () => new Count()),
        new("sum", "Total of numbers or durations", [Number], Keep, (_, _) => () => new Sum(average: false)),
        new("avg", "Average of numbers or durations", [Number], Keep, (_, _) => () => new Sum(average: true)),
        new("min", "Smallest value", [Any], t => t, (_, _) => () => new Extreme(-1)),
        new("max", "Largest value", [Any], t => t, (_, _) => () => new Extreme(1)),
        new("distinct", "Number of different values", [Any], _ => FieldType.Number, (_, state) =>
        {
            var budget = new Budget(state, "distinct()");
            return () => new Distinct(budget);
        }),
        new("percentile", "Value below which the given percentage falls", [Number, new("percent", FieldType.Number, MustBeConstant: true)], Keep, (constants, state) =>
        {
            if (constants[0] is not (long or double) || Values.ToDouble(constants[0]!) is < 0 or > 100)
            {
                throw new ArgumentException("The percentage must be between 0 and 100.");
            }

            var budget = new Budget(state, "percentile()");
            return () => new Percentile(Values.ToDouble(constants[0]!), budget);
        }),
    }.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);

    private static FieldType Keep(FieldType type) => type is FieldType.Duration or FieldType.Number ? type : FieldType.Any;

    /// <summary>Limits values held by all groups together, so many groups cannot exhaust memory.</summary>
    private sealed class Budget(RunState state, string function)
    {
        private int _used;

        public bool TryTake()
        {
            if (_used < MaxValuesPerRun)
            {
                _used++;
                return true;
            }

            state.MarkIncomplete($"{function} used only the first {MaxValuesPerRun:N0} values because of the memory limit.");
            return false;
        }
    }

    private sealed class Count : IAccumulator
    {
        private long _count;

        public object Result => _count;

        public void Add(object? value) => _count += value is null ? 0 : 1;
    }

    private sealed class Sum(bool average) : IAccumulator
    {
        private long _count;
        private double _numbers;
        private long _whole;
        private bool _isWhole = true;
        private bool _isDuration;

        public object? Result
        {
            get
            {
                if (_count == 0)
                {
                    return null;
                }

                var value = average ? _numbers / _count : _numbers;
                return _isDuration ? TimeSpan.FromTicks((long)value) : _isWhole && !average ? (object)_whole : value;
            }
        }

        public void Add(object? value)
        {
            if (value is TimeSpan duration)
            {
                _isDuration = true;
                _numbers += duration.Ticks;
                _count++;
            }
            else if (!_isDuration && Values.ToNumber(value) is { } number)
            {
                _numbers += Values.ToDouble(number);
                _count++;
                if (_isWhole && number is long l && Math.Abs(_numbers) < 9e18)
                {
                    _whole += l;
                }
                else
                {
                    _isWhole = false;
                }
            }
        }
    }

    private sealed class Extreme(int direction) : IAccumulator
    {
        public object? Result { get; private set; }

        public void Add(object? value)
        {
            if (value is not null && (Result is null || Math.Sign(Values.Compare(value, Result) ?? 0) == direction))
            {
                Result = value;
            }
        }
    }

    private sealed class Distinct(Budget budget) : IAccumulator
    {
        private readonly HashSet<object> _values = [];

        public object Result => (long)_values.Count;

        public void Add(object? value)
        {
            if (Values.GroupKey(value) is { } key && !_values.Contains(key) && budget.TryTake())
            {
                _values.Add(key);
            }
        }
    }

    /// <summary>Exact, using the nearest-rank method.</summary>
    private sealed class Percentile(double percent, Budget budget) : IAccumulator
    {
        private readonly List<double> _values = [];
        private bool _isDuration;

        public object? Result
        {
            get
            {
                if (_values.Count == 0)
                {
                    return null;
                }

                _values.Sort();
                var value = _values[Math.Max(0, (int)Math.Ceiling(percent / 100 * _values.Count) - 1)];
                return _isDuration ? TimeSpan.FromTicks((long)value) : value;
            }
        }

        public void Add(object? value)
        {
            _isDuration |= value is TimeSpan;
            var number = value is TimeSpan t ? t.Ticks : Values.ToNumber(value) is { } n ? Values.ToDouble(n) : (double?)null;
            if (number is { } v && budget.TryTake())
            {
                _values.Add(v);
            }
        }
    }
}

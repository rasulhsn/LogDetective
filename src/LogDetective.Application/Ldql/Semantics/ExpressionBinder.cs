using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Ldql.Semantics;

/// <summary>An expression with a known type, ready to run.</summary>
/// <param name="Cost">Relative cost, used to test cheap conditions first.</param>
public sealed record BoundExpression(FieldType Type, Func<LdqlRow, object?> Evaluate, int Cost)
{
    public bool IsConstant { get; init; }

    public object? Constant { get; init; }

    public static BoundExpression Literal(object? value) =>
        new(Values.TypeOf(value), _ => value, 0) { IsConstant = true, Constant = value };
}

/// <summary>The names an expression can use at one point of the pipeline.</summary>
public interface IFieldScope
{
    /// <summary>Returns null after reporting an error when the name is unknown.</summary>
    BoundExpression? Resolve(FieldExpression field, DiagnosticBag diagnostics);
}

/// <summary>Checks expressions and turns them into functions. Constant parts are calculated once, here.</summary>
public sealed class ExpressionBinder(IFieldScope scope, RunState state, DiagnosticBag diagnostics)
{
    /// <summary>Returns null when the expression has errors; they are in the diagnostics.</summary>
    public BoundExpression? Bind(LdqlExpression expression)
    {
        var bound = expression switch
        {
            LiteralExpression e => BoundExpression.Literal(e.Value),
            FieldExpression e => scope.Resolve(e, diagnostics),
            CallExpression e => BindCall(e),
            NotExpression e => BindNot(e),
            NegateExpression e => BindNegate(e),
            BinaryExpression { Operator: "AND" or "OR" } e => BindLogical(e),
            BinaryExpression e => BindOperator(e.Operator, e.Left, e.Right, e.Span),
            InExpression e => BindIn(e),
            BetweenExpression e => BindBetween(e),
            IsNullExpression e => Bind(e.Operand) is { } operand
                ? Fold(new BoundExpression(FieldType.Boolean, r => operand.Evaluate(r) is null, operand.Cost), operand)
                : null,
            _ => throw new NotSupportedException(expression.GetType().Name),
        };
        return bound;
    }

    /// <summary>Binds a condition and splits it at AND, cheapest test first. All tests are pure, so the order is free.</summary>
    public IReadOnlyList<Func<LdqlRow, bool>>? BindCondition(LdqlExpression condition)
    {
        var parts = new List<LdqlExpression>();
        Split(condition);
        var bound = parts.Select(p => BindBoolean(p)).ToList();
        return bound.Contains(null)
            ? null
            : bound.OfType<BoundExpression>().Where(b => b is not { IsConstant: true, Constant: true }).OrderBy(b => b.Cost)
                .Select(b => (Func<LdqlRow, bool>)(r => b.Evaluate(r) is true)).ToList();

        void Split(LdqlExpression e)
        {
            if (e is BinaryExpression { Operator: "AND" } and)
            {
                Split(and.Left);
                Split(and.Right);
            }
            else
            {
                parts.Add(e);
            }
        }
    }

    public BoundExpression? BindBoolean(LdqlExpression expression)
    {
        if (Bind(expression) is not { } bound)
        {
            return null;
        }

        if (bound.Type is FieldType.Boolean or FieldType.Any)
        {
            return bound;
        }

        diagnostics.Error(expression.Span, $"A condition was expected here, but this is {Values.Describe(bound.Type)}.");
        return null;
    }

    private BoundExpression? BindLogical(BinaryExpression e)
    {
        var left = BindBoolean(e.Left);
        var right = BindBoolean(e.Right);
        if (left is null || right is null)
        {
            return null;
        }

        var (first, second) = left.Cost <= right.Cost ? (left, right) : (right, left);
        return Fold(new BoundExpression(
            FieldType.Boolean,
            e.Operator == "AND"
                ? r => first.Evaluate(r) is true && second.Evaluate(r) is true
                : r => first.Evaluate(r) is true || second.Evaluate(r) is true,
            left.Cost + right.Cost), left, right);
    }

    private BoundExpression? BindNot(NotExpression e) => BindBoolean(e.Operand) is { } operand
        ? Fold(new BoundExpression(FieldType.Boolean, r => operand.Evaluate(r) is not true, operand.Cost), operand)
        : null;

    private BoundExpression? BindNegate(NegateExpression e)
    {
        if (Bind(e.Operand) is not { } operand)
        {
            return null;
        }

        if (operand.Type is not (FieldType.Number or FieldType.Duration or FieldType.Any or FieldType.Text))
        {
            diagnostics.Error(e.Span, $"'-' needs a number or a duration, but this is {Values.Describe(operand.Type)}.");
            return null;
        }

        return Fold(new BoundExpression(operand.Type == FieldType.Text ? FieldType.Number : operand.Type, r => operand.Evaluate(r) switch
        {
            TimeSpan t when t != TimeSpan.MinValue => -t,
            var v => Values.ToNumber(v) switch { long l and > long.MinValue => -l, double d => -d, _ => null },
        }, operand.Cost), operand);
    }

    private BoundExpression? BindOperator(string name, LdqlExpression leftSyntax, LdqlExpression rightSyntax, TextSpan span)
    {
        var left = Bind(leftSyntax);
        var right = Bind(rightSyntax);
        if (left is null || right is null)
        {
            return null;
        }

        var op = OperatorRegistry.All[name];
        if (!ConvertLiteral(ref left, right.Type, leftSyntax) || !ConvertLiteral(ref right, left.Type, rightSyntax))
        {
            return null;
        }

        if (left is { IsConstant: true, Constant: null } || right is { IsConstant: true, Constant: null })
        {
            diagnostics.Error(span, "A comparison with NULL is never true. Use IS NULL or IS NOT NULL.");
            return null;
        }

        if (op.ResultType(left.Type, right.Type) is not { } type)
        {
            var hint = (left.Type, right.Type) is (FieldType.Duration, FieldType.Number) or (FieldType.Number, FieldType.Duration)
                ? " Write a duration such as 500ms, or convert the number with ms(…)."
                : string.Empty;
            diagnostics.Error(span, $"'{name}' cannot be used with {Values.Describe(left.Type)} and {Values.Describe(right.Type)}.{hint}");
            return null;
        }

        if (op.Prepare is not null)
        {
            if (!right.IsConstant || right.Constant is null)
            {
                diagnostics.Error(rightSyntax.Span, $"The right side of {name} must be a fixed text.");
                return null;
            }

            try
            {
                var prepared = op.Prepare(right.Constant, state);
                return Fold(new BoundExpression(type, r => left.Evaluate(r) is { } v ? prepared(v) : op.WhenMissing, left.Cost + 20), left);
            }
            catch (ArgumentException ex)
            {
                diagnostics.Error(rightSyntax.Span, $"The regular expression is not valid: {ex.Message}");
                return null;
            }
        }

        var evaluate = op.Evaluate;
        var missing = op.WhenMissing;
        return Fold(new BoundExpression(type, r =>
            left.Evaluate(r) is { } a && right.Evaluate(r) is { } b ? evaluate(a, b, state) : missing,
            left.Cost + right.Cost + (name.Length > 2 ? 3 : 1)), left, right);
    }

    /// <summary>
    /// A text constant next to a level, time or duration is converted now, so a misspelt value is an error in the editor
    /// instead of a query that finds nothing.
    /// </summary>
    private bool ConvertLiteral(ref BoundExpression side, FieldType target, LdqlExpression syntax)
    {
        if (side is not { IsConstant: true, Constant: string text } || target is not (FieldType.Level or FieldType.Time or FieldType.Duration or FieldType.Number or FieldType.Boolean))
        {
            return true;
        }

        if (Values.Convert(text, target) is { } converted)
        {
            side = BoundExpression.Literal(converted);
            return true;
        }

        var hint = target == FieldType.Level ? $" Use {string.Join(", ", Enum.GetValues<LogSeverity>().Where(s => s != LogSeverity.Unknown))}." : string.Empty;
        diagnostics.Error(syntax.Span, $"\"{text}\" is not {Values.Describe(target)}.{hint}");
        return false;
    }

    private BoundExpression? BindIn(InExpression e)
    {
        var items = e.Items.Select(i => BindOperator("=", e.Operand, i, i.Span)).ToList();
        if (items.Contains(null))
        {
            return null;
        }

        var tests = items.OfType<BoundExpression>().ToArray();
        return new BoundExpression(FieldType.Boolean, r => Array.Exists(tests, t => t.Evaluate(r) is true), tests.Sum(t => t.Cost));
    }

    private BoundExpression? BindBetween(BetweenExpression e)
    {
        var low = BindOperator(">=", e.Operand, e.Low, e.Span);
        var high = BindOperator("<=", e.Operand, e.High, e.Span);
        return low is null || high is null
            ? null
            : new BoundExpression(FieldType.Boolean, r => low.Evaluate(r) is true && high.Evaluate(r) is true, low.Cost + high.Cost);
    }

    private BoundExpression? BindCall(CallExpression e)
    {
        if (!FunctionRegistry.All.TryGetValue(e.Function, out var function))
        {
            diagnostics.Error(e.Span, AggregateRegistry.All.ContainsKey(e.Function)
                ? $"{e.Function}() summarizes several rows. Use it after GROUP BY … AGGREGATE."
                : $"There is no function named '{e.Function}'.{Suggestion.For(e.Function, FunctionRegistry.All.Keys)}");
            return null;
        }

        var arguments = BindArguments(e, function.Name, function.Parameters, function.IsVariadic);
        if (arguments is null)
        {
            return null;
        }

        try
        {
            var evaluate = function.Prepare(arguments.Select(a => a.IsConstant ? a.Constant : null).ToList(), state);
            var evaluators = arguments.Select(a => a.Evaluate).ToArray();
            return Fold(new BoundExpression(function.ReturnType(arguments.Select(a => a.Type).ToList()), r =>
            {
                var values = new object?[evaluators.Length];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = evaluators[i](r);
                }

                return evaluate(values);
            }, arguments.Sum(a => a.Cost) + 10), [.. arguments]);
        }
        catch (ArgumentException ex)
        {
            diagnostics.Error(e.Span, $"{function.Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Checks the number, types and constness of arguments. Shared by functions and aggregates.</summary>
    public IReadOnlyList<BoundExpression>? BindArguments(CallExpression call, string name, IReadOnlyList<FunctionParameter> parameters, bool isVariadic)
    {
        var required = parameters.Count(p => !p.IsOptional);
        if (call.Arguments.Count < required || (!isVariadic && call.Arguments.Count > parameters.Count))
        {
            var expected = isVariadic ? $"at least {required}" : required == parameters.Count ? $"{required}" : $"{required} to {parameters.Count}";
            diagnostics.Error(call.Span, $"{name}() needs {expected} argument(s), but has {call.Arguments.Count}.");
            return null;
        }

        var bound = new List<BoundExpression>();
        var valid = true;
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var parameter = parameters[Math.Min(i, parameters.Count - 1)];
            var syntax = call.Arguments[i];
            if (Bind(syntax) is not { } argument || (parameter.Type is not FieldType.Text && !ConvertLiteral(ref argument, parameter.Type, syntax)))
            {
                valid = false;
                continue;
            }

            if (parameter.MustBeConstant && !argument.IsConstant)
            {
                diagnostics.Error(syntax.Span, $"{name}(): '{parameter.Name}' must be a fixed value.");
                valid = false;
            }
            else if (!Accepts(parameter.Type, argument.Type))
            {
                diagnostics.Error(syntax.Span, $"{name}(): '{parameter.Name}' must be {Values.Describe(parameter.Type)}, but this is {Values.Describe(argument.Type)}.");
                valid = false;
            }

            bound.Add(argument);
        }

        return valid ? bound : null;
    }

    /// <summary>Every value has a text form, and text may hold any type; other types must match.</summary>
    private static bool Accepts(FieldType expected, FieldType actual) =>
        expected == actual || expected is FieldType.Any or FieldType.Text || actual is FieldType.Any || (actual is FieldType.Text && expected is not FieldType.Boolean);

    private static BoundExpression Fold(BoundExpression expression, params BoundExpression[] operands)
    {
        if (operands.All(o => o.IsConstant))
        {
            var value = expression.Evaluate(new LdqlRow([]));
            return new BoundExpression(expression.Type, _ => value, 0) { IsConstant = true, Constant = value };
        }

        return expression;
    }
}

/// <summary>"Did you mean" hints for misspelt names.</summary>
public static class Suggestion
{
    public static string For(string name, IEnumerable<string> candidates) =>
        Closest(name, candidates) is { } match ? $" Did you mean '{match}'?" : string.Empty;

    public static string? Closest(string name, IEnumerable<string> candidates)
    {
        var limit = name.Length <= 4 ? 1 : 2;
        return candidates.Select(c => (Name: c, Distance: Distance(FieldNames.Normalize(name), FieldNames.Normalize(c))))
            .Where(c => c.Distance <= limit && c.Distance > 0).OrderBy(c => c.Distance).Select(c => c.Name).FirstOrDefault();
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }
}

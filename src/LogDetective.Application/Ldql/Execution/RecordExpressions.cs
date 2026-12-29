using LogDetective.Application.Definitions;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Ldql.Execution;

/// <summary>Compiles single LDQL expressions that are evaluated for a record, as used by rules and field definitions.</summary>
public sealed class RecordExpressions(IWorkspaceDefinitions definitions, TimeProvider time)
{
    /// <summary>Returns what is wrong with an expression, or null when it can be used.</summary>
    /// <param name="virtualFields">Virtual fields to use instead of the saved ones.</param>
    public string? Validate(string? expression, IReadOnlyList<VirtualField>? virtualFields = null)
    {
        try
        {
            Compile(expression ?? string.Empty, null, virtualFields);
            return null;
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    /// <param name="sourceNames">Names for the <c>source</c> field, by source id.</param>
    /// <exception cref="FormatException">The expression is not valid.</exception>
    public Func<LogEntry, object?> Compile(string expression, IReadOnlyDictionary<string, string>? sourceNames, IReadOnlyList<VirtualField>? virtualFields = null)
    {
        var (syntax, errors) = Parser.ParseExpression(expression);
        var diagnostics = new DiagnosticBag(expression);
        var state = new RunState(new LdqlLimits(), time.GetUtcNow(), CancellationToken.None);
        var bound = syntax is null ? null : new ExpressionBinder(new RecordScope(new FieldResolver(sourceNames, RecordClock.Create(definitions.Relationships, sourceNames)), virtualFields ?? definitions.VirtualFields, state), state, diagnostics).Bind(syntax);
        if (bound is null || errors.Concat(diagnostics.Items).FirstOrDefault(d => d.Severity == LdqlSeverity.Error) is not null)
        {
            throw new FormatException(string.IsNullOrWhiteSpace(expression)
                ? "The expression is empty."
                : errors.Concat(diagnostics.Items).First(d => d.Severity == LdqlSeverity.Error).Message);
        }

        return entry => bound.Evaluate(new LdqlRow([], entry));
    }
}

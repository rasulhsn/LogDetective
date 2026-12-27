using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Fields;

namespace LogDetective.Application.Ldql.Semantics;

/// <summary>Names available while rows are log records: EXTRACT/LET values, virtual fields, then record fields.</summary>
public sealed class RecordScope(FieldResolver resolver, IReadOnlyList<VirtualField> virtualFields, RunState state) : IFieldScope
{
    private readonly Dictionary<string, (int Slot, FieldType Type)> _slots = new(FieldNameComparer.Instance);
    private readonly Dictionary<string, BoundExpression> _virtual = new(FieldNameComparer.Instance);
    private readonly HashSet<string> _binding = new(FieldNameComparer.Instance);

    public IReadOnlyList<LdqlColumn> Defined => _slots.OrderBy(s => s.Value.Slot).Select(s => new LdqlColumn(s.Key, s.Value.Type)).ToList();

    public int SlotCount { get; private set; }

    /// <summary>Adds a value. A second definition of a name replaces the first one from here on.</summary>
    public int Define(string name, FieldType type)
    {
        _slots.Remove(name);
        _slots[name] = (SlotCount, type);
        return SlotCount++;
    }

    /// <summary>True when the name refers to a calculated value and not to a field of the source.</summary>
    public bool IsCalculated(string name) => _slots.ContainsKey(name) || FindVirtual(name) is not null;

    public BoundExpression? Resolve(FieldExpression field, DiagnosticBag diagnostics)
    {
        var segments = field.Path.Segments;
        var name = segments[0].Name!;
        if (_slots.TryGetValue(name, out var slot))
        {
            return segments.Count == 1
                ? new BoundExpression(slot.Type, r => r.Values[slot.Slot], 1)
                : new BoundExpression(FieldType.Any, r => Values.Normalize(FieldPath.Walk(r.Values[slot.Slot], segments, 1)), 2);
        }

        if (field.Path.IsSimple && FindVirtual(name) is { } definition)
        {
            return ResolveVirtual(definition, field, diagnostics);
        }

        var known = field.Path.IsSimple ? FieldResolver.Find(name) : null;
        if (known is null && field.Path.IsSimple && Suggestion.Closest(name, FieldResolver.KnownFields.Select(f => f.Name)) is { } similar)
        {
            diagnostics.Warning(field.Span, $"'{name}' is not a standard field, so it is looked up in the source's own fields. Did you mean '{similar}'?");
        }

        var read = resolver.Compile(field.Path);
        var cost = known?.Name is "error_pattern" or "template" ? 50 : known is null ? 4 : 1;
        return new BoundExpression(known?.Type ?? FieldType.Any, r => Values.Normalize(read(r.Entry!)), cost);
    }

    private VirtualField? FindVirtual(string name) => virtualFields.FirstOrDefault(v => v.IsEnabled && FieldNames.AreEqual(v.Name, name));

    private BoundExpression? ResolveVirtual(VirtualField definition, FieldExpression use, DiagnosticBag diagnostics)
    {
        if (_virtual.TryGetValue(definition.Name, out var cached))
        {
            return cached;
        }

        if (!_binding.Add(definition.Name))
        {
            diagnostics.Error(use.Span, $"The virtual field '{definition.Name}' refers to itself.");
            return null;
        }

        try
        {
            var inner = new DiagnosticBag(definition.Expression);
            var (expression, syntaxErrors) = Parser.ParseExpression(definition.Expression);
            // The binder sees only record fields and other virtual fields, not this query's EXTRACT and LET values.
            var bound = expression is null ? null : new ExpressionBinder(new VirtualScope(this), state, inner).Bind(expression);
            if (bound is null)
            {
                var problem = syntaxErrors.Concat(inner.Items).FirstOrDefault(d => d.Severity == LdqlSeverity.Error)?.Message;
                diagnostics.Error(use.Span, $"The virtual field '{definition.Name}' is not valid: {problem}");
                return null;
            }

            return _virtual[definition.Name] = bound;
        }
        finally
        {
            _binding.Remove(definition.Name);
        }
    }

    private sealed class VirtualScope(RecordScope owner) : IFieldScope
    {
        public BoundExpression? Resolve(FieldExpression field, DiagnosticBag diagnostics)
        {
            var name = field.Path.Segments[0].Name!;
            if (field.Path.IsSimple && owner.FindVirtual(name) is { } other)
            {
                return owner.ResolveVirtual(other, field, diagnostics);
            }

            var read = owner.Resolver.Compile(field.Path);
            var type = field.Path.IsSimple ? FieldResolver.Find(name)?.Type ?? FieldType.Any : FieldType.Any;
            return new BoundExpression(type, r => Values.Normalize(read(r.Entry!)), 4);
        }
    }

    private FieldResolver Resolver => resolver;
}

/// <summary>Names available after rows were grouped or projected: exactly the columns.</summary>
public sealed class TableScope(IReadOnlyList<LdqlColumn> columns) : IFieldScope
{
    public IReadOnlyList<LdqlColumn> Columns { get; } = columns;

    public BoundExpression? Resolve(FieldExpression field, DiagnosticBag diagnostics)
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (FieldNames.AreEqual(Columns[i].Name, field.Name) || Synonym(Columns[i].Name, field.Name))
            {
                var index = i;
                return new BoundExpression(Columns[i].Type, r => r.Values[index], 1);
            }
        }

        diagnostics.Error(field.Span,
            $"There is no column named '{field.Name}' here.{Suggestion.For(field.Name, Columns.Select(c => c.Name))} Available: {string.Join(", ", Columns.Select(c => c.Name))}.");
        return null;
    }

    /// <summary>After <c>GROUP BY service</c>, <c>service_name</c> still means the same field.</summary>
    private static bool Synonym(string column, string name) => FieldResolver.Find(name) is { } known && known == FieldResolver.Find(column);
}

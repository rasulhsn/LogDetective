namespace LogDetective.Application.Ldql.Syntax;

/// <summary>A range of characters in the query text.</summary>
public readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;

    public static TextSpan Between(TextSpan first, TextSpan last) => new(first.Start, Math.Max(0, last.End - first.Start));
}

public enum LdqlSeverity
{
    Warning = 0,
    Error = 1,
}

/// <summary>A problem found in a query, with its position. Line and column start at 1.</summary>
public sealed record LdqlDiagnostic(LdqlSeverity Severity, string Message, TextSpan Span, int Line, int Column)
{
    public override string ToString() => $"Line {Line}, column {Column}: {Message}";
}

public sealed class DiagnosticBag(string text)
{
    private readonly List<LdqlDiagnostic> _items = [];

    public IReadOnlyList<LdqlDiagnostic> Items => _items;

    public bool HasErrors => _items.Exists(d => d.Severity == LdqlSeverity.Error);

    public void Error(TextSpan span, string message) => Add(LdqlSeverity.Error, span, message);

    public void Warning(TextSpan span, string message) => Add(LdqlSeverity.Warning, span, message);

    private void Add(LdqlSeverity severity, TextSpan span, string message)
    {
        var before = text.AsSpan(0, Math.Clamp(span.Start, 0, text.Length));
        var line = before.Count('\n') + 1;
        var column = before.Length - (before.LastIndexOf('\n') + 1) + 1;
        var item = new LdqlDiagnostic(severity, message, span, line, column);
        if (!_items.Contains(item))
        {
            _items.Add(item);
        }
    }
}

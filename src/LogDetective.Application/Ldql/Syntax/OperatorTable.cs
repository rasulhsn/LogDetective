namespace LogDetective.Application.Ldql.Syntax;

public enum OperatorLevel
{
    Comparison = 0,
    Sum = 1,
    Product = 2,
}

/// <param name="Words">The operator as it is written: one symbol or several words.</param>
public sealed record OperatorSyntax(string Name, IReadOnlyList<string> Words, OperatorLevel Level, string Description);

/// <summary>
/// Operators the parser understands. A new operator needs an entry here and its meaning in
/// <see cref="Semantics.OperatorRegistry"/>; the parser itself does not change.
/// </summary>
public static class OperatorTable
{
    public static readonly IReadOnlyList<OperatorSyntax> All =
    [
        new("=", ["="], OperatorLevel.Comparison, "Equal, ignoring case"),
        new("==", ["=="], OperatorLevel.Comparison, "Equal, case-sensitive"),
        new("!=", ["!="], OperatorLevel.Comparison, "Not equal"),
        new("!=", ["<>"], OperatorLevel.Comparison, "Not equal"),
        new("<", ["<"], OperatorLevel.Comparison, "Less than"),
        new("<=", ["<="], OperatorLevel.Comparison, "Less than or equal"),
        new(">", [">"], OperatorLevel.Comparison, "Greater than"),
        new(">=", [">="], OperatorLevel.Comparison, "Greater than or equal"),
        new("CONTAINS", ["CONTAINS"], OperatorLevel.Comparison, "Text contains, ignoring case"),
        new("MATCHES", ["MATCHES"], OperatorLevel.Comparison, "Matches a regular expression"),
        new("STARTS WITH", ["STARTS", "WITH"], OperatorLevel.Comparison, "Text begins with"),
        new("ENDS WITH", ["ENDS", "WITH"], OperatorLevel.Comparison, "Text ends with"),
        new("+", ["+"], OperatorLevel.Sum, "Add"),
        new("-", ["-"], OperatorLevel.Sum, "Subtract"),
        new("*", ["*"], OperatorLevel.Product, "Multiply"),
        new("/", ["/"], OperatorLevel.Product, "Divide"),
        new("%", ["%"], OperatorLevel.Product, "Remainder"),
    ];
}

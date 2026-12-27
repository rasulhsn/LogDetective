namespace LogDetective.Domain.Queries;

/// <summary>A single structured condition on a normalized field or an attribute key.</summary>
public sealed record LogFilter(string Field, FilterOperator Operator, string? Value)
{
    public override string ToString() => Operator switch
    {
        FilterOperator.Exists => $"{Field} EXISTS",
        FilterOperator.NotExists => $"{Field} NOT EXISTS",
        _ => $"{Field} {Operator.ToSymbol()} \"{Value}\"",
    };
}

public enum FilterOperator
{
    Equals = 0,
    NotEquals = 1,
    Contains = 2,
    NotContains = 3,
    StartsWith = 4,
    Regex = 5,
    GreaterThanOrEqual = 6,
    LessThanOrEqual = 7,
    Exists = 8,
    NotExists = 9,
}

public static class FilterOperatorExtensions
{
    public static string ToSymbol(this FilterOperator op) => op switch
    {
        FilterOperator.Equals => "=",
        FilterOperator.NotEquals => "!=",
        FilterOperator.Contains => "CONTAINS",
        FilterOperator.NotContains => "NOT CONTAINS",
        FilterOperator.StartsWith => "STARTS WITH",
        FilterOperator.Regex => "MATCHES",
        FilterOperator.GreaterThanOrEqual => ">=",
        FilterOperator.LessThanOrEqual => "<=",
        FilterOperator.Exists => "EXISTS",
        FilterOperator.NotExists => "NOT EXISTS",
        _ => op.ToString(),
    };
}

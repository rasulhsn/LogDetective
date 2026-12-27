namespace LogDetective.Application.Common;

/// <summary>Error categories of section 20.1.</summary>
public enum SourceErrorCategory
{
    Unknown = 0,
    Connection,
    Authentication,
    Authorization,
    Timeout,
    QuerySyntax,
    UnsupportedQuery,
    Parsing,
    DataConversion,
    RateLimit,
    SourceUnavailable,
    LocalStorage,
    Cancellation,
    Configuration,
}

/// <summary>A failure raised by a connector, carrying a category and whether a retry can help.</summary>
public sealed class LogSourceException : Exception
{
    public LogSourceException(SourceErrorCategory category, string message, bool isRetryable = false, Exception? inner = null)
        : base(message, inner)
    {
        Category = category;
        IsRetryable = isRetryable;
    }

    public SourceErrorCategory Category { get; }

    public bool IsRetryable { get; }
}

/// <summary>Thrown when a query is invalid before execution (for example a malformed regex).</summary>
public sealed class QueryValidationException(IReadOnlyList<string> errors)
    : Exception(string.Join(Environment.NewLine, errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

public static class ErrorClassifier
{
    public static (SourceErrorCategory Category, bool Retryable) Classify(Exception exception) => exception switch
    {
        LogSourceException lse => (lse.Category, lse.IsRetryable),
        QueryValidationException => (SourceErrorCategory.QuerySyntax, false),
        OperationCanceledException => (SourceErrorCategory.Cancellation, true),
        TimeoutException => (SourceErrorCategory.Timeout, true),
        UnauthorizedAccessException => (SourceErrorCategory.Authorization, false),
        FileNotFoundException or DirectoryNotFoundException => (SourceErrorCategory.SourceUnavailable, true),
        IOException => (SourceErrorCategory.SourceUnavailable, true),
        System.Net.Http.HttpRequestException => (SourceErrorCategory.Connection, true),
        InvalidDataException => (SourceErrorCategory.Parsing, false),
        FormatException or InvalidCastException => (SourceErrorCategory.DataConversion, false),
        _ => (SourceErrorCategory.Unknown, false),
    };

    public static string SuggestAction(SourceErrorCategory category) => category switch
    {
        SourceErrorCategory.Connection => "Check that the source is reachable and the address is correct, then retry.",
        SourceErrorCategory.Authentication => "Verify the credentials configured for this source.",
        SourceErrorCategory.Authorization => "The account lacks permission. Use an account with read access.",
        SourceErrorCategory.Timeout => "Narrow the time range or add filters, or increase the query timeout.",
        SourceErrorCategory.QuerySyntax => "Correct the query syntax and run it again.",
        SourceErrorCategory.UnsupportedQuery => "Remove the unsupported condition or use another source.",
        SourceErrorCategory.SourceUnavailable => "Check that the file or service exists and is accessible.",
        SourceErrorCategory.RateLimit => "Wait a moment before retrying, or reduce the query frequency.",
        SourceErrorCategory.Configuration => "Edit the source configuration.",
        _ => "See the diagnostic log for details.",
    };
}

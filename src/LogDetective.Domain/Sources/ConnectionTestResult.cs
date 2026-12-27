namespace LogDetective.Domain.Sources;

public sealed record ConnectionTestResult(bool Success, string Message, TimeSpan? Duration = null)
{
    public static ConnectionTestResult Ok(string message, TimeSpan? duration = null) => new(true, message, duration);

    public static ConnectionTestResult Failed(string message, TimeSpan? duration = null) => new(false, message, duration);
}

using System.Runtime.CompilerServices;
using LogDetective.Application.Abstractions;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Tests;

internal static class TestData
{
    private static int _counter;

    public static LogEntry Entry(
        string body = "message",
        LogSeverity severity = LogSeverity.Information,
        DateTimeOffset? timestamp = null,
        string sourceId = "src",
        string? correlationId = null,
        string? traceId = null,
        string? spanId = null,
        string? service = null,
        string? exceptionType = null,
        IReadOnlyDictionary<string, object?>? attributes = null) => new()
    {
        RecordId = Interlocked.Increment(ref _counter).ToString(),
        SourceId = sourceId,
        Body = body,
        Timestamp = timestamp,
        SeverityText = severity.ToString(),
        SeverityNumber = SeverityMapper.ToNumber(severity),
        CorrelationId = correlationId,
        TraceId = traceId,
        SpanId = spanId,
        ServiceName = service,
        ExceptionType = exceptionType,
        Attributes = attributes ?? LogEntry.EmptyFields,
    };

    public static LogSource Source(string id, string providerId = FakeConnector.DefaultProviderId) => new()
    {
        Id = id,
        Name = id,
        ProviderId = providerId,
        Type = LogSourceType.File,
        Configuration = new LogSourceConfiguration(),
    };
}

/// <summary>Configurable connector for orchestrator tests.</summary>
internal sealed class FakeConnector(
    string providerId,
    Func<string, LogQuery, CancellationToken, IAsyncEnumerable<LogEntry>> query,
    LogSourceCapabilities? capabilities = null) : ILogSourceConnector
{
    public const string DefaultProviderId = "fake";

    public string ProviderId => providerId;

    public string DisplayName => providerId;

    public LogSourceType SourceType => LogSourceType.File;

    public LogSourceCapabilities Capabilities { get; } = capabilities ?? new LogSourceCapabilities { IsLocal = true };

    public LogQuery? LastQuery { get; private set; }

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration) => [];

    public Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult(ConnectionTestResult.Ok("ok"));

    public Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult(new LogSourceMetadata());

    public IAsyncEnumerable<LogEntry> QueryAsync(string sourceId, LogSourceConfiguration configuration, LogQuery q, CancellationToken cancellationToken)
    {
        LastQuery = q;
        return query(sourceId, q, cancellationToken);
    }

    public static async IAsyncEnumerable<LogEntry> Generate(
        string sourceId,
        int count,
        Func<int, LogEntry>? factory = null,
        int failAfter = -1,
        TimeSpan? delayEach = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i == failAfter)
            {
                throw new IOException("disk on fire");
            }

            if (delayEach is { } delay)
            {
                await Task.Delay(delay, cancellationToken);
            }

            yield return (factory?.Invoke(i) ?? TestData.Entry($"record {i}")) with { SourceId = sourceId };
        }

        await Task.CompletedTask;
    }
}

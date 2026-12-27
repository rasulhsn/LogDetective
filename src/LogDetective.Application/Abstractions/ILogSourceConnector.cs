using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Abstractions;

/// <summary>
/// Contract every log source connector implements (section 11.1). A connector is stateless with respect to
/// sources: configuration is passed on every call, so one connector instance serves many sources.
/// </summary>
/// <remarks>
/// <para><see cref="QueryAsync"/> receives only the conditions the connector declared it can execute
/// (see <see cref="Capabilities"/>); the remaining conditions are applied locally by the orchestrator.</para>
/// <para>Implementations must stream results, honour cancellation and release resources when the
/// enumeration is disposed. Failures should be reported as <see cref="Common.LogSourceException"/>.</para>
/// </remarks>
public interface ILogSourceConnector
{
    string ProviderId { get; }

    string DisplayName { get; }

    LogSourceType SourceType { get; }

    LogSourceCapabilities Capabilities { get; }

    /// <summary>Returns configuration problems; an empty list means the configuration is usable.</summary>
    IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration);

    Task<ConnectionTestResult> TestConnectionAsync(
        LogSourceConfiguration configuration,
        CancellationToken cancellationToken);

    Task<LogSourceMetadata> GetMetadataAsync(
        LogSourceConfiguration configuration,
        CancellationToken cancellationToken);

    IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        CancellationToken cancellationToken);
}

/// <summary>
/// Implemented by connectors that can follow new records as they arrive. A tail session is a live view
/// only: it never represents a complete historical record (FR-033).
/// </summary>
public interface ILiveTailConnector : ILogSourceConnector
{
    IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        TailOptions options,
        CancellationToken cancellationToken);
}

public sealed record TailOptions
{
    /// <summary>Number of existing trailing records to emit before following. 0 starts at the end.</summary>
    public int InitialLines { get; init; } = 100;

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);
}

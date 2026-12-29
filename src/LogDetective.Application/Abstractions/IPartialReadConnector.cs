using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace LogDetective.Application.Abstractions;

/// <summary>
/// Implemented by connectors that may read only a part of a source, for example the end of large files on a server. They say
/// what they left out, so that a partial result is never taken for a complete one.
/// </summary>
public interface IPartialReadConnector : ILogSourceConnector
{
    /// <param name="reportPartial">Called with a sentence for every reason why records are missing.</param>
    IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId, LogSourceConfiguration configuration, LogQuery query, Action<string> reportPartial, CancellationToken cancellationToken);
}

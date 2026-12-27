using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;

namespace Sample.Plugin;

/// <summary>
/// The start of every running process as a record, to relate restarts to other logs. The application itself applies all
/// conditions of a search because the capabilities do not promise any.
/// </summary>
public sealed class ProcessConnector : ILogSourceConnector, IConfigurableConnector
{
    private const string NameContains = "name";

    public string ProviderId => SamplePlugin.Id + ".processes";

    public string DisplayName => "Processes on this computer";

    public LogSourceType SourceType => LogSourceType.Plugin;

    public LogSourceCapabilities Capabilities { get; } = new() { IsLocal = true };

    public string? SecurityNotice => "Lists only names and start times of processes. Processes of other users are left out when Windows denies access.";

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
        [new SettingDescriptor { Key = NameContains, Label = "Name contains", Placeholder = "all processes" }];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From();

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration) => [];

    public Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult(ConnectionTestResult.Ok($"{Process.GetProcesses().Length} processes are running.", TimeSpan.Zero));

    public Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult(new LogSourceMetadata { Description = "Start times of the processes that are running now" });

    public async IAsyncEnumerable<LogEntry> QueryAsync(string sourceId, LogSourceConfiguration configuration, LogQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Listing processes blocks for a moment; keep it off the thread of the caller.
        var processes = await Task.Run(Process.GetProcesses, cancellationToken);
        foreach (var process in processes)
        {
            using (process)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (configuration.Get(NameContains) is { } part && !process.ProcessName.Contains(part, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                DateTimeOffset started;
                try
                {
                    started = process.StartTime;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // Protected by Windows, or already ended.
                    continue;
                }

                yield return new LogEntry
                {
                    SourceId = sourceId,
                    RecordId = $"{process.Id}:{started.UtcTicks}",
                    Timestamp = started,
                    SeverityNumber = SeverityMapper.ToNumber(LogSeverity.Information),
                    ServiceName = process.ProcessName,
                    HostName = Environment.MachineName,
                    Body = $"Process {process.ProcessName} started",
                    Attributes = new Dictionary<string, object?> { ["process.pid"] = process.Id },
                };
            }
        }
    }
}

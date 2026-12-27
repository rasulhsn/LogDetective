using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading.Channels;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.Files.Parsing;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.WindowsEventLog;

public static class EventLogSettings
{
    public const string ProviderId = "eventlog";
    public const string Channel = "channel";
    public const string EventIds = "eventIds";
    public const string Providers = "providers";
    public const string Computer = "computer";
    public const string Keyword = "keyword";
}

/// <summary>
/// Windows Event Logs of this computer (FR-045..048): Application, System, Security (when Windows permits) and custom
/// channels, filtered by level, time, event ID, provider, computer and audit keyword at the source.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogConnector(TimeProvider time, ILogger<WindowsEventLogConnector> logger)
    : ILiveTailConnector, IConfigurableConnector, IConnectorDiscovery
{
    private static readonly string[] CommonChannels = ["Application", "System", "Security", "Setup", "ForwardedEvents"];

    public string ProviderId => EventLogSettings.ProviderId;

    public string DisplayName => "Windows Event Log";

    public LogSourceType SourceType => LogSourceType.WindowsEventLog;

    public LogSourceCapabilities Capabilities { get; } = new()
    {
        SupportsLiveTail = true,
        SupportsTimeFiltering = true,
        SupportsSeverityFiltering = true,
        SupportsStableOrdering = true,
    };

    public string? SecurityNotice => null;

    public IReadOnlyList<SettingDescriptor> Settings { get; } =
    [
        new SettingDescriptor
        {
            Key = EventLogSettings.Channel, Label = "Channel", Required = true, Discoverable = true, DefaultValue = "Application", Group = "Events",
            Help = "Application, System, Security (needs administrator rights or the Event Log Readers group) or any custom channel.",
        },
        new SettingDescriptor
        {
            Key = EventLogSettings.Providers, Label = "Providers (sources)", Group = "Filter", Placeholder = "Application Error, .NET Runtime",
            Help = "Optional. Separate several providers with commas.",
        },
        new SettingDescriptor
        {
            Key = EventLogSettings.EventIds, Label = "Event IDs", Group = "Filter", Placeholder = "1000, 1026, 4625",
            Help = "Optional. Separate several IDs with commas.",
        },
        new SettingDescriptor { Key = EventLogSettings.Computer, Label = "Computer", Group = "Filter", Help = "Optional. Matches the Computer field of each event." },
        new SettingDescriptor
        {
            Key = EventLogSettings.Keyword, Label = "Audit keyword", Kind = SettingKind.Choice, DefaultValue = "any", Group = "Filter",
            Options = [new("any", "Any"), new("auditSuccess", "Audit success"), new("auditFailure", "Audit failure")],
        },
    ];

    public LogSourceConfiguration CreateDefaultConfiguration() => LogSourceConfiguration.From(
        (EventLogSettings.Channel, "Application"),
        (EventLogSettings.Keyword, "any"));

    public IReadOnlyList<string> ValidateConfiguration(LogSourceConfiguration configuration)
    {
        var errors = new List<string>();
        if (configuration.Get(EventLogSettings.Channel) is null)
        {
            errors.Add("Choose an event channel.");
        }

        try
        {
            var filter = ReadFilter(configuration);
            if (filter.Providers.Any(p => !EventLogXPathBuilder.IsSafeLiteral(p)) ||
                (filter.Computer is { } c && !EventLogXPathBuilder.IsSafeLiteral(c)))
            {
                errors.Add("Provider and computer names cannot contain quotes or brackets.");
            }
        }
        catch (FormatException ex)
        {
            errors.Add(ex.Message);
        }

        return errors;
    }

    public Task<ConnectionTestResult> TestConnectionAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            return Task.FromResult(ConnectionTestResult.Failed(string.Join(" ", errors)));
        }

        try
        {
            var channel = configuration.Get(EventLogSettings.Channel)!;
            var info = EventLogSession.GlobalSession.GetLogInformation(channel, PathType.LogName);
            var query = new EventLogQuery(channel, PathType.LogName, EventLogXPathBuilder.Build(new LogQuery(), ReadFilter(configuration)))
            {
                ReverseDirection = true,
            };
            using var reader = new EventLogReader(query);
            using var latest = reader.ReadEvent();
            return Task.FromResult(ConnectionTestResult.Ok(
                $"Channel '{channel}' is readable: {info.RecordCount:N0} event(s), " +
                (latest?.TimeCreated is { } t ? $"latest matching event at {t:yyyy-MM-dd HH:mm:ss}." : "no event matches the filter."),
                stopwatch.Elapsed));
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            return Task.FromResult(ConnectionTestResult.Failed(Translate(ex).Message, stopwatch.Elapsed));
        }
    }

    public Task<LogSourceMetadata> GetMetadataAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        var channel = configuration.Get(EventLogSettings.Channel) ?? "Application";
        var properties = new Dictionary<string, string> { ["Channel"] = channel };
        try
        {
            var info = EventLogSession.GlobalSession.GetLogInformation(channel, PathType.LogName);
            properties["Events"] = info.RecordCount?.ToString("N0", CultureInfo.CurrentCulture) ?? "?";
            properties["Size"] = info.FileSize is { } size ? $"{size / 1024.0 / 1024.0:N1} MB" : "?";
            properties["Oldest record"] = info.OldestRecordNumber?.ToString(CultureInfo.InvariantCulture) ?? "?";
            using var config = new EventLogConfiguration(channel);
            properties["Enabled"] = config.IsEnabled ? "Yes" : "No";
            properties["Type"] = config.LogType.ToString();
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            properties["Status"] = Translate(ex).Message;
        }

        properties["Filter"] = EventLogXPathBuilder.Build(new LogQuery(), ReadFilter(configuration));
        return Task.FromResult(new LogSourceMetadata
        {
            Description = channel,
            Fields = new[] { "EventId", "Provider", "Channel", "Task", "Opcode", "Keywords", "ProcessId", "ThreadId", "UserId", "EventRecordId" }
                .Select(f => new SourceField(f)).ToList(),
            Properties = properties,
        });
    }

    public Task<IReadOnlyList<SettingOption>> DiscoverAsync(string settingKey, LogSourceConfiguration configuration, CancellationToken cancellationToken)
    {
        if (settingKey != EventLogSettings.Channel)
        {
            return Task.FromResult<IReadOnlyList<SettingOption>>([]);
        }

        var names = EventLogSession.GlobalSession.GetLogNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var options = CommonChannels.Where(names.Contains).Select(n => new SettingOption(n, n, "standard"))
            .Concat(names.Except(CommonChannels, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(n => new SettingOption(n, n)))
            .ToList();
        return Task.FromResult<IReadOnlyList<SettingOption>>(options);
    }

    public Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoveredColumn>>([]);

    public async IAsyncEnumerable<LogEntry> QueryAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        LogQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors));
        }

        var channel = configuration.Get(EventLogSettings.Channel)!;
        var xpath = EventLogXPathBuilder.Build(query, ReadFilter(configuration));
        logger.LogDebug("Reading event channel {Channel}", channel);
        var observedAt = time.GetUtcNow();

        EventLogReader reader;
        try
        {
            reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, xpath) { ReverseDirection = true });
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            throw Translate(ex);
        }

        using (reader)
        {
            var emitted = 0;
            while (emitted < query.MaxResults)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EventRecord? record;
                try
                {
                    record = reader.ReadEvent();
                }
                catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
                {
                    throw Translate(ex);
                }

                if (record is null)
                {
                    yield break;
                }

                using (record)
                {
                    emitted++;
                    yield return ToEntry(record, sourceId, channel, observedAt);
                }

                if (emitted % 500 == 0)
                {
                    // Reading events is synchronous: give the scheduler a chance to observe cancellation.
                    await Task.Yield();
                }
            }
        }
    }

    public async IAsyncEnumerable<TailEvent> TailAsync(
        string sourceId,
        LogSourceConfiguration configuration,
        TailOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (ValidateConfiguration(configuration) is { Count: > 0 } errors)
        {
            throw new LogSourceException(SourceErrorCategory.Configuration, string.Join(" ", errors));
        }

        var channelName = configuration.Get(EventLogSettings.Channel)!;
        var xpath = EventLogXPathBuilder.Build(new LogQuery(), ReadFilter(configuration));
        var channel = Channel.CreateBounded<TailEvent>(new BoundedChannelOptions(2048) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

        // Recent history first (oldest to newest), then new events as Windows writes them.
        var initial = new List<LogEntry>();
        await foreach (var entry in QueryAsync(sourceId, configuration, new LogQuery { MaxResults = Math.Max(0, options.InitialLines) }, cancellationToken))
        {
            initial.Add(entry);
        }

        initial.Reverse();
        foreach (var entry in initial)
        {
            yield return new TailRecord(entry);
        }

        EventLogWatcher watcher;
        try
        {
            watcher = new EventLogWatcher(new EventLogQuery(channelName, PathType.LogName, xpath));
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
        {
            throw Translate(ex);
        }

        using (watcher)
        {
            watcher.EventRecordWritten += (_, args) =>
            {
                if (args.EventException is { } error)
                {
                    channel.Writer.TryWrite(new TailNotice(sourceId, $"Event subscription error: {error.Message}", TailNoticeKind.Info));
                    return;
                }

                if (args.EventRecord is { } record)
                {
                    using (record)
                    {
                        var entry = ToEntry(record, sourceId, channelName, time.GetUtcNow());
                        try
                        {
                            // Blocking here applies backpressure: Windows keeps buffering events for the subscription.
                            channel.Writer.WriteAsync(new TailRecord(entry), cancellationToken).AsTask().GetAwaiter().GetResult();
                        }
                        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
                        {
                            // The tail session is ending.
                        }
                    }
                }
            };

            try
            {
                watcher.Enabled = true;
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
            {
                throw Translate(ex);
            }

            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }
        }
    }

    internal static LogEntry ToEntry(EventRecord record, string sourceId, string channel, DateTimeOffset observedAt)
    {
        string? message = null;
        try
        {
            message = record.FormatDescription();
        }
        catch (EventLogException)
        {
            // The provider's message resources are missing: the raw event data is still shown below.
        }

        var data = record.Properties.Select(p => Convert.ToString(p.Value, CultureInfo.InvariantCulture)).Where(v => !string.IsNullOrEmpty(v)).ToList();
        var body = !string.IsNullOrWhiteSpace(message)
            ? message.Trim()
            : $"(No message text available for event {record.Id} from {record.ProviderName}.) {string.Join(" | ", data)}".Trim();

        string? levelName = null;
        try
        {
            levelName = record.LevelDisplayName;
        }
        catch (EventLogException)
        {
        }

        string? xml = null;
        try
        {
            xml = record.ToXml();
        }
        catch (EventLogException)
        {
        }

        IEnumerable<string> keywords = [];
        try
        {
            keywords = record.KeywordsDisplayNames ?? [];
        }
        catch (EventLogException)
        {
        }

        var attributes = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["EventId"] = (long)record.Id,
            ["Provider"] = record.ProviderName,
            ["Channel"] = record.LogName ?? channel,
            ["EventRecordId"] = record.RecordId,
            ["ProcessId"] = record.ProcessId,
            ["ThreadId"] = record.ThreadId,
            ["UserId"] = record.UserId?.Value,
            ["Keywords"] = string.Join(", ", keywords),
            ["RelatedActivityId"] = record.RelatedActivityId?.ToString(),
        };

        try
        {
            attributes["Task"] = record.TaskDisplayName;
            attributes["Opcode"] = record.OpcodeDisplayName;
        }
        catch (EventLogException)
        {
        }

        var exception = ExceptionExtractor.Extract(body);
        return new LogEntry
        {
            RecordId = $"evt:{channel}:{record.RecordId}",
            OriginalRecordId = record.RecordId?.ToString(CultureInfo.InvariantCulture),
            SourceId = sourceId,
            Timestamp = record.TimeCreated is { } created ? new DateTimeOffset(created) : null,
            ObservedTimestamp = observedAt,
            SeverityText = levelName ?? record.Level?.ToString(CultureInfo.InvariantCulture),
            SeverityNumber = EventLogXPathBuilder.SeverityNumberFor(record.Level),
            Body = body,
            ServiceName = record.ProviderName,
            HostName = record.MachineName,
            CorrelationId = record.ActivityId?.ToString(),
            ExceptionType = exception?.Type,
            ExceptionMessage = exception?.Message,
            StackTrace = exception?.StackTrace,
            Resource = new Dictionary<string, object?> { ["windows.eventlog.channel"] = channel },
            Attributes = attributes.Where(p => p.Value is not null and not "").ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase),
            RawRecord = xml ?? body,
        };
    }

    private static EventLogFilter ReadFilter(LogSourceConfiguration configuration)
    {
        static IEnumerable<string> Split(string? value) =>
            (value ?? string.Empty).Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var ids = new List<int>();
        foreach (var part in Split(configuration.Get(EventLogSettings.EventIds)))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id < 0 || id > 65535)
            {
                throw new FormatException($"'{part}' is not a valid event ID.");
            }

            ids.Add(id);
        }

        return new EventLogFilter
        {
            EventIds = ids,
            Providers = Split(configuration.Get(EventLogSettings.Providers)).ToList(),
            Computer = configuration.Get(EventLogSettings.Computer),
            Keyword = configuration.Get(EventLogSettings.Keyword) is "auditSuccess" or "auditFailure" ? configuration.Get(EventLogSettings.Keyword) : null,
        };
    }

    private static LogSourceException Translate(Exception exception) => exception switch
    {
        EventLogNotFoundException => new LogSourceException(SourceErrorCategory.Configuration, "The event channel does not exist on this computer.", inner: exception),
        UnauthorizedAccessException or EventLogReadingException when exception.Message.Contains("denied", StringComparison.OrdinalIgnoreCase) =>
            new LogSourceException(SourceErrorCategory.Authorization,
                "Windows denied access to this channel. The Security log requires administrator rights or membership in the 'Event Log Readers' group.",
                inner: exception),
        UnauthorizedAccessException => new LogSourceException(SourceErrorCategory.Authorization,
            "Windows denied access to this channel. The Security log requires administrator rights or membership in the 'Event Log Readers' group.", inner: exception),
        EventLogInvalidDataException => new LogSourceException(SourceErrorCategory.QuerySyntax, $"The event filter is not valid: {exception.Message}", inner: exception),
        _ => new LogSourceException(SourceErrorCategory.SourceUnavailable, exception.Message, isRetryable: true, exception),
    };
}

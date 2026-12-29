using System.Collections.Concurrent;
using System.Text;
using LogDetective.Application;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Infrastructure.DependencyInjection;
using LogDetective.Infrastructure.Sftp;
using LogDetective.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>A test server, and the real services of the application with their data in a folder of their own.</summary>
internal sealed class RemoteHost : IAsyncDisposable
{
    private readonly TempDir _data = new();
    private readonly ServiceProvider _services;
    private RemoteConnectionProfile? _profile;

    public RemoteHost(Action<RemoteOptions>? configure = null)
    {
        _services = new ServiceCollection()
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Log))
            .AddLogDetectiveApplication()
            .AddLogDetectiveInfrastructure(new AppPaths(_data.Path))
            .BuildServiceProvider();
        var options = Get<RemoteOptions>();
        options.PartialLineWait = TimeSpan.FromMilliseconds(300);
        configure?.Invoke(options);
    }

    public TestSftpServer Server { get; } = new();

    public CollectedLog Log { get; } = new();

    public string DataDirectory => _data.Path;

    public TempDir Data => _data;

    public RemoteConnections Connections => Get<RemoteConnections>();

    public SftpLogConnector Connector => Get<SftpLogConnector>();

    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    public RemoteConnectionProfile Profile(Func<RemoteConnectionProfile, RemoteConnectionProfile>? change = null)
    {
        var profile = new RemoteConnectionProfile
        {
            Id = RemoteConnectionProfile.NewId(), Name = "test server", Host = "127.0.0.1", Port = Server.Port, UserName = TestSftpServer.User,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            Reconnect = new ReconnectSettings { MaxAttempts = 20, FirstDelay = TimeSpan.FromMilliseconds(50), MaxDelay = TimeSpan.FromMilliseconds(200) },
        };
        return change?.Invoke(profile) ?? profile;
    }

    /// <summary>A saved connection to the server, whose key was confirmed the way a user does it.</summary>
    public async Task<RemoteConnectionProfile> ConnectedProfileAsync(Func<RemoteConnectionProfile, RemoteConnectionProfile>? change = null)
    {
        var profile = await Connections.SaveAsync(Profile(change), TestSftpServer.Password, keepSecret: true, default);
        await TrustAsync(profile);
        return profile;
    }

    public async Task TrustAsync(RemoteConnectionProfile profile)
    {
        var refused = await Assert.ThrowsAsync<RemoteException>(() => Connections.ConnectAsync(profile, TestSftpServer.Password, default));
        await Connections.TrustAsync(refused.HostKey!, default);
    }

    public async Task<LogSourceConfiguration> SourceAsync(string paths, params (string Key, string Value)[] settings)
    {
        var profile = _profile ??= await ConnectedProfileAsync();
        var configuration = LogSourceConfiguration.From([
            (SftpSourceSettings.Connection, profile.Id), (SftpSourceSettings.ConnectionName, profile.Name), (SftpSourceSettings.Paths, paths),
            (FileSourceSettings.UnzonedTimestamps, "utc"), (SftpSourceSettings.PollMilliseconds, "100"), (SftpSourceSettings.IdlePollMilliseconds, "200"), .. settings]);
        Assert.Empty(Connector.ValidateConfiguration(configuration));
        return configuration;
    }

    public async Task<(List<LogEntry> Entries, List<string> Partial)> ReadAsync(LogSourceConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var (entries, partial) = (new List<LogEntry>(), new List<string>());
        await foreach (var entry in Connector.QueryAsync("remote", configuration, new LogQuery(), partial.Add, cancellationToken))
        {
            entries.Add(entry);
        }

        return (entries, partial);
    }

    public LiveView Follow(LogSourceConfiguration configuration, int initialLines = 100) => new(Connector, configuration, initialLines);

    /// <summary>Ends the services in the way the application does.</summary>
    public void DisposeServices() => _services.Dispose();

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Server.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _data.Dispose();
    }

    public static string Line(int number, string text = "message") =>
        $"2026-12-04 10:{number / 60 % 60:00}:{number % 60:00}.000 +00:00 [INF] {text} {number}\n";

    public static string Lines(int from, int count, string text = "message")
    {
        var builder = new StringBuilder();
        for (var i = from; i < from + count; i++)
        {
            builder.Append(Line(i, text));
        }

        return builder.ToString();
    }
}

/// <summary>A running live view that collects what arrives.</summary>
internal sealed class LiveView : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<TailEvent> _events = new();
    private readonly Task _task;

    public LiveView(ILiveTailConnector connector, LogSourceConfiguration configuration, int initialLines) => _task = Task.Run(async () =>
    {
        await foreach (var item in connector.TailAsync("remote", configuration, new TailOptions { InitialLines = initialLines }, _stop.Token))
        {
            _events.Enqueue(item);
        }
    });

    public IReadOnlyList<string> Bodies => [.. _events.OfType<TailRecord>().Select(r => r.Entry.Body)];

    public IReadOnlyList<LogEntry> Entries => [.. _events.OfType<TailRecord>().Select(r => r.Entry)];

    public IReadOnlyList<TailNotice> Notices => [.. _events.OfType<TailNotice>()];

    public Task Completion => _task;

    public async Task UntilAsync(Func<LiveView, bool> condition, string expectation)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition(this))
        {
            if (_task.IsFaulted)
            {
                await _task;
            }

            Assert.True(DateTime.UtcNow < deadline, $"Expected {expectation}. Records: {string.Join(" | ", Bodies.TakeLast(12))}. Notices: {string.Join(" | ", Notices.Select(n => n.Kind + " " + n.Message))}");
            await Task.Delay(20);
        }
    }

    public Task UntilBodyAsync(string body) => UntilAsync(v => v.Bodies.Contains(body), $"the record '{body}'");

    public Task UntilNoticeAsync(TailNoticeKind kind) => UntilAsync(v => v.Notices.Any(n => n.Kind == kind), $"a notice of kind {kind}");

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _stop.Dispose();
    }
}

/// <summary>Everything the application logged, for checking that no secret is among it.</summary>
internal sealed class CollectedLog : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    public string Text => string.Join('\n', _lines);

    public ILogger CreateLogger(string categoryName) => new Logger(_lines);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue(formatter(state, exception) + exception);
    }
}

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using LogDetective.Application;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Quality;
using LogDetective.Application.Sources;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;
using LogDetective.Domain.Queries;
using LogDetective.Domain.Sources;
using LogDetective.Domain.Workspaces;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Indexing;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.OpenTelemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LogDetective.Infrastructure.Tests.Quality;

/// <summary>Writes logs to real files and analyzes them through the same path as the application: connector, parser, analyzer.</summary>
internal sealed class QualityLab : IDisposable
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly TempDir _dir = new();
    private readonly ServiceProvider _services;
    private int _files;

    public QualityLab(QualityOptions? options = null, IEnumerable<ILogQualityRule>? more = null)
    {
        var settings = new FileConnectorOptions { AssumeUtcForUnzoned = true };
        var services = new ServiceCollection().AddLogging().AddSingleton<TimeProvider>(new FixedTime()).AddSingleton(options ?? new QualityOptions());
        services.AddLogDetectiveApplication();
        services.AddSingleton<ILogSourceConnector>(new FileLogConnector(
            settings, new ParserFactory([new BuiltInParserProvider()]), new FileIndexStore((string?)null, settings), new FixedTime(), NullLogger<FileLogConnector>.Instance));
        services.AddSingleton<ILogSourceConnector>(new OtlpLogConnector(new FixedTime()));
        foreach (var rule in more ?? [])
        {
            services.AddSingleton(rule);
        }

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false });
        Analyzer = _services.GetRequiredService<LogQualityAnalyzer>();
        Validator = _services.GetRequiredService<QualityProfileValidator>();
    }

    public LogQualityAnalyzer Analyzer { get; }

    public QualityProfileValidator Validator { get; }

    public T Get<T>()
        where T : notnull => _services.GetRequiredService<T>();

    public LogSource Source(string name, string text, string provider = FileSourceSettings.ProviderId) => new()
    {
        Id = "id-" + name, Name = name, ProviderId = provider, Type = LogSourceType.File,
        Configuration = LogSourceConfiguration.From((FileSourceSettings.Paths, FileSourceSettings.JoinPaths([_dir.File($"{name}-{++_files}.log", text)]))),
    };

    public static QualityRequest Request(QualityProfile? profile, params LogSource[] sources) => new()
    {
        Workspace = new Workspace { Id = "w", Name = "w", Sources = sources }, Profile = profile ?? QualityProfiles.General, Description = "all sources", Sources = sources, Query = new LogQuery(),
    };

    public Task<QualityAnalysis> AnalyzeAsync(QualityProfile? profile, params LogSource[] sources) => Analyzer.AnalyzeAsync(Request(profile, sources), null, CancellationToken.None);

    public Task<QualityAnalysis> AnalyzeAsync(string text, QualityProfile? profile = null) => AnalyzeAsync(profile, Source("app", text));

    public void Dispose()
    {
        _services.Dispose();
        _dir.Dispose();
    }

    /// <summary>One JSON record. Fields replace the standard ones; a field with the value <see cref="Drop"/> is left out.</summary>
    public static string Json(double seconds, string message, string level = "Information", params (string Name, object? Value)[] fields)
    {
        var record = new Dictionary<string, object?>
        {
            ["timestamp"] = Stamp(seconds), ["level"] = level, ["message"] = message, ["service"] = "orders",
        };
        foreach (var (name, value) in fields)
        {
            record[name] = value;
        }

        return JsonSerializer.Serialize(record.Where(f => !ReferenceEquals(f.Value, Drop)).ToDictionary(), Plain);
    }

    public static readonly object Drop = new();

    public static string Stamp(double seconds, string format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'") => T0.AddSeconds(seconds).ToString(format, CultureInfo.InvariantCulture);

    public static string Lines(int count, Func<int, string> line) => string.Join('\n', Enumerable.Range(0, count).Select(line)) + "\n";

    public static string Hex(int number, int length) => (0x1234_5678_9abcL * (number + 1) % 0xffff_ffff_ffffL).ToString("x12", CultureInfo.InvariantCulture).PadLeft(length, 'a')[..length];

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => T0.AddDays(20);
    }
}

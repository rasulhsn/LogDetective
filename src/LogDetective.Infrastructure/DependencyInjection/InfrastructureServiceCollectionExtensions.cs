using LogDetective.Application.Abstractions;
using LogDetective.Infrastructure.Databases.PostgreSql;
using LogDetective.Infrastructure.Databases.SqlServer;
using LogDetective.Infrastructure.Docker;
using LogDetective.Infrastructure.Elasticsearch;
using LogDetective.Application.Parsing;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Files.Indexing;
using LogDetective.Infrastructure.Files.Parsing;
using LogDetective.Infrastructure.Files.Parsing.Profiles;
using LogDetective.Infrastructure.Kubernetes;
using LogDetective.Infrastructure.Loki;
using LogDetective.Infrastructure.OpenTelemetry;
using LogDetective.Application.Plugins;
using LogDetective.Infrastructure.Plugins;
using LogDetective.Infrastructure.Remote;
using LogDetective.Infrastructure.Security;
using LogDetective.Infrastructure.Storage;
using LogDetective.Infrastructure.WindowsEventLog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LogDetective.Infrastructure.DependencyInjection;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddLogDetectiveInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<IDataLocations>(paths);
        services.AddSingleton(sp => new SqliteDatabase(paths.DatabasePath, sp.GetRequiredService<ILogger<SqliteDatabase>>()));
        services.AddSingleton<IWorkspaceRepository, SqliteWorkspaceRepository>();
        services.AddSingleton<IActivityStore, SqliteActivityStore>();
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<ISecretStore, DpapiSecretStore>();
        }
        else
        {
            services.AddSingleton<ISecretStore, UnavailableSecretStore>();
        }

        services.AddSingleton<IHttpHandlerProvider, DefaultHttpHandlerProvider>();

        // Connectors: each one is registered once under its interface; the registry resolves them by provider id.
        services.AddSingleton<FileConnectorOptions>();
        services.AddSingleton(sp => new FileIndexStore(paths, sp.GetRequiredService<FileConnectorOptions>()));
        services.AddSingleton<IIndexStorage>(sp => sp.GetRequiredService<FileIndexStore>());
        services.AddSingleton<IRecordParserProvider, BuiltInParserProvider>();
        services.AddSingleton<IRecordParserProvider, ProfileParserProvider>();
        services.AddSingleton<ParserFactory>();
        services.AddSingleton<IParserProfileService, ParserProfileService>();
        AddConnector<FileLogConnector>(services);
        AddConnector<SqlServerLogConnector>(services);
        AddConnector<PostgreSqlLogConnector>(services);
        AddConnector<LokiLogConnector>(services);
        AddConnector<ElasticsearchLogConnector>(services);
        AddConnector<DockerLogConnector>(services);
        AddConnector<KubernetesLogConnector>(services);
        AddConnector<OtlpLogConnector>(services);
        if (OperatingSystem.IsWindows())
        {
            AddConnector<WindowsEventLogConnector>(services);
        }

        return services;
    }

    /// <summary>Adds what the plugins in the data directory contribute. Call it after the built-in services.</summary>
    /// <param name="enabled">False starts without any plugin, to recover from one that causes trouble.</param>
    public static IServiceCollection AddLogDetectivePlugins(this IServiceCollection services, AppPaths paths, ILogger logger, bool enabled = true)
    {
        var catalog = PluginCatalog.Load(enabled ? paths.PluginsDirectory : string.Empty, paths.PluginApprovalsPath, logger);
        services.AddSingleton<IPluginCatalog>(catalog);
        foreach (var connector in catalog.Connectors)
        {
            services.AddSingleton(sp =>
            {
                catalog.Secrets.Store = sp.GetRequiredService<ISecretStore>();
                return connector;
            });
        }

        foreach (var detector in catalog.Detectors)
        {
            services.AddSingleton(detector);
        }

        foreach (var parsers in catalog.Parsers)
        {
            services.AddSingleton(parsers);
        }

        return services;
    }

    private static void AddConnector<T>(IServiceCollection services)
        where T : class, ILogSourceConnector
    {
        services.AddSingleton<T>();
        services.AddSingleton<ILogSourceConnector>(sp => sp.GetRequiredService<T>());
    }
}

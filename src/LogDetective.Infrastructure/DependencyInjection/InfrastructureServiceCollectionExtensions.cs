using LogDetective.Application.Abstractions;
using LogDetective.Infrastructure.Databases.PostgreSql;
using LogDetective.Infrastructure.Databases.SqlServer;
using LogDetective.Infrastructure.Docker;
using LogDetective.Infrastructure.Elasticsearch;
using LogDetective.Infrastructure.Files;
using LogDetective.Infrastructure.Loki;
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
        AddConnector<FileLogConnector>(services);
        AddConnector<SqlServerLogConnector>(services);
        AddConnector<PostgreSqlLogConnector>(services);
        AddConnector<LokiLogConnector>(services);
        AddConnector<ElasticsearchLogConnector>(services);
        AddConnector<DockerLogConnector>(services);
        if (OperatingSystem.IsWindows())
        {
            AddConnector<WindowsEventLogConnector>(services);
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

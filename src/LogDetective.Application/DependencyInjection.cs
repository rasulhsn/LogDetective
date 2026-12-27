using LogDetective.Application.Correlation;
using LogDetective.Application.ErrorAnalysis;
using LogDetective.Application.Export;
using LogDetective.Application.Queries;
using LogDetective.Application.Sources;
using LogDetective.Application.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LogDetective.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddLogDetectiveApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new QueryExecutionOptions());
        services.TryAddSingleton(new CorrelationOptions());
        services.TryAddSingleton(new ErrorAnalysisOptions());

        services.AddSingleton<ConnectorRegistry>();
        services.AddSingleton<QueryPlanner>();
        services.AddSingleton<QueryOrchestrator>();
        services.AddSingleton<CorrelationEngine>();
        services.AddSingleton<CorrelationService>();
        services.AddSingleton<LogExportService>();
        services.AddSingleton<WorkspaceService>();
        return services;
    }
}

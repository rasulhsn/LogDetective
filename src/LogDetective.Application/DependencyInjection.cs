using LogDetective.Application.Clocks;
using LogDetective.Application.Correlation;
using LogDetective.Application.Definitions;
using LogDetective.Application.Detection;
using LogDetective.Application.ErrorAnalysis;
using LogDetective.Application.Export;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality;
using LogDetective.Application.Quality.Rules;
using LogDetective.Application.Queries;
using LogDetective.Application.Relationships;
using LogDetective.Application.Remote;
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

        services.AddSingleton<SensitiveDataMasker>();
        services.AddSingleton<WorkspaceDefinitions>();
        services.AddSingleton<IWorkspaceDefinitions>(sp => sp.GetRequiredService<WorkspaceDefinitions>());
        services.AddSingleton<ConnectorRegistry>();
        services.AddSingleton<QueryPlanner>();
        services.AddSingleton<QueryOrchestrator>();
        services.AddSingleton<LdqlEngine>();
        services.AddSingleton<RecordExpressions>();
        services.AddSingleton<DefinitionValidator>();
        services.AddSingleton<RelationshipEngine>();
        services.TryAddSingleton(new ClockAnalysisOptions());
        services.AddSingleton<ClockAnalyzer>();
        services.AddSingleton<DetectionEngine>();
        services.AddSingleton<IDetector, LatencyDetector>();
        services.AddSingleton<IDetector, RetryStormDetector>();
        services.AddSingleton<IDetector, DuplicateOperationDetector>();
        services.AddSingleton<IDetector, ErrorBurstDetector>();
        services.AddSingleton<IDetector, FailurePropagationDetector>();
        services.AddSingleton<IDetector, FirstSeenErrorDetector>();
        services.AddSingleton<IDetector, DeploymentDetector>();
        services.AddSingleton<IDetector, MissingIntervalDetector>();
        services.AddSingleton<IDetector, VolumeAnomalyDetector>();
        services.AddSingleton<IDetector, RareMessageDetector>();
        services.TryAddSingleton(new QualityOptions());
        foreach (var rule in BuiltInRules.All)
        {
            services.AddSingleton(rule);
        }

        services.AddSingleton<OperationAnalyzer>();
        services.AddSingleton<LogQualityAnalyzer>();
        services.AddSingleton<QualityProfileValidator>();
        services.AddSingleton<QualityEvidenceReader>();
        services.AddSingleton<CompletionProvider>();
        services.AddSingleton<CorrelationEngine>();
        services.AddSingleton<CorrelationService>();
        services.AddSingleton<LogExportService>();
        services.AddSingleton<WorkspaceService>();
        services.AddSingleton<RemoteConnections>();
        services.AddSingleton<RemoteSessionPool>();
        services.AddSingleton<RemoteActivityMonitor>();
        return services;
    }
}

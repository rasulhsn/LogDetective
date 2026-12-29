using LogDetective.Application.Queries;
using LogDetective.Application.Reporting;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.ViewModels.Definitions;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.ViewModels.Quality;
using LogDetective.Desktop.ViewModels.Remote;
using Microsoft.Extensions.DependencyInjection;

namespace LogDetective.Desktop.DependencyInjection;

public static class DesktopServiceCollectionExtensions
{
    public static IServiceCollection AddLogDetectiveDesktop(this IServiceCollection services)
    {
        // Registered before AddLogDetectiveApplication (which uses TryAdd) so user settings drive execution limits.
        services.AddSingleton(sp => new QueryExecutionOptions
        {
            MaxConcurrentSources = sp.GetRequiredService<SettingsState>().Current.MaxConcurrentSources,
        });

        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<SettingsState>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<WorkspaceSession>();
        services.AddSingleton<ResultsStore>();
        services.AddSingleton<LiveRecords>();
        services.AddSingleton<LdqlRunner>();
        services.AddSingleton<IReportFonts, WindowsReportFonts>();

        // Pages are singletons so their state survives navigation.
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddSingleton<LogExplorerViewModel>();
        services.AddSingleton<ErrorAnalysisViewModel>();
        services.AddSingleton<CorrelationViewModel>();
        services.AddSingleton<SourceManagerViewModel>();
        services.AddSingleton<RemoteSettingsViewModel>();
        services.AddSingleton<RemoteWizard>();
        services.AddSingleton<RemoteActivityViewModel>();
        services.AddSingleton<RemoteStatusRows>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<PluginsViewModel>();
        services.AddSingleton<AnalyticsViewModel>();
        services.AddSingleton<ComparisonViewModel>();
        services.AddSingleton<NotesViewModel>();
        services.AddSingleton<QueryViewModel>();
        services.AddSingleton<PatternsViewModel>();
        services.AddSingleton<ServiceMapViewModel>();
        services.AddSingleton<TimelineViewModel>();
        services.AddSingleton<InvestigationViewModel>();
        services.AddSingleton<ClockAnalysisViewModel>();
        services.AddSingleton<FindingsViewModel>();
        AddLogQuality(services);
        services.AddSingleton<ReportViewModel>();
        services.AddSingleton<ParserProfilesViewModel>();
        services.AddSingleton<VirtualFieldsViewModel>();
        services.AddSingleton<CorrelationRulesViewModel>();
        services.AddSingleton<DetectionRulesViewModel>();
        services.AddSingleton<DefinitionsViewModel>();
        services.AddSingleton<MainWindow>();
        return services;
    }

    private static void AddLogQuality(IServiceCollection services)
    {
        services.AddSingleton<QualityStore>();
        services.AddSingleton<QualityScopeViewModel>();
        services.AddSingleton<FindingActions>();
        AddSection<OverviewViewModel>();
        AddSection<QualityFindingsViewModel>();
        AddSection<CategoriesViewModel>();
        AddSection<ServicesViewModel>();
        AddSection<SchemaViewModel>();
        AddSection<SecurityViewModel>();
        AddSection<VolumeViewModel>();
        AddSection<RecommendationsViewModel>();
        AddSection<QualityCompareViewModel>();
        AddSection<QualityProfilesViewModel>();
        services.AddSingleton<QualityReportViewModel>();
        services.AddSingleton<LogQualityViewModel>();

        // The page knows its sections only as a list; reports use some of them directly.
        void AddSection<T>()
            where T : QualitySectionViewModel
        {
            services.AddSingleton<T>();
            services.AddSingleton<QualitySectionViewModel>(sp => sp.GetRequiredService<T>());
        }
    }
}

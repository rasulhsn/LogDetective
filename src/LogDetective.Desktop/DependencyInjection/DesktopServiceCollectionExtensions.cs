using LogDetective.Application.Queries;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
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

        // Pages are singletons so their state survives navigation.
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddSingleton<LogExplorerViewModel>();
        services.AddSingleton<ErrorAnalysisViewModel>();
        services.AddSingleton<CorrelationViewModel>();
        services.AddSingleton<SourceManagerViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AnalyticsViewModel>();
        services.AddSingleton<ComparisonViewModel>();
        services.AddSingleton<NotesViewModel>();
        services.AddSingleton<MainWindow>();
        return services;
    }
}

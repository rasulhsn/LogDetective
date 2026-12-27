using System.IO;
using System.Windows;
using System.Windows.Threading;
using LogDetective.Application;
using LogDetective.Desktop.DependencyInjection;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Infrastructure.DependencyInjection;
using LogDetective.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;

namespace LogDetective.Desktop;

public partial class App : System.Windows.Application
{
    /// <summary>Starts without plugins, to recover from one that causes trouble.</summary>
    private const string NoPlugins = "--no-plugins";

    private ServiceProvider? _services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;

        try
        {
            var configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: true)
                .Build();

            var paths = new AppPaths(configuration["LogDetective:DataDirectory"]);
            paths.EnsureCreated();
            ConfigureDiagnostics(paths, configuration["LogDetective:DiagnosticsMinimumLevel"]);
            RegisterGlobalExceptionHandlers();

            var services = new ServiceCollection();
            services.AddLogging(builder => builder.ClearProviders().AddSerilog(dispose: true));
            services.AddLogDetectiveDesktop();
            services.AddLogDetectiveApplication();
            services.AddLogDetectiveInfrastructure(paths);
            using (var startup = new SerilogLoggerFactory())
            {
                services.AddLogDetectivePlugins(paths, startup.CreateLogger("Plugins"), enabled: !e.Args.Contains(NoPlugins));
            }

            _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

            await _services.GetRequiredService<SettingsState>().LoadAsync(CancellationToken.None);

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();

            await _services.GetRequiredService<MainViewModel>().InitializeAsync(e.Args.Where(a => a != NoPlugins).ToList());
            Log.Information("Log Detective started (data directory {DataDirectory})", paths.DataDirectory);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            MessageBox.Show($"Log Detective could not start:\n\n{ex.Message}", "Log Detective", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    private static void ConfigureDiagnostics(AppPaths paths, string? minimumLevel)
    {
        var level = Enum.TryParse<LogEventLevel>(minimumLevel, true, out var parsed) ? parsed : LogEventLevel.Information;

        // Diagnostics never contain log payloads or secrets; exception messages are masked where they are logged.
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(level)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "logdetective-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 20 * 1024 * 1024,
                rollOnFileSizeLimit: true)
            .CreateLogger();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", args.IsTerminating);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        MessageBox.Show(
            $"An unexpected error occurred:\n\n{Application.Common.SensitiveDataDetector.Mask(e.Exception.Message)}\n\nDetails were written to the diagnostic log.",
            "Log Detective", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}

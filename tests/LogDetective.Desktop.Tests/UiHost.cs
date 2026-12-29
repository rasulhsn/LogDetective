using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LogDetective.Application;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.DependencyInjection;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels;
using LogDetective.Desktop.Views;
using LogDetective.Infrastructure.DependencyInjection;
using LogDetective.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace LogDetective.Desktop.Tests;

/// <summary>
/// The real application on its own UI thread: real services, a temporary data directory and sample logs. Only dialogs are
/// replaced. Set LOGDETECTIVE_SHOTS to a folder to keep a picture of every page the tests open.
/// </summary>
public sealed class UiHost : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "logdetective-ui-" + Guid.NewGuid().ToString("N"));
    private readonly Thread _thread;
    private readonly BindingErrors _bindingErrors = new();
    private Dispatcher _dispatcher = null!;
    private ServiceProvider _services = null!;
    private MainWindow _window = null!;

    public UiHost()
    {
        Directory.CreateDirectory(_directory);
        LogFiles = SampleLogs.Write(Path.Combine(_directory, "logs"));
        using var ready = new ManualResetEventSlim();
        Exception? failure = null;
        _thread = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_dispatcher));
            _dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await StartAsync();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    ready.Set();
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(60)) || failure is not null)
        {
            throw new InvalidOperationException("The application did not start.", failure);
        }
    }

    public IReadOnlyList<string> LogFiles { get; }

    public IDialogService Dialogs { get; } = Substitute.For<IDialogService>();

    public string WorkingDirectory => _directory;

    public T Get<T>() where T : class => _services.GetRequiredService<T>();

    public MainViewModel Main => Get<MainViewModel>();

    /// <summary>The first visible element of a type.</summary>
    public T Find<T>() where T : DependencyObject => Search<T>(_window) ?? throw new InvalidOperationException($"No {typeof(T).Name} is shown.");

    /// <summary>The first element of a type inside another element.</summary>
    public T FindIn<T>(DependencyObject parent) where T : DependencyObject => Search<T>(parent) ?? throw new InvalidOperationException($"No {typeof(T).Name} is shown.");

    /// <summary>All elements of a type.</summary>
    public IReadOnlyList<T> FindAll<T>(DependencyObject? parent = null) where T : DependencyObject
    {
        var result = new List<T>();
        Collect(parent ?? _window);
        return result;

        void Collect(DependencyObject element)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var child = VisualTreeHelper.GetChild(element, i);
                if (child is T found)
                {
                    result.Add(found);
                }

                Collect(child);
            }
        }
    }

    private static T? Search<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? Search<T>(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Runs a test on the UI thread and fails it when a binding is broken.</summary>
    public async Task RunAsync(Func<Task> test)
    {
        _bindingErrors.Clear();
        await (await _dispatcher.InvokeAsync(test));
        await _dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Empty(_bindingErrors.Messages);
    }

    /// <summary>Lays out and draws the window, then returns what was drawn.</summary>
    public async Task<BitmapSource> DrawAsync(string name)
    {
        var bitmap = await RenderAsync(1);
        if (Environment.GetEnvironmentVariable("LOGDETECTIVE_SHOTS") is { Length: > 0 } folder)
        {
            Save(bitmap, Path.Combine(folder, name + ".png"));
        }

        return bitmap;
    }

    /// <summary>Opens the window of a dialog page out of sight, as the dialog service does for the user.</summary>
    public PageWindow OpenPage(string title, IDialogPage page)
    {
        var window = new PageWindow(title, page) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false };
        window.Show();
        return window;
    }

    /// <summary>Like <see cref="DrawAsync(string)"/> for the window of a dialog page.</summary>
    public async Task DrawAsync(string name, Window window)
    {
        var bitmap = await RenderAsync(1, window);
        if (Environment.GetEnvironmentVariable("LOGDETECTIVE_SHOTS") is { Length: > 0 } folder)
        {
            Save(bitmap, Path.Combine(folder, name + ".png"));
        }
    }

    /// <summary>Saves a picture of the window with a multiple of its resolution.</summary>
    public async Task SaveAsync(string path, double scale, Window? window = null) => Save(await RenderAsync(scale, window), path);

    public void Resize(double width, double height)
    {
        _window.Width = width;
        _window.Height = height;
        _window.UpdateLayout();
    }

    private async Task<BitmapSource> RenderAsync(double scale, Window? other = null)
    {
        var window = other ?? _window;
        await _dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(content.ActualWidth * scale), (int)(content.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        // The window paints its own background, which is not part of the content.
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(content.RenderSize));
        }

        bitmap.Render(background);
        bitmap.Render(content);
        return bitmap;
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    public void Dispose()
    {
        _dispatcher.Invoke(() =>
        {
            _window.Close();
            _services.Dispose();
        });
        _dispatcher.InvokeShutdown();
        _thread.Join(TimeSpan.FromSeconds(10));
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A virus scanner can hold a file for a moment; the folder is in the temporary directory.
        }
    }

    private async Task StartAsync()
    {
        // Pictures and layout checks need the final state of the pages.
        Motion.Enabled = false;

        // Not the App class: its start-up code opens the data directory of the person who runs the tests.
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var name in new[] { "Dark", "Shared" })
        {
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/LogDetective;component/Themes/{name}.xaml") });
        }
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(_bindingErrors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

        var paths = new AppPaths(Path.Combine(_directory, "data"));
        paths.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLogDetectiveDesktop();
        services.AddLogDetectiveApplication();
        services.AddLogDetectiveInfrastructure(paths);
        services.AddLogDetectivePlugins(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        services.AddSingleton(Dialogs);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        await Get<SettingsState>().LoadAsync(CancellationToken.None);
        _window = Get<MainWindow>();
        _window.WindowStartupLocation = WindowStartupLocation.Manual;
        _window.Left = -20000;
        _window.ShowInTaskbar = false;
        _window.ShowActivated = false;
        _window.Show();
        await Main.InitializeAsync(LogFiles);
    }

    private sealed class BindingErrors : TraceListener
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages => _messages;

        public void Clear() => _messages.Clear();

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => _messages.Add(message ?? string.Empty);
    }
}

[CollectionDefinition("ui")]
public sealed class UiCollection : ICollectionFixture<UiHost>;

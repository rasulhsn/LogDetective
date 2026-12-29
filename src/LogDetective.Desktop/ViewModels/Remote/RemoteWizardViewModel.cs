using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Sources;

namespace LogDetective.Desktop.ViewModels.Remote;

public enum WizardStep
{
    Connection = 0,
    Authentication = 1,
    Host = 2,
    Files = 3,
    Reading = 4,
}

/// <summary>A step in the list at the top of the wizard.</summary>
public sealed partial class WizardStepItem(WizardStep step, string title) : ObservableObject
{
    public WizardStep Step => step;

    public string Title => title;

    public int Number => (int)step + 1;

    [ObservableProperty] private bool isCurrent;
    [ObservableProperty] private bool isDone;
}

/// <summary>A saved connection.</summary>
public sealed record ConnectionItem(RemoteConnectionProfile Profile)
{
    public string Name => Profile.Name;

    public string Details => $"{Profile.Address} · {Profile.Authentication switch { RemoteAuthentication.PrivateKey => "private key", RemoteAuthentication.Agent => "SSH agent", _ => "password" }}";
}

/// <summary>
/// Leads from "which server" to a source that can be searched. Each step has its own view model; this one only decides which
/// step comes next and what is handed from one to the other.
/// </summary>
public sealed partial class RemoteWizardViewModel : ObservableObject, IDialogPage, IAsyncDisposable
{
    private readonly RemoteConnections _connections;
    private readonly IDialogService _dialogs;
    private readonly LatestRequest _connecting = new();
    private readonly LogSource? _source;
    private readonly IReadOnlyList<string> _sourcePaths;
    private RemoteConnectionProfile? _profile;
    private string? _suggestedName;

    /// <param name="source">The source to change, or null to make a new one.</param>
    public RemoteWizardViewModel(RemoteConnections connections, IRemoteProfileStore places, RemoteSessionPool sessions, IRemotePreviewer previewer,
        IDialogService dialogs, TimeProvider time, LogSource? source)
    {
        (_connections, _dialogs, _source) = (connections, dialogs, source);
        _sourcePaths = FileSourceSettings.SplitPaths(source?.Configuration.Get(SftpSourceSettings.Paths));
        Form = new ConnectionFormViewModel(dialogs, time);
        Host = new HostVerificationViewModel(connections);
        Explorer = new RemoteExplorerViewModel(places, sessions, previewer);
        Reading = new ReadingOptionsViewModel(sessions);
        Reading.Load(source?.Configuration ?? new LogSourceConfiguration(), source?.Name);
        Form.Load(null, false);
        Host.Connected += OnConnectedAsync;
        Explorer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RemoteExplorerViewModel.HasChosen))
            {
                NextCommand.NotifyCanExecuteChanged();
            }
        };
        Host.PropertyChanged += (_, _) => NextCommand.NotifyCanExecuteChanged();
        Show(WizardStep.Connection);
    }

    public event Action<bool>? CloseRequested;

    public IReadOnlyList<WizardStepItem> Steps { get; } =
    [
        new(WizardStep.Connection, "Connection"), new(WizardStep.Authentication, "Authentication"), new(WizardStep.Host, "Host verification"),
        new(WizardStep.Files, "Files"), new(WizardStep.Reading, "Reading options"),
    ];

    public ObservableCollection<ConnectionItem> Connections { get; } = [];

    public ConnectionFormViewModel Form { get; }

    public HostVerificationViewModel Host { get; }

    public RemoteExplorerViewModel Explorer { get; }

    public ReadingOptionsViewModel Reading { get; }

    public bool IsNewSource => _source is null;

    /// <summary>What the user set up; read it after the window was closed as completed.</summary>
    public (string Name, LogSourceConfiguration Configuration)? Result { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextText))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(NextCommand))]
    private WizardStep step;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand), nameof(RemoveCommand))]
    private ConnectionItem? selected;

    [ObservableProperty] private bool isTesting;
    [ObservableProperty] private string? testResult;
    [ObservableProperty] private bool testSucceeded;

    public string NextText => Step switch
    {
        WizardStep.Authentication => "Connect",
        WizardStep.Reading => IsNewSource ? "Add source" : "Save source",
        _ => "Next",
    };

    /// <summary>Loads the saved connections. An existing source continues at its files when its server is known and answers.</summary>
    public async Task StartAsync()
    {
        await ShowConnectionsAsync(_source?.Configuration.Get(SftpSourceSettings.Connection));
        if (_source is not null && Selected is not null && Form.Build(withAuthentication: true) is not null)
        {
            Step = WizardStep.Authentication;
            await NextAsync();
        }
    }

    public void Cancel()
    {
        _connecting.Cancel();
        Reading.Stop();
    }

    public async ValueTask DisposeAsync()
    {
        Cancel();
        Host.Reset();
        await Explorer.DisposeAsync();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(false);

    private bool CanGoBack => Step > WizardStep.Connection;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        _connecting.Cancel();
        Reading.Stop();
        // Once connected there is nothing to decide about the server any more.
        Step = Step == WizardStep.Files || Step == WizardStep.Host ? WizardStep.Authentication : Step - 1;
    }

    private bool CanGoNext => Step switch
    {
        WizardStep.Host => Host.IsConnected,
        WizardStep.Files => Explorer.HasChosen,
        _ => true,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        switch (Step)
        {
            case WizardStep.Connection:
                if (Form.Build(withAuthentication: false) is not null)
                {
                    Step = WizardStep.Authentication;
                }

                break;
            case WizardStep.Authentication:
                if (Form.Build(withAuthentication: true) is { } profile)
                {
                    Step = WizardStep.Host;
                    await Host.ConnectAsync(profile, Secret, _connecting.Next());
                }

                break;
            case WizardStep.Host:
                await BrowseAsync();
                break;
            case WizardStep.Files:
                Step = WizardStep.Reading;
                await Reading.ShowAsync(_profile!.Id, [.. Explorer.Chosen]);
                break;
            case WizardStep.Reading:
                Finish();
                break;
        }
    }

    /// <summary>Checks the login without leaving the step. An unknown server is reported, never accepted here.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task TestAsync(CancellationToken cancellationToken)
    {
        TestResult = null;
        if (Form.Build(withAuthentication: true) is not { } profile)
        {
            return;
        }

        IsTesting = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await using (await Task.Run(() => _connections.ConnectAsync(profile, Secret, cancellationToken), cancellationToken))
            {
                (TestSucceeded, TestResult) = (true, $"✓ Connected and logged in ({started.Elapsed.TotalMilliseconds:N0} ms). The server showed the key you trust.");
            }
        }
        catch (OperationCanceledException)
        {
            (TestSucceeded, TestResult) = (false, "The test was cancelled.");
        }
        catch (RemoteException ex) when (ex.Kind == RemoteErrorKind.HostKeyUnknown)
        {
            (TestSucceeded, TestResult) = (true, $"The server answers. You have not confirmed its key yet, so no login was tried. Choose Connect to compare {ex.HostKey?.Offered.Fingerprint}.");
        }
        catch (RemoteException ex)
        {
            (TestSucceeded, TestResult) = (false, "✗ " + ex.Message);
        }
        finally
        {
            IsTesting = false;
        }
    }

    [RelayCommand]
    private void NewConnection()
    {
        Selected = null;
        Form.Load(null, false);
    }

    private bool HasSelected => Selected is not null;

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private async Task DuplicateAsync()
    {
        if (Selected is { } item)
        {
            var copy = await _connections.DuplicateAsync(item.Profile, item.Name + " (copy)", CancellationToken.None);
            await ShowConnectionsAsync(copy.Id);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelected))]
    private async Task RemoveAsync()
    {
        if (Selected is { } item && _dialogs.Confirm("Remove connection",
                $"Remove the connection '{item.Name}' and its stored password from this computer? Sources that use it cannot be read until you choose another connection for them."))
        {
            await _connections.DeleteAsync(item.Profile, CancellationToken.None);
            await ShowConnectionsAsync(null);
        }
    }

    private string? Secret => Form.IsAgent || string.IsNullOrEmpty(Form.Secret) ? null : Form.Secret;

    /// <summary>A connection is saved after it worked, so the list holds no settings that never did.</summary>
    private async Task OnConnectedAsync(RemoteConnectionProfile profile)
    {
        if (!Form.IsUnchanged(profile))
        {
            profile = await _connections.SaveAsync(profile, Secret, Form.KeepSecret && !Form.IsAgent, CancellationToken.None);
            Form.Saved(profile, _connections.HasSecret(profile));
        }

        _profile = profile;
        if (Step == WizardStep.Host)
        {
            await BrowseAsync();
        }
    }

    private Task BrowseAsync()
    {
        Step = WizardStep.Files;
        return Explorer.OpenAsync(_profile!, _profile!.Id == _source?.Configuration.Get(SftpSourceSettings.Connection) ? _sourcePaths : []);
    }

    private void Finish()
    {
        var name = string.IsNullOrWhiteSpace(Reading.SourceName) ? DefaultName() : Reading.SourceName.Trim();
        var configuration = (_source?.Configuration ?? LogSourceConfiguration.From((FileSourceSettings.Parser, "auto")))
            .With(SftpSourceSettings.Connection, _profile!.Id)
            .With(SftpSourceSettings.ConnectionName, _profile.Name);
        Result = (name, Reading.Apply(configuration));
        Reading.Stop();
        CloseRequested?.Invoke(true);
    }

    private string DefaultName() => Explorer.Chosen is [var only] ? $"{RemotePath.Name(only.Path)} ({_profile!.Host})" : _profile!.Name;

    private async Task ShowConnectionsAsync(string? selectedId)
    {
        var profiles = await _connections.GetProfilesAsync(CancellationToken.None);
        Connections.Clear();
        foreach (var profile in profiles)
        {
            Connections.Add(new ConnectionItem(profile));
        }

        Selected = Connections.FirstOrDefault(c => c.Profile.Id == selectedId);
        if (Selected is null)
        {
            Form.Load(null, false);
        }
    }

    partial void OnSelectedChanged(ConnectionItem? value)
    {
        TestResult = null;
        if (value is not null)
        {
            Form.Load(value.Profile, _connections.HasSecret(value.Profile));
        }
    }

    partial void OnStepChanged(WizardStep value) => Show(value);

    private void Show(WizardStep current)
    {
        TestResult = null;
        foreach (var item in Steps)
        {
            (item.IsCurrent, item.IsDone) = (item.Step == current, item.Step < current);
        }

        // A suggestion follows the chosen files until the user writes a name of their own.
        if (current == WizardStep.Reading && (string.IsNullOrWhiteSpace(Reading.SourceName) || Reading.SourceName == _suggestedName))
        {
            Reading.SourceName = _suggestedName = DefaultName();
        }
    }
}

/// <summary>Opens the wizard and hands its result to the workspace.</summary>
public sealed class RemoteWizard(RemoteConnections connections, IRemoteProfileStore places, RemoteSessionPool sessions, IRemotePreviewer previewer,
    IDialogService dialogs, WorkspaceSession session, ConnectorRegistry connectors, TimeProvider time)
{
    /// <summary>The new or changed source, or null when the user gave up.</summary>
    public async Task<LogSource?> OpenAsync(LogSource? source)
    {
        await using var page = new RemoteWizardViewModel(connections, places, sessions, previewer, dialogs, time, source);
        var starting = page.StartAsync();
        if (!dialogs.ShowPage(source is null ? "Add remote files (SSH/SFTP)" : $"Remote files of {source.Name}", page) || page.Result is not { } result)
        {
            return null;
        }

        await starting;
        if (source is not null)
        {
            source = source with { Name = result.Name, Configuration = result.Configuration };
            await session.UpdateSourceAsync(source);
            return source;
        }

        source = new LogSource
        {
            Id = LogSource.NewId(),
            Name = result.Name,
            ProviderId = SftpSourceSettings.ProviderId,
            Type = connectors.Get(SftpSourceSettings.ProviderId).SourceType,
            Configuration = result.Configuration,
            CreatedAt = time.GetUtcNow(),
        };
        await session.AddSourceAsync(source);
        return source;
    }
}

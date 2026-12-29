using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Remote;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>
/// Connects and lets the user decide about the key of the server (step 3). Trust is given by an explicit confirmation only:
/// nothing here continues by itself with a key that was not confirmed.
/// </summary>
public sealed partial class HostVerificationViewModel(RemoteConnections connections) : ObservableObject
{
    private RemoteConnectionProfile? _profile;
    private string? _secret;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(IsConnecting))]
    private RemoteState state;

    [ObservableProperty] private string? address;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsDecision), nameof(IsUnknown), nameof(IsChanged), nameof(StateText))]
    private HostKeyReview? review;

    [ObservableProperty] private string? error;

    /// <summary>"I compared the fingerprint."</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TrustCommand))]
    private bool isCompared;

    public bool NeedsDecision => Review is not null;

    public bool IsUnknown => Review?.Verdict == HostKeyVerdict.Unknown;

    public bool IsChanged => Review?.Verdict == HostKeyVerdict.Changed;

    public bool IsConnected => State == RemoteState.Connected;

    public bool IsConnecting => State == RemoteState.Connecting;

    public string StateText => State switch
    {
        RemoteState.Connecting => "Connecting…",
        RemoteState.Connected => "Connected. The server showed the key you trust.",
        RemoteState.Failed => "Not connected",
        _ => Review is null ? "Not connected" : "Waiting for your decision",
    };

    /// <summary>The server accepted the login and showed a trusted key.</summary>
    public event Func<RemoteConnectionProfile, Task>? Connected;

    /// <summary>Connects with settings that may not be saved yet.</summary>
    public async Task ConnectAsync(RemoteConnectionProfile profile, string? secret, CancellationToken cancellationToken)
    {
        (_profile, _secret) = (profile, secret);
        (Review, Error, IsCompared, Address, State) = (null, null, false, profile.Address, RemoteState.Connecting);
        try
        {
            await using (await Task.Run(() => connections.ConnectAsync(profile, secret, cancellationToken), cancellationToken))
            {
                // Only a check: browsing and reading share a connection of their own.
            }

            State = RemoteState.Connected;
            _secret = null;
            if (Connected is { } connected)
            {
                await connected(profile);
            }
        }
        catch (OperationCanceledException)
        {
            (State, Error) = (RemoteState.Disconnected, "Connecting was cancelled.");
        }
        catch (RemoteException ex) when (ex.HostKey is { } key)
        {
            Review = key;
            State = RemoteState.Disconnected;
        }
        catch (RemoteException ex)
        {
            (State, Error) = (RemoteState.Failed, ex.Message);
        }
    }

    /// <summary>Forgets the typed secret and any open question.</summary>
    public void Reset() => (_profile, _secret, Review, Error, IsCompared, State) = (null, null, null, null, false, RemoteState.Disconnected);

    private bool CanTrust => IsCompared && Review is not null;

    [RelayCommand(CanExecute = nameof(CanTrust), IncludeCancelCommand = true)]
    private async Task TrustAsync(CancellationToken cancellationToken)
    {
        if (Review is not { } confirmed || _profile is not { } profile)
        {
            return;
        }

        await connections.TrustAsync(confirmed, cancellationToken);
        await ConnectAsync(profile, _secret, cancellationToken);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private Task RetryAsync(CancellationToken cancellationToken) => _profile is { } profile ? ConnectAsync(profile, _secret, cancellationToken) : Task.CompletedTask;

    partial void OnReviewChanged(HostKeyReview? value) => TrustCommand.NotifyCanExecuteChanged();
}

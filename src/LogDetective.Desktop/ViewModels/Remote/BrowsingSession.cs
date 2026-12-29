using LogDetective.Application.Remote;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>Holds the connection while the user looks around on a server, and makes it again when it was lost.</summary>
internal sealed class BrowsingSession(RemoteSessionPool sessions, string profileId) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RemoteLease? _lease;
    private bool _isClosed;

    public string ProfileId => profileId;

    public async Task<RemoteLease> ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_isClosed, this);
            if (_lease is { Files.IsConnected: false } lost)
            {
                _lease = null;
                await lost.DisposeAsync();
            }

            return _lease ??= await sessions.AcquireAsync(profileId, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _isClosed = true;
            if (_lease is { } lease)
            {
                _lease = null;
                await lease.DisposeAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}

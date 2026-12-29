namespace LogDetective.Application.Remote;

/// <summary>
/// Shares one connection per profile between everything that uses it: browsing, reading several files, following them. A
/// server therefore sees one login and not one per file. An unused connection is kept for a moment and then closed.
/// </summary>
public sealed class RemoteSessionPool : IAsyncDisposable, IDisposable
{
    /// <summary>Operations sent over one connection at the same time.</summary>
    public const int OperationsPerConnection = 4;

    private static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(30);

    private readonly RemoteConnections _connections;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, Shared> _shared = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public RemoteSessionPool(RemoteConnections connections, TimeProvider time)
    {
        (_connections, _time) = (connections, time);
        connections.ProfileChanged += Forget;
    }

    /// <summary>Connects, or joins a connection that is already open. Dispose the lease when done with it.</summary>
    public async Task<RemoteLease> AcquireAsync(string profileId, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            Shared shared;
            lock (_lock)
            {
                if (!_shared.TryGetValue(profileId, out var existing) || existing.IsBroken)
                {
                    _shared[profileId] = existing = new Shared(profileId);
                }

                shared = existing;
                shared.Users++;
            }

            try
            {
                var files = await shared.ConnectAsync(_connections, cancellationToken);
                if (files.IsConnected)
                {
                    return new RemoteLease(files, shared.Gate, () => shared.IsBroken = true, () => ReleaseAsync(shared));
                }

            }
            catch
            {
                await ReleaseAsync(shared);
                throw;
            }

            shared.IsBroken = true;
            await ReleaseAsync(shared);
            if (attempt > 1)
            {
                throw new RemoteException(RemoteErrorKind.ConnectionLost, "The server closed the connection right after it was made.");
            }
        }
    }

    /// <summary>For the end of the application. A server that does not answer must not keep it from closing.</summary>
    public void Dispose() => Task.Run(async () => await DisposeAsync()).Wait(TimeSpan.FromSeconds(3));

    public async ValueTask DisposeAsync()
    {
        _connections.ProfileChanged -= Forget;
        List<Shared> all;
        lock (_lock)
        {
            all = [.. _shared.Values];
            _shared.Clear();
        }

        foreach (var shared in all)
        {
            await shared.CloseAsync();
        }
    }

    private void Forget(string profileId)
    {
        Shared? unused = null;
        lock (_lock)
        {
            if (_shared.Remove(profileId, out var shared) && shared.Users == 0)
            {
                unused = shared;
            }
        }

        // Whoever still uses the old connection keeps it; it closes with its last user.
        _ = unused?.CloseAsync();
    }

    private async ValueTask ReleaseAsync(Shared shared)
    {
        lock (_lock)
        {
            if (--shared.Users > 0)
            {
                return;
            }

            if (IsCurrent(shared) && !shared.IsBroken && shared.IsConnected)
            {
                shared.CloseAfter(IdleTime, _time, () => CloseIfUnused(shared));
                return;
            }

            if (IsCurrent(shared))
            {
                _shared.Remove(shared.ProfileId);
            }
        }

        await shared.CloseAsync();
    }

    private bool IsCurrent(Shared shared) => _shared.TryGetValue(shared.ProfileId, out var current) && current == shared;

    private void CloseIfUnused(Shared shared)
    {
        lock (_lock)
        {
            if (shared.Users > 0 || !IsCurrent(shared))
            {
                return;
            }

            _shared.Remove(shared.ProfileId);
        }

        _ = shared.CloseAsync();
    }

    private sealed class Shared(string profileId)
    {
        private readonly SemaphoreSlim _connecting = new(1, 1);
        private IRemoteFileSystem? _files;
        private ITimer? _idle;

        public string ProfileId => profileId;

        public int Users { get; set; }

        public volatile bool IsBroken;

        public bool IsConnected => _files?.IsConnected == true;

        public SemaphoreSlim Gate { get; } = new(OperationsPerConnection, OperationsPerConnection);

        public async Task<IRemoteFileSystem> ConnectAsync(RemoteConnections connections, CancellationToken cancellationToken)
        {
            await _connecting.WaitAsync(cancellationToken);
            try
            {
                return _files ??= await connections.ConnectAsync(profileId, cancellationToken);
            }
            finally
            {
                _connecting.Release();
            }
        }

        public void CloseAfter(TimeSpan time, TimeProvider provider, Action close)
        {
            _idle?.Dispose();
            _idle = provider.CreateTimer(_ => close(), null, time, Timeout.InfiniteTimeSpan);
        }

        public async Task CloseAsync()
        {
            _idle?.Dispose();
            if (Interlocked.Exchange(ref _files, null) is { } files)
            {
                await files.DisposeAsync();
            }
        }
    }
}

/// <summary>The right to use a shared connection for a while.</summary>
public sealed class RemoteLease(IRemoteFileSystem files, SemaphoreSlim gate, Action broken, Func<ValueTask> release) : IAsyncDisposable
{
    private int _released;

    public IRemoteFileSystem Files => files;

    /// <summary>Runs one operation while keeping the number of simultaneous ones within the limit of the connection.</summary>
    public async Task<T> RunAsync<T>(Func<IRemoteFileSystem, Task<T>> operation, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await operation(files);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The connection stopped answering: nobody should be given it again, even if it still looks open.</summary>
    public void MarkBroken() => broken();

    public ValueTask DisposeAsync() => Interlocked.Exchange(ref _released, 1) == 0 ? release() : ValueTask.CompletedTask;
}

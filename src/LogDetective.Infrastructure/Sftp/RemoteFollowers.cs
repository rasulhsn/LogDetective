using LogDetective.Application.Abstractions;
using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Sftp;

/// <summary>
/// Follows all files of a source, and looks from time to time whether new ones have appeared in its directories. The number of
/// files is limited, because each of them is asked for new lines again and again.
/// </summary>
internal sealed class RemoteFollowers(RemoteTailing tailing, IReadOnlyList<string> paths, TailOptions tail) : IAsyncDisposable
{
    private readonly Dictionary<string, Task> _followed = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly RemoteLink _link = new(tailing.Reading);
    private bool _limitReported;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var hasDirectory = await StartAsync(isFirst: true, both.Token);
        if (_followed.Count == 0 && !hasDirectory)
        {
            throw new RemoteException(RemoteErrorKind.NotFound, "Following needs at least one file that is not compressed.");
        }

        while (true)
        {
            var next = hasDirectory ? Task.Delay(tailing.Options.NewFileInterval, tailing.Reading.Time, both.Token) : Task.Delay(Timeout.Infinite, both.Token);
            // A follower ends by itself only when its file cannot be read any more. If it fails, all of them failed.
            var ended = await Task.WhenAny([next, .. _followed.Values.Where(t => !t.IsCompletedSuccessfully)]);
            await ended;
            if (ended != next)
            {
                if (!hasDirectory && _followed.Values.All(t => t.IsCompleted))
                {
                    return;
                }

                continue;
            }

            try
            {
                await StartAsync(isFirst: false, both.Token);
            }
            catch (RemoteException ex) when (ex.IsTemporary)
            {
                // The followers notice the same interruption and report it. The next look comes after the usual time.
                await _link.DisposeAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await Task.WhenAll(_followed.Values).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await _link.DisposeAsync();
        _stop.Dispose();
    }

    /// <returns>True when at least one of the paths is a directory.</returns>
    private async Task<bool> StartAsync(bool isFirst, CancellationToken cancellationToken)
    {
        var hasDirectory = false;
        var found = new List<string>();
        foreach (var path in paths)
        {
            RemoteEntry? entry;
            try
            {
                entry = await _link.RunAsync(files => files.FindAsync(path, cancellationToken), cancellationToken);
            }
            catch (RemoteException ex) when (ex.Kind == RemoteErrorKind.PermissionDenied && paths.Count > 1)
            {
                await StoppedAsync($"{path} is not followed: {ex.Message}", TailNoticeKind.Stopped, isFirst, cancellationToken);
                continue;
            }

            if (entry is not { IsDirectory: true })
            {
                // A file that does not exist yet is followed too; it is reported and waited for.
                found.Add(path);
                continue;
            }

            hasDirectory = true;
            var selection = await _link.RunAsync(files => RemoteFileFinder.FindAsync(files, [path], false, tailing.Reading.Options.Limits, cancellationToken), cancellationToken);
            selection.Problems.ToList().ForEach(tailing.Reading.Activity.Warn);

            // The newest files are the ones that are being written.
            found.AddRange(selection.Files.Where(f => f.Size > 0 || !isFirst).OrderByDescending(f => f.ModifiedAt).Select(f => f.Path));
        }

        foreach (var path in found.Where(p => !_followed.ContainsKey(p) && !RemoteTransferEstimate.IsGzip(p) && !RemoteTransferEstimate.IsZip(p)))
        {
            if (_followed.Values.Count(t => !t.IsCompleted) >= tailing.Options.MaxFollowedFiles)
            {
                if (!_limitReported)
                {
                    _limitReported = true;
                    await StoppedAsync($"Only the {tailing.Options.MaxFollowedFiles} newest files are followed. Choose fewer files or a smaller directory to follow the others.",
                        TailNoticeKind.Uncertain, true, cancellationToken);
                }

                break;
            }

            if (!isFirst && await IsRotatedCopyAsync(path, cancellationToken))
            {
                _followed[path] = Task.CompletedTask;
                await tailing.Writer.WriteAsync(new TailNotice(tailing.SourceId, $"{path} is a rotated file that was already followed.", TailNoticeKind.Info), cancellationToken);
                continue;
            }

            var tailer = new RemoteTailer(tailing, path, _followed.Count);
            _followed[path] = Task.Run(() => tailer.RunAsync(isFirst ? tail.InitialLines : null, _stop.Token), CancellationToken.None);
        }

        return hasDirectory;
    }

    private async Task StoppedAsync(string message, TailNoticeKind kind, bool isNew, CancellationToken cancellationToken)
    {
        tailing.Reading.Activity.Warn(message);
        if (isNew)
        {
            await tailing.Writer.WriteAsync(new TailNotice(tailing.SourceId, message, kind), cancellationToken);
        }
    }

    /// <summary>A file with the content that was followed until now is that file under its rotated name; its lines have been shown.</summary>
    private Task<bool> IsRotatedCopyAsync(string path, CancellationToken cancellationToken) => _link.RunAsync(async files =>
    {
        await using var file = await files.OpenAsync(path, cancellationToken);
        foreach (var check in tailing.Checks)
        {
            if (await check.MatchesAsync(file, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }, cancellationToken);
}

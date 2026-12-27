namespace LogDetective.Desktop.Services;

/// <summary>
/// Computes on a background thread and hands the result to the calling thread. When a newer computation was started in
/// the meantime, the older result is dropped.
/// </summary>
public sealed class LatestResult
{
    private int _version;

    /// <summary>Completes when the newest computation has been shown.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    public Task ShowAsync<T>(Func<T> compute, Action<T> show)
    {
        return Completion = RunAsync(++_version);

        async Task RunAsync(int version)
        {
            var result = await Task.Run(compute);
            if (version == _version)
            {
                show(result);
            }
        }
    }
}

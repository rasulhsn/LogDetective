namespace LogDetective.Application.Common;

/// <summary>
/// Async gate used to pause a consumer without dropping data: while paused the consumer stops pulling,
/// so the bounded producer upstream stops reading as well (backpressure instead of discarding).
/// </summary>
public sealed class PauseGate
{
    private readonly Lock _lock = new();
    private TaskCompletionSource _released = CreateReleased();

    public bool IsPaused { get; private set; }

    public void Pause()
    {
        lock (_lock)
        {
            if (!IsPaused)
            {
                IsPaused = true;
                _released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    public void Resume()
    {
        lock (_lock)
        {
            IsPaused = false;
            _released.TrySetResult();
        }
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_lock)
        {
            task = _released.Task;
        }

        return task.IsCompleted ? Task.CompletedTask : task.WaitAsync(cancellationToken);
    }

    private static TaskCompletionSource CreateReleased()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }
}

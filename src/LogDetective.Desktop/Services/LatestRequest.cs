namespace LogDetective.Desktop.Services;

/// <summary>Cancels a running request when the user asks for something else.</summary>
public sealed class LatestRequest
{
    private CancellationTokenSource? _current;

    /// <summary>Begins a new request and cancels the one before it.</summary>
    public CancellationToken Next()
    {
        Cancel();
        _current = new CancellationTokenSource();
        return _current.Token;
    }

    public void Cancel()
    {
        // Not disposed: the cancelled request may still look at its token.
        _current?.Cancel();
        _current = null;
    }
}

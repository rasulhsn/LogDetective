namespace LogDetective.Desktop.Services;

/// <summary>Runs an action once the user has stopped typing. A new call replaces the waiting one.</summary>
public sealed class Debounce(TimeSpan delay)
{
    private int _version;

    public async void Run(Action action)
    {
        var version = ++_version;
        await Task.Delay(delay);
        if (version == _version)
        {
            action();
        }
    }
}

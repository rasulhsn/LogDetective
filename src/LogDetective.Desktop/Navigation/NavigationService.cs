using Microsoft.Extensions.DependencyInjection;

namespace LogDetective.Desktop.Navigation;

/// <summary>Implemented by page view models that refresh when shown.</summary>
public interface INavigationAware
{
    void OnNavigatedTo();
}

/// <summary>Page navigation by view model type. Pages are singletons, so their state survives navigation.</summary>
public sealed class NavigationService(IServiceProvider services)
{
    public event EventHandler<object>? Navigated;

    public object? Current { get; private set; }

    public T NavigateTo<T>() where T : class
    {
        var page = services.GetRequiredService<T>();
        Current = page;
        if (page is INavigationAware aware)
        {
            aware.OnNavigatedTo();
        }

        Navigated?.Invoke(this, page);
        return page;
    }
}

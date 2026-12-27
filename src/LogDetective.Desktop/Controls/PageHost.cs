using System.Windows;
using System.Windows.Controls;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Shows the view of the current page. A view is created once and kept, so going back to a page is immediate and finds it as
/// it was left: scroll position, column widths, sorting and open tabs.
/// </summary>
public sealed class PageHost : Decorator
{
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(object), typeof(PageHost), new PropertyMetadata(null, (d, e) => ((PageHost)d).Show(e.NewValue)));

    private readonly Dictionary<object, ContentPresenter> _views = new(ReferenceEqualityComparer.Instance);

    /// <summary>View model of the page. Its view comes from the data template of its type.</summary>
    public object? Page { get => GetValue(PageProperty); set => SetValue(PageProperty, value); }

    private void Show(object? page)
    {
        if (page is null)
        {
            Child = null;
            return;
        }

        if (!_views.TryGetValue(page, out var view))
        {
            _views[page] = view = new ContentPresenter { Content = page };
        }

        Child = view;
        Motion.Reveal(view);
    }
}

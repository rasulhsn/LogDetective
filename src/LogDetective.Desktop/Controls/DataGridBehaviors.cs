using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// DataGrid helpers for large result sets:
/// <list type="bullet">
/// <item>Typed sorting through <see cref="ListCollectionView.CustomSort"/> instead of reflection-based sorting.</item>
/// <item>A column chooser on the header context menu: show/hide columns (FR-051).</item>
/// </list>
/// </summary>
public static class DataGridBehaviors
{
    public static readonly DependencyProperty EnableLogBehaviorsProperty = DependencyProperty.RegisterAttached(
        "EnableLogBehaviors", typeof(bool), typeof(DataGridBehaviors), new PropertyMetadata(false, OnEnableChanged));

    public static bool GetEnableLogBehaviors(DependencyObject obj) => (bool)obj.GetValue(EnableLogBehaviorsProperty);

    public static void SetEnableLogBehaviors(DependencyObject obj, bool value) => obj.SetValue(EnableLogBehaviorsProperty, value);

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid || e.NewValue is not true)
        {
            return;
        }

        grid.Sorting += OnSorting;
        grid.Loaded += OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        // A page is shown again with the same grid, which keeps its column chooser.
        var grid = (DataGrid)sender;
        grid.Loaded -= OnLoaded;
        AttachColumnChooser(grid);
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var grid = (DataGrid)sender;
        if (CollectionViewSource.GetDefaultView(grid.ItemsSource) is not ListCollectionView view)
        {
            return;
        }

        e.Handled = true;
        var direction = e.Column.SortDirection == ListSortDirection.Ascending
            ? ListSortDirection.Descending
            : ListSortDirection.Ascending;

        foreach (var column in grid.Columns)
        {
            if (!ReferenceEquals(column, e.Column))
            {
                column.SortDirection = null;
            }
        }

        e.Column.SortDirection = direction;
        view.CustomSort = new LogEntryComparer(e.Column.SortMemberPath, direction == ListSortDirection.Descending);
    }

    private static void AttachColumnChooser(DataGrid grid)
    {
        var menu = new ContextMenu();
        foreach (var column in grid.Columns)
        {
            var item = new MenuItem
            {
                Header = column.Header?.ToString() ?? "(column)",
                IsCheckable = true,
                IsChecked = column.Visibility == Visibility.Visible,
                StaysOpenOnClick = true,
            };
            var target = column;
            item.Click += (_, _) => target.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            menu.Items.Add(item);
        }

        var style = new Style(typeof(DataGridColumnHeader), grid.ColumnHeaderStyle ?? (Style)grid.FindResource(typeof(DataGridColumnHeader)));
        style.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Click to sort · right-click to show or hide columns · drag to reorder"));
        grid.ColumnHeaderStyle = style;
    }

    /// <summary>Compares records on one column. Undated records sort last when ascending, never before dated ones.</summary>
    private sealed class LogEntryComparer(string member, bool descending) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not LogEntry a || y is not LogEntry b)
            {
                return 0;
            }

            var result = member switch
            {
                "Timestamp" => CompareTime(a.Timestamp, b.Timestamp),
                "Severity" => a.Severity.CompareTo(b.Severity),
                "ServiceName" => string.Compare(a.ServiceName, b.ServiceName, StringComparison.OrdinalIgnoreCase),
                "HostName" => string.Compare(a.HostName, b.HostName, StringComparison.OrdinalIgnoreCase),
                "Body" => string.Compare(a.Body, b.Body, StringComparison.OrdinalIgnoreCase),
                "CorrelationId" => string.CompareOrdinal(a.CorrelationId, b.CorrelationId),
                "TraceId" => string.CompareOrdinal(a.TraceId, b.TraceId),
                "SourceId" => string.CompareOrdinal(a.SourceId, b.SourceId),
                "ExceptionType" => string.CompareOrdinal(a.ExceptionType, b.ExceptionType),
                _ => 0,
            };

            if (result == 0)
            {
                // Stable tie-breaker keeps the original reading order within equal keys.
                result = CompareRecordIds(a.RecordId, b.RecordId);
            }

            return descending ? -result : result;
        }

        private static int CompareTime(DateTimeOffset? a, DateTimeOffset? b) => (a, b) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => a.Value.UtcTicks.CompareTo(b.Value.UtcTicks),
        };

        private static int CompareRecordIds(string a, string b)
        {
            // Ids look like "input:line"; compare numerically when possible.
            var ai = a.IndexOf(':');
            var bi = b.IndexOf(':');
            if (ai > 0 && bi > 0 &&
                int.TryParse(a.AsSpan(0, ai), out var af) && int.TryParse(b.AsSpan(0, bi), out var bf) &&
                long.TryParse(a.AsSpan(ai + 1), out var al) && long.TryParse(b.AsSpan(bi + 1), out var bl))
            {
                return af != bf ? af.CompareTo(bf) : al.CompareTo(bl);
            }

            return string.CompareOrdinal(a, b);
        }
    }
}

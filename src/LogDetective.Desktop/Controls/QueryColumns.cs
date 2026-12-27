using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Desktop.Converters;

namespace LogDetective.Desktop.Controls;

/// <summary>Gives a DataGrid the columns of a query result and sorts them with the rules of the language.</summary>
public static class QueryColumns
{
    private static readonly LdqlValueConverter Converter = new();

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.RegisterAttached(
        "Columns", typeof(IReadOnlyList<LdqlColumn>), typeof(QueryColumns), new PropertyMetadata(null, OnColumnsChanged));

    public static IReadOnlyList<LdqlColumn>? GetColumns(DependencyObject obj) => (IReadOnlyList<LdqlColumn>?)obj.GetValue(ColumnsProperty);

    public static void SetColumns(DependencyObject obj, IReadOnlyList<LdqlColumn>? value) => obj.SetValue(ColumnsProperty, value);

    private static void OnColumnsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
        {
            return;
        }

        grid.Sorting -= OnSorting;
        grid.Sorting += OnSorting;
        grid.Columns.Clear();
        var columns = (IReadOnlyList<LdqlColumn>?)e.NewValue ?? [];
        for (var i = 0; i < columns.Count; i++)
        {
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = columns[i].Name,
                Binding = new Binding($"Values[{i}]") { Converter = Converter, Mode = BindingMode.OneTime },
                Width = Width(columns[i]),
                MinWidth = Math.Max(90, 30 + (7 * columns[i].Name.Length)),
                SortMemberPath = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ElementStyle = ElementStyle(columns[i].Type),
            });
        }
    }

    private static DataGridLength Width(LdqlColumn column) => column.Type switch
    {
        FieldType.Time => 175,
        FieldType.Level => 90,
        FieldType.Number or FieldType.Boolean => 100,
        FieldType.Duration => 110,
        _ => column.Name is "message" or "raw" or "stack_trace" or "issues" or "missing" or "error_pattern" or "template" ? new DataGridLength(3, DataGridLengthUnitType.Star) : 170,
    };

    private static Style ElementStyle(FieldType type)
    {
        var style = new Style(typeof(TextBlock), (Style)System.Windows.Application.Current.FindResource(typeof(TextBlock)));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        if (type is FieldType.Number or FieldType.Duration)
        {
            style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0)));
        }

        return style;
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        var grid = (DataGrid)sender;
        if (CollectionViewSource.GetDefaultView(grid.ItemsSource) is not ListCollectionView view || !int.TryParse(e.Column.SortMemberPath, out var index))
        {
            return;
        }

        e.Handled = true;
        var descending = e.Column.SortDirection == ListSortDirection.Ascending;
        foreach (var column in grid.Columns)
        {
            column.SortDirection = null;
        }

        e.Column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        view.CustomSort = new RowComparer(index, descending);
    }

    private sealed class RowComparer(int index, bool descending) : IComparer
    {
        // Rows of the previous result can still be in the grid while its columns change.
        public int Compare(object? x, object? y) => x is LdqlRow a && y is LdqlRow b && index < a.Values.Length && index < b.Values.Length
            ? Values.CompareForSort(a.Values[index], b.Values[index], descending)
            : 0;
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Converters;

namespace LogDetective.Desktop.Tests;

[Collection("ui")]
public class LayoutTests(UiHost ui)
{
    [Theory]
    [InlineData(300, 1)]
    [InlineData(809, 1)]
    [InlineData(810, 2)]
    [InlineData(3000, 2)]
    public Task Columns_fill_the_width(double width, int columns) => ui.RunAsync(() =>
    {
        var panel = new ColumnsPanel { ColumnWidth = 400, Gap = 10, MaxColumns = 2 };
        foreach (var height in new[] { 100, 30, 40 })
        {
            panel.Children.Add(new Border { Height = height });
        }

        panel.Measure(new Size(width, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
        var at = panel.Children.Cast<Border>().Select(c => c.TranslatePoint(default, panel)).ToList();
        Assert.Equal(columns, at.Select(p => p.X).Distinct().Count());
        Assert.Equal(columns == 1 ? width : (width - 10) / 2, ((Border)panel.Children[0]).ActualWidth, 0.5);

        // The third child goes below the shorter second one.
        Assert.Equal(columns == 1 ? new Point(0, 150) : new Point((width + 10) / 2, 40), at[2]);
        Assert.Equal(columns == 1 ? 190 : 100, panel.DesiredSize.Height);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Narrow_elements_are_marked() => ui.RunAsync(() =>
    {
        var element = new Border();
        Narrow.SetBelow(element, 500);
        element.Measure(new Size(400, 100));
        element.Arrange(new Rect(0, 0, 400, 100));
        element.UpdateLayout();
        Assert.True(Narrow.GetIsNarrow(element));
        element.Arrange(new Rect(0, 0, 600, 100));
        element.UpdateLayout();
        Assert.False(Narrow.GetIsNarrow(element));
        return Task.CompletedTask;
    });

    [Fact]
    public void Sizes_are_added_and_never_negative()
    {
        var plus = new PlusConverter();
        Assert.Equal(110.0, plus.Convert(100.0, typeof(double), "10", CultureInfo.InvariantCulture));
        Assert.Equal(0.0, plus.Convert(100.0, typeof(double), "-208", CultureInfo.InvariantCulture));
    }
}

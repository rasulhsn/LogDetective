using System.Globalization;

namespace LogDetective.Application.Common;

/// <summary>Plain statistics used by detectors, the clock analysis and the quality rules.</summary>
internal static class Numbers
{
    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
    }

    /// <summary>
    /// Median and typical deviation from it, scaled like a standard deviation. Unlike a mean, both hardly change when a
    /// few values are extreme, so an outlier cannot hide itself.
    /// </summary>
    public static (double Median, double Deviation) Robust(IReadOnlyCollection<double> values)
    {
        var median = Median(values);
        return (median, 1.4826 * Median(values.Select(v => Math.Abs(v - median))));
    }

    public static string Percent(double value) => value.ToString("P1", CultureInfo.InvariantCulture);
}

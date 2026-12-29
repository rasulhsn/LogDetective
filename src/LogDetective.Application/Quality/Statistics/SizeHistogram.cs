using System.Numerics;

namespace LogDetective.Application.Quality.Statistics;

/// <summary>
/// Sizes with a fixed amount of memory. Sizes below 2,048 are kept exactly; above that, a percentile is at most 0.8 % too low.
/// </summary>
internal sealed class SizeHistogram
{
    private const int ExactBits = 11;
    private const int StepBits = 7;

    private readonly long[] _counts = new long[(1 << ExactBits) + ((63 - ExactBits) << StepBits)];

    public long Count { get; private set; }

    public long Sum { get; private set; }

    public long Largest { get; private set; }

    public void Add(long size)
    {
        size = Math.Max(0, size);
        _counts[IndexOf(size)]++;
        Count++;
        Sum += size;
        Largest = Math.Max(Largest, size);
    }

    /// <summary>The size that <paramref name="share"/> of all records do not exceed.</summary>
    public long Percentile(double share)
    {
        var rank = Math.Max(1, (long)Math.Ceiling(Count * share));
        long seen = 0;
        for (var i = 0; i < _counts.Length; i++)
        {
            seen += _counts[i];
            if (seen >= rank)
            {
                return Math.Min(ValueOf(i), Largest);
            }
        }

        return Largest;
    }

    private static int IndexOf(long size)
    {
        if (size < 1 << ExactBits)
        {
            return (int)size;
        }

        var exponent = 63 - BitOperations.LeadingZeroCount((ulong)size);
        var step = (int)(size >> (exponent - StepBits)) & ((1 << StepBits) - 1);
        return (1 << ExactBits) + ((exponent - ExactBits) << StepBits) + step;
    }

    private static long ValueOf(int index)
    {
        if (index < 1 << ExactBits)
        {
            return index;
        }

        var place = index - (1 << ExactBits);
        var exponent = (place >> StepBits) + ExactBits;
        return ((1L << StepBits) + (place & ((1 << StepBits) - 1))) << (exponent - StepBits);
    }
}

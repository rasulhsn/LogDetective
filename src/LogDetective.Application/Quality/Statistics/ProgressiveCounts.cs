namespace LogDetective.Application.Quality.Statistics;

/// <summary>
/// Counts along a sequence of unknown length in a fixed number of parts. When the parts are full, neighbours are joined and
/// every part covers twice as much, so the beginning and the end can be compared without knowing the end in advance.
/// </summary>
internal sealed class ProgressiveCounts(int parts = 16)
{
    private readonly long[] _counts = new long[parts];

    /// <summary>Items per part.</summary>
    public long Width { get; private set; } = 1;

    public IReadOnlyList<long> Counts => _counts;

    /// <param name="position">0 for the first item. Must not decrease.</param>
    public void Add(long position, long amount = 1)
    {
        while (position / Width >= parts)
        {
            for (var i = 0; i < parts; i++)
            {
                _counts[i] = (2 * i) + 1 < parts ? _counts[2 * i] + _counts[(2 * i) + 1] : 0;
            }

            Width *= 2;
        }

        _counts[position / Width] += amount;
    }

    /// <summary>The counts with the given width, for a comparison with a sequence that has become longer.</summary>
    public IReadOnlyList<long> WithWidth(long width)
    {
        var factor = (int)(width / Width);
        return factor <= 1 ? _counts : Enumerable.Range(0, parts).Select(i => Enumerable.Range(i * factor, factor).Where(j => j < parts).Sum(j => _counts[j])).ToList();
    }
}

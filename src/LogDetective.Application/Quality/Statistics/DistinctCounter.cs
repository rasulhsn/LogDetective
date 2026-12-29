using System.Numerics;

namespace LogDetective.Application.Quality.Statistics;

/// <summary>
/// Counts different values with a fixed amount of memory: exactly up to 64, then with HyperLogLog (Flajolet et al., 2007)
/// and a typical error of 3 %.
/// </summary>
internal sealed class DistinctCounter
{
    private const int ExactLimit = 64;
    private const int Bits = 10;
    private const int Registers = 1 << Bits;

    private HashSet<ulong>? _exact = [];
    private byte[]? _registers;

    public bool IsEstimated => _registers is not null;

    /// <returns>True when the value is certainly new.</returns>
    public bool Add(ulong hash)
    {
        hash = StableHash.Mix(hash);
        if (_exact is not null)
        {
            if (!_exact.Add(hash))
            {
                return false;
            }

            if (_exact.Count <= ExactLimit)
            {
                return true;
            }

            _registers = new byte[Registers];
            foreach (var known in _exact)
            {
                Register(known);
            }

            _exact = null;
            return true;
        }

        Register(hash);
        return false;
    }

    public long Count
    {
        get
        {
            if (_registers is null)
            {
                return _exact!.Count;
            }

            var sum = 0.0;
            var zeros = 0;
            foreach (var register in _registers)
            {
                sum += Math.ScaleB(1, -register);
                zeros += register == 0 ? 1 : 0;
            }

            var estimate = 0.7213 / (1 + (1.079 / Registers)) * Registers * Registers / sum;
            return (long)Math.Round(estimate <= 2.5 * Registers && zeros > 0 ? Registers * Math.Log((double)Registers / zeros) : estimate);
        }
    }

    private void Register(ulong hash)
    {
        var index = (int)(hash >> (64 - Bits));
        var rank = (byte)(BitOperations.LeadingZeroCount((hash << Bits) | (1UL << (Bits - 1))) + 1);
        _registers![index] = Math.Max(_registers[index], rank);
    }
}

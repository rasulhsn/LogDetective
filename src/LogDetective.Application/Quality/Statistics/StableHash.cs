using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace LogDetective.Application.Quality.Statistics;

/// <summary>
/// A fast hash that is the same in every run, unlike <see cref="HashCode"/>. Samples and estimates must not change when an
/// analysis is repeated. Not suited for anything that needs to resist an attacker.
/// </summary>
internal static class StableHash
{
    private const ulong Seed = 0x9E3779B97F4A7C15;

    public static ulong Mix(ulong value)
    {
        value ^= value >> 32;
        value *= 0xD6E8FEB86659FD93;
        value ^= value >> 32;
        value *= 0xD6E8FEB86659FD93;
        return value ^ (value >> 32);
    }

    public static ulong Of(string text) => Of(MemoryMarshal.AsBytes(text.AsSpan()));

    public static ulong Of(ReadOnlySpan<byte> bytes)
    {
        var hash = Seed ^ (ulong)bytes.Length;
        while (bytes.Length >= 8)
        {
            hash = Mix(hash ^ BinaryPrimitives.ReadUInt64LittleEndian(bytes));
            bytes = bytes[8..];
        }

        ulong last = 0;
        foreach (var b in bytes)
        {
            last = (last << 8) | b;
        }

        return Mix(hash ^ last);
    }
}

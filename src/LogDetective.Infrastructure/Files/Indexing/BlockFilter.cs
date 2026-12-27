using LogDetective.Domain.Correlation;

namespace LogDetective.Infrastructure.Files.Indexing;

/// <summary>
/// A Bloom filter over the texts of one block. It can say "certainly not here" or "maybe here", never the opposite, and it
/// does not contain the texts. Texts are added as all their pieces of four characters, so any longer part can be tested.
/// </summary>
internal static class BlockFilter
{
    public const int Bytes = 16 * 1024;
    private const int Piece = 4;
    private const int SlotBits = 17;

    public static void AddText(Span<byte> filter, string? text)
    {
        if (text is null || text.Length < Piece)
        {
            return;
        }

        ulong piece = 0;
        for (var i = 0; i < text.Length; i++)
        {
            piece = (piece << 16) | Fold(text[i]);
            if (i >= Piece - 1)
            {
                Set(filter, Slot(piece));
            }
        }
    }

    /// <summary>Slots that are set in every block with a text that contains this one, ignoring case.</summary>
    public static IEnumerable<int> SlotsOfText(string text)
    {
        ulong piece = 0;
        var usable = 0;
        foreach (var c in text)
        {
            piece = (piece << 16) | Fold(c);

            // The two halves of a rare letter cannot be folded one by one; pieces with them prove nothing.
            usable = char.IsSurrogate(c) ? 0 : usable + 1;
            if (usable >= Piece)
            {
                yield return Slot(piece);
            }
        }
    }

    public static void AddIdentifier(Span<byte> filter, string? value)
    {
        foreach (var slot in SlotsOfIdentifier(value))
        {
            Set(filter, slot);
        }
    }

    /// <summary>Slots of a whole identifier in its normalized spelling.</summary>
    public static IEnumerable<int> SlotsOfIdentifier(string? value)
    {
        if (IdentifierNormalizer.Normalize(value) is not { } identifier)
        {
            yield break;
        }

        var hash = 14695981039346656037UL;
        foreach (var c in identifier)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        for (var i = 0; i < 4; i++)
        {
            hash = (hash ^ (hash >> 29)) * 0xBF58476D1CE4E5B9UL;
            yield return Slot(hash);
        }
    }

    public static bool HasAll(ReadOnlySpan<byte> filter, int[] slots)
    {
        foreach (var slot in slots)
        {
            if ((filter[slot >> 3] & (1 << (slot & 7))) == 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The same form for all characters that a search without case treats as equal.</summary>
    internal static char Fold(char c) => char.ToUpperInvariant(c);

    private static int Slot(ulong value) => (int)((value * 0x9E3779B97F4A7C15UL) >> (64 - SlotBits));

    private static void Set(Span<byte> filter, int slot) => filter[slot >> 3] |= (byte)(1 << (slot & 7));
}

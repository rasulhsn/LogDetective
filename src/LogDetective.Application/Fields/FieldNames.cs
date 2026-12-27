namespace LogDetective.Application.Fields;

/// <summary>Field names are compared without regard to case, underscores and dashes: <c>trace_id</c> = <c>TraceId</c>.</summary>
public static class FieldNames
{
    public static bool AreEqual(string left, string right)
    {
        int i = 0, j = 0;
        while (true)
        {
            while (i < left.Length && (left[i] is '_' or '-'))
            {
                i++;
            }

            while (j < right.Length && (right[j] is '_' or '-'))
            {
                j++;
            }

            if (i == left.Length || j == right.Length)
            {
                return i == left.Length && j == right.Length;
            }

            if (char.ToLowerInvariant(left[i++]) != char.ToLowerInvariant(right[j++]))
            {
                return false;
            }
        }
    }

    public static string Normalize(string name) =>
        string.Concat(name.Where(c => c is not ('_' or '-')).Select(char.ToLowerInvariant));
}

/// <summary>Compares names with <see cref="FieldNames.AreEqual"/>.</summary>
public sealed class FieldNameComparer : IEqualityComparer<string>
{
    public static readonly FieldNameComparer Instance = new();

    public bool Equals(string? x, string? y) => x is null || y is null ? x == y : FieldNames.AreEqual(x, y);

    public int GetHashCode(string obj) => FieldNames.Normalize(obj).GetHashCode(StringComparison.Ordinal);
}

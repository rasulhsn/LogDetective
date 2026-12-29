using System.Text.RegularExpressions;

namespace LogDetective.Application.Sources;

/// <summary>Which file names look like logs.</summary>
public static partial class LogFileNames
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".txt", ".json", ".jsonl", ".ndjson", ".csv", ".xml", ".gz", ".zip", ".out", ".err",
    };

    public static bool IsLog(string name) => Extensions.Contains(Path.GetExtension(name)) || IsNumbered(name);

    internal static bool IsNumbered(string name) => NumberedRegex().IsMatch(name);

    [GeneratedRegex(@"\.\d+(\.gz)?$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedRegex();
}

/// <summary>
/// Recognizes the files a log was rotated into from their names alone, so the same rules apply to a local folder and to a
/// directory on a server (FR-011).
/// </summary>
public static partial class RotatedFiles
{
    /// <summary>
    /// The rotation set of <paramref name="name"/> among <paramref name="siblings"/>, oldest first and the active file last:
    /// app.log.3.gz, app.log.2, app.log.1, app-2026-12-03.log, app.log.
    /// </summary>
    public static IReadOnlyList<string> SetOf(string name, IEnumerable<string> siblings, StringComparison comparison = StringComparison.OrdinalIgnoreCase)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        var numbered = new List<(int Number, string Name)>();
        var dated = new List<(string Key, string Name)>();
        foreach (var candidate in siblings)
        {
            if (string.Equals(candidate, name, comparison))
            {
                continue;
            }

            if (candidate.StartsWith(name + ".", comparison))
            {
                var suffix = candidate[(name.Length + 1)..];
                if (int.TryParse(suffix.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? suffix[..^3] : suffix, out var number))
                {
                    numbered.Add((number, candidate));
                }

                continue;
            }

            if (candidate.StartsWith(stem, comparison) && DatedSuffixRegex().Match(candidate[stem.Length..]) is { Success: true } match &&
                (extension.Length == 0 || candidate.Contains(extension, comparison)))
            {
                dated.Add((match.Groups["date"].Value.Replace("-", string.Empty).Replace("_", string.Empty) + candidate, candidate));
            }
        }

        return
        [
            .. numbered.OrderByDescending(n => n.Number).Select(n => n.Name),
            .. dated.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => d.Name),
            name,
        ];
    }

    /// <summary>Orders the files of one folder so that every rotation set is read oldest first.</summary>
    public static IReadOnlyList<string> Order(IEnumerable<string> names, StringComparison comparison = StringComparison.OrdinalIgnoreCase)
    {
        var comparer = StringComparer.FromComparison(comparison);
        var all = names.Order(comparer).ToList();
        var known = all.ToHashSet(comparer);
        var taken = new HashSet<string>(comparer);
        var result = new List<string>(all.Count);
        foreach (var name in all.Where(n => !LogFileNames.IsNumbered(n) && !taken.Contains(n)))
        {
            result.AddRange(SetOf(name, all, comparison).Where(m => known.Contains(m) && taken.Add(m)));
        }

        result.AddRange(all.Where(taken.Add));
        return result;
    }

    [GeneratedRegex(@"^[-_.](?<date>\d{4}[-_]?\d{2}[-_]?\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex DatedSuffixRegex();
}

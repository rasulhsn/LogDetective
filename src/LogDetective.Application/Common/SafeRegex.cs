using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace LogDetective.Application.Common;

/// <summary>
/// Runs regular expressions written by users or imported with a workspace. The linear-time engine is used when it
/// supports the pattern, so a hostile pattern cannot backtrack for long; otherwise every match has a short timeout.
/// </summary>
public sealed class SafeRegex
{
    public static readonly TimeSpan BacktrackingTimeout = TimeSpan.FromMilliseconds(250);

    private const int MaxPatternLength = 4_000;

    /// <summary>
    /// Building an expression takes up to 50 ms, and analyses use the same ones again and again. Expressions are immutable,
    /// so they can be shared; the count of timeouts belongs to each user.
    /// </summary>
    private const int MaxKnown = 200;
    private static readonly ConcurrentDictionary<(string Pattern, bool IgnoreCase), (Regex Regex, bool IsLinear)> Known = new();

    private readonly Regex _regex;
    private long _timeouts;

    private SafeRegex(Regex regex, bool isLinear)
    {
        _regex = regex;
        IsLinearTime = isLinear;
    }

    /// <summary>False when the pattern uses features (lookarounds, backreferences) that need backtracking.</summary>
    public bool IsLinearTime { get; }

    /// <summary>Matches abandoned because of the timeout. They count as "no match", so callers must report them.</summary>
    public long Timeouts => Interlocked.Read(ref _timeouts);

    public IReadOnlyList<string> GroupNames =>
        _regex.GetGroupNames().Where(n => !int.TryParse(n, out _)).ToList();

    /// <exception cref="ArgumentException">The pattern is invalid or too long.</exception>
    public static SafeRegex Create(string pattern, bool ignoreCase = false)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (pattern.Length > MaxPatternLength)
        {
            throw new ArgumentException($"The pattern is longer than {MaxPatternLength} characters.");
        }

        if (!Known.TryGetValue((pattern, ignoreCase), out var known))
        {
            known = Build(pattern, RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None));
            if (Known.Count >= MaxKnown)
            {
                Known.Clear();
            }

            Known[(pattern, ignoreCase)] = known;
        }

        return new SafeRegex(known.Regex, known.IsLinear);
    }

    private static (Regex, bool) Build(string pattern, RegexOptions options)
    {
        try
        {
            return (new Regex(pattern, options | RegexOptions.NonBacktracking, BacktrackingTimeout), true);
        }
        catch (NotSupportedException)
        {
            return (new Regex(pattern, options, BacktrackingTimeout), false);
        }
    }

    /// <summary>Returns the problem with a pattern, or null when it is valid.</summary>
    public static string? Validate(string? pattern)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return "The pattern is empty.";
        }

        try
        {
            Create(pattern);
            return null;
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
    }

    public bool IsMatch(string input)
    {
        try
        {
            return _regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            Interlocked.Increment(ref _timeouts);
            return false;
        }
    }

    /// <summary>Returns the match, or null when there is none.</summary>
    public Match? Match(string input)
    {
        try
        {
            var match = _regex.Match(input);
            return match.Success ? match : null;
        }
        catch (RegexMatchTimeoutException)
        {
            Interlocked.Increment(ref _timeouts);
            return null;
        }
    }

    /// <summary>Replaces every match. When the pattern times out the whole text is replaced: hiding too much is safer.</summary>
    public string Replace(string input, string replacement)
    {
        try
        {
            return _regex.Replace(input, _ => replacement);
        }
        catch (RegexMatchTimeoutException)
        {
            Interlocked.Increment(ref _timeouts);
            return replacement;
        }
    }

    /// <summary>The group named "value", else the first group, else the whole match. Null when nothing matched.</summary>
    public string? Extract(string input)
    {
        if (Match(input) is not { } match)
        {
            return null;
        }

        var group = match.Groups["value"].Success ? match.Groups["value"] : match.Groups.Count > 1 ? match.Groups[1] : match.Groups[0];
        return group.Success ? group.Value : null;
    }
}

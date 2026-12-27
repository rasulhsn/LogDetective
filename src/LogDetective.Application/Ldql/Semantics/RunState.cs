using LogDetective.Application.Common;
using LogDetective.Application.Ldql.Execution;

namespace LogDetective.Application.Ldql.Semantics;

/// <summary>Counters and limits of one execution, shared by the compiled expressions and operators.</summary>
public sealed class RunState(LdqlLimits limits, DateTimeOffset now, CancellationToken cancellationToken)
{
    private readonly List<SafeRegex> _patterns = [];
    private readonly HashSet<string> _incomplete = [];
    private readonly HashSet<string> _notes = [];

    public LdqlLimits Limits { get; } = limits;

    public DateTimeOffset Now { get; } = now;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Ordering comparisons between values that have no order, such as text and a number.</summary>
    public long Incomparable { get; set; }

    public IEnumerable<string> IncompleteReasons => _patterns.Sum(p => p.Timeouts) is > 0 and var n
        ? _incomplete.Append($"A regular expression took too long on {n:N0} value(s); they were treated as not matching.")
        : _incomplete;

    public IEnumerable<string> Notes => Incomparable > 0
        ? _notes.Append($"{Incomparable:N0} comparison(s) involved values that cannot be compared, such as text and a number. They were treated as not matching.")
        : _notes;

    /// <summary>Records that rows may be missing or a value may be wrong because of a limit.</summary>
    public void MarkIncomplete(string reason) => _incomplete.Add(reason);

    public void AddNote(string note) => _notes.Add(note);

    public SafeRegex Compile(string pattern, bool ignoreCase)
    {
        var regex = SafeRegex.Create(pattern, ignoreCase);
        _patterns.Add(regex);
        return regex;
    }

    /// <summary>Long loops over buffered rows call this so that Cancel works at once.</summary>
    public void ThrowIfCancelled() => CancellationToken.ThrowIfCancellationRequested();
}

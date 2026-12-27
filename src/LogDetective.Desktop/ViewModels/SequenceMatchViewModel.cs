using LogDetective.Application.Fields;
using LogDetective.Application.Sequences;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.ViewModels;

/// <param name="State">Short state shown next to the step.</param>
public sealed record SequenceStepRow(string Name, string Role, string State, StatusKind Kind, string Time, string Gap, string Message, LogEntry? Entry);

/// <summary>Details of one observed sequence: every step, its evidence and everything unusual.</summary>
public sealed class SequenceMatchViewModel
{
    public SequenceMatchViewModel(SequenceMatch match)
    {
        Match = match;
        Title = $"{Describe(match.Outcome)} · {string.Join(", ", match.Key.Select(k => k?.ToString()))}";
        Summary = $"{DurationText.Humanize(match.Duration)} between the first and the last observed event" +
                  (match.BrokenTransition is null ? string.Empty : $" · stops at {match.BrokenTransition}");
        var rows = new List<SequenceStepRow>();
        DateTimeOffset? previous = null;
        foreach (var step in match.Steps)
        {
            if (step.Events.Count == 0)
            {
                rows.Add(new SequenceStepRow(step.Name, Role(step.Role), step.IsMissing ? "not observed" : step.Role == EventRole.Forbidden ? "not observed, as expected" : "not observed (optional)",
                    step.IsMissing ? StatusKind.Error : StatusKind.Neutral, string.Empty, string.Empty, string.Empty, null));
                continue;
            }

            for (var i = 0; i < step.Events.Count; i++)
            {
                var e = step.Events[i];
                var gap = previous is { } p ? e.Timestamp >= p ? "+" + DurationText.Humanize(e.Timestamp - p) : "−" + DurationText.Humanize(p - e.Timestamp) : string.Empty;
                rows.Add(new SequenceStepRow(step.Name + (step.Events.Count > 1 ? $" ({i + 1}/{step.Events.Count})" : string.Empty), Role(step.Role),
                    step.Role == EventRole.Forbidden ? "observed, but not allowed" : step.IsMissing ? "observed too few times" : "observed",
                    step.Role == EventRole.Forbidden ? StatusKind.Error : step.IsMissing ? StatusKind.Warning : StatusKind.Success,
                    e.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.CurrentCulture), gap, e.Entry.Body, e.Entry));
                previous = e.Timestamp;
            }
        }

        Steps = rows;
    }

    public SequenceMatch Match { get; }

    public string Title { get; }

    public string Summary { get; }

    public IReadOnlyList<SequenceStepRow> Steps { get; }

    public IReadOnlyList<SequenceIssue> Issues => Match.Issues;

    public static string Describe(SequenceOutcome outcome) => outcome switch
    {
        SequenceOutcome.Complete => "Complete",
        SequenceOutcome.Incomplete => "Incomplete",
        SequenceOutcome.Timeout => "Too late",
        SequenceOutcome.Open => "Undecided",
        SequenceOutcome.OutOfOrder => "Wrong order",
        SequenceOutcome.Duplicate => "Duplicate events",
        _ => "Violated",
    };

    private static string Role(EventRole role) => role switch
    {
        EventRole.Optional => "optional",
        EventRole.Forbidden => "must not happen",
        _ => string.Empty,
    };
}

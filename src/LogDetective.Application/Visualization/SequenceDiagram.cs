using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Application.Tracing;
using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Visualization;

public enum DiagramMessageKind
{
    /// <summary>The caller waited: the called operation ended before the caller's did.</summary>
    Synchronous = 0,

    /// <summary>The called operation outlived the caller's.</summary>
    Asynchronous,

    /// <summary>The logs do not contain the durations needed to tell whether the caller waited.</summary>
    Call,
    Return,

    /// <summary>A record written by a participant itself.</summary>
    Internal,
}

public sealed record DiagramMessage(int From, int To, string Text, DateTimeOffset Time, DiagramMessageKind Kind, RelationshipKind Certainty)
{
    public bool HasError { get; init; }

    /// <summary>2 for the second attempt of the same operation, and so on. 0 when it was not repeated.</summary>
    public int Attempt { get; init; }

    /// <summary>Operations that ran at the same time under one caller share a number.</summary>
    public int? ParallelGroup { get; init; }

    public TimeSpan? Duration { get; init; }

    public LogEntry? Entry { get; init; }
}

/// <param name="Participants">Services in the order in which they appear.</param>
public sealed record SequenceDiagram(IReadOnlyList<string> Participants, IReadOnlyList<DiagramMessage> Messages, IReadOnlyList<string> Notes);

/// <summary>
/// Derives who called whom. Calls between spans are confirmed by their parent reference. Without spans, a change of
/// service between two records is only an inferred hand-over and is marked as such.
/// </summary>
public static class SequenceDiagramBuilder
{
    private const int MaxMessages = 500;
    private static readonly ErrorFingerprinter Fingerprinter = new();

    public static SequenceDiagram Build(Transaction transaction, TraceView trace)
    {
        var participants = new List<string>();
        var messages = new List<DiagramMessage>();
        var notes = new List<string>();
        var spans = trace.Rows.Where(r => !r.IsGroup).ToList();
        var byId = spans.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var groups = 0;

        foreach (var span in spans)
        {
            Participant(span.Service);
        }

        foreach (var parent in spans)
        {
            var attempts = Attempts(parent.Children);
            var parallel = Parallel(parent.Children, ref groups);
            foreach (var child in parent.Children)
            {
                Call(parent, child, attempts.GetValueOrDefault(child), parallel.TryGetValue(child, out var g) ? g : null);
            }
        }

        foreach (var root in spans.Where(s => s.ParentId is null || !byId.ContainsKey(s.ParentId)))
        {
            messages.Add(new DiagramMessage(Participant(root.Service), Participant(root.Service), root.IsParentMissing ? $"{root.Name} (caller unknown)" : root.Name, root.Start,
                DiagramMessageKind.Internal, root.IsParentMissing ? RelationshipKind.Unknown : RelationshipKind.Confirmed)
            {
                HasError = root.HasError, Duration = root.IsDurationKnown ? root.Duration : null, Entry = root.Entries[0],
            });
        }

        AddRecordsWithoutSpan();
        var ordered = messages.OrderBy(m => m.Time).ThenBy(m => m.Kind == DiagramMessageKind.Return ? 0 : 1).ToList();
        if (ordered.Count > MaxMessages)
        {
            notes.Add($"Only the first {MaxMessages} of {ordered.Count:N0} messages are drawn.");
            ordered = ordered[..MaxMessages];
        }

        if (ordered.Any(m => m.Certainty == RelationshipKind.Inferred))
        {
            notes.Add("Dashed grey arrows are inferred from the order of records in different services. The logs do not say who called whom.");
        }

        if (ordered.Any(m => m.Kind == DiagramMessageKind.Call))
        {
            notes.Add("Some calls have no duration in the logs, so it is not known whether the caller waited.");
        }

        if (ordered.Any(m => m.Attempt > 1))
        {
            notes.Add("Repeated operations are marked with their attempt. That they are retries is an interpretation.");
        }

        return new SequenceDiagram(participants, ordered, notes);

        int Participant(string service)
        {
            var index = participants.FindIndex(p => p.Equals(service, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                participants.Add(service);
                index = participants.Count - 1;
            }

            return index;
        }

        void Call(TraceSpan parent, TraceSpan child, int attempt, int? group)
        {
            var from = Participant(parent.Service);
            var to = Participant(child.Service);
            var known = parent.IsDurationKnown && child.IsDurationKnown;
            var kind = from == to ? DiagramMessageKind.Internal
                : !known ? DiagramMessageKind.Call
                : child.End <= parent.End ? DiagramMessageKind.Synchronous : DiagramMessageKind.Asynchronous;
            messages.Add(new DiagramMessage(from, to, child.Name, child.Start, kind, RelationshipKind.Confirmed)
            {
                HasError = child.HasError, Attempt = attempt, ParallelGroup = group, Duration = child.IsDurationKnown ? child.Duration : null, Entry = child.Entries[0],
            });
            if (kind == DiagramMessageKind.Synchronous)
            {
                messages.Add(new DiagramMessage(to, from, child.HasError ? "failed" : string.Empty, child.End, DiagramMessageKind.Return, RelationshipKind.Confirmed)
                {
                    HasError = child.HasError, ParallelGroup = group, Entry = child.Entries[^1],
                });
            }
        }

        void AddRecordsWithoutSpan()
        {
            var hasSpans = spans.Count > 0;
            var previous = -1;
            foreach (var member in transaction.Confirmed.Where(m => m.Time is not null && m.Entry.SpanId is null))
            {
                var entry = member.Entry;
                var to = Participant(entry.ServiceName ?? entry.SourceId);
                var isHandover = !hasSpans && previous >= 0 && previous != to;
                messages.Add(new DiagramMessage(isHandover ? previous : to, to, FirstLine(entry.Body), member.Time!.Value,
                    isHandover ? DiagramMessageKind.Call : DiagramMessageKind.Internal, isHandover ? RelationshipKind.Inferred : RelationshipKind.Confirmed)
                {
                    HasError = TraceBuilder.IsError(entry), Entry = entry,
                });
                previous = to;
            }
        }
    }

    /// <summary>Numbers operations with the same service and message pattern that follow each other.</summary>
    private static Dictionary<TraceSpan, int> Attempts(IReadOnlyList<TraceSpan> children)
    {
        var result = new Dictionary<TraceSpan, int>();
        foreach (var group in children.GroupBy(c => (c.Service, Pattern: Fingerprinter.NormalizeText(c.Name))).Where(g => g.Count() > 1))
        {
            var attempt = 0;
            TraceSpan? last = null;
            foreach (var span in group)
            {
                attempt = last is null || span.Start < last.End ? Math.Max(1, attempt) : attempt + 1;
                result[span] = attempt;
                last = span;
            }

            if (attempt == 1)
            {
                foreach (var span in group)
                {
                    result.Remove(span); // They ran at the same time.
                }
            }
        }

        return result;
    }

    private static Dictionary<TraceSpan, int> Parallel(IReadOnlyList<TraceSpan> children, ref int groups)
    {
        var result = new Dictionary<TraceSpan, int>();
        var known = children.Where(c => c.IsDurationKnown).ToList();
        for (var i = 1; i < known.Count; i++)
        {
            var overlapping = known.Take(i).LastOrDefault(p => p.End > known[i].Start);
            if (overlapping is null)
            {
                continue;
            }

            if (!result.TryGetValue(overlapping, out var group))
            {
                group = result[overlapping] = ++groups;
            }

            result[known[i]] = group;
        }

        return result;
    }

    private static string FirstLine(string text)
    {
        var end = text.AsSpan().IndexOfAny('\r', '\n');
        return end < 0 ? text : text[..end];
    }
}

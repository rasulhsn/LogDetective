using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Domain.Logs;

namespace LogDetective.Application.Tracing;

/// <summary>Builds the span tree of a transaction from its confirmed records.</summary>
public static class TraceBuilder
{
    /// <summary>Measured children may leave their parent by this much before the clocks are considered different.</summary>
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(1);

    public static TraceView Build(Transaction transaction)
    {
        var warnings = transaction.Issues.Select(i => i.Message).ToList();
        var dated = transaction.Confirmed.Where(m => m.Time is not null).ToList();
        if (dated.Count == 0)
        {
            return TraceView.Empty with { Warnings = [.. warnings, "None of the records has a timestamp, so nothing can be placed on a time axis."] };
        }

        var spans = dated.Where(m => m.Entry.SpanId is not null)
            .GroupBy(m => m.Entry.SpanId!, StringComparer.OrdinalIgnoreCase)
            .Select(g => FromSpan(g.Key, [.. g]))
            .ToList();
        var ids = spans.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        spans = spans.Select(s => s.ParentId is not null && !ids.Contains(s.ParentId) ? Copy(s, isParentMissing: true) : s).ToList();

        // Records without a span are shown as one row per service, clearly marked as observed.
        var loose = dated.Where(m => m.Entry.SpanId is null)
            .GroupBy(m => m.Entry.ServiceName ?? m.Entry.SourceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => FromRecords(g.Key, [.. g]))
            .ToList();

        var rows = Arrange(spans);
        rows.AddRange(loose.OrderBy(s => s.Start));
        Measure(rows);

        var missing = spans.Count(s => s.IsParentMissing);
        if (missing > 0)
        {
            warnings.Add($"{missing} span(s) name a parent that is not in the loaded records. They are shown at the top level.");
        }

        if (spans.Any(s => s.Timing == TimingSource.Reported))
        {
            warnings.Add("Some spans report only a duration. They are placed as if their record was written when they ended.");
        }

        if (rows.Any(s => s.Timing == TimingSource.Observed))
        {
            warnings.Add("Some rows have no duration in the logs. They extend from the first to the last record, which can be shorter than the operation.");
        }

        var outside = spans.SelectMany(s => s.Children.Where(c => s.IsDurationKnown && c.IsDurationKnown && c.Start < s.Start - Tolerance).Select(c => (Parent: s.Service, Child: c.Service)))
            .Distinct().ToList();
        if (outside.Count > 0)
        {
            warnings.Add($"Spans start before their parent ({string.Join(", ", outside.Select(o => $"{o.Child} before {o.Parent}"))}). The clocks probably differ; a correction can be set in the relationship settings.");
        }

        return new TraceView(rows, rows.Min(r => r.Start), rows.Max(r => r.End), warnings.Distinct().ToList());
    }

    private static TraceSpan FromSpan(string id, IReadOnlyList<TransactionMember> members)
    {
        // Several records can describe one span; the one with the best timing decides.
        var timed = members.Select(m => (Member: m, Timing: SpanTiming.TryRead(m.Entry))).Where(t => t.Timing is not null)
            .OrderBy(t => t.Timing!.Value.Start is null).ThenByDescending(t => t.Timing!.Value.Duration).FirstOrDefault();
        var start = members.Min(m => m.Time!.Value);
        var end = members.Max(m => m.Time!.Value);
        var source = TimingSource.Observed;
        if (timed.Timing is { } timing)
        {
            var correction = timed.Member.Time!.Value - timed.Member.Entry.Timestamp!.Value;
            source = timing.Start is null ? TimingSource.Reported : TimingSource.Measured;
            start = timing.Start is { } s ? s + correction : timed.Member.Time.Value - timing.Duration;
            end = start + timing.Duration;
        }

        var main = timed.Member ?? members[0];
        return new TraceSpan
        {
            Id = id,
            ParentId = members.Select(m => FieldResolver.ParentSpanId(m.Entry)).FirstOrDefault(p => p is not null && !p.All(c => c == '0')),
            Name = NameOf(main.Entry),
            Service = main.Entry.ServiceName ?? main.Entry.SourceId,
            Start = start,
            End = end,
            Timing = source,
            Entries = members.Select(m => m.Entry).ToList(),
            HasError = members.Any(m => IsError(m.Entry)),
        };
    }

    private static TraceSpan FromRecords(string service, IReadOnlyList<TransactionMember> members) => new()
    {
        Id = "group:" + service,
        Name = members.Count == 1 ? NameOf(members[0].Entry) : $"{members.Count} records without a span",
        Service = service,
        Start = members.Min(m => m.Time!.Value),
        End = members.Max(m => m.Time!.Value),
        Timing = TimingSource.Observed,
        Entries = members.Select(m => m.Entry).ToList(),
        HasError = members.Any(m => IsError(m.Entry)),
        IsGroup = true,
    };

    private static TraceSpan Copy(TraceSpan s, bool isParentMissing) => new()
    {
        Id = s.Id, ParentId = s.ParentId, Name = s.Name, Service = s.Service, Start = s.Start, End = s.End, Timing = s.Timing,
        Entries = s.Entries, HasError = s.HasError, IsParentMissing = isParentMissing,
    };

    /// <summary>Orders spans as a tree. Spans in a circular reference have no root; each circle is entered once.</summary>
    private static List<TraceSpan> Arrange(List<TraceSpan> spans)
    {
        var children = spans.Where(s => s is { ParentId: not null, IsParentMissing: false }).ToLookup(s => s.ParentId!, StringComparer.OrdinalIgnoreCase);
        var rows = new List<TraceSpan>(spans.Count);
        var placed = new HashSet<TraceSpan>();
        foreach (var root in spans.Where(s => s.ParentId is null || s.IsParentMissing).OrderBy(s => s.Start).Concat(spans.OrderBy(s => s.Start)))
        {
            var stack = new Stack<(TraceSpan Span, int Depth)>();
            stack.Push((root, 0));
            while (stack.TryPop(out var item))
            {
                if (!placed.Add(item.Span))
                {
                    continue;
                }

                item.Span.Depth = item.Depth;
                rows.Add(item.Span);
                item.Span.Children = children[item.Span.Id].Where(c => !placed.Contains(c)).OrderBy(c => c.Start).ToList();
                foreach (var child in item.Span.Children.Reverse())
                {
                    stack.Push((child, item.Depth + 1));
                }
            }
        }

        return rows;
    }

    private static void Measure(List<TraceSpan> rows)
    {
        foreach (var span in rows.Where(s => s.IsDurationKnown && s.Children.All(c => c.IsDurationKnown)))
        {
            var covered = TimeSpan.Zero;
            var until = span.Start;
            foreach (var child in span.Children)
            {
                var from = child.Start > until ? child.Start : until;
                var to = child.End < span.End ? child.End : span.End;
                if (to > from)
                {
                    covered += to - from;
                    until = to;
                }
            }

            span.SelfTime = span.Duration - covered;
        }

        // Critical path: from the end of the longest root backwards, always through the child that finished last.
        var root = rows.Where(s => s.Depth == 0 && s.IsDurationKnown).MaxBy(s => s.Duration);
        if (root is null || root.Children.Count == 0)
        {
            return;
        }

        var contributions = new List<(TraceSpan Span, TimeSpan Time)>();
        Walk(root, root.End);
        if (contributions.Count > 0)
        {
            contributions.GroupBy(c => c.Span).MaxBy(g => g.Sum(c => c.Time.Ticks))!.Key.IsBottleneck = true;
        }

        void Walk(TraceSpan span, DateTimeOffset end)
        {
            span.IsCritical = true;
            var cursor = end;
            var own = TimeSpan.Zero;
            foreach (var child in span.Children.Where(c => c.IsDurationKnown).OrderByDescending(c => c.End))
            {
                if (child.End > cursor || child.Start < span.Start || child.Start >= cursor)
                {
                    continue;
                }

                own += cursor - child.End;
                Walk(child, child.End);
                cursor = child.Start;
            }

            contributions.Add((span, own + (cursor > span.Start ? cursor - span.Start : TimeSpan.Zero)));
        }
    }

    private static string NameOf(LogEntry entry)
    {
        foreach (var key in new[] { "span.name", "span_name", "operation", "operation_name", "name" })
        {
            if (FieldPath.Member(entry.Attributes, key) is string { Length: > 0 } name)
            {
                return name;
            }
        }

        var end = entry.Body.AsSpan().IndexOfAny('\r', '\n');
        return end < 0 ? entry.Body : entry.Body[..end];
    }

    internal static bool IsError(LogEntry entry) => entry.Severity is LogSeverity.Error or LogSeverity.Critical;
}

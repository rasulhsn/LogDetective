using System.Globalization;
using LogDetective.Application.Detection;
using LogDetective.Application.Fields;
using LogDetective.Application.Masking;
using LogDetective.Application.Relationships;
using LogDetective.Application.Tracing;
using LogDetective.Application.Visualization;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Reporting;

/// <summary>A result table from another page, such as an LDQL result.</summary>
public sealed record ReportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, long Total, string? Note = null);

/// <summary>What the user chose for a report. Parts that are null or empty are left out.</summary>
public sealed record ReportContent
{
    public required string Title { get; init; }

    public required string WorkspaceName { get; init; }

    /// <summary>Conclusions in the user's own words.</summary>
    public string? Summary { get; init; }

    public required IReadOnlyCollection<LogEntry> Entries { get; init; }

    /// <summary>Everything that makes the data or a result incomplete.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Sources { get; init; } = [];

    public IReadOnlyList<Finding>? Findings { get; init; }

    public Transaction? Transaction { get; init; }

    public ServiceMap? Map { get; init; }

    public IReadOnlyList<GraphPoint> MapPositions { get; init; } = [];

    public EventTimeline? Timeline { get; init; }

    public IReadOnlyList<Bookmark>? Bookmarks { get; init; }

    public IReadOnlyList<InvestigationNote>? Notes { get; init; }

    public IReadOnlyList<ReportTable> Tables { get; init; } = [];

    /// <summary>How many records to list; 0 lists none.</summary>
    public int MaxRecords { get; init; }

    public Func<string, string> SourceName { get; init; } = id => id;

    /// <summary>Clock corrections in use. Records are listed with their original time and, when it differs, the corrected one.</summary>
    public RecordClock Clock { get; init; } = RecordClock.Original;
}

/// <summary>Arranges the chosen content and masks every text of it in one place.</summary>
public static class ReportBuilder
{
    private const int MaxEvidence = 5;

    /// <param name="masker">Applied to every text of the report, whatever it came from.</param>
    public static Report Build(ReportContent content, SensitiveDataMasker masker, DateTimeOffset now)
    {
        var blocks = new List<ReportBlock>();
        var dated = content.Entries.Where(e => e.Timestamp is not null).ToList();
        blocks.Add(new TextBlock($"Workspace: {content.WorkspaceName}. Created {Time(now)}. Times are local (UTC{now.ToLocalTime():zzz}).", TextStyle.Muted));
        if (!string.IsNullOrWhiteSpace(content.Summary))
        {
            blocks.Add(new HeadingBlock("Summary"));
            blocks.Add(new TextBlock(content.Summary.Trim()));
        }

        blocks.Add(new HeadingBlock("Data and completeness"));
        blocks.Add(new TextBlock($"{content.Entries.Count:N0} records" + (dated.Count == 0 ? "." : $" from {Time(dated.Min(e => e.Timestamp))} to {Time(dated.Max(e => e.Timestamp))}, " +
            $"{content.Entries.Count(DetectionInput.IsError):N0} of them errors.")));
        if (content.Sources.Count > 0)
        {
            blocks.Add(new TextBlock("Sources: " + string.Join(", ", content.Sources) + "."));
        }

        var warnings = content.Warnings.ToList();
        if (content.Entries.Count - dated.Count is > 0 and var undated)
        {
            warnings.Add($"{undated:N0} records have no timestamp and do not appear in views that need time.");
        }

        if (content.Clock.IsCorrecting)
        {
            warnings.Add("Clock corrections are in use. Durations, the transaction and the timeline are based on estimated times. Lists of records show the original time first.");
        }

        blocks.AddRange(warnings.Distinct().Select(w => new TextBlock(w, TextStyle.Warning)));
        blocks.Add(new TextBlock((warnings.Count == 0 ? "No limits of the data are known. " : string.Empty) +
            "An event that does not appear in this report was not found in the searched logs; it can still have happened.", TextStyle.Muted));

        AddFindings(blocks, content);
        AddTransaction(blocks, content);
        if (content.Map is { Nodes.Count: > 0 } map)
        {
            blocks.Add(new HeadingBlock("Service map"));
            blocks.Add(new FigureBlock(ReportCharts.Map(map, content.MapPositions.Count == map.Nodes.Count ? content.MapPositions : GraphLayout.All[0].Arrange(map)),
                "Calls, failed calls (✕) and typical latency per connection. Dashed connections are inferred from the order of records."));
        }

        if (content.Timeline is { Lanes.Count: > 0 } timeline)
        {
            blocks.Add(new HeadingBlock("Timeline"));
            blocks.Add(new FigureBlock(ReportCharts.Timeline(timeline), $"Records per {DurationText.Humanize(timeline.Interval)}; the red part of a bar is the share of errors."));
        }

        AddBookmarksAndNotes(blocks, content);
        foreach (var table in content.Tables)
        {
            blocks.Add(new HeadingBlock(table.Title));
            blocks.Add(new TableBlock(table.Columns.Select(c => new ReportColumn(c)).ToList(), table.Rows));
            if (table.Rows.Count < table.Total)
            {
                blocks.Add(new TextBlock($"The first {table.Rows.Count:N0} of {table.Total:N0} rows are shown.", TextStyle.Warning));
            }

            if (table.Note is { } note)
            {
                blocks.Add(new TextBlock(note, TextStyle.Muted));
            }
        }

        if (content.MaxRecords > 0 && content.Entries.Count > 0)
        {
            blocks.Add(new HeadingBlock("Records"));
            blocks.Add(Records(content.Entries.OrderBy(e => e.Timestamp ?? DateTimeOffset.MaxValue).Take(content.MaxRecords), content));
            if (content.Entries.Count > content.MaxRecords)
            {
                blocks.Add(new TextBlock($"The first {content.MaxRecords:N0} of {content.Entries.Count:N0} records are shown.", TextStyle.Warning));
            }
        }

        return Masked(content.Title, blocks, masker, now);
    }

    /// <summary>Masks every text of a report in one place, whatever it came from.</summary>
    internal static Report Masked(string title, IEnumerable<ReportBlock> blocks, SensitiveDataMasker masker, DateTimeOffset now)
    {
        return new Report(Masked(title), now, blocks.Select(Mask).ToList());

        string Masked(string text) => masker.Apply(text) ?? string.Empty;

        ReportBlock Mask(ReportBlock block) => block switch
        {
            HeadingBlock h => h with { Text = Masked(h.Text) },
            TextBlock t => t with { Text = Masked(t.Text) },
            TableBlock t => t with { Rows = t.Rows.Select(r => (IReadOnlyList<string>)r.Select((v, i) => masker.ApplyToValue(v, t.Columns[i].Name) as string ?? string.Empty).ToList()).ToList() },
            FigureBlock f => f with
            {
                Caption = Masked(f.Caption),
                Drawing = f.Drawing with { Shapes = f.Drawing.Shapes.Select(s => s is LabelShape l ? l with { Text = Masked(l.Text) } : s).ToList() },
            },
            _ => block,
        };
    }

    private static void AddFindings(List<ReportBlock> blocks, ReportContent content)
    {
        if (content.Findings is not { } findings)
        {
            return;
        }

        blocks.Add(new HeadingBlock("Findings"));
        if (findings.Count == 0)
        {
            blocks.Add(new TextBlock("No findings were selected."));
            return;
        }

        blocks.Add(new TextBlock("Observed: the records say this directly. Statistical: a number is unusual, which can have harmless reasons. " +
                                 "Suspected cause: an explanation that fits the records but is not proven.", TextStyle.Muted));
        foreach (var finding in findings)
        {
            blocks.Add(new HeadingBlock(finding.Title, 2));
            blocks.Add(new TextBlock($"{finding.Severity} · {Basis(finding.Basis)} · {finding.DetectorName}" + (finding.Start is { } start ? $" · {Time(start)}" : string.Empty), TextStyle.Strong));
            if (finding.Description.Length > 0)
            {
                blocks.Add(new TextBlock(finding.Description));
            }

            if (finding.Evidence.Count > 0)
            {
                blocks.Add(Records(finding.Evidence.Take(MaxEvidence), content));
                if (finding.EvidenceCount > MaxEvidence)
                {
                    blocks.Add(new TextBlock($"{MaxEvidence} of {finding.EvidenceCount:N0} records.", TextStyle.Muted));
                }
            }
        }
    }

    private static string Basis(FindingBasis basis) => basis switch
    {
        FindingBasis.Observed => "Observed",
        FindingBasis.Statistical => "Statistical",
        _ => "Suspected cause",
    };

    private static void AddTransaction(List<ReportBlock> blocks, ReportContent content)
    {
        if (content.Transaction is not { } transaction)
        {
            return;
        }

        const int maxRows = 100;
        var trace = TraceBuilder.Build(transaction);
        var diagram = SequenceDiagramBuilder.Build(transaction, trace);
        var services = content.Entries.Select(DetectionInput.ServiceOf).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        blocks.Add(new HeadingBlock($"Transaction {transaction.Id}"));
        blocks.Add(new TextBlock($"{transaction.Confirmed.Count:N0} records of {string.Join(", ", transaction.Services)}; {transaction.ErrorCount:N0} errors" +
                                 (transaction.ObservedDuration is { } d ? $"; {DurationText.Humanize(d)} between the first and the last record." : ".")));
        blocks.AddRange(transaction.Issues.Select(i => i.Message).Concat(trace.Warnings).Distinct().Select(m => new TextBlock(m, TextStyle.Warning)));
        AddFigures(ReportCharts.Waterfall(trace, s => services.FindIndex(n => n.Equals(s, StringComparison.OrdinalIgnoreCase)), maxRows), trace.Rows.Count,
            "Waterfall. Filled bar: the duration is in the logs. Dashed bar: only the time between records is known. Underlined: critical path. ✕: failed.");
        AddFigures(ReportCharts.Sequence(diagram, maxRows), diagram.Messages.Count,
            "Sequence. Filled arrow: the caller waited. Open arrow: it did not, or this is not known. Dashed: return or inferred. ✕: failed.");

        void AddFigures(IEnumerable<Drawing> drawings, int total, string caption)
        {
            var parts = drawings.ToList();
            for (var i = 0; i < parts.Count; i++)
            {
                blocks.Add(new FigureBlock(parts[i], parts.Count == 1 ? caption : $"{caption} Part {i + 1} of {parts.Count}."));
            }

            if (total > maxRows)
            {
                blocks.Add(new TextBlock($"The first {maxRows} of {total:N0} rows are shown.", TextStyle.Warning));
            }
        }
    }

    private static void AddBookmarksAndNotes(List<ReportBlock> blocks, ReportContent content)
    {
        if (content.Bookmarks is { Count: > 0 } bookmarks)
        {
            // A bookmarked record that is loaded is shown in full; the others only with their title.
            blocks.Add(new HeadingBlock("Bookmarked evidence"));
            var loaded = content.Entries.ToLookup(e => (e.SourceId, e.RecordId));
            var found = bookmarks.Where(b => b.Kind == BookmarkKind.Record).Select(b => loaded[(b.SourceId ?? string.Empty, b.Target)].FirstOrDefault()).OfType<LogEntry>().ToList();
            blocks.Add(new TableBlock([new("Kind"), new("Title", 4), new("Comment", 2), new("Bookmarked", 1.4)],
                bookmarks.Select(b => (IReadOnlyList<string>)[b.Kind == BookmarkKind.Record ? "Record" : "Error group", b.Title, b.Comment ?? string.Empty, Time(b.CreatedAt)]).ToList()));
            if (found.Count > 0)
            {
                blocks.Add(Records(found, content));
            }
        }

        if (content.Notes is { Count: > 0 } notes)
        {
            blocks.Add(new HeadingBlock("Investigation notes"));
            foreach (var note in notes.OrderBy(n => n.CreatedAt))
            {
                blocks.Add(new TextBlock(Time(note.UpdatedAt), TextStyle.Strong));
                blocks.Add(new TextBlock(note.Text));
            }
        }
    }

    private static TableBlock Records(IEnumerable<LogEntry> entries, ReportContent content) => new(
        [new("Time", 2), new("Level", 0.9), new("Service", 1.1), new("Message", 4.4), new("Source", 1.3)],
        entries.Select(e => (IReadOnlyList<string>)
            [Time(e.Timestamp) + Corrected(e, content.Clock), e.SeverityText ?? e.Severity.ToString(), e.ServiceName ?? string.Empty,
             Shorten(e.Body) + (e.ExceptionType is null ? string.Empty : $"\n{e.ExceptionType}: {Shorten(e.ExceptionMessage ?? string.Empty)}"), content.SourceName(e.SourceId)]).ToList());

    private static string Corrected(LogEntry entry, RecordClock clock) => clock.CorrectionOf(entry) == TimeSpan.Zero ? string.Empty : $"\ncorrected: {Time(clock.TimeOf(entry))}";

    private static string Shorten(string text) => text.Length <= 600 ? text : text[..600] + "…";

    internal static string Time(DateTimeOffset? time) => time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "no time";
}

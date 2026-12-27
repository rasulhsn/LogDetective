using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Fields;
using LogDetective.Application.Relationships;
using LogDetective.Application.Tracing;
using LogDetective.Application.Visualization;
using LogDetective.Desktop.Converters;
using LogDetective.Domain.Logs;

namespace LogDetective.Desktop.ViewModels.Investigation;

/// <summary>One row of the waterfall.</summary>
public sealed record SpanRow(TraceSpan Span, int SeriesIndex)
{
    public double Indent => Math.Min(Span.Depth, 12) * 14;

    public string Tip => $"{Span.Service}: {Span.Name}\n" +
        Span.Timing switch
        {
            TimingSource.Measured => $"Took {DurationText.Humanize(Span.Duration)} (start and end are in the logs)",
            TimingSource.Reported => $"Took {DurationText.Humanize(Span.Duration)} (reported; placed by the time of its record)",
            _ => $"Records over {DurationText.Humanize(Span.Duration)}. The logs contain no duration.",
        } +
        (Span.SelfTime is { } self && Span.Children.Count > 0 ? $"\nOwn time without the called operations: {DurationText.Humanize(self)}" : string.Empty) +
        (Span.IsParentMissing ? "\nIts parent is not in the loaded records" : string.Empty) +
        (Span.IsCritical ? "\nDetermines the total duration (critical path)" : string.Empty);
}

/// <summary>The waterfall and the sequence diagram of one transaction.</summary>
public sealed partial class TraceViewModel : ObservableObject
{
    [ObservableProperty] private IReadOnlyList<SpanRow> rows = [];
    [ObservableProperty] private IReadOnlyList<string> warnings = [];
    [ObservableProperty] private DateTimeOffset start;
    [ObservableProperty] private DateTimeOffset end;

    /// <summary>Visible part of the time axis.</summary>
    [ObservableProperty] private DateTimeOffset from;
    [ObservableProperty] private DateTimeOffset to;

    [ObservableProperty] private SpanRow? selectedRow;
    [ObservableProperty] private SequenceDiagram? diagram;
    [ObservableProperty] private string summary = string.Empty;

    /// <summary>Raised when the user picks a row.</summary>
    public event EventHandler<LogEntry>? EntrySelected;

    /// <param name="seriesOf">Fixed colour number of each service, so that a service looks the same in every trace.</param>
    public void Show(Transaction? transaction, Func<string, int> seriesOf)
    {
        SelectedRow = null;
        if (transaction is null)
        {
            Rows = [];
            Warnings = [];
            Diagram = null;
            Summary = string.Empty;
            return;
        }

        var trace = TraceBuilder.Build(transaction);
        var edge = trace.Duration / 6; // room for the labels
        Start = trace.Start;
        End = trace.End + (edge > TimeSpan.Zero ? edge : TimeSpan.FromMilliseconds(1));
        From = Start;
        To = End;
        Rows = trace.Rows.Select(s => new SpanRow(s, seriesOf(s.Service))).ToList();
        Warnings = trace.Warnings;
        Diagram = SequenceDiagramBuilder.Build(transaction, trace);
        Summary = $"{CountedConverter.Of(transaction.Services.Count, "service")} · {CountedConverter.Of(transaction.Confirmed.Count, "record")} · {DurationText.Humanize(trace.Duration)} between the first and last observation" +
                  (transaction.ErrorCount > 0 ? $" · ✕ {CountedConverter.Of(transaction.ErrorCount, "error")}" : string.Empty) +
                  (transaction.Inferred.Count > 0 ? $" · {transaction.Inferred.Count} records of other operations may be related" : string.Empty);
    }

    /// <summary>Selects the row that contains a record, without reporting it as a choice of the user.</summary>
    public void Follow(LogEntry? entry)
    {
        if (entry is null || SelectedRow?.Span.Entries.Contains(entry) != true)
        {
            _following = true;
            SelectedRow = entry is null ? null : Rows.FirstOrDefault(r => r.Span.Entries.Contains(entry));
            _following = false;
        }
    }

    private bool _following;

    partial void OnSelectedRowChanged(SpanRow? value)
    {
        if (!_following && value is not null)
        {
            EntrySelected?.Invoke(this, value.Span.Entries.FirstOrDefault(e => e.Severity >= LogSeverity.Error && e.Severity != LogSeverity.Unknown) ?? value.Span.Entries[0]);
        }
    }
}

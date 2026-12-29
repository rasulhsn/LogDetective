using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Ldql.Semantics;
using LogDetective.Application.Masking;
using LogDetective.Application.Reporting;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Investigation;
using LogDetective.Desktop.ViewModels.Quality;
using LogDetective.Domain.Analysis;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Collects what the other pages show into an HTML or PDF report.</summary>
public sealed partial class ReportViewModel(
    WorkspaceSession session, ResultsStore results, InvestigationViewModel investigation, ClockAnalysisViewModel clocks, FindingsViewModel findings, QualityStore quality, QueryViewModel query, PatternsViewModel patterns,
    SettingsState settings, IDialogService dialogs, IReportFonts fonts, TimeProvider time, ILogger<ReportViewModel> logger) : ObservableObject, INavigationAware
{
    private const int MaxTableRows = 500;
    private const int MaxRecordsAllowed = 5000;

    [ObservableProperty] private string title = "Investigation report";
    [ObservableProperty] private string summary = string.Empty;
    [ObservableProperty] private bool includeFindings = true;
    [ObservableProperty] private bool includeTransaction = true;
    [ObservableProperty] private bool includeMap = true;
    [ObservableProperty] private bool includeTimeline = true;
    [ObservableProperty] private bool includeClocks = true;
    [ObservableProperty] private bool includeQuality = true;
    [ObservableProperty] private bool includeBookmarks = true;
    [ObservableProperty] private bool includeNotes = true;
    [ObservableProperty] private bool includeQuery;
    [ObservableProperty] private bool includePatterns;
    [ObservableProperty] private bool includeRecords;
    [ObservableProperty] private int maxRecords = 200;

    /// <summary>On by default: a report is made to be passed on, whatever the setting for the screen is.</summary>
    [ObservableProperty] private bool maskSensitive = true;

    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind = StatusKind.Neutral;

    public string FindingsText => $"Findings marked for the report ({findings.AllFindings.Count(f => f.IsIncluded):N0})";

    public string TransactionText => investigation.SelectedTransaction is { } t ? $"Selected transaction with waterfall and sequence: {t.Id}" : "Selected transaction with waterfall and sequence (none is selected)";

    public string ClocksText => $"Clock analysis ({clocks.ClocksWithIssues:N0} with a possible problem)";

    public string QualityText => quality.Analysis is { } analysis ? $"Log quality ({analysis.Scope.Description})" : "Log quality (nothing is analyzed yet)";

    public string BookmarksText => $"Bookmarks ({session.Bookmarks.Count:N0})";

    public string NotesText => $"Investigation notes ({session.Notes.Count:N0})";

    public string QueryText => $"Result of the LDQL query ({query.Rows.Count:N0} rows)";

    public string PatternsText => $"Result of the pattern search ({patterns.Matches.Count:N0} sequences)";

    public string RecordsText => $"Loaded records ({results.Entries.Count:N0}), at most";

    public void OnNavigatedTo() => _ = PrepareAsync();

    /// <summary>The report uses the analyses of the other pages; they run first when they are out of date.</summary>
    private async Task PrepareAsync()
    {
        if (results.Entries.Count > 0)
        {
            await investigation.EnsureAnalyzedAsync();
            await findings.EnsureAnalyzedAsync();
            if (IncludeClocks)
            {
                await clocks.EnsureAnalyzedAsync();
            }
        }

        foreach (var name in new[] { nameof(FindingsText), nameof(TransactionText), nameof(ClocksText), nameof(QualityText), nameof(BookmarksText), nameof(NotesText), nameof(QueryText), nameof(PatternsText), nameof(RecordsText) })
        {
            OnPropertyChanged(name);
        }
    }

    [RelayCommand] private Task SaveHtmlAsync(CancellationToken cancellationToken) => SaveAsync("HTML page (*.html)|*.html", ".html", (r, s, ct) => HtmlReportWriter.WriteAsync(r, s, ct), cancellationToken);

    [RelayCommand]
    private Task SavePdfAsync(CancellationToken cancellationToken) => SaveAsync("PDF document (*.pdf)|*.pdf", ".pdf", (r, s, ct) =>
    {
        new PdfReportWriter(fonts).Write(r, s, ct);
        return Task.CompletedTask;
    }, cancellationToken);

    [RelayCommand]
    private void Cancel()
    {
        SaveHtmlCommand.Cancel();
        SavePdfCommand.Cancel();
    }

    private async Task SaveAsync(string filter, string extension, Func<Report, Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        if (IsRunning)
        {
            return;
        }

        if (!MaskSensitive && settings.Current.WarnBeforeSensitiveExport &&
            !dialogs.Confirm("Save report", "Masking is switched off for this report. It can contain passwords, tokens or personal data from the logs. Save it anyway?"))
        {
            return;
        }

        var name = string.Join("_", $"{Title.Trim()} {time.GetLocalNow():yyyy-MM-dd}".Split(Path.GetInvalidFileNameChars()));
        if (dialogs.SaveFile("Save report", filter, name + extension) is not { } path)
        {
            return;
        }

        IsRunning = true;
        SetStatus("Creating the report…", StatusKind.Running);
        try
        {
            await PrepareAsync();
            var content = Collect();
            var masker = new SensitiveDataMasker();
            var masking = settings.Current.Masking;
            masker.Configure(masking with { IsEnabled = MaskSensitive || masking.IsEnabled });
            await Task.Run(async () =>
            {
                // Complete in memory first, so a failure or cancellation never leaves half a report or destroys an old one.
                using var file = new MemoryStream();
                await write(ReportBuilder.Build(content, masker, time.GetUtcNow()), file, cancellationToken);
                await File.WriteAllBytesAsync(path, file.ToArray(), cancellationToken);
            }, cancellationToken);
            SetStatus($"Saved: {path}" + (MaskSensitive ? " Automatic masking cannot find every sensitive value; look through the report before you share it." : string.Empty), StatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetStatus("The report was cancelled.", StatusKind.Warning);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Report failed");
            SetStatus($"The report was not saved. {ex.Message}", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private ReportContent Collect()
    {
        var entries = results.Entries.ToArray();
        var used = entries.Select(e => e.SourceId).ToHashSet();
        var tables = new List<ReportTable>();
        if (IncludeClocks && clocks.Clocks.Count > 1)
        {
            tables.Add(new ReportTable("Clock analysis", ["Clock", "Estimated offset", "Possible range", "Evidence", "Samples", "Correction in use"],
                clocks.Clocks.Select(c => (IReadOnlyList<string>)[c.Result.Origin, c.Offset, c.Range, c.Evidence, c.Samples, clocks.IsCorrecting ? c.Correction : "—"]).ToList(),
                clocks.Clocks.Count, "Offsets are estimates from related records. They describe differences between clocks and do not say which clock is right."));
            if (clocks.Findings.Count > 0)
            {
                tables.Add(new ReportTable("Clocks and timestamps", ["Finding", "Evidence", "Explanation"],
                    clocks.Findings.Take(MaxTableRows).Select(f => (IReadOnlyList<string>)[f.Finding.Title, f.Finding.Evidence.ToString(), f.Finding.Explanation]).ToList(), clocks.Findings.Count));
            }
        }

        if (IncludeQuality && quality is { Analysis: { } analysis, IsPreview: false })
        {
            tables.AddRange(QualityReportBuilder.Tables(analysis, MaxTableRows));
        }

        if (IncludeQuery && query.Rows.Count > 0)
        {
            tables.Add(new ReportTable("LDQL result", query.Columns.Select(c => c.Name).ToList(),
                query.Rows.Take(MaxTableRows).Select(r => (IReadOnlyList<string>)r.Values.Select(v => Values.ToText(v) ?? string.Empty).ToList()).ToList(), query.Rows.Count, "Query: " + query.ResultText));
        }

        if (IncludePatterns && patterns.Matches.Count > 0)
        {
            tables.Add(new ReportTable("Sequences", ["Result", "Process", "Steps", "Not observed", "Start"],
                patterns.Matches.Take(MaxTableRows).Select(m => (IReadOnlyList<string>)[m.Outcome, m.Key, m.Steps, m.Missing, m.Match.Start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff")]).ToList(),
                patterns.Matches.Count, "\"Not observed\" means that the event is not in the searched logs."));
        }

        return new ReportContent
        {
            Title = string.IsNullOrWhiteSpace(Title) ? "Investigation report" : Title.Trim(),
            WorkspaceName = session.Workspace.Name,
            Summary = Summary,
            Entries = entries,
            Sources = session.Sources.Where(s => used.Contains(s.Id)).Select(s => s.Source.Name).ToList(),
            Warnings =
            [
                .. results.Accuracy is ResultAccuracy.Partial ? [results.AccuracyReason ?? "The search was not completed; records are missing."] : Array.Empty<string>(),
                .. investigation.Notes, .. findings.Notes,
                .. IncludeQuery ? query.Problems.Select(p => $"LDQL result: {p}") : [], .. IncludePatterns ? patterns.Problems.Select(p => $"Pattern search: {p}") : [],
            ],
            Findings = IncludeFindings ? findings.AllFindings.Where(f => f.IsIncluded).Select(f => f.Finding).ToList() : null,
            Transaction = IncludeTransaction ? investigation.SelectedTransaction?.Transaction : null,
            Map = IncludeMap ? investigation.Map.Map : null,
            MapPositions = investigation.Map.Positions,
            Timeline = IncludeTimeline ? investigation.Timeline.Timeline : null,
            Bookmarks = IncludeBookmarks ? session.Bookmarks.ToList() : null,
            Notes = IncludeNotes ? session.Notes.ToList() : null,
            Tables = tables,
            MaxRecords = IncludeRecords ? Math.Clamp(MaxRecords, 1, MaxRecordsAllowed) : 0,
            SourceName = SourceNameConverter.NameOf,
            Clock = session.Clock,
        };
    }

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}

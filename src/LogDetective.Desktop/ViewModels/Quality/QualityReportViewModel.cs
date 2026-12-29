using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Export;
using LogDetective.Application.Masking;
using LogDetective.Application.Quality;
using LogDetective.Application.Reporting;
using LogDetective.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>Writes the current result to a file: as a report for people, or as data for other programs.</summary>
public sealed partial class QualityReportViewModel(
    QualityStore store, QualityFindingsViewModel findings, VolumeViewModel volume, QualityCompareViewModel compare, WorkspaceSession session, SensitiveDataMasker masker,
    IDialogService dialogs, IReportFonts fonts, TimeProvider time, ILogger<QualityReportViewModel> logger) : ObservableObject
{
    [ObservableProperty] private bool isOpen;
    [ObservableProperty] private string title = "Log quality report";
    [ObservableProperty] private string summary = string.Empty;
    [ObservableProperty] private int maxEvidence = 3;
    [ObservableProperty] private bool includeExamples = true;
    [ObservableProperty] private bool includeCost = true;
    [ObservableProperty] private bool includeComparison = true;
    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private StatusKind statusKind;

    public IReadOnlyList<int> EvidenceCounts { get; } = [0, 1, 3, 5, 10, 30];

    public bool HasCost => volume.Estimate is not null;

    public bool HasComparison => compare.Comparison is not null;

    partial void OnIsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(HasCost));
        OnPropertyChanged(nameof(HasComparison));
        Status = string.Empty;
    }

    [RelayCommand] private void Toggle() => IsOpen = !IsOpen;

    [RelayCommand] private void Close() => IsOpen = false;

    [RelayCommand]
    private Task SaveHtmlAsync(CancellationToken cancellationToken) =>
        SaveAsync("HTML page (*.html)|*.html", ".html", (analysis, stream, ct) => HtmlReportWriter.WriteAsync(Report(analysis), stream, ct), cancellationToken);

    [RelayCommand]
    private Task SavePdfAsync(CancellationToken cancellationToken) => SaveAsync("PDF document (*.pdf)|*.pdf", ".pdf", (analysis, stream, ct) =>
    {
        new PdfReportWriter(fonts).Write(Report(analysis), stream, ct);
        return Task.CompletedTask;
    }, cancellationToken);

    [RelayCommand]
    private Task SaveJsonAsync(CancellationToken cancellationToken) =>
        SaveAsync("JSON (*.json)|*.json", ".json", (analysis, stream, ct) => QualityExport.WriteJsonAsync(analysis, store.Rules, time.GetUtcNow(), stream, ct), cancellationToken);

    /// <summary>The rows of the findings list with its filter.</summary>
    [RelayCommand]
    private Task SaveCsvAsync(CancellationToken cancellationToken)
    {
        var shown = findings.Rows.Select(r => r.Outcome).ToList();
        return SaveAsync("CSV (*.csv)|*.csv", ".csv", (analysis, stream, ct) =>
            QualityExport.WriteCsvAsync(analysis, shown.Count > 0 ? shown : analysis.Findings, store.Rules, SourceNameConverter.NameOf, stream, ct), cancellationToken);
    }

    [RelayCommand]
    private void Cancel()
    {
        foreach (var command in new[] { SaveHtmlCommand, SavePdfCommand, SaveJsonCommand, SaveCsvCommand })
        {
            command.Cancel();
        }
    }

    private Report Report(QualityAnalysis analysis) => QualityReportBuilder.Build(new QualityReportContent
    {
        Title = string.IsNullOrWhiteSpace(Title) ? "Log quality report" : Title.Trim(), WorkspaceName = session.Workspace.Name, Summary = Summary, Analysis = analysis, Rules = store.Rules,
        MaxEvidence = MaxEvidence, IncludeExamples = IncludeExamples, Cost = IncludeCost ? volume.Estimate : null, Comparison = IncludeComparison ? compare.Comparison : null, SourceName = SourceNameConverter.NameOf,
    }, masker, time.GetUtcNow());

    private async Task SaveAsync(string filter, string extension, Func<QualityAnalysis, Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        if (IsRunning)
        {
            return;
        }

        if (store.Analysis is not { } analysis)
        {
            SetStatus("There is no result to save. Run an analysis first.", StatusKind.Warning);
            return;
        }

        var name = string.Join("_", $"{(string.IsNullOrWhiteSpace(Title) ? "Log quality report" : Title.Trim())} {time.GetLocalNow():yyyy-MM-dd}".Split(Path.GetInvalidFileNameChars()));
        if (dialogs.SaveFile("Save log quality result", filter, name + extension) is not { } path)
        {
            return;
        }

        IsRunning = true;
        SetStatus("Writing the file…", StatusKind.Running);
        try
        {
            await Task.Run(async () =>
            {
                // Complete in memory first, so a failure or cancellation never leaves half a file or destroys an old one.
                using var file = new MemoryStream();
                await write(analysis, file, cancellationToken);
                await File.WriteAllBytesAsync(path, file.ToArray(), cancellationToken);
            }, cancellationToken);
            SetStatus($"Saved: {path} Automatic masking cannot find every confidential value; look through the file before you share it.", StatusKind.Success);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Cancelled. Nothing was saved.", StatusKind.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Not saved. {ex.Message}", StatusKind.Error);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Quality report failed");
            SetStatus("Not saved. Details are in the diagnostic log.", StatusKind.Error);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void SetStatus(string message, StatusKind kind)
    {
        Status = message;
        StatusKind = kind;
    }
}

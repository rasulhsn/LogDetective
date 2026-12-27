using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Analytics;
using LogDetective.Application.ErrorAnalysis;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;
using LogDetective.Domain.Errors;

namespace LogDetective.Desktop.ViewModels;

/// <summary>One column of the volume chart. Heights are in pixels of the chart area.</summary>
public sealed record VolumeBar(string ToolTip, double TotalHeight, double ErrorHeight, double WarningHeight)
{
    public double OtherHeight => Math.Max(0, TotalHeight - ErrorHeight - WarningHeight);
}

/// <summary>A labelled horizontal bar.</summary>
public sealed record ShareBar(string Name, long Count, string ShareText, double Width);

/// <summary>Statistics over the current explorer results (section 18), always labelled with their accuracy (FR-084).</summary>
public sealed partial class AnalyticsViewModel(
    ResultsStore results,
    ErrorAnalysisOptions errorOptions,
    NavigationService navigation) : ObservableObject, INavigationAware
{
    public const double ChartHeight = 160;
    private const double ShareBarWidth = 220;

    private int _analyzedVersion = -1;
    private int _analyzedCount = -1;

    public ObservableCollection<VolumeBar> Volume { get; } = [];

    public ObservableCollection<ShareBar> Severities { get; } = [];

    public ObservableCollection<ShareBar> Services { get; } = [];

    public ObservableCollection<ShareBar> Hosts { get; } = [];

    public ObservableCollection<ShareBar> Sources { get; } = [];

    public ObservableCollection<ErrorGroup> TopErrors { get; } = [];

    [ObservableProperty]
    private bool isAnalyzing;

    [ObservableProperty]
    private bool hasData;

    [ObservableProperty]
    private string summary = "Run a search in the Log Explorer; its results are summarised here.";

    [ObservableProperty]
    private string accuracyText = string.Empty;

    [ObservableProperty]
    private bool isPartial;

    [ObservableProperty]
    private string volumeCaption = string.Empty;

    [ObservableProperty]
    private string? rangeStart;

    [ObservableProperty]
    private string? rangeEnd;

    [ObservableProperty]
    private string peakText = string.Empty;

    public void OnNavigatedTo()
    {
        if (results.Version != _analyzedVersion || results.Entries.Count != _analyzedCount)
        {
            RefreshCommand.Execute(null);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var snapshot = results.Entries.ToArray();
        _analyzedVersion = results.Version;
        _analyzedCount = snapshot.Length;
        IsAnalyzing = true;
        try
        {
            var report = await Task.Run(() => ResultAnalytics.Compute(snapshot, maxBuckets: 80, topCount: 10, errorOptions));
            Apply(report);
            IsPartial = results.Accuracy != ResultAccuracy.ExactLocal || results.IsLiveTail;
            AccuracyText = results.IsLiveTail
                ? $"Live tail: a moving window of the {snapshot.Length:N0} records received, not a complete history."
                : results.Accuracy == ResultAccuracy.ExactLocal
                    ? $"Exact for the {snapshot.Length:N0} records in the current results."
                    : $"Partial: {results.AccuracyReason ?? "the results are incomplete."} Figures cover the {snapshot.Length:N0} records received.";
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    [RelayCommand]
    private void OpenErrorGroup(ErrorGroup? group)
    {
        if (group is not null)
        {
            navigation.NavigateTo<ErrorAnalysisViewModel>().SelectFingerprint(group.Fingerprint);
        }
    }

    private void Apply(AnalyticsReport report)
    {
        HasData = report.TotalRecords > 0;
        var parts = new List<string> { $"{report.TotalRecords:N0} records", $"{report.ErrorRecords:N0} errors" };
        if (report.RecordsWithoutTimestamp > 0)
        {
            parts.Add($"{report.RecordsWithoutTimestamp:N0} without a timestamp (not in the chart)");
        }

        if (report.MalformedRecords > 0)
        {
            parts.Add($"{report.MalformedRecords:N0} malformed");
        }

        Summary = string.Join(" · ", parts);

        Volume.Clear();
        var max = report.Volume.Count == 0 ? 0 : report.Volume.Max(b => b.Total);
        foreach (var bucket in report.Volume)
        {
            double Scale(long value) => max == 0 ? 0 : Math.Max(value > 0 ? 1 : 0, value * ChartHeight / max);
            var local = bucket.Start.ToLocalTime();
            Volume.Add(new VolumeBar(
                $"{local:yyyy-MM-dd HH:mm:ss}  (+{Describe(report.BucketSize)})\n{bucket.Total:N0} records · {bucket.Errors:N0} errors · {bucket.Warnings:N0} warnings",
                Scale(bucket.Total), Scale(bucket.Errors), Scale(bucket.Warnings)));
        }

        VolumeCaption = report.Volume.Count == 0
            ? "No timestamped records."
            : $"Records per {Describe(report.BucketSize)} (local time). Red: errors, amber: warnings.";
        RangeStart = report.First?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
        RangeEnd = report.Last?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
        var peak = report.Volume.OrderByDescending(b => b.Errors).FirstOrDefault();
        PeakText = peak is { Errors: > 0 }
            ? $"Most errors: {peak.Errors:N0} at {peak.Start.ToLocalTime():yyyy-MM-dd HH:mm}"
            : string.Empty;

        Fill(Severities, report.Severities, n => n);
        Fill(Services, report.Services, n => n);
        Fill(Hosts, report.Hosts, n => n);
        Fill(Sources, report.Sources, SourceNameConverter.NameOf);

        TopErrors.Clear();
        foreach (var group in report.TopErrors)
        {
            TopErrors.Add(group);
        }
    }

    private static void Fill(ObservableCollection<ShareBar> target, IReadOnlyList<CountItem> items, Func<string, string> name)
    {
        target.Clear();
        var max = items.Count == 0 ? 0 : items.Max(i => i.Count);
        foreach (var item in items)
        {
            target.Add(new ShareBar(name(item.Name), item.Count, item.Share.ToString("P1", CultureInfo.CurrentCulture),
                max == 0 ? 0 : Math.Max(2, item.Count * ShareBarWidth / max)));
        }
    }

    private static string Describe(TimeSpan span) => span switch
    {
        { TotalDays: >= 1 } => span.TotalDays == 1 ? "day" : $"{span.TotalDays:0.#} days",
        { TotalHours: >= 1 } => span.TotalHours == 1 ? "hour" : $"{span.TotalHours:0.#} hours",
        { TotalMinutes: >= 1 } => span.TotalMinutes == 1 ? "minute" : $"{span.TotalMinutes:0.#} minutes",
        _ => span.TotalSeconds == 1 ? "second" : $"{span.TotalSeconds:0.#} seconds",
    };
}

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Analytics;
using LogDetective.Application.ErrorAnalysis;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Analysis;

namespace LogDetective.Desktop.ViewModels;

public sealed record ComparisonRow(string Label, string A, string B);

/// <summary>Compares two sources within the current results (section 18): volume, levels and error groups.</summary>
public sealed partial class ComparisonViewModel(
    ResultsStore results,
    ErrorAnalysisOptions errorOptions,
    NavigationService navigation) : ObservableObject, INavigationAware
{
    private readonly LatestResult _latest = new();
    private bool _suppress;

    public ObservableCollection<OptionItem> SourceOptions { get; } = [];

    public ObservableCollection<ComparisonRow> Rows { get; } = [];

    public ObservableCollection<ErrorGroupComparison> OnlyInA { get; } = [];

    public ObservableCollection<ErrorGroupComparison> OnlyInB { get; } = [];

    public ObservableCollection<ErrorGroupComparison> InBoth { get; } = [];

    public ObservableCollection<string> Warnings { get; } = [];

    [ObservableProperty]
    private OptionItem? sourceA;

    [ObservableProperty]
    private OptionItem? sourceB;

    [ObservableProperty]
    private bool hasResult;

    [ObservableProperty]
    private bool isComparing;

    [ObservableProperty]
    private string nameA = "A";

    [ObservableProperty]
    private string nameB = "B";

    [ObservableProperty]
    private string message = "Search two or more sources in the Log Explorer, then compare them here.";

    public void OnNavigatedTo()
    {
        var ids = results.Entries.Select(e => e.SourceId).Distinct(StringComparer.Ordinal).ToList();
        var previousA = SourceA?.Key;
        var previousB = SourceB?.Key;
        _suppress = true;
        SourceOptions.Clear();
        foreach (var id in ids.OrderBy(SourceNameConverter.NameOf, StringComparer.CurrentCultureIgnoreCase))
        {
            SourceOptions.Add(new OptionItem(id, SourceNameConverter.NameOf(id)));
        }

        SourceA = SourceOptions.FirstOrDefault(o => o.Key == previousA) ?? SourceOptions.ElementAtOrDefault(0);
        SourceB = SourceOptions.FirstOrDefault(o => o.Key == previousB && o.Key != SourceA?.Key) ?? SourceOptions.FirstOrDefault(o => o.Key != SourceA?.Key);
        _suppress = false;

        if (SourceOptions.Count < 2)
        {
            HasResult = false;
            Message = SourceOptions.Count == 0
                ? "There are no results yet. Search two or more sources in the Log Explorer, then compare them here."
                : "The current results come from one source only. Select two or more sources in the Log Explorer and search again.";
            return;
        }

        CompareCommand.Execute(null);
    }

    [RelayCommand]
    private void Swap()
    {
        _suppress = true;
        (SourceA, SourceB) = (SourceB, SourceA);
        _suppress = false;
        CompareIfReady();
    }

    partial void OnSourceAChanged(OptionItem? value) => CompareIfReady();

    partial void OnSourceBChanged(OptionItem? value) => CompareIfReady();

    private void CompareIfReady()
    {
        if (!_suppress && SourceA is not null && SourceB is not null && SourceOptions.Count >= 2)
        {
            CompareCommand.Execute(null);
        }
    }

    /// <summary>The sources can be changed while a comparison is running; only the newest one is shown.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CompareAsync()
    {
        if (SourceA is not { } a || SourceB is not { } b)
        {
            return;
        }

        IsComparing = true;
        var snapshot = results.Entries.ToArray();
        await _latest.ShowAsync(
            () => a.Key == b.Key ? null : ResultAnalytics.Compare(snapshot, a.Key, b.Key, errorOptions),
            comparison =>
            {
                IsComparing = false;
                HasResult = comparison is not null;
                if (comparison is null)
                {
                    Message = "Choose two different sources.";
                    return;
                }

                NameA = a.DisplayName;
                NameB = b.DisplayName;
                Apply(comparison);
            });
    }

    [RelayCommand]
    private void OpenGroup(ErrorGroupComparison? group)
    {
        if (group is not null)
        {
            navigation.NavigateTo<ErrorAnalysisViewModel>().SelectFingerprint(group.Fingerprint);
        }
    }

    private void Apply(SourceComparison c)
    {
        Rows.Clear();
        Rows.Add(new ComparisonRow("Records", c.A.Records.ToString("N0", CultureInfo.CurrentCulture), c.B.Records.ToString("N0", CultureInfo.CurrentCulture)));
        Rows.Add(new ComparisonRow("First record (UTC)", Utc(c.A.First), Utc(c.B.First)));
        Rows.Add(new ComparisonRow("Last record (UTC)", Utc(c.A.Last), Utc(c.B.Last)));
        Rows.Add(new ComparisonRow("Error groups", (c.OnlyInA.Count + c.InBoth.Count).ToString("N0", CultureInfo.CurrentCulture),
            (c.OnlyInB.Count + c.InBoth.Count).ToString("N0", CultureInfo.CurrentCulture)));
        foreach (var level in c.A.Severities.Select(s => s.Name).Union(c.B.Severities.Select(s => s.Name)))
        {
            var countA = c.A.Severities.FirstOrDefault(s => s.Name == level)?.Count ?? 0;
            var countB = c.B.Severities.FirstOrDefault(s => s.Name == level)?.Count ?? 0;
            Rows.Add(new ComparisonRow("  " + level, Ratio(countA, c.A.Records), Ratio(countB, c.B.Records)));
        }

        Replace(OnlyInA, c.OnlyInA);
        Replace(OnlyInB, c.OnlyInB);
        Replace(InBoth, c.InBoth);

        Warnings.Clear();
        if (results.IsLiveTail)
        {
            Warnings.Add("These are live-tail results: a moving window, not a complete history.");
        }
        else if (results.Accuracy != ResultAccuracy.ExactLocal)
        {
            Warnings.Add($"Partial results: {results.AccuracyReason ?? "the result set is incomplete."} An error that seems to exist in only one source may simply not have been loaded from the other.");
        }

        if (c.OverlapFrom is null)
        {
            Warnings.Add("The two sources do not cover a common time range, so their counts are not directly comparable.");
        }
        else if (c.A.First != c.B.First || c.A.Last != c.B.Last)
        {
            Warnings.Add($"Coverage differs. Both sources have records from {Utc(c.OverlapFrom)} to {Utc(c.OverlapTo)} UTC; outside that window only one of them does.");
        }

        Message = string.Empty;
    }

    private static string Ratio(long count, long total) =>
        total == 0 ? "0" : $"{count.ToString("N0", CultureInfo.CurrentCulture)}  ({((double)count / total).ToString("P1", CultureInfo.CurrentCulture)})";

    private static string Utc(DateTimeOffset? value) =>
        value?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "—";

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}

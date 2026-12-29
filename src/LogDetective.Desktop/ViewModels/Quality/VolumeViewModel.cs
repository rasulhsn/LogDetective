using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Quality;
using LogDetective.Desktop.Controls;
using LogDetective.Desktop.Controls.Charts;
using LogDetective.Desktop.Converters;
using LogDetective.Desktop.Services;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

/// <summary>A message template that can be chosen for the estimate of the saving.</summary>
public sealed partial class TemplateRow(TemplateVolume template) : ObservableObject
{
    public TemplateVolume Template => template;

    public string Text => template.Text;

    public long Records => template.Records;

    public long Bytes => template.Bytes;

    public string Size => ByteText.Format(template.Bytes);

    public string Share => QualityFormat.Percent(template.Share);

    public string Level => template.Level.ToString();

    public string Services => string.Join(", ", template.Services);

    /// <summary>In the minute with the most records of this template.</summary>
    public long BusiestMinute => template.BusiestMinute;

    [ObservableProperty] private bool isSelected;
}

/// <summary>What the logs consist of, what repeats, and what it costs with the prices of the user.</summary>
public sealed partial class VolumeViewModel : QualitySectionViewModel
{
    private const string ByRecords = "Records";
    private const string BySize = "Size";

    private readonly WorkspaceSession _session;
    private readonly Debounce _typing = new(TimeSpan.FromMilliseconds(250));
    private bool _isLoading;

    public VolumeViewModel(QualityStore store, WorkspaceSession session) : base(store)
    {
        _session = session;
        session.WorkspaceSwitched += (_, _) => LoadPrices();
        LoadPrices();
    }

    public override QualitySection Section => QualitySection.Volume;

    public override string Title => "Volume & Noise";

    public override string Icon => Icons.Sliders;

    public override string Hint => "Size, repetition and cost";

    public IReadOnlyList<string> Measures { get; } = [ByRecords, BySize];

    [ObservableProperty] private string measure = ByRecords;
    [ObservableProperty] private IReadOnlyList<NamedText> sizes = [];
    [ObservableProperty] private IReadOnlyList<BarItem> services = [];
    [ObservableProperty] private IReadOnlyList<BarItem> levels = [];
    [ObservableProperty] private IReadOnlyList<BarItem> sources = [];
    [ObservableProperty] private string templatesNote = string.Empty;
    [ObservableProperty] private bool hasNoTemplates;

    public BatchObservableCollection<TemplateRow> Templates { get; } = [];

    public BatchObservableCollection<QualityRuleRow> Findings { get; } = [];

    // ---- Cost --------------------------------------------------------------------------------------------------

    [ObservableProperty] private string currency = "USD";
    [ObservableProperty] private string ingestPrice = string.Empty;
    [ObservableProperty] private string storagePrice = string.Empty;
    [ObservableProperty] private string retentionDays = "30";
    [ObservableProperty] private string storedPercent = "100";
    [ObservableProperty] private string removedPercent = "100";
    [ObservableProperty] private CostEstimate? estimate;
    [ObservableProperty] private string? costProblem;
    [ObservableProperty] private string totalText = string.Empty;
    [ObservableProperty] private string? savingText;

    protected override void Show(QualityAnalysis analysis)
    {
        var volume = analysis.Volume;
        var exact = volume.IsEstimated ? "≈ " : string.Empty;
        Sizes =
        [
            new("Records", volume.Records.ToString("N0")), new("Size", exact + ByteText.Format(volume.Bytes)), new("Average record", exact + ByteText.Format((long)volume.Average)),
            new("Median", exact + ByteText.Format(volume.Median)), new("95 % are below", exact + ByteText.Format(volume.P95)), new("99 % are below", exact + ByteText.Format(volume.P99)),
            new("Largest", exact + ByteText.Format(volume.Largest)),
            new("Repeated records", volume.Comparable == 0 ? "—" : $"{volume.Duplicates:N0} ({QualityFormat.Percent((double)volume.Duplicates / volume.Comparable)})"),
        ];
        var chosen = Templates.Where(t => t.IsSelected).Select(t => t.Text).ToHashSet();
        foreach (var row in Templates)
        {
            row.PropertyChanged -= OnTemplateChanged;
        }

        var rows = volume.Templates.Select(t => new TemplateRow(t) { IsSelected = chosen.Contains(t.Text) }).ToList();
        rows.ForEach(r => r.PropertyChanged += OnTemplateChanged);
        Templates.ReplaceWith(rows);
        HasNoTemplates = rows.Count == 0;
        TemplatesNote = $"The {rows.Count:N0} most frequent of {CountedConverter.Of(volume.TemplateCount, "message template")}. Parts that vary are replaced by placeholders.";
        Findings.ReplaceWith(analysis.Findings.Where(f => f.Category == QualityCategory.Noise).OrderByDescending(f => f.PointsLost).Select(f => new QualityRuleRow(f, null)));
        ShowBars();
        Calculate();
    }

    partial void OnMeasureChanged(string value) => ShowBars();

    private void ShowBars()
    {
        if (Store.Analysis?.Volume is not { } volume)
        {
            return;
        }

        Services = Bars(volume.Services, n => n);
        Levels = Bars(volume.Levels, n => n);
        Sources = Bars(volume.Sources, SourceNameConverter.NameOf);

        IReadOnlyList<BarItem> Bars(IReadOnlyList<VolumeCount> counts, Func<string, string> name)
        {
            var isSize = Measure == BySize;
            long Of(VolumeCount c) => isSize ? c.Bytes : c.Records;
            var total = Math.Max(1, counts.Sum(Of));
            return counts.OrderByDescending(Of).Take(12).Select(c => new BarItem(name(c.Name), Of(c), $"{(isSize ? ByteText.Format(c.Bytes) : c.Records.ToString("N0"))} · {QualityFormat.Percent((double)Of(c) / total)}")
            {
                Key = c.Name, Detail = $"{CountedConverter.Of(c.Records, "record")}, {ByteText.Format(c.Bytes)}",
            }).ToList();
        }
    }

    private void OnTemplateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Calculate();

    partial void OnCurrencyChanged(string value) => PriceChanged();

    partial void OnIngestPriceChanged(string value) => PriceChanged();

    partial void OnStoragePriceChanged(string value) => PriceChanged();

    partial void OnRetentionDaysChanged(string value) => PriceChanged();

    partial void OnStoredPercentChanged(string value) => PriceChanged();

    partial void OnRemovedPercentChanged(string value) => PriceChanged();

    private void PriceChanged()
    {
        if (!_isLoading)
        {
            _typing.Run(async () =>
            {
                Calculate();
                if (Read() is { } cost && LoggingCostEstimator.Validate(cost) is null && _session.Current is { } workspace && workspace.Quality.Cost != cost)
                {
                    await _session.UpdateAsync(w => w with { Quality = w.Quality with { Cost = cost } });
                }
            });
        }
    }

    private void LoadPrices()
    {
        var cost = _session.Current?.Quality.Cost ?? new LoggingCost();
        _isLoading = true;
        Currency = cost.Currency;
        IngestPrice = Text(cost.IngestPerGigabyte);
        StoragePrice = Text(cost.StoragePerGigabyteMonth);
        RetentionDays = Text(cost.RetentionDays);
        StoredPercent = Text(cost.StoredShare * 100);
        _isLoading = false;
        Calculate();

        static string Text(double value) => value.ToString("0.####", CultureInfo.CurrentCulture);
    }

    /// <summary>Null when a number cannot be read.</summary>
    private LoggingCost? Read() =>
        Number(IngestPrice) is { } ingest && Number(StoragePrice) is { } storage && Number(RetentionDays) is { } days && Number(StoredPercent) is { } stored
            ? new LoggingCost { Currency = Currency.Trim(), IngestPerGigabyte = ingest, StoragePerGigabyteMonth = storage, RetentionDays = days, StoredShare = stored / 100 } : null;

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : null;

    /// <summary>The estimate changes with every price and every chosen template.</summary>
    private void Calculate()
    {
        (Estimate, SavingText) = (null, null);
        if (Store.Analysis is not { } analysis)
        {
            return;
        }

        if (Read() is not { } cost || Number(RemovedPercent) is not { } removed)
        {
            CostProblem = "Enter numbers only.";
            return;
        }

        if (cost is { IngestPerGigabyte: 0, StoragePerGigabyteMonth: 0 })
        {
            CostProblem = "Enter the prices of your provider or of your own servers. No price list is built in, because prices differ by contract and change.";
            return;
        }

        var chosen = Templates.Where(t => t.IsSelected).Select(t => t.Template).ToList();
        (Estimate, CostProblem) = LoggingCostEstimator.Estimate(analysis, cost, chosen, removed / 100);
        if (Estimate is { } result)
        {
            TotalText = $"≈ {Money(result.Total.PerMonth)} per month: {Money(result.Total.IngestPerMonth)} for {result.Total.GigabytesPerMonth:N1} GB taken in, {Money(result.Total.StoragePerMonth)} for {result.Total.StoredGigabytes:N1} GB kept";
            SavingText = result.Saving is { } saving
                ? $"≈ {Money(saving.PerMonth)} per month less without {(chosen.Count == 1 ? "the chosen template" : $"the {chosen.Count} chosen templates")} ({QualityFormat.Percent(result.Total.PerMonth > 0 ? saving.PerMonth / result.Total.PerMonth : 0)})"
                : "Choose templates in the list to see what they cost.";
        }

        string Money(double amount) => $"{amount.ToString(amount < 100 ? "N2" : "N0", CultureInfo.CurrentCulture)} {cost.Currency}";
    }

    [RelayCommand] private void OpenFinding(QualityRuleRow? row) => Store.Open(QualitySection.Findings, new FindingFilter(RuleId: row?.RuleId));

    [RelayCommand]
    private void OpenService(object? key)
    {
        if (key is string service)
        {
            Store.Open(QualitySection.Services, service);
        }
    }
}

using System.IO;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Settings;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Remote;

namespace LogDetective.Desktop.ViewModels;

public sealed partial class SettingsViewModel(
    SettingsState settings, IDataLocations paths, PluginsViewModel plugins, IIndexStorage indexes, RemoteSettingsViewModel remote) : ObservableObject, INavigationAware
{
    public IReadOnlyList<AppTheme> Themes { get; } = Enum.GetValues<AppTheme>();

    public IReadOnlyList<OptionItem> TimestampModes { get; } =
    [
        new(nameof(UnzonedTimestampHandling.AssumeLocal), "Local time of this computer"),
        new(nameof(UnzonedTimestampHandling.AssumeUtc), "UTC"),
    ];

    public IReadOnlyList<TimeRangeOption> TimeRanges { get; } =
        Application.Queries.QueryDefinitionMapper.RelativeRanges.Where(r => r.Key != "custom").Select(r => new TimeRangeOption(r.Key, r.DisplayName)).ToList();

    public string DataDirectory => paths.DataDirectory;

    public string LogsDirectory => paths.LogsDirectory;

    [ObservableProperty] private AppTheme theme;
    [ObservableProperty] private int maxResults;
    [ObservableProperty] private int queryTimeoutSeconds;
    [ObservableProperty] private int maxConcurrentSources;
    [ObservableProperty] private int maxIndexMegabytes;
    [ObservableProperty] private string? indexUsage;
    [ObservableProperty] private string timestampMode = nameof(UnzonedTimestampHandling.AssumeLocal);
    [ObservableProperty] private string defaultTimeRange = "all";
    [ObservableProperty] private bool warnBeforeSensitiveExport;
    [ObservableProperty] private string? message;
    [ObservableProperty] private StatusKind statusKind;

    public MaskingSettingsViewModel Masking { get; } = new();

    public PluginsViewModel Plugins => plugins;

    public RemoteSettingsViewModel Remote => remote;

    public void OnNavigatedTo()
    {
        var s = settings.Current;
        Theme = s.Theme;
        MaxResults = s.MaxResults;
        QueryTimeoutSeconds = s.QueryTimeoutSeconds;
        MaxConcurrentSources = s.MaxConcurrentSources;
        MaxIndexMegabytes = s.MaxIndexMegabytes;
        ShowIndexUsage();
        TimestampMode = s.UnzonedTimestamps.ToString();
        DefaultTimeRange = s.DefaultTimeRange;
        WarnBeforeSensitiveExport = s.WarnBeforeSensitiveExport;
        Masking.Load(s.Masking);
        plugins.Load();
        _ = remote.LoadAsync();
        Message = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        Application.Masking.MaskingOptions masking;
        try
        {
            masking = Masking.ToOptions();
        }
        catch (FormatException ex)
        {
            StatusKind = StatusKind.Error;
            Message = "Not saved. " + ex.Message;
            return;
        }

        var maskingChanged = masking.IsEnabled != settings.Current.Masking.IsEnabled;
        var restartNeeded = MaxConcurrentSources != settings.Current.MaxConcurrentSources;
        var updated = settings.Current with
        {
            Theme = Theme,
            MaxResults = Math.Clamp(MaxResults, 1_000, 5_000_000),
            QueryTimeoutSeconds = Math.Clamp(QueryTimeoutSeconds, 0, 24 * 3600),
            MaxConcurrentSources = Math.Clamp(MaxConcurrentSources, 1, 32),
            MaxIndexMegabytes = Math.Clamp(MaxIndexMegabytes, 0, 1024 * 1024),
            UnzonedTimestamps = Enum.Parse<UnzonedTimestampHandling>(TimestampMode),
            DefaultTimeRange = DefaultTimeRange,
            WarnBeforeSensitiveExport = WarnBeforeSensitiveExport,
            Masking = masking,
        };

        await settings.SaveAsync(updated, CancellationToken.None);
        OnNavigatedTo();
        StatusKind = StatusKind.Success;
        Message = "Saved." + (restartNeeded ? " The concurrency limit applies after restarting Log Detective." : string.Empty) +
                  (maskingChanged ? " Masking applies to records that are read from now on; run the search again." : string.Empty);
    }

    [RelayCommand]
    private void ClearIndexes()
    {
        indexes.Clear();
        ShowIndexUsage();
    }

    private void ShowIndexUsage() => IndexUsage = indexes.Count == 0
        ? "No file is indexed."
        : $"{indexes.Count:N0} files are indexed, {indexes.SizeOnDisk / 1024.0 / 1024:N1} MB in use.";

    [RelayCommand]
    private void OpenDataFolder() => Open(paths.DataDirectory);

    [RelayCommand]
    private void OpenLogsFolder() => Open(paths.LogsDirectory);

    private static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}

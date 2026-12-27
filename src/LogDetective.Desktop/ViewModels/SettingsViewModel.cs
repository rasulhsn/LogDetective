using System.IO;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Settings;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Infrastructure.Storage;

namespace LogDetective.Desktop.ViewModels;

public sealed partial class SettingsViewModel(SettingsState settings, AppPaths paths) : ObservableObject, INavigationAware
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
    [ObservableProperty] private string timestampMode = nameof(UnzonedTimestampHandling.AssumeLocal);
    [ObservableProperty] private string defaultTimeRange = "all";
    [ObservableProperty] private bool warnBeforeSensitiveExport;
    [ObservableProperty] private string? message;

    public void OnNavigatedTo()
    {
        var s = settings.Current;
        Theme = s.Theme;
        MaxResults = s.MaxResults;
        QueryTimeoutSeconds = s.QueryTimeoutSeconds;
        MaxConcurrentSources = s.MaxConcurrentSources;
        TimestampMode = s.UnzonedTimestamps.ToString();
        DefaultTimeRange = s.DefaultTimeRange;
        WarnBeforeSensitiveExport = s.WarnBeforeSensitiveExport;
        Message = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var restartNeeded = MaxConcurrentSources != settings.Current.MaxConcurrentSources;
        var updated = settings.Current with
        {
            Theme = Theme,
            MaxResults = Math.Clamp(MaxResults, 1_000, 5_000_000),
            QueryTimeoutSeconds = Math.Clamp(QueryTimeoutSeconds, 0, 24 * 3600),
            MaxConcurrentSources = Math.Clamp(MaxConcurrentSources, 1, 32),
            UnzonedTimestamps = Enum.Parse<UnzonedTimestampHandling>(TimestampMode),
            DefaultTimeRange = DefaultTimeRange,
            WarnBeforeSensitiveExport = WarnBeforeSensitiveExport,
        };

        await settings.SaveAsync(updated, CancellationToken.None);
        OnNavigatedTo();
        Message = restartNeeded
            ? "Saved. The concurrency limit applies after restarting Log Detective."
            : "Saved.";
    }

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

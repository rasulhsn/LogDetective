using LogDetective.Application.Abstractions;
using LogDetective.Application.Masking;
using LogDetective.Application.Settings;
using LogDetective.Infrastructure.Files;

namespace LogDetective.Desktop.Services;

/// <summary>The current user settings, applied to the services that depend on them.</summary>
public sealed class SettingsState(ISettingsStore store, FileConnectorOptions fileOptions, SensitiveDataMasker masker, ThemeService theme)
{
    public AppSettings Current { get; private set; } = new();

    public event EventHandler? Changed;

    public async Task LoadAsync(CancellationToken ct)
    {
        Current = await store.LoadAsync(ct);
        Apply();
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct)
    {
        Current = settings;
        await store.SaveAsync(settings, ct);
        Apply();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Apply()
    {
        fileOptions.AssumeUtcForUnzoned = Current.UnzonedTimestamps == UnzonedTimestampHandling.AssumeUtc;
        fileOptions.MaxIndexBytes = Current.MaxIndexMegabytes * 1024L * 1024;
        masker.Configure(Current.Masking);
        theme.Apply(Current.Theme);
    }
}

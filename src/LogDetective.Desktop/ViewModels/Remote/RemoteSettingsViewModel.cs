using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;
using LogDetective.Desktop.Services;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>A server in the list of trusted ones.</summary>
public sealed record TrustedHostItem(TrustedHostRecord Record)
{
    public string Address => Record.Port == RemoteConnectionProfile.DefaultPort ? Record.Host : $"{Record.Host}:{Record.Port}";

    public string Details => Record.Trusted is { } trusted
        ? $"{trusted.Key.Fingerprint} · {trusted.Key.Algorithm} · trusted since {trusted.TrustedAt.ToLocalTime():yyyy-MM-dd}"
        : "⚠ This entry was changed outside Log Detective and is not trusted. The next connection asks again.";
}

/// <summary>What remote sources keep on this computer: the servers the user trusts, and copies of transferred parts.</summary>
public sealed partial class RemoteSettingsViewModel(RemoteConnections connections, IRemoteCacheStorage cache, IDialogService dialogs) : ObservableObject
{
    public ObservableCollection<TrustedHostItem> Hosts { get; } = [];

    [ObservableProperty] private string? cacheUsage;

    public async Task LoadAsync()
    {
        var hosts = await connections.GetTrustedHostsAsync(CancellationToken.None);
        Hosts.Clear();
        foreach (var host in hosts)
        {
            Hosts.Add(new TrustedHostItem(host));
        }

        await ShowCacheUsageAsync();
    }

    [RelayCommand]
    private async Task ForgetAsync(TrustedHostItem? host)
    {
        if (host is not null && dialogs.Confirm("Forget server", $"Forget the key of {host.Address}? The next connection shows its fingerprint and asks you again."))
        {
            await connections.ForgetHostAsync(host.Record, CancellationToken.None);
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        await Task.Run(cache.Clear);
        await ShowCacheUsageAsync();
    }

    private async Task ShowCacheUsageAsync()
    {
        var size = await Task.Run(() => cache.SizeOnDisk);
        CacheUsage = size == 0 ? "No copies are kept." : $"{ByteText.Format(size)} in use. The copies are not encrypted.";
    }
}

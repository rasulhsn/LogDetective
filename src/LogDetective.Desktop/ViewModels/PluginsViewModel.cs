using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Plugins;
using LogDetective.Desktop.Services;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Shows the installed plugins and asks before one of them may run.</summary>
public sealed partial class PluginsViewModel(IPluginCatalog catalog, IDialogService dialogs) : ObservableObject
{
    public ObservableCollection<PluginItemViewModel> Items { get; } = [];

    public string Directory => catalog.Directory;

    public bool IsEmpty => Items.Count == 0;

    [ObservableProperty] private string? message;

    public void Load()
    {
        Items.Clear();
        foreach (var plugin in catalog.Plugins)
        {
            Items.Add(new PluginItemViewModel(plugin));
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void Allow(PluginItemViewModel? item)
    {
        if (item is null || !dialogs.Confirm("Allow plugin",
                $"Allow the plugin '{item.Plugin.Id}' to run?\n\nA plugin is a program with your rights: it can read your files and use the network. Allow it only if you trust where it comes from.\n\nFingerprint (SHA-256):\n{item.Plugin.Fingerprint}"))
        {
            return;
        }

        Decide(() => catalog.Approve(item.Plugin.Id), "The plugin is loaded when Log Detective starts the next time.");
    }

    [RelayCommand]
    private void Block(PluginItemViewModel? item)
    {
        if (item is not null)
        {
            Decide(() => catalog.Revoke(item.Plugin.Id), "The plugin is no longer loaded when Log Detective starts the next time. Its files were not deleted.");
        }
    }

    private void Decide(Action change, string done)
    {
        try
        {
            change();
            Message = done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = "The decision was not saved: " + ex.Message;
        }

        Load();
    }
}

public sealed class PluginItemViewModel(PluginInfo plugin)
{
    public PluginInfo Plugin => plugin;

    public string Title => plugin.Name == plugin.Id ? plugin.Id : $"{plugin.Name} ({plugin.Id})";

    public string Status => plugin.Status switch
    {
        PluginStatus.Loaded => "Active",
        PluginStatus.NeedsApproval => "Not allowed yet. None of its code has run.",
        PluginStatus.Changed => "Its files are not the ones you allowed. None of their code has run; allow the plugin again if you updated it.",
        PluginStatus.ApprovedForNextStart => "Allowed. It is loaded at the next start.",
        PluginStatus.RemovedAtNextStart => "Active until Log Detective is closed.",
        _ => "Not loaded: " + plugin.Problem,
    };

    public string Details => string.Join(Environment.NewLine, new[] { plugin.Description }.Concat(plugin.Contributions).Where(t => t.Length > 0));

    public bool HasDetails => Details.Length > 0;

    public bool CanAllow => plugin.Fingerprint.Length > 0 && plugin.Status is PluginStatus.NeedsApproval or PluginStatus.Changed or PluginStatus.RemovedAtNextStart;

    public bool CanBlock => plugin.Fingerprint.Length > 0 && plugin.Status is PluginStatus.Loaded or PluginStatus.ApprovedForNextStart or PluginStatus.Failed;
}

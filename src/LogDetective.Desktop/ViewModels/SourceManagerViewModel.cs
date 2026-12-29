using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Common;
using LogDetective.Application.Remote;
using LogDetective.Application.Sources;
using LogDetective.Desktop.Navigation;
using LogDetective.Desktop.Services;
using LogDetective.Desktop.ViewModels.Remote;
using LogDetective.Domain.Sources;

namespace LogDetective.Desktop.ViewModels;

public sealed record OptionItem(string Key, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Source manager (FR-006, screen 2): add, configure, test and inspect sources of any type. The editor is generated
/// from each connector's setting descriptors, so a new connector needs no UI code.
/// </summary>
public sealed partial class SourceManagerViewModel(
    WorkspaceSession session,
    ConnectorRegistry connectors,
    ISecretStore secrets,
    IDialogService dialogs,
    RemoteWizard remoteWizard,
    RemoteActivityViewModel remoteActivity,
    TimeProvider time) : ObservableObject, INavigationAware
{
    public WorkspaceSession Session => session;

    /// <summary>What the selected remote source is doing.</summary>
    public RemoteActivityViewModel RemoteActivity => remoteActivity;

    /// <summary>Source types that can be added from the "Add source" menu (files have their own buttons).</summary>
    public IReadOnlyList<OptionItem> SourceTypes { get; } = connectors.All
        .Where(c => c is IConfigurableConnector && c.ProviderId != FileSourceSettings.ProviderId)
        .OrderBy(c => c.SourceType)
        .Select(c => new OptionItem(c.ProviderId, c.DisplayName))
        .ToList();

    public IReadOnlyList<OptionItem> MappingTargets { get; } =
        [new(string.Empty, "— not mapped —"), .. ColumnMapping.Targets.Select(t => new OptionItem(t.Field, t.Label))];

    public ObservableCollection<SettingFieldViewModel> Fields { get; } = [];

    public ObservableCollection<MappingRowViewModel> MappingRows { get; } = [];

    public ObservableCollection<FieldRow> Capabilities { get; } = [];

    public ObservableCollection<FieldRow> Metadata { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(IsFileSource), nameof(IsRemoteSource), nameof(CanIndex))]
    private SourceItem? selected;

    public bool HasSelection => Selected is not null;

    public bool IsFileSource => Selected?.Source.ProviderId == FileSourceSettings.ProviderId;

    public bool IsRemoteSource => Selected?.Source.ProviderId == SftpSourceSettings.ProviderId;

    /// <summary>True when the selected source can be searched faster after it was indexed.</summary>
    public bool CanIndex => Selected is not null && connectors.TryGet(Selected.Source.ProviderId, out var connector) && connector is ISourceIndexer;

    [ObservableProperty] private string? name;
    [ObservableProperty] private bool isEnabled = true;
    [ObservableProperty] private string? testResult;
    [ObservableProperty] private bool testSucceeded;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private bool hasMapping;
    private string _mappingSetting = string.Empty;
    [ObservableProperty] private string? securityNotice;
    [ObservableProperty] private string? mappingStatus;
    [ObservableProperty] private double indexPercent;

    public void OnNavigatedTo()
    {
        Selected ??= session.Sources.FirstOrDefault();
        ShowRemoteActivity();
    }

    private void ShowRemoteActivity() => remoteActivity.Show(IsRemoteSource ? Selected!.Id : null);

    partial void OnSelectedChanged(SourceItem? value)
    {
        ShowRemoteActivity();
        TestResult = null;
        Capabilities.Clear();
        Metadata.Clear();
        MappingRows.Clear();
        foreach (var field in Fields)
        {
            field.PropertyChanged -= OnFieldChanged;
        }

        Fields.Clear();
        HasMapping = false;
        SecurityNotice = null;
        MappingStatus = null;
        if (value is null)
        {
            return;
        }

        var source = value.Source;
        Name = source.Name;
        IsEnabled = source.IsEnabled;
        if (!connectors.TryGet(source.ProviderId, out var connector))
        {
            TestResult = $"No connector is installed for '{source.ProviderId}'.";
            return;
        }

        if (connector is IConfigurableConnector configurable)
        {
            SecurityNotice = configurable.SecurityNotice;
            string? lastGroup = null;
            foreach (var descriptor in configurable.Settings)
            {
                if (descriptor.Kind == SettingKind.FieldMapping)
                {
                    HasMapping = true;
                    _mappingSetting = descriptor.Key;
                    LoadMapping(source.Configuration.Get(descriptor.Key));
                    continue;
                }

                var field = new SettingFieldViewModel(descriptor, source.Configuration.Get(descriptor.Key), source.Configuration.CredentialReference is not null);
                // A setting without a group continues the previous one.
                if (descriptor.Group is { } group && !string.Equals(group, lastGroup, StringComparison.OrdinalIgnoreCase))
                {
                    field.GroupHeader = group.ToUpperInvariant();
                    lastGroup = group;
                }

                field.PropertyChanged += OnFieldChanged;
                Fields.Add(field);
                if (field is { IsChoice: true, Descriptor.Discoverable: true })
                {
                    _ = LoadChoicesAsync(field, connector, source.Configuration);
                }
            }

            UpdateVisibility();
        }

        var c = connector.Capabilities;
        Capabilities.Add(new FieldRow("Connector", connector.DisplayName, string.Empty));
        Capabilities.Add(new FieldRow("Execution", c.IsLocal ? "Local (every condition runs on this machine)" : "At the source, with local re-checking", string.Empty));
        Capabilities.Add(new FieldRow("Live tail", c.SupportsLiveTail ? "Yes (a live view, not a complete history)" : "No", string.Empty));
        Capabilities.Add(new FieldRow("Text search", c.SupportsFullTextSearch ? (c.IsLocal ? "Yes" : "At the source") : "On this machine", string.Empty));
        Capabilities.Add(new FieldRow("Regex search", c.SupportsRegex ? (c.IsLocal ? "Yes" : "At the source") : "On this machine", string.Empty));
        Capabilities.Add(new FieldRow("Level filter", c.SupportsSeverityFiltering ? (c.IsLocal ? "Yes" : "At the source") : "On this machine", string.Empty));
        Capabilities.Add(new FieldRow("Time filter", c.SupportsTimeFiltering ? (c.IsLocal ? "Yes" : "At the source") : "On this machine", string.Empty));
        Capabilities.Add(new FieldRow("Paging", c.SupportsPagination ? "Incremental" : c.IsLocal ? "Streaming" : "Single request", string.Empty));
        if (c.DefaultLookback is { } lookback)
        {
            Capabilities.Add(new FieldRow("Without a time range", $"Searches the last {lookback.TotalHours:N0} hours", string.Empty));
        }

        _ = LoadMetadataAsync();
    }

    [RelayCommand]
    private async Task AddFilesAsync()
    {
        var files = dialogs.OpenFiles("Add log files as a source");
        if (files.Count > 0)
        {
            var source = await session.AddFilesAsync(files, includeRotated: false);
            Selected = session.Sources.FirstOrDefault(s => s.Id == source.Id);
        }
    }

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (dialogs.OpenFolder("Add a log folder as a source") is { } folder)
        {
            var source = await session.AddFilesAsync([folder], includeRotated: false);
            Selected = session.Sources.FirstOrDefault(s => s.Id == source.Id);
        }
    }

    /// <summary>Opens the wizard for files on a server: for a new source, or at the files of the selected one.</summary>
    [RelayCommand]
    private Task AddRemoteAsync() => OpenRemoteWizardAsync(null);

    [RelayCommand]
    private Task EditRemoteAsync() => IsRemoteSource ? OpenRemoteWizardAsync(Selected!.Source) : Task.CompletedTask;

    private async Task OpenRemoteWizardAsync(LogSource? source)
    {
        if (await remoteWizard.OpenAsync(source) is not { } saved)
        {
            return;
        }

        // Selecting the same item again would not load its new settings into the editor.
        Selected = null;
        Selected = session.Sources.FirstOrDefault(s => s.Id == saved.Id);
        TestSucceeded = true;
        TestResult = source is null ? "Added. Search it in the Log Explorer, or follow it with Live tail." : "Saved.";
    }

    /// <summary>A choice that only the connector knows, such as the saved connections, needs its names to show the current value.</summary>
    private static async Task LoadChoicesAsync(SettingFieldViewModel field, ILogSourceConnector connector, LogSourceConfiguration configuration)
    {
        if (connector is not IConnectorDiscovery discovery)
        {
            return;
        }

        var options = await Task.Run(() => discovery.DiscoverAsync(field.Key, configuration, CancellationToken.None));
        var value = field.Value;
        field.Options.Clear();
        foreach (var option in options)
        {
            field.Options.Add(option);
        }

        field.Value = value;
    }

    [RelayCommand]
    private async Task AddSourceAsync(OptionItem? type)
    {
        if (type is null || !connectors.TryGet(type.Key, out var connector) || connector is not IConfigurableConnector configurable)
        {
            return;
        }

        if (type.Key == SftpSourceSettings.ProviderId)
        {
            await AddRemoteAsync();
            return;
        }

        var count = session.Sources.Count(s => s.Source.ProviderId == connector.ProviderId) + 1;
        var source = new LogSource
        {
            Id = LogSource.NewId(),
            Name = count == 1 ? connector.DisplayName : $"{connector.DisplayName} {count}",
            ProviderId = connector.ProviderId,
            Type = connector.SourceType,
            Configuration = configurable.CreateDefaultConfiguration(),
            CreatedAt = time.GetUtcNow(),
        };

        await session.AddSourceAsync(source);
        Selected = session.Sources.FirstOrDefault(s => s.Id == source.Id);
        TestResult = "New source: fill in the settings, then Test and Save.";
        TestSucceeded = true;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var configuration = await BuildConfigurationAsync();
            var updated = Selected.Source with
            {
                Name = string.IsNullOrWhiteSpace(Name) ? Selected.Source.Name : Name.Trim(),
                IsEnabled = IsEnabled,
                Configuration = configuration,
            };
            var id = updated.Id;
            await session.UpdateSourceAsync(updated);
            Selected = session.Sources.FirstOrDefault(s => s.Id == id);

            // Saving is always possible so a source can be completed step by step; problems are listed.
            var problems = connectors.TryGet(updated.ProviderId, out var connector) ? connector.ValidateConfiguration(configuration) : [];
            TestSucceeded = problems.Count == 0;
            TestResult = problems.Count == 0
                ? "Saved."
                : "Saved. Before this source can be searched:" + Environment.NewLine + "• " + string.Join(Environment.NewLine + "• ", problems);
        }
        catch (Exception ex) when (ex is LogSourceException or InvalidOperationException)
        {
            TestSucceeded = false;
            TestResult = "✗ " + SensitiveDataDetector.Mask(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestAsync()
    {
        if (Selected is null || !connectors.TryGet(Selected.Source.ProviderId, out var connector))
        {
            return;
        }

        IsBusy = true;
        TestResult = "Testing…";
        try
        {
            var configuration = await BuildConfigurationAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var result = await Task.Run(() => connector.TestConnectionAsync(configuration, cts.Token));
            TestSucceeded = result.Success;
            TestResult = $"{(result.Success ? "✓" : "✗")} {SensitiveDataDetector.Mask(result.Message)}" +
                         (result.Duration is { } d ? $" ({d.TotalMilliseconds:N0} ms)" : string.Empty);
            Selected.Status = result.Success ? "OK" : "Error";
        }
        catch (Exception ex)
        {
            TestSucceeded = false;
            TestResult = "✗ " + SensitiveDataDetector.Mask(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Indexing also happens during a search; this does it in advance, for example before an investigation.</summary>
    [RelayCommand(IncludeCancelCommand = true)]
    private async Task BuildIndexAsync(CancellationToken cancellationToken)
    {
        if (Selected is null || !connectors.TryGet(Selected.Source.ProviderId, out var connector) || connector is not ISourceIndexer indexer)
        {
            return;
        }

        IndexPercent = 0;
        TestSucceeded = true;
        TestResult = "Indexing…";
        try
        {
            var configuration = Selected.Source.Configuration;
            var progress = new Progress<IndexProgress>(p =>
            {
                IndexPercent = p.Total == 0 ? 0 : 100.0 * p.Done / p.Total;
                if (BuildIndexCommand.IsRunning)
                {
                    TestResult = $"Indexing {p.File}: {IndexPercent:N0} %";
                }
            });
            var result = await Task.Run(() => indexer.BuildIndexAsync(configuration, progress, cancellationToken), cancellationToken);
            TestResult = $"{result.Indexed:N0} files are indexed." +
                         (result.Skipped > 0 ? $" {result.Skipped:N0} do not need or support an index (small, compressed or JSON array files, or indexing is switched off) and are read completely." : string.Empty);
        }
        catch (OperationCanceledException)
        {
            TestResult = "Indexing was stopped. The finished part is kept.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LogSourceException or InvalidDataException)
        {
            TestSucceeded = false;
            TestResult = "✗ " + SensitiveDataDetector.Mask(ex.Message);
        }
    }

    [RelayCommand]
    private async Task DiscoverAsync(SettingFieldViewModel? field)
    {
        if (field is null || Selected is null || !connectors.TryGet(Selected.Source.ProviderId, out var connector) ||
            connector is not IConnectorDiscovery discovery)
        {
            return;
        }

        field.IsDiscovering = true;
        try
        {
            var configuration = await BuildConfigurationAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var options = await Task.Run(() => discovery.DiscoverAsync(field.Key, configuration, cts.Token));
            field.Options.Clear();
            foreach (var option in options)
            {
                field.Options.Add(option);
            }

            if (options.Count == 0)
            {
                TestSucceeded = false;
                TestResult = $"Nothing found for '{field.Descriptor.Label}'.";
            }
            else
            {
                field.IsDropDownOpen = true;
            }
        }
        catch (Exception ex)
        {
            TestSucceeded = false;
            TestResult = "✗ " + SensitiveDataDetector.Mask(ex.Message);
        }
        finally
        {
            field.IsDiscovering = false;
        }
    }

    [RelayCommand]
    private async Task LoadColumnsAsync()
    {
        if (Selected is null || !connectors.TryGet(Selected.Source.ProviderId, out var connector) || connector is not IConnectorDiscovery discovery)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var configuration = await BuildConfigurationAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var columns = await Task.Run(() => discovery.DiscoverColumnsAsync(configuration, cts.Token));
            var existing = MappingRows.Where(r => !string.IsNullOrEmpty(r.Target)).ToDictionary(r => r.Column, r => r.Target, StringComparer.OrdinalIgnoreCase);
            MappingRows.Clear();
            foreach (var column in columns)
            {
                MappingRows.Add(new MappingRowViewModel(column.Name, column.DataType,
                    existing.Count > 0 ? existing.GetValueOrDefault(column.Name) : column.SuggestedField));
            }

            MappingStatus = existing.Count > 0
                ? $"{columns.Count} columns. Your existing mapping was kept."
                : $"{columns.Count} columns. Suggestions are based on names and types: check them, then tick the confirmation below.";
            UncheckConfirmation();
        }
        catch (Exception ex)
        {
            MappingStatus = "✗ " + SensitiveDataDetector.Mask(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (Selected is null || !dialogs.Confirm("Remove source",
                $"Remove '{Selected.Source.Name}' from this workspace? Its stored credentials are deleted; the logs themselves are not touched."))
        {
            return;
        }

        await session.RemoveSourceAsync(Selected.Source);
        Selected = session.Sources.FirstOrDefault();
    }

    [RelayCommand]
    private async Task DuplicateAsync()
    {
        if (Selected is null)
        {
            return;
        }

        var copy = await session.DuplicateSourceAsync(Selected.Source);
        Selected = session.Sources.FirstOrDefault(s => s.Id == copy.Id);
        TestResult = "Duplicated. Credentials are never copied: enter them again for the copy.";
        TestSucceeded = true;
    }

    private void OnFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingFieldViewModel.Value))
        {
            UpdateVisibility();
        }
    }

    private void UpdateVisibility()
    {
        var configuration = CurrentValues();
        foreach (var field in Fields)
        {
            field.IsVisible = field.Descriptor.IsVisible(configuration);
        }
    }

    private LogSourceConfiguration CurrentValues()
    {
        var configuration = Selected?.Source.Configuration ?? new LogSourceConfiguration();
        foreach (var field in Fields.Where(f => !f.IsSecret))
        {
            configuration = configuration.With(field.Key, field.StoredValue);
        }

        return configuration;
    }

    private async Task<LogSourceConfiguration> BuildConfigurationAsync()
    {
        var configuration = CurrentValues();
        if (HasMapping)
        {
            var map = MappingRows.Where(r => !string.IsNullOrEmpty(r.Target))
                .GroupBy(r => r.Target!)
                .ToDictionary(g => g.Key, g => g.First().Column);
            configuration = configuration.With(_mappingSetting, map.Count == 0 ? null : JsonSerializer.Serialize(map));
        }

        foreach (var field in Fields.Where(f => f.IsSecret && !string.IsNullOrEmpty(f.SecretInput)))
        {
            var reference = await secrets.StoreAsync(field.SecretInput!, configuration.CredentialReference, CancellationToken.None);
            configuration = configuration with { CredentialReference = reference };
            field.SecretInput = null;
            field.HasStoredSecret = true;

            // Persist the reference at once so the encrypted secret is never orphaned.
            if (Selected is { } item)
            {
                var id = item.Id;
                await session.UpdateSourceAsync(item.Source with { Configuration = item.Source.Configuration with { CredentialReference = reference } });
                if (!ReferenceEquals(Selected, session.Sources.FirstOrDefault(s => s.Id == id)))
                {
                    // Keep the editor attached to the refreshed item without reloading the fields being edited.
                    SetSelectedWithoutReload(session.Sources.FirstOrDefault(s => s.Id == id));
                }
            }
        }

        return configuration;
    }

    private void SetSelectedWithoutReload(SourceItem? item)
    {
#pragma warning disable MVVMTK0034 // The backing field is set directly on purpose: the editor keeps its unsaved values.
        selected = item;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(Selected));
    }

    private void LoadMapping(string? json)
    {
        MappingRows.Clear();
        if (string.IsNullOrWhiteSpace(json))
        {
            MappingStatus = "Load the columns to map them to log fields.";
            return;
        }

        var mapping = ColumnMapping.Parse(json);
        foreach (var (field, column) in mapping.ColumnsByField)
        {
            MappingRows.Add(new MappingRowViewModel(column, string.Empty, field));
        }

        MappingStatus = "Load the columns to see every column of the table and change the mapping.";
    }

    private void UncheckConfirmation()
    {
        if (Fields.FirstOrDefault(f => f.Key == ColumnMapping.ConfirmedSetting) is { } confirmed)
        {
            confirmed.BoolValue = false;
        }
    }

    private async Task LoadMetadataAsync()
    {
        var item = Selected;
        Metadata.Clear();
        if (item is null || !connectors.TryGet(item.Source.ProviderId, out var connector) ||
            connector.ValidateConfiguration(item.Source.Configuration).Count > 0)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var metadata = await Task.Run(() => connector.GetMetadataAsync(item.Source.Configuration, cts.Token));
            if (!ReferenceEquals(item, Selected))
            {
                return;
            }

            var p = metadata.Properties;
            if (item.Source.ProviderId == FileSourceSettings.ProviderId)
            {
                string Get(string key) => p.TryGetValue(key, out var v) ? v : "—";
                Metadata.Add(new FieldRow("Inputs", Get("inputs"), string.Empty));
                if (p.ContainsKey("parser"))
                {
                    var confident = Get("parserConfident") == bool.TrueString;
                    Metadata.Add(new FieldRow("Detected format", $"{Get("parser")} ({Get("parserConfidence")}{(confident ? string.Empty : ", low confidence — please confirm")})", string.Empty));
                    Metadata.Add(new FieldRow("Format reason", Get("parserExplanation"), string.Empty));
                    Metadata.Add(new FieldRow("Encoding", $"{Get("encoding")} ({Get("encodingConfidence")} confidence)", string.Empty));
                    Metadata.Add(new FieldRow("Encoding reason", Get("encodingExplanation"), string.Empty));
                }

                Metadata.Add(new FieldRow("Timestamps without zone", Get("unzonedTimestamps"), string.Empty));
            }
            else
            {
                foreach (var (key, value) in p)
                {
                    Metadata.Add(new FieldRow(key, value, string.Empty));
                }
            }

            if (metadata.Fields.Count > 0)
            {
                Metadata.Add(new FieldRow("Fields", string.Join(", ", metadata.Fields.Select(f => f.MappedTo is null ? f.Name : $"{f.Name} → {f.MappedTo}")), string.Empty));
            }
        }
        catch (Exception ex)
        {
            Metadata.Add(new FieldRow("Metadata", "Unavailable: " + SensitiveDataDetector.Mask(ex.Message), string.Empty));
        }
    }
}

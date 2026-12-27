using LogDetective.Domain.Sources;

namespace LogDetective.Application.Sources;

/// <summary>How a connector setting is edited.</summary>
public enum SettingKind
{
    Text = 0,
    MultilineText = 1,
    Number = 2,
    Boolean = 3,
    Choice = 4,

    /// <summary>A password, token or API key. Stored in the protected secret store, never in the configuration.</summary>
    Secret = 5,

    /// <summary>A column-to-field mapping (JSON object). Edited in the mapping grid.</summary>
    FieldMapping = 6,

    /// <summary>A list of values separated by <see cref="ConnectorSettingValues.ListSeparator"/>, picked from discovered options.</summary>
    MultiChoice = 7,
}

/// <summary>A selectable value for a <see cref="SettingKind.Choice"/> or discovered setting.</summary>
public sealed record SettingOption(string Value, string DisplayName, string? Details = null)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Describes one setting of a connector so the UI can render an editor for it without knowing the connector.
/// </summary>
public sealed record SettingDescriptor
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public SettingKind Kind { get; init; } = SettingKind.Text;

    public string? DefaultValue { get; init; }

    public string? Help { get; init; }

    public string? Placeholder { get; init; }

    public bool Required { get; init; }

    public IReadOnlyList<SettingOption> Options { get; init; } = [];

    /// <summary>True when <see cref="IConnectorDiscovery.DiscoverAsync"/> can list values for this setting.</summary>
    public bool Discoverable { get; init; }

    /// <summary>Optional group header shown above the setting.</summary>
    public string? Group { get; init; }

    /// <summary>
    /// Shows the setting only when another setting has one of the given values (for example the custom query
    /// only in query mode). Format: <c>key=value1|value2</c>.
    /// </summary>
    public string? VisibleWhen { get; init; }

    public bool IsVisible(LogSourceConfiguration configuration)
    {
        if (VisibleWhen is null)
        {
            return true;
        }

        var separator = VisibleWhen.IndexOf('=');
        var key = VisibleWhen[..separator];
        var values = VisibleWhen[(separator + 1)..].Split('|');
        var actual = configuration.Get(key) ?? string.Empty;
        return values.Contains(actual, StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>A connector that describes its settings for the generic source editor.</summary>
public interface IConfigurableConnector
{
    IReadOnlyList<SettingDescriptor> Settings { get; }

    /// <summary>Configuration of a newly added source of this type.</summary>
    LogSourceConfiguration CreateDefaultConfiguration();

    /// <summary>Warning shown in the source editor (for example about privileged access). Null when none.</summary>
    string? SecurityNotice { get; }
}

/// <summary>A column of a table discovered for the mapping grid.</summary>
public sealed record DiscoveredColumn(string Name, string DataType, string? SuggestedField);

/// <summary>Lists values available at the source: tables, indices, labels, containers or event channels.</summary>
public interface IConnectorDiscovery
{
    Task<IReadOnlyList<SettingOption>> DiscoverAsync(
        string settingKey,
        LogSourceConfiguration configuration,
        CancellationToken cancellationToken);

    /// <summary>Columns for the field mapping grid. Empty for connectors without a mapping step.</summary>
    Task<IReadOnlyList<DiscoveredColumn>> DiscoverColumnsAsync(
        LogSourceConfiguration configuration,
        CancellationToken cancellationToken);
}

public static class ConnectorSettingValues
{
    public const char ListSeparator = '|';

    public static IReadOnlyList<string> SplitList(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(ListSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string JoinList(IEnumerable<string> values) => string.Join(ListSeparator, values);
}

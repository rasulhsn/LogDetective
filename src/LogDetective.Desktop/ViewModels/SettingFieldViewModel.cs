using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LogDetective.Application.Sources;

namespace LogDetective.Desktop.ViewModels;

/// <summary>Editor state of one connector setting, rendered generically from its <see cref="SettingDescriptor"/>.</summary>
public sealed partial class SettingFieldViewModel : ObservableObject
{
    public SettingFieldViewModel(SettingDescriptor descriptor, string? value, bool hasStoredSecret)
    {
        Descriptor = descriptor;
        this.value = value ?? descriptor.DefaultValue;
        HasStoredSecret = hasStoredSecret;
        foreach (var option in descriptor.Options)
        {
            Options.Add(option);
        }
    }

    public SettingDescriptor Descriptor { get; }

    public string Key => Descriptor.Key;

    public string Label => Descriptor.Label + (Descriptor.Required ? " *" : string.Empty);

    public string? Help => Descriptor.Help;

    public string? Placeholder => Descriptor.Placeholder;

    public ObservableCollection<SettingOption> Options { get; } = [];

    /// <summary>Header shown above the first field of a group.</summary>
    public string? GroupHeader { get; set; }

    public bool HasGroupHeader => GroupHeader is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoolValue), nameof(EditorText))]
    private string? value;

    /// <summary>A newly typed secret. Never read back from storage: the stored secret stays in the secret store.</summary>
    [ObservableProperty]
    private string? secretInput;

    [ObservableProperty]
    private bool isVisible = true;

    [ObservableProperty]
    private bool isDiscovering;

    [ObservableProperty]
    private bool isDropDownOpen;

    [ObservableProperty]
    private bool hasStoredSecret;

    public bool IsPlainText => Descriptor.Kind is SettingKind.Text or SettingKind.Number && !Descriptor.Discoverable;

    public bool IsDiscoverableText => Descriptor.Kind is SettingKind.Text && Descriptor.Discoverable;

    public bool IsMultiline => Descriptor.Kind is SettingKind.MultilineText or SettingKind.MultiChoice;

    public bool IsChoice => Descriptor.Kind == SettingKind.Choice;

    public bool IsBoolean => Descriptor.Kind == SettingKind.Boolean;

    public bool IsSecret => Descriptor.Kind == SettingKind.Secret;

    public bool IsDiscoverableList => Descriptor.Kind == SettingKind.MultiChoice && Descriptor.Discoverable;

    /// <summary>A choice is filled when the source is shown, so there is nothing left to ask for.</summary>
    public bool CanDiscover => Descriptor.Discoverable && !IsChoice;

    public bool ShowLabel => !IsBoolean;

    public bool BoolValue
    {
        get => string.Equals(Value, "true", StringComparison.OrdinalIgnoreCase);
        set => Value = value ? "true" : "false";
    }

    /// <summary>Text of multi-line editors. Lists are stored '|'-separated and edited one item per line.</summary>
    public string? EditorText
    {
        get => Descriptor.Kind == SettingKind.MultiChoice
            ? string.Join(Environment.NewLine, ConnectorSettingValues.SplitList(Value))
            : Value;
        set => Value = Descriptor.Kind == SettingKind.MultiChoice
            ? ConnectorSettingValues.JoinList((value ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : value;
    }

    /// <summary>Picking a discovered option sets a single value, or adds it to a list setting.</summary>
    public SettingOption? PickedOption
    {
        get => null;
        set
        {
            if (value is null)
            {
                return;
            }

            if (Descriptor.Kind == SettingKind.MultiChoice)
            {
                var items = ConnectorSettingValues.SplitList(Value).ToList();
                if (!items.Contains(value.Value, StringComparer.OrdinalIgnoreCase))
                {
                    items.Add(value.Value);
                    Value = ConnectorSettingValues.JoinList(items);
                }
            }
            else
            {
                Value = value.Value;
                IsDropDownOpen = false;
            }

            OnPropertyChanged();
        }
    }

    public string? StoredValue => Descriptor.Kind switch
    {
        SettingKind.Boolean => BoolValue ? "true" : "false",
        _ => string.IsNullOrWhiteSpace(Value) ? null : Value.Trim(),
    };
}

/// <summary>One row of the column mapping grid.</summary>
public sealed partial class MappingRowViewModel(string column, string dataType, string? target) : ObservableObject
{
    public string Column { get; } = column;

    public string DataType { get; } = dataType;

    [ObservableProperty]
    private string? target = target;
}

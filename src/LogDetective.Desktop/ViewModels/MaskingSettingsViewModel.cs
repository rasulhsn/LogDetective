using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Common;
using LogDetective.Application.Masking;
using LogDetective.Desktop.ViewModels.Builder;

namespace LogDetective.Desktop.ViewModels;

public sealed partial class MaskingRuleOption(MaskingRule rule, bool isOn) : ObservableObject
{
    public string Id => rule.Id;

    public string Name => rule.Name;

    [ObservableProperty] private bool isOn = isOn;
}

public sealed partial class CustomMaskingRuleViewModel : EditNode
{
    [ObservableProperty] private string name = string.Empty;
    [ObservableProperty] private string pattern = string.Empty;
}

/// <summary>Editor of <see cref="MaskingOptions"/> with a preview that uses the real masker.</summary>
public sealed partial class MaskingSettingsViewModel : EditNode
{
    public MaskingSettingsViewModel() => CustomRules = new EditList<CustomMaskingRuleViewModel>(this);

    [ObservableProperty] private bool isMaskingEnabled;
    [ObservableProperty] private string sensitiveFields = string.Empty;
    [ObservableProperty] private IReadOnlyList<MaskingRuleOption> rules = [];
    [ObservableProperty] private string sample = "login failed for anna@example.com, password=Winter2026! token: eyJhbGciOiJIUzI1NiJ9.e30.abc";
    [ObservableProperty] private string preview = string.Empty;

    public EditList<CustomMaskingRuleViewModel> CustomRules { get; }

    protected override bool IsEdit(string? propertyName) => base.IsEdit(propertyName) && propertyName is not nameof(Preview);

    public void Load(MaskingOptions options)
    {
        IsMaskingEnabled = options.IsEnabled;
        SensitiveFields = string.Join(Environment.NewLine, options.SensitiveFields);
        Rules = SensitiveDataMasker.BuiltInRules.Select(r => new MaskingRuleOption(r, !options.DisabledRules.Contains(r.Id))).ToList();
        CustomRules.Reset(options.CustomRules.Select(r => new CustomMaskingRuleViewModel { Name = r.Name, Pattern = r.Pattern }));
        ShowPreview();
    }

    /// <exception cref="FormatException">A pattern is not valid.</exception>
    public MaskingOptions ToOptions()
    {
        foreach (var rule in CustomRules)
        {
            rule.Error = SafeRegex.Validate(rule.Pattern);
        }

        if (CustomRules.FirstOrDefault(r => r.Error is not null) is { } invalid)
        {
            throw new FormatException($"Masking rule '{invalid.Name}': {invalid.Error}");
        }

        return new MaskingOptions
        {
            IsEnabled = IsMaskingEnabled,
            DisabledRules = Rules.Where(r => !r.IsOn).Select(r => r.Id).ToList(),
            SensitiveFields = SensitiveFields.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            CustomRules = CustomRules.Select(r => new CustomMaskingRule(r.Name.Trim(), r.Pattern)).ToList(),
        };
    }

    [RelayCommand] private void AddRule() => CustomRules.Add(new CustomMaskingRuleViewModel { Name = "Customer number", Pattern = @"\bC\d{6}\b" });

    /// <summary>Shows what the rules do to the sample, whether masking is switched on or not.</summary>
    [RelayCommand]
    private void ShowPreview()
    {
        try
        {
            var masker = new SensitiveDataMasker();
            masker.Configure(ToOptions() with { IsEnabled = true });
            Preview = masker.Apply(Sample) ?? string.Empty;
        }
        catch (FormatException ex)
        {
            Preview = ex.Message;
        }
    }
}

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Quality;
using LogDetective.Desktop.ViewModels.Builder;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Desktop.ViewModels.Quality;

public sealed partial class CategoryWeightRow(QualityCategory category, double weight) : EditNode
{
    public QualityCategory Category => category;

    public string Name => QualityNames.Of(category);

    public string Standard => $"Standard: {QualityProfile.StandardWeights[category]:0.##}";

    [ObservableProperty] private string value = ProfileText.Of(weight);
}

/// <summary>Switch, weight and settings of one rule in a profile.</summary>
public sealed partial class RuleEditRow : EditNode
{
    public RuleEditRow(QualityRuleInfo rule, QualityRuleSettings? stored)
    {
        Rule = rule;
        isEnabled = stored?.IsEnabled ?? true;
        weight = stored?.Weight is { } own ? ProfileText.Of(own) : string.Empty;
        Settings = rule.AllSettings.Select(s => Own(new DetectorSettingRow(s, stored?.Values.GetValueOrDefault(s.Key) is { Length: > 0 } v ? v : s.Default))).ToList();
    }

    public QualityRuleInfo Rule { get; }

    public string Name => $"{Rule.Id}  {Rule.Title}";

    public string Category => QualityNames.Of(Rule.Category);

    public string WeightHint => $"Default: {Rule.Weight:0.##}";

    public IReadOnlyList<DetectorSettingRow> Settings { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    private bool isEnabled;

    /// <summary>Empty: the default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    private string weight;

    public string State => !IsEnabled ? "off" : IsChanged ? "changed" : string.Empty;

    public bool IsChanged => !IsEnabled || Weight.Trim().Length > 0 || Settings.Any(IsOwn);

    protected override bool IsEdit(string? propertyName) => propertyName != nameof(State) && base.IsEdit(propertyName);

    private static bool IsOwn(DetectorSettingRow s) => s.Value.Trim() is { Length: > 0 } v && v != s.Setting.Default;

    [RelayCommand]
    private void Reset()
    {
        IsEnabled = true;
        Weight = string.Empty;
        foreach (var setting in Settings)
        {
            setting.Value = setting.Setting.Default;
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(State));

    /// <summary>Only what differs from the defaults, so an improved default reaches this profile. Null when nothing does.</summary>
    /// <exception cref="FormatException">The weight is not a number.</exception>
    public QualityRuleSettings? ToSettings() => !IsChanged ? null : new QualityRuleSettings
    {
        RuleId = Rule.Id, IsEnabled = IsEnabled, Weight = Weight.Trim().Length == 0 ? null : ProfileText.Number(Weight, $"The weight of {Rule.Id}"),
        Values = Settings.Where(IsOwn).ToDictionary(s => s.Setting.Key, s => s.Value.Trim()),
    };
}

public sealed partial class ExpectedFieldRow(ExpectedField field) : EditNode
{
    public static IReadOnlyList<ExpectedType> Types { get; } = Enum.GetValues<ExpectedType>();

    [ObservableProperty] private string name = field.Name;
    [ObservableProperty] private ExpectedType type = field.Type;
    [ObservableProperty] private string service = field.Service ?? string.Empty;

    public ExpectedField ToField() => new(Name.Trim(), Type, Service.Trim() is { Length: > 0 } s ? s : null);
}

public sealed partial class ExceptionRow(QualityException exception) : EditNode
{
    [ObservableProperty] private string ruleId = exception.RuleId;
    [ObservableProperty] private string service = exception.Service;
    [ObservableProperty] private string reason = exception.Reason ?? string.Empty;

    public QualityException ToException() => new(RuleId.Trim().ToUpperInvariant(), Service.Trim(), Reason.Trim() is { Length: > 0 } r ? r : null);
}

public sealed partial class SensitivePatternRow(SensitivePattern pattern) : EditNode
{
    [ObservableProperty] private string name = pattern.Name;
    [ObservableProperty] private string pattern = pattern.Pattern;
    [ObservableProperty] private bool isPersonal = pattern.IsPersonal;

    public SensitivePattern ToPattern() => new(Name.Trim(), Pattern, IsPersonal);
}

/// <summary>A pattern that says what a message means.</summary>
public sealed partial class VocabularyRow(string name, string value) : EditNode
{
    public string Name => name;

    [ObservableProperty] private string value = value;
}

/// <summary>Lists that are easier to write as lines of text than to click together.</summary>
internal static class ProfileText
{
    public static string Of(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static double Number(string text, string name) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
            ? value : throw new FormatException($"{name} must be a number, not '{text}'.");

    public static string Lines(IEnumerable<string> values) => string.Join(Environment.NewLine, values);

    public static List<string> Lines(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>Lines of the form <c>name = value</c>.</summary>
    public static Dictionary<string, string> Pairs(string text, string what)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Lines(text))
        {
            var at = line.IndexOf('=');
            if (at <= 0 || at == line.Length - 1)
            {
                throw new FormatException($"{what}: '{line}' does not have the form name = value.");
            }

            if (!result.TryAdd(line[..at].Trim(), line[(at + 1)..].Trim()))
            {
                throw new FormatException($"{what}: '{line[..at].Trim()}' is listed twice.");
            }
        }

        return result;
    }
}

/// <summary>A profile while it is edited. Nothing is stored before the user saves.</summary>
public sealed partial class ProfileEditorViewModel : EditNode
{
    private readonly QualityProfile _original;
    private readonly IReadOnlyList<QualityRuleSettings> _unknownRules;

    public ProfileEditorViewModel(QualityProfile profile, IReadOnlyList<ILogQualityRule> rules)
    {
        _original = profile;
        IsBuiltIn = QualityProfiles.IsBuiltIn(profile.Id);
        name = profile.Name;
        description = profile.Description;
        minimumSample = profile.MinimumSample.ToString(CultureInfo.InvariantCulture);
        everyRecordIsOperation = profile.EveryRecordIsOperation;
        Weights = Enum.GetValues<QualityCategory>().Select(c => Own(new CategoryWeightRow(c, profile.WeightOf(c)))).ToList();
        Rules = rules.Select(r => Own(new RuleEditRow(r.Info, profile.SettingsOf(r.Info.Id)))).ToList();
        _unknownRules = profile.Rules.Where(r => !rules.Any(x => x.Info.Id.Equals(r.RuleId, StringComparison.OrdinalIgnoreCase))).ToList();
        ExpectedFields = new EditList<ExpectedFieldRow>(this);
        ExpectedFields.Reset(profile.ExpectedFields.Select(f => new ExpectedFieldRow(f)));
        Exceptions = new EditList<ExceptionRow>(this);
        Exceptions.Reset(profile.Exceptions.Select(e => new ExceptionRow(e)));
        Patterns = new EditList<SensitivePatternRow>(this);
        Patterns.Reset(profile.SensitivePatterns.Select(p => new SensitivePatternRow(p)));
        aliases = ProfileText.Lines(profile.FieldAliases.Select(a => $"{a.Key} = {string.Join(", ", a.Value)}"));
        levels = ProfileText.Lines(profile.SeverityMappings.Select(m => $"{m.Key} = {m.Value}"));
        sensitiveFields = ProfileText.Lines(profile.SensitiveFields);
        personalFields = ProfileText.Lines(profile.PersonalFields);
        uncheckedFields = ProfileText.Lines(profile.UncheckedFields);
        allowedValues = ProfileText.Lines(profile.AllowedValues);
        var words = profile.Vocabulary;
        Vocabulary =
        [
            Own(new VocabularyRow("An application starts or stops", words.Lifecycle)), Own(new VocabularyRow("An operation begins", words.Start)), Own(new VocabularyRow("It succeeded", words.Success)),
            Own(new VocabularyRow("It failed", words.Failure)), Own(new VocabularyRow("It is tried again", words.Retry)), Own(new VocabularyRow("Health checks", words.HealthCheck)),
        ];
        VisibleRules = Rules;
        selectedRule = Rules.FirstOrDefault();
        Changed += (_, _) =>
        {
            IsModified = true;
            SelectedRule?.Refresh();
        };
    }

    public bool IsBuiltIn { get; }

    public bool IsEditable => !IsBuiltIn;

    public string BasedOn => IsBuiltIn ? "Built in. Copy it to change it." : $"Based on {QualityProfiles.BuiltIn.FirstOrDefault(p => p.Id == _original.BasedOn)?.Name ?? QualityProfiles.General.Name}";

    [ObservableProperty] private bool isModified;
    [ObservableProperty] private string name;
    [ObservableProperty] private string description;
    [ObservableProperty] private string minimumSample;
    [ObservableProperty] private bool everyRecordIsOperation;
    [ObservableProperty] private string aliases;
    [ObservableProperty] private string levels;
    [ObservableProperty] private string sensitiveFields;
    [ObservableProperty] private string personalFields;
    [ObservableProperty] private string uncheckedFields;
    [ObservableProperty] private string allowedValues;

    public IReadOnlyList<CategoryWeightRow> Weights { get; }

    public IReadOnlyList<RuleEditRow> Rules { get; }

    public EditList<ExpectedFieldRow> ExpectedFields { get; }

    public EditList<ExceptionRow> Exceptions { get; }

    public EditList<SensitivePatternRow> Patterns { get; }

    public IReadOnlyList<VocabularyRow> Vocabulary { get; }

    /// <summary>Names of levels for the help text.</summary>
    public string LevelNames { get; } = string.Join(", ", Enum.GetNames<LogSeverity>());

    public string FieldNames { get; } = string.Join(", ", Application.Quality.Records.FieldRoles.Names);

    [ObservableProperty] private string ruleFilter = string.Empty;
    [ObservableProperty] private IReadOnlyList<RuleEditRow> visibleRules;
    [ObservableProperty] private RuleEditRow? selectedRule;

    protected override bool IsEdit(string? propertyName) =>
        propertyName is not (nameof(IsModified) or nameof(RuleFilter) or nameof(VisibleRules) or nameof(SelectedRule)) && base.IsEdit(propertyName);

    partial void OnRuleFilterChanged(string value)
    {
        var selected = SelectedRule;
        VisibleRules = value.Trim() is not { Length: > 0 } text ? Rules
            : Rules.Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || r.Category.Contains(text, StringComparison.OrdinalIgnoreCase) || r.State.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
        SelectedRule = selected is not null && VisibleRules.Contains(selected) ? selected : VisibleRules.FirstOrDefault();
    }

    public void ShowRule(string ruleId)
    {
        RuleFilter = string.Empty;
        SelectedRule = Rules.FirstOrDefault(r => r.Rule.Id.Equals(ruleId, StringComparison.OrdinalIgnoreCase)) ?? SelectedRule;
    }

    [RelayCommand] private void AddField() => ExpectedFields.Add(new ExpectedFieldRow(new ExpectedField(string.Empty)));

    [RelayCommand] private void AddException() => Exceptions.Add(new ExceptionRow(new QualityException(SelectedRule?.Rule.Id ?? string.Empty, string.Empty)));

    [RelayCommand] private void AddPattern() => Patterns.Add(new SensitivePatternRow(new SensitivePattern(string.Empty, string.Empty)));

    /// <exception cref="FormatException">A text cannot be read. Whether the values make sense is checked by <see cref="QualityProfileValidator"/>.</exception>
    public QualityProfile ToProfile()
    {
        var weights = Weights.ToDictionary(w => w.Category, w => ProfileText.Number(w.Value, $"The weight of {w.Name}"));
        if (!int.TryParse(MinimumSample, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minimum))
        {
            throw new FormatException("The smallest number of records must be a whole number.");
        }

        var words = Vocabulary.Select(v => v.Value).ToList();
        return _original with
        {
            Name = Name.Trim(), Description = Description.Trim(), MinimumSample = minimum, EveryRecordIsOperation = EveryRecordIsOperation,
            Weights = weights.Where(w => w.Value != QualityProfile.StandardWeights[w.Key]).ToDictionary(),
            Rules = [.. Rules.Select(r => r.ToSettings()).OfType<QualityRuleSettings>(), .. _unknownRules],
            ExpectedFields = ExpectedFields.Select(f => f.ToField()).ToList(), Exceptions = Exceptions.Select(e => e.ToException()).ToList(), SensitivePatterns = Patterns.Select(p => p.ToPattern()).ToList(),
            FieldAliases = ProfileText.Pairs(Aliases, "Field names").ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
            SeverityMappings = ProfileText.Pairs(Levels, "Levels").ToDictionary(p => p.Key, p => Enum.TryParse<LogSeverity>(p.Value, ignoreCase: true, out var level) && Enum.IsDefined(level) && !char.IsAsciiDigit(p.Value[0])
                ? level : throw new FormatException($"Levels: '{p.Value}' is not one of {LevelNames}.")),
            SensitiveFields = ProfileText.Lines(SensitiveFields), PersonalFields = ProfileText.Lines(PersonalFields), UncheckedFields = ProfileText.Lines(UncheckedFields), AllowedValues = ProfileText.Lines(AllowedValues),
            Vocabulary = new QualityVocabulary { Lifecycle = words[0], Start = words[1], Success = words[2], Failure = words[3], Retry = words[4], HealthCheck = words[5] },
        };
    }
}

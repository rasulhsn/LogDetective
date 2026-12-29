using LogDetective.Application.Common;
using LogDetective.Application.Definitions;
using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Records;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <param name="IsError">The profile cannot be used. Otherwise a part of it has no effect.</param>
/// <param name="Where">The part of the profile, for example a rule or a field.</param>
public sealed record ProfileProblem(bool IsError, string Where, string Message)
{
    public override string ToString() => $"{Where}: {Message}";
}

/// <param name="Problems">Remarks about the imported profiles. None of them is an error.</param>
public sealed record ProfileImport(IReadOnlyList<QualityProfile> Profiles, IReadOnlyList<ProfileProblem> Problems);

/// <summary>
/// Checks profiles before they are used or imported. A profile is data: numbers, names and regular expressions with a time
/// limit. Nothing in it is executed.
/// </summary>
public sealed class QualityProfileValidator(IEnumerable<ILogQualityRule> rules)
{
    public const string FileKind = "quality-profiles";

    private const int MaxEntries = 1_000;
    private readonly Dictionary<string, QualityRuleInfo> _rules = rules.ToDictionary(r => r.Info.Id, r => r.Info, StringComparer.OrdinalIgnoreCase);

    public static string Export(IReadOnlyList<QualityProfile> profiles) => DefinitionFile.Write(FileKind, profiles);

    /// <summary>Reads profiles from a file. They get new ids, so they never replace existing ones.</summary>
    /// <exception cref="InvalidDataException">The file is damaged or a profile is not valid. The message lists every problem.</exception>
    public ProfileImport Import(string json, IReadOnlyCollection<string> existingNames)
    {
        var profiles = DefinitionFile.Read<QualityProfile>(FileKind, json).Select(WithoutNulls).ToList();
        if (profiles.Count == 0)
        {
            throw new InvalidDataException("The file contains no profiles.");
        }

        var problems = profiles.SelectMany(p => Validate(p).Select(x => profiles.Count > 1 ? x with { Where = $"{p.Name}, {x.Where}" } : x)).ToList();
        if (problems.Exists(p => p.IsError))
        {
            throw new InvalidDataException("The profile is not valid:" + string.Concat(problems.Where(p => p.IsError).Take(20).Select(p => $"{Environment.NewLine}• {p}")));
        }

        var names = existingNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<QualityProfile>();
        foreach (var profile in profiles)
        {
            var name = UniqueName(profile.Name.Trim(), names);
            names.Add(name);
            result.Add(profile with { Id = Guid.NewGuid().ToString("N"), Name = name, BasedOn = QualityProfiles.IsBuiltIn(profile.Id) ? profile.Id : profile.BasedOn });
        }

        return new ProfileImport(result, problems);
    }

    public static string UniqueName(string name, IReadOnlyCollection<string> existing)
    {
        var result = name;
        for (var i = 2; existing.Contains(result, StringComparer.OrdinalIgnoreCase); i++)
        {
            result = $"{name} ({i})";
        }

        return result;
    }

    public IReadOnlyList<ProfileProblem> Validate(QualityProfile profile)
    {
        var problems = new List<ProfileProblem>();
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            Error("Name", "The profile needs a name.");
        }

        var weights = Enum.GetValues<QualityCategory>().Select(c => (Category: c, Weight: profile.WeightOf(c))).ToList();
        foreach (var (category, _) in weights.Where(w => !IsWeight(w.Weight)))
        {
            Error($"Weight of {category}", "Enter a number from 0 to 1000.");
        }

        if (weights.TrueForAll(w => w.Weight == 0))
        {
            Error("Weights", "At least one category needs a weight above 0.");
        }

        if (profile.MinimumSample is < 1 or > 1_000_000)
        {
            Error("Smallest number of records", "Enter a number from 1 to 1,000,000.");
        }

        foreach (var settings in profile.Rules)
        {
            CheckRule(settings);
        }

        foreach (var id in profile.Rules.GroupBy(r => r.RuleId, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            Error(id, "The rule is listed twice.");
        }

        foreach (var field in profile.ExpectedFields.Where(f => string.IsNullOrWhiteSpace(f.Name)))
        {
            Error("Expected fields", $"A field without a name{(field.Service is null ? "" : " for " + field.Service)}.");
        }

        CheckAliases();
        foreach (var name in profile.SeverityMappings.Keys.Where(string.IsNullOrWhiteSpace))
        {
            Error("Levels", $"The name '{name}' is empty.");
        }

        foreach (var exception in profile.Exceptions)
        {
            if (string.IsNullOrWhiteSpace(exception.Service))
            {
                Error("Exceptions", $"The exception for {exception.RuleId} names no service.");
            }
            else if (!_rules.ContainsKey(exception.RuleId))
            {
                Remark("Exceptions", $"There is no rule {exception.RuleId}. The exception has no effect.");
            }
        }

        CheckPattern("Words for start and stop of an application", profile.Vocabulary.Lifecycle);
        CheckPattern("Words for a beginning", profile.Vocabulary.Start);
        CheckPattern("Words for success", profile.Vocabulary.Success);
        CheckPattern("Words for failure", profile.Vocabulary.Failure);
        CheckPattern("Words for a retry", profile.Vocabulary.Retry);
        CheckPattern("Words for health checks", profile.Vocabulary.HealthCheck);
        foreach (var pattern in profile.SensitivePatterns)
        {
            CheckPattern($"Confidential values '{pattern.Name}'", pattern.Pattern);
        }

        foreach (var pattern in profile.AllowedValues)
        {
            CheckPattern("Harmless values", pattern);
        }

        if (new[] { profile.Rules.Count, profile.ExpectedFields.Count, profile.Exceptions.Count, profile.FieldAliases.Count, profile.SeverityMappings.Count, profile.SensitivePatterns.Count, profile.AllowedValues.Count }.Max() > MaxEntries)
        {
            Error("Size", $"A list has more than {MaxEntries:N0} entries.");
        }

        return problems;

        void CheckRule(QualityRuleSettings settings)
        {
            if (!_rules.TryGetValue(settings.RuleId, out var rule))
            {
                Remark(settings.RuleId, "This rule does not exist here. Its settings have no effect; a plugin may be missing.");
                return;
            }

            if (settings.Weight is { } weight && !IsWeight(weight))
            {
                Error(rule.Id, "The weight must be a number from 0 to 1000.");
            }

            foreach (var (key, value) in settings.Values)
            {
                if (rule.AllSettings.FirstOrDefault(s => s.Key == key) is not { } setting)
                {
                    Remark(rule.Id, $"The rule has no setting '{key}'.");
                }
                else if (value.Length > 0 && DetectorValues.Check(setting, value) is { } problem)
                {
                    Error(rule.Id, problem);
                }
            }

            try
            {
                var values = new DetectorValues(rule.AllSettings, settings.Values);
                if (values.Number(QualityRuleInfo.LimitKey) <= values.Number(QualityRuleInfo.ToleratedKey))
                {
                    Error(rule.Id, "The share for 0 points must be larger than the tolerated share.");
                }
            }
            catch (FormatException)
            {
                // Already reported above, with the name of the setting.
            }
        }

        void CheckAliases()
        {
            var owners = new Dictionary<string, string>(Fields.FieldNameComparer.Instance);
            foreach (var (name, aliases) in profile.FieldAliases)
            {
                if (FieldRoles.Find(name) is null)
                {
                    Error("Field names", $"'{name}' is not one of the known names: {string.Join(", ", FieldRoles.Names)}.");
                }

                foreach (var alias in aliases)
                {
                    if (string.IsNullOrWhiteSpace(alias))
                    {
                        Error("Field names", $"An additional name for '{name}' is empty.");
                    }
                    else if (!owners.TryAdd(alias, name) && owners[alias] != name)
                    {
                        Error("Field names", $"'{alias}' is listed for '{owners[alias]}' and for '{name}'.");
                    }
                }
            }
        }

        void CheckPattern(string where, string pattern)
        {
            if (SafeRegex.Validate(pattern) is { } problem)
            {
                Error(where, "This is not a valid pattern. " + problem);
            }
        }

        void Error(string where, string message) => problems.Add(new ProfileProblem(true, where, message));
        void Remark(string where, string message) => problems.Add(new ProfileProblem(false, where, message));
    }

    private static bool IsWeight(double weight) => weight is >= 0 and <= 1_000;

    /// <summary>A file can contain <c>null</c> where a list is expected.</summary>
    private static QualityProfile WithoutNulls(QualityProfile p) => p with
    {
        Id = p.Id ?? "", Name = p.Name ?? "", Description = p.Description ?? "", Weights = p.Weights ?? new Dictionary<QualityCategory, double>(),
        Rules = (p.Rules ?? []).Where(r => r?.RuleId is not null).Select(r => r with { Values = r.Values?.Where(v => v.Value is not null).ToDictionary() ?? [] }).ToList(),
        ExpectedFields = (p.ExpectedFields ?? []).Where(f => f is not null).ToList(), FieldAliases = p.FieldAliases?.ToDictionary(a => a.Key, a => a.Value ?? []) ?? [],
        SeverityMappings = p.SeverityMappings ?? new Dictionary<string, Domain.Logs.LogSeverity>(), Exceptions = (p.Exceptions ?? []).Where(e => e?.RuleId is not null).ToList(),
        Vocabulary = p.Vocabulary ?? new QualityVocabulary(), SensitivePatterns = (p.SensitivePatterns ?? []).Where(s => s?.Pattern is not null).ToList(),
        AllowedValues = (p.AllowedValues ?? []).Where(v => v is not null).ToList(), SensitiveFields = (p.SensitiveFields ?? []).Where(v => v is not null).ToList(),
        PersonalFields = (p.PersonalFields ?? []).Where(v => v is not null).ToList(), UncheckedFields = (p.UncheckedFields ?? []).Where(v => v is not null).ToList(),
    };
}

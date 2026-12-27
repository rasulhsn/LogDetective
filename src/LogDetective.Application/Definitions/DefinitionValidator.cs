using LogDetective.Application.Fields;
using LogDetective.Application.Ldql.Editing;
using LogDetective.Application.Ldql.Execution;
using LogDetective.Application.Ldql.Syntax;
using LogDetective.Domain.Detection;
using LogDetective.Domain.Fields;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Sequences;

namespace LogDetective.Application.Definitions;

/// <summary>Checks user definitions with the same code that later runs them. An empty list means usable.</summary>
public sealed class DefinitionValidator(RecordExpressions expressions)
{
    /// <param name="all">Every virtual field as it would be after saving, so references and circles are checked too.</param>
    public IReadOnlyList<string> Validate(VirtualField field, IReadOnlyList<VirtualField> all)
    {
        var errors = new List<string>();
        if (field.Name.Length == 0 || !(char.IsLetter(field.Name[0]) || field.Name[0] == '_') || !field.Name.All(c => char.IsLetterOrDigit(c) || c == '_'))
        {
            errors.Add("The name must start with a letter and contain only letters, digits and underscores.");
        }
        else if (Classifier.IsKeyword(field.Name))
        {
            errors.Add($"'{field.Name}' is a word of the query language.");
        }
        else if (FieldResolver.Find(field.Name) is not null)
        {
            errors.Add($"'{field.Name}' is a standard field. Choose another name.");
        }
        else if (all.Any(o => o.Id != field.Id && FieldNames.AreEqual(o.Name, field.Name)))
        {
            errors.Add($"Another virtual field is already called '{field.Name}'.");
        }
        else if (expressions.Validate(field.Name, [.. all.Where(o => o.Id != field.Id), field with { IsEnabled = true }]) is { } problem)
        {
            errors.Add(problem);
        }

        return errors;
    }

    public IReadOnlyList<string> Validate(CorrelationRule rule)
    {
        var errors = new List<string>();
        RequireName(rule.Name, errors);
        if (rule.Parts.Count == 0)
        {
            errors.Add("Add at least one value that must be equal.");
        }

        for (var i = 0; i < rule.Parts.Count; i++)
        {
            if (rule.Parts[i].Fields.Count == 0)
            {
                errors.Add($"Value {i + 1} has no field.");
            }
        }

        if (rule.IsDirected && rule.Parts.Any(p => p.TargetFields.Count == 0))
        {
            errors.Add("In a cause-and-effect rule every value needs a field for the effect.");
        }

        errors.AddRange(rule.Parts.SelectMany(p => p.Fields.Concat(p.TargetFields))
            .Select(f => (f.Expression, Error: expressions.Validate(f.Expression))).Where(f => f.Error is not null).Select(f => $"'{f.Expression}': {f.Error}"));
        if (rule.Weight is not (> 0 and <= 1))
        {
            errors.Add("The strength must be greater than 0 and at most 1.");
        }

        if (rule.Window < TimeSpan.Zero)
        {
            errors.Add("The time window must not be negative.");
        }

        return errors;
    }

    public IReadOnlyList<string> Validate(DetectionRule rule)
    {
        var errors = new List<string>();
        RequireName(rule.Name, errors);
        errors.AddRange(Parser.Parse(rule.Query).Diagnostics.Where(d => d.Severity == LdqlSeverity.Error).Select(d => d.ToString()));
        return errors;
    }

    public IReadOnlyList<string> Validate(SequencePattern pattern)
    {
        var errors = new List<string>();
        RequireName(pattern.Name, errors);
        errors.AddRange(Parser.Parse(SequencePatterns.ToQuery(pattern)).Diagnostics.Where(d => d.Severity == LdqlSeverity.Error).Select(d => d.Message));
        return errors;
    }

    private static void RequireName(string name, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add("Enter a name.");
        }
    }
}

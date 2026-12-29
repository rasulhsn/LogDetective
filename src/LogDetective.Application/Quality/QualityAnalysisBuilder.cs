using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Collectors;
using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <summary>Turns what a pass has collected into a result that can be shown, stored and compared.</summary>
internal static class QualityAnalysisBuilder
{
    private const int MaxTemplates = 100;
    private const int MaxNotes = 20;

    public static QualityAnalysis Build(
        QualityPass pass, IReadOnlyList<RuleMeasurement> measurements, IReadOnlyDictionary<string, QualityRuleInfo> rules, AnalyzedScope scope, IReadOnlyList<string> limitations, bool isComplete)
    {
        var outcomes = measurements.Select(m => ToOutcome(m, pass)).ToList();
        var foreign = pass.Problems.GetValueOrDefault(ParseProblem.OtherFormat);
        var (score, judged) = QualityScorer.Score(outcomes, rules, pass.Profile, pass.Records, foreign);
        return new QualityAnalysis
        {
            ProfileId = pass.Profile.Id, ProfileName = pass.Profile.Name, ProfileFingerprint = QualityProfiles.Fingerprint(pass.Profile),
            Scope = scope, Records = pass.Records, Foreign = foreign, IsComplete = isComplete, Limitations = limitations, Score = score, Rules = judged, Services = ServiceScores(pass, judged, rules),
            Volume = Volume(pass), Times = Times(pass), Spellings = Spellings(pass), Identifiers = Identifiers(pass), Context = Context(pass), Fields = Fields(pass),
            Frameworks = FrameworkHints.Find(pass.Fields.Fields),
        };
    }

    /// <summary>The score of every service, calculated like the overall score from the records of that service only.</summary>
    public static IReadOnlyList<ServiceScore> Scores(
        IEnumerable<(string Name, long Records, bool IsNamed, long Foreign)> services, IReadOnlyList<RuleOutcome> outcomes, IReadOnlyDictionary<string, QualityRuleInfo> rules, QualityProfile profile) =>
        services.Select(s =>
        {
            var own = outcomes.Select(o =>
            {
                if (o.Status is not (RuleStatus.Finding or RuleStatus.Passed))
                {
                    return o;
                }

                return o.Services.FirstOrDefault(c => c.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase)) is { Applicable: > 0 } count
                    ? o with { Applicable = count.Applicable, Affected = count.Affected, Status = RuleStatus.Evaluated }
                    : o with { Status = RuleStatus.NotApplicable };
            }).ToList();
            return new ServiceScore(s.Name, s.Records, s.IsNamed, QualityScorer.Score(own, rules, profile, s.Records, s.Foreign).Score, s.Foreign);
        }).ToList();

    private static IReadOnlyList<ServiceScore> ServiceScores(QualityPass pass, IReadOnlyList<RuleOutcome> outcomes, IReadOnlyDictionary<string, QualityRuleInfo> rules) =>
        Scores(pass.Services.Services.Select(s => (s.Name, s.Records, s.IsNamed, s.Foreign)), outcomes, rules, pass.Profile);

    private static RuleOutcome ToOutcome(RuleMeasurement m, QualityPass pass) => new()
    {
        RuleId = m.Rule.Id, RuleVersion = m.Rule.Version, Title = m.Rule.Title, Category = m.Rule.Category, Severity = m.Rule.Severity, Unit = m.Rule.Unit, IsHeuristic = m.Rule.IsHeuristic,
        Status = m.Status, Reason = m.Reason, IsEstimated = m.IsEstimated, Observation = m.Observation is null ? null : pass.MaskText(m.Observation, 2_000),
        Applicable = m.Tally?.Applicable ?? 0, Affected = m.Tally?.Affected ?? 0,
        Notes = m.Tally?.Notes.Take(MaxNotes).Select(n => new NoteCount(pass.MaskText(n.Note, 300), n.Count)).ToList() ?? [],
        Services = m.Tally?.Services ?? [], Sources = m.Tally?.Sources ?? [], Evidence = m.Tally?.Evidence.ToList() ?? [],
    };

    private static VolumeReport Volume(QualityPass pass)
    {
        var volume = pass.Volume;
        var names = volume.Sources.Keys.ToDictionary(id => id, id => pass.SourceName(id));
        return new VolumeReport
        {
            Records = volume.Sizes.Count, Bytes = volume.Sizes.Sum, Average = volume.Sizes.Count == 0 ? 0 : (double)volume.Sizes.Sum / volume.Sizes.Count,
            Median = volume.Sizes.Percentile(0.5), P95 = volume.Sizes.Percentile(0.95), P99 = volume.Sizes.Percentile(0.99), Largest = volume.Sizes.Largest,
            IsEstimated = volume.EstimatedSizes > 0, Duplicates = volume.Duplicates, Comparable = volume.Comparable, First = volume.First, Last = volume.Last,
            Services = Sorted(volume.Services.Select(s => new VolumeCount(s.Key, s.Value.Records, s.Value.Bytes))),
            Sources = Sorted(volume.Sources.Select(s => new VolumeCount(names[s.Key], s.Value.Records, s.Value.Bytes))),
            Levels = Enum.GetValues<LogSeverity>().Select(l => new VolumeCount(l.ToString(), volume.Levels[(int)l].Records, volume.Levels[(int)l].Bytes)).Where(l => l.Records > 0).ToList(),
            TemplateCount = pass.Templates.Count,
            Templates = pass.Templates.Templates.OrderByDescending(t => t.Bytes).ThenBy(t => t.Text, StringComparer.Ordinal).Take(MaxTemplates).Select(t => new TemplateVolume(
                pass.MaskText(t.Text, 300), t.Count, t.Bytes, volume.Sizes.Sum == 0 ? 0 : (double)t.Bytes / volume.Sizes.Sum, (LogSeverity)Array.IndexOf(t.Levels, t.Levels.Max()),
                t.IsNamed, t.HasValues, t.Services.OrderByDescending(s => s.Value).Select(s => s.Key).Take(10).ToList(), t.BusiestMinute)).ToList(),
        };

        static List<VolumeCount> Sorted(IEnumerable<VolumeCount> counts) => counts.OrderByDescending(c => c.Bytes).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static TimeReport Times(QualityPass pass)
    {
        var services = pass.Services.Services;
        return new TimeReport
        {
            Records = pass.Records, Dated = services.Sum(s => s.Dated), WithText = services.Sum(s => s.TimeFormats.Values.Sum()),
            WithZone = services.Sum(s => s.WithZone), WithoutZone = services.Sum(s => s.WithoutZone), Ambiguous = pass.Services.AmbiguousTimes,
            Formats = services.SelectMany(s => s.TimeFormats).GroupBy(f => f.Key).Select(g => new NoteCount(g.Key, g.Sum(f => f.Value))).OrderByDescending(f => f.Count).ThenBy(f => f.Note, StringComparer.Ordinal).ToList(),
            Precisions = services.Where(s => s.Dated > 0).OrderBy(s => s.Precision).GroupBy(s => s.Precision).Select(g => new NoteCount(UnitName(g.Key), g.Sum(s => s.Dated))).ToList(),
        };
    }

    public static string UnitName(long ticks) => ticks switch
    {
        >= TimeSpan.TicksPerMinute => "1 minute",
        >= TimeSpan.TicksPerSecond => "1 second",
        >= TimeSpan.TicksPerMillisecond * 100 => "100 milliseconds",
        >= TimeSpan.TicksPerMillisecond * 10 => "10 milliseconds",
        >= TimeSpan.TicksPerMillisecond => "1 millisecond",
        >= TimeSpan.TicksPerMicrosecond => "1 microsecond",
        _ => "below 1 microsecond",
    };

    private static List<SpellingCount> Spellings(QualityPass pass) => pass.Services.Services.SelectMany(s => s.LevelTexts)
        .GroupBy(l => l.Key).Select(g => new SpellingCount(g.Key.Level, g.Key.Text, g.Sum(l => l.Value)))
        .OrderByDescending(l => l.Level).ThenByDescending(l => l.Records).ThenBy(l => l.Text, StringComparer.Ordinal).ToList();

    private static List<FieldCoverage> Identifiers(QualityPass pass)
    {
        var services = pass.Services.Services;
        var operations = services.Sum(s => s.InOperations);
        var spans = Count(FieldRole.SpanId);
        var messages = pass.Services.Messaging;
        return
        [
            Of(FieldRole.TraceId, operations, "records of an operation"), Of(FieldRole.SpanId, Count(FieldRole.TraceId), "records with a trace ID"),
            Of(FieldRole.ParentSpanId, spans, "records with a span ID; the first span of a trace has no parent"),
            Of(FieldRole.CorrelationId, operations, "records of an operation"), Of(FieldRole.RequestId, operations, "records of an operation"),
            Of(FieldRole.MessageId, messages, "records about messages"), Of(FieldRole.CausationId, messages, "records about messages"),
        ];

        long Count(FieldRole role) => services.Sum(s => s.RolesInOperations[(int)role]);

        FieldCoverage Of(FieldRole role, long applicable, string basis) => new(FieldRoles.NameOf(role), Math.Min(Count(role), applicable), applicable, basis);
    }

    private static List<FieldCoverage> Context(QualityPass pass)
    {
        var services = pass.Services.Services;
        FieldRole[] general = [FieldRole.Service, FieldRole.Environment, FieldRole.Version, FieldRole.Host, FieldRole.Container, FieldRole.EventId];
        FieldRole[] operation = [FieldRole.Operation, FieldRole.Endpoint, FieldRole.HttpMethod, FieldRole.HttpStatus, FieldRole.Duration];
        var all = services.Sum(s => s.Records);
        var inOperations = services.Sum(s => s.InOperations);
        return
        [
            .. general.Select(r => new FieldCoverage(FieldRoles.NameOf(r), services.Sum(s => s.Roles[(int)r]), all, "all records")),
            .. operation.Select(r => new FieldCoverage(FieldRoles.NameOf(r), services.Sum(s => s.RolesInOperations[(int)r]), inOperations, "records of an operation")),
        ];
    }

    private static List<SchemaField> Fields(QualityPass pass)
    {
        var records = pass.Fields.Records;
        var totals = pass.Fields.Schemas.ToDictionary(s => s.Key, s => s.Value.Structured, StringComparer.OrdinalIgnoreCase);
        var expected = pass.Profile.ExpectedFields.Select(f => f.Name).ToList();
        return pass.Fields.Fields.OrderBy(f => f.Node.Path, StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var written = f.Kinds.Sum();
            return new SchemaField
            {
                Path = f.Node.Path, Role = f.Node.Role, IsNested = f.Node.Depth > 1,
                Types = Enum.GetValues<FieldKind>().Where(k => k != FieldKind.Null && f.Kinds[(int)k] > 0).Select(k => new TypeCount(k, f.Kinds[(int)k])).OrderByDescending(t => t.Records).ToList(),
                Records = f.Present, Presence = records == 0 ? 0 : (double)f.Present / records,
                NullShare = written == 0 ? 0 : (double)f.Nulls / written, EmptyShare = written == 0 ? 0 : (double)f.Empty / written,
                Distinct = f.Distinct.Count, IsDistinctEstimated = f.Distinct.IsEstimated,
                Examples = f.Examples.Select(e => pass.ExampleOf(e, f.Node)).OfType<string>().Distinct().ToList(), First = f.First, Last = f.Last,
                Services = f.Services.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(s => new FieldInService(
                    s.Key, totals.TryGetValue(s.Key, out var total) && total > 0 ? Math.Min(1, (double)s.Value.Present / total) : 1, (FieldKind)Array.IndexOf(s.Value.Kinds, s.Value.Kinds.Max()))).ToList(),
                IsExpected = expected.Exists(e => (f.Node.Role != FieldRole.None && FieldRoles.Find(e) == f.Node.Role) || Application.Fields.FieldNames.AreEqual(e, f.Node.Path) || Application.Fields.FieldNames.AreEqual(e, f.Node.Name)),
            };
        }).ToList();
    }
}

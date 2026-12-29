using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogDetective.Application.Workspaces;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <summary>
/// The profiles that come with the application. Each one changes the defaults of the rules only where its kind of system
/// needs something else, so an improved default reaches every profile.
/// </summary>
public static class QualityProfiles
{
    private const string LibraryLevels = "SEV-004";

    public static QualityProfile General { get; } = new()
    {
        Id = "general", Name = "General Purpose", Description = "For any application. Expects a service name and leaves everything else to what the logs show.",
        ExpectedFields = [new("service")],
    };

    public static IReadOnlyList<QualityProfile> BuiltIn { get; } =
    [
        General,
        new()
        {
            Id = "production", Name = "Production Applications", Description = "For systems in operation. Asks for what is needed after an incident at night, and is strict about confidential values and volume.",
            Weights = Weigh(time: 10, structure: 12, correlation: 15, errors: 15, severity: 5, security: 18, noise: 10, context: 8, readiness: 7),
            ExpectedFields = [new("service"), new("environment"), new("version"), new("host")],
            Rules = [Set(LibraryLevels, 1, ("tolerated", "1"), ("limit", "30")), Set("ERR-003", 4), Set("ERR-007", 4), Set("NOI-006", null, ("limit", "20"))],
        },
        new()
        {
            Id = "development", Name = "Development Environment", Description = "For logs from a developer machine or a test system. Debug records and stack traces are welcome, volume does not matter much.",
            Weights = Weigh(time: 10, structure: 20, correlation: 10, errors: 20, severity: 5, security: 15, noise: 5, context: 10, readiness: 5),
            Rules = [Off(LibraryLevels), Off("SEV-005"), Off("SEV-008"), Off("NOI-009"), Off("RDY-008"), Off("TIME-012"), Set("TIME-003", 1, ("tolerated", "20")), Set("NOI-002", null, ("records", "100"))],
            MinimumSample = 10,
        },
        new()
        {
            Id = "microservices", Name = "Distributed Microservices", Description = "For many services that work on one request together. Correlation decides whether such logs can be used.",
            Weights = Weigh(time: 12, structure: 13, correlation: 25, errors: 10, severity: 3, security: 13, noise: 6, context: 8, readiness: 10),
            ExpectedFields = [new("service"), new("environment"), new("version"), new("trace_id"), new("span_id"), new("operation")],
            Rules = [Set("COR-001", 4), Set("COR-009", 3), Set("TIME-011", 3, ("offset", "50ms"))],
        },
        new()
        {
            Id = "legacy", Name = "Legacy Applications", Description = "For older applications that write plain text and cannot be changed much. Judges what is possible there: readable times, levels and errors.",
            Weights = Weigh(time: 20, structure: 5, correlation: 5, errors: 20, severity: 10, security: 20, noise: 10, context: 10, readiness: 0),
            Rules =
            [
                Off("STR-001"), Off("STR-016"), Off("STR-015"), Off("COR-004"), Off("COR-009"), Off("COR-013"), Off("CTX-019"), Off("NOI-010"),
                Set("TIME-003", 1, ("tolerated", "50")), Set("TIME-007", null, ("unit", "1s")), Set("COR-001", 1, ("tolerated", "50")), Set("ERR-007", 1, ("tolerated", "50")),
            ],
        },
        new()
        {
            Id = "http", Name = "HTTP/API Services", Description = "For web applications and interfaces. Every request should be found with its route, method, status, duration and identifier.",
            Weights = Weigh(time: 8, structure: 13, correlation: 17, errors: 12, severity: 4, security: 18, noise: 8, context: 12, readiness: 8),
            ExpectedFields = [new("service"), new("environment"), new("version"), new("trace_id"), new("endpoint"), new("http_method"), new("http_status")],
            Rules = [Set("RDY-004", 3), Set("RDY-005", 3), Set("NOI-006", 2)],
        },
        new()
        {
            Id = "workers", Name = "Background Workers", Description = "For jobs, schedules and services without a user in front. Nobody notices when they fail silently, so beginning, end and result count most.",
            Weights = Weigh(time: 10, structure: 13, correlation: 12, errors: 15, severity: 5, security: 12, noise: 10, context: 8, readiness: 15),
            ExpectedFields = [new("service"), new("version"), new("host"), new("operation")],
            Rules = [Off("RDY-005"), Set("RDY-001", 4), Set("RDY-008", 2, ("pause", "1h")), Set("COR-006", null, ("period", "72h"), ("records", "100000"))],
        },
        new()
        {
            Id = "events", Name = "Event-Driven Systems", Description = "For producers and consumers of message brokers such as Kafka and RabbitMQ. Asks for message and causation IDs, and accepts redeliveries.",
            Weights = Weigh(time: 12, structure: 12, correlation: 23, errors: 10, severity: 3, security: 13, noise: 7, context: 7, readiness: 13),
            ExpectedFields = [new("service"), new("version"), new("trace_id"), new("operation"), new("message_id"), new("causation_id")],
            Rules = [Set("COR-010", 4), Set("COR-011", 2), Set("RDY-006", 3), Set("NOI-005", null, ("tolerated", "5")), Set("COR-006", null, ("period", "168h"))],
        },
        new()
        {
            Id = "opentelemetry", Name = "OpenTelemetry-Oriented", Description = "For logs that follow the data model and the conventions of OpenTelemetry: trace and span IDs in their exact format, resource attributes and known levels.",
            Weights = Weigh(time: 10, structure: 18, correlation: 25, errors: 10, severity: 5, security: 12, noise: 5, context: 10, readiness: 5),
            ExpectedFields = [new("service"), new("environment"), new("version"), new("trace_id"), new("span_id")],
            Rules = [Set("COR-004", 3), Set("COR-007", 2), Set("STR-003", 3), Set("SEV-002", 3)],
        },
        new()
        {
            Id = "security", Name = "Security and Privacy Review", Description = "Only looks for confidential and personal values and for what leads to them. The score says nothing about the usefulness of the logs, and it is no proof of compliance.",
            Weights = Weigh(time: 0, structure: 0, correlation: 0, errors: 0, severity: 0, security: 85, noise: 15, context: 0, readiness: 0),
            Rules =
            [
                Off("NOI-001"), Off("NOI-002"), Off("NOI-003"), Off("NOI-004"), Off("NOI-005"), Off("NOI-006"), Off("NOI-007"), Off("NOI-009"), Off("NOI-010"),
                Set("PII-001", 2, ("limit", "5")), Set("PII-002", 2, ("limit", "5")), Set("PII-003", 3), Set("PII-004", 2, ("limit", "5")), Set("NOI-008", null, ("tolerated", "0"), ("limit", "20")),
            ],
        },
    ];

    public static bool IsBuiltIn(string id) => BuiltIn.Any(p => p.Id == id);

    /// <summary>A profile of the workspace or a built-in one; null when it no longer exists.</summary>
    public static QualityProfile? Find(QualitySettings settings, string id) => settings.Profiles.FirstOrDefault(p => p.Id == id) ?? BuiltIn.FirstOrDefault(p => p.Id == id);

    public static QualityProfile Selected(QualitySettings settings) => Find(settings, settings.SelectedProfile) ?? General;

    /// <summary>Built-in profiles first, then those of the workspace.</summary>
    public static IReadOnlyList<QualityProfile> All(QualitySettings settings) => [.. BuiltIn, .. settings.Profiles];

    /// <summary>A copy that can be changed.</summary>
    public static QualityProfile Clone(QualityProfile profile, string name) => profile with
    {
        Id = Guid.NewGuid().ToString("N"), Name = name, BasedOn = IsBuiltIn(profile.Id) ? profile.Id : profile.BasedOn,
    };

    /// <summary>The settings a copied profile began with; identity and name stay.</summary>
    public static QualityProfile Restore(QualityProfile profile) =>
        (BuiltIn.FirstOrDefault(p => p.Id == profile.BasedOn) ?? General) with { Id = profile.Id, Name = profile.Name, BasedOn = profile.BasedOn ?? General.Id };

    /// <summary>Equal when two profiles judge records in the same way, whatever their names are.</summary>
    public static string Fingerprint(QualityProfile profile) => Hash(Judgement(profile));

    /// <summary>Equal when two profiles count the same. They may still weigh the counts differently.</summary>
    internal static string MeasurementKey(QualityProfile profile) => Hash(Judgement(profile) with
    {
        Weights = new Dictionary<QualityCategory, double>(),
        Rules = profile.Rules.OrderBy(r => r.RuleId, StringComparer.OrdinalIgnoreCase).Select(r => r with { Weight = null, Values = Sorted(r.Values.Where(v => v.Key is not (QualityRuleInfo.ToleratedKey or QualityRuleInfo.LimitKey))) }).Where(r => !r.IsEnabled || r.Values.Count > 0).ToList(),
    });

    private static QualityProfile Judgement(QualityProfile profile) => profile with
    {
        Id = "", Name = "", Description = "", BasedOn = null,
        Weights = Sorted(Enum.GetValues<QualityCategory>().Select(c => KeyValuePair.Create(c, profile.WeightOf(c)))),
        Rules = profile.Rules.OrderBy(r => r.RuleId, StringComparer.OrdinalIgnoreCase).Select(r => r with { Values = Sorted(r.Values) }).ToList(),
        FieldAliases = Sorted(profile.FieldAliases), SeverityMappings = Sorted(profile.SeverityMappings),
        Exceptions = profile.Exceptions.Select(e => e with { Reason = null }).OrderBy(e => e.RuleId, StringComparer.Ordinal).ThenBy(e => e.Service, StringComparer.Ordinal).ToList(),
    };

    private static SortedDictionary<TKey, TValue> Sorted<TKey, TValue>(IEnumerable<KeyValuePair<TKey, TValue>> values)
        where TKey : notnull => new(values.ToDictionary(v => v.Key, v => v.Value), typeof(TKey) == typeof(string) ? (IComparer<TKey>)StringComparer.Ordinal : null);

    private static string Hash(QualityProfile profile) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(profile, WorkspaceSerializer.Options))))[..16];

    /// <summary>All nine weights are required, so none is forgotten. They add up to 100.</summary>
    private static Dictionary<QualityCategory, double> Weigh(double time, double structure, double correlation, double errors, double severity, double security, double noise, double context, double readiness) => new()
    {
        [QualityCategory.Time] = time, [QualityCategory.Structure] = structure, [QualityCategory.Correlation] = correlation, [QualityCategory.Errors] = errors,
        [QualityCategory.Severity] = severity, [QualityCategory.Security] = security, [QualityCategory.Noise] = noise, [QualityCategory.Context] = context, [QualityCategory.Readiness] = readiness,
    };

    private static QualityRuleSettings Off(string rule) => new() { RuleId = rule, IsEnabled = false };

    private static QualityRuleSettings Set(string rule, double? weight, params (string Key, string Value)[] values) => new() { RuleId = rule, Weight = weight, Values = values.ToDictionary(v => v.Key, v => v.Value) };
}

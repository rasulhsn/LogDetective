using LogDetective.Application.Quality.Collectors;

namespace LogDetective.Application.Quality;

/// <summary>
/// Recognises logging libraries by the field names that they write. This only selects which code examples are shown first;
/// the names can also have been chosen by someone else.
/// </summary>
public static class FrameworkHints
{
    public const string Microsoft = ".NET (Microsoft.Extensions.Logging)";
    public const string Serilog = "Serilog";
    public const string NLog = "NLog";
    public const string Java = "Java (SLF4J)";
    public const string Python = "Python (logging)";
    public const string OpenTelemetry = "OpenTelemetry";

    private static readonly (string Name, string[][] Fields)[] Signs =
    [
        (Serilog, [["@t", "@mt"], ["@t", "@m"], ["MessageTemplate", "Properties"]]),
        (Microsoft, [["EventId", "LogLevel", "Category"], ["State", "Category"]]),
        (NLog, [["logger", "callsite", "level"], ["machinename", "threadid", "logger"]]),
        (Java, [["logger_name", "thread_name"], ["loggerName", "thread"], ["log.logger", "process.thread.name"]]),
        (Python, [["levelname", "asctime"], ["levelname", "name"], ["funcName", "lineno"]]),
        (OpenTelemetry, [["otel.scope.name"], ["telemetry.sdk.name"], ["trace_flags", "severity_number"]]),
    ];

    public static IReadOnlyList<string> All { get; } = [Microsoft, Serilog, NLog, Java, Python, OpenTelemetry];

    public static IReadOnlyList<string> Find(IEnumerable<ObservedField> fields)
    {
        var names = fields.Where(f => f.Node.Depth <= 2).Select(f => f.Node.Path).ToHashSet(StringComparer.Ordinal);
        return Signs.Where(s => s.Fields.Any(set => set.All(names.Contains))).Select(s => s.Name).ToList();
    }
}

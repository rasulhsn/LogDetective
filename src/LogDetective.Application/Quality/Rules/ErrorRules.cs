using LogDetective.Application.Detection;
using LogDetective.Application.Quality.Records;
using LogDetective.Application.Quality.Statistics;
using LogDetective.Domain.Logs;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality.Rules;

/// <summary>Whether an error record tells enough to find the cause.</summary>
internal static class ErrorRules
{
    private const string Exceptions = "Records with an exception";

    public static IReadOnlyList<ILogQualityRule> All { get; } =
    [
        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-001", Category = QualityCategory.Errors, Severity = QualitySeverity.Medium, Weight = 2, Applicability = Exceptions,
            Title = "Exceptions without a message", Description = "The exception has a type or a stack trace, but no message.",
            Impact = "The type says what kind of problem it was, but not which file, which value or which address.",
            Recommendation = "Pass the exception object to the logging library, not only its type. Give your own exceptions a message with the values that matter.",
            Verification = "Share of exceptions without a message.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.Exceptions,
        }, r => !r.Entry.HasException || r.IsUnreadable ? RuleVerdict.NotApplicable : RuleVerdict.Of(!string.IsNullOrWhiteSpace(r.Entry.ExceptionMessage))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-002", Category = QualityCategory.Errors, Severity = QualitySeverity.Medium, Weight = 2, Applicability = "Records with a stack trace or a message of an exception",
            Title = "Exceptions without a type", Description = "The record has a stack trace or an exception message, but does not name the type of the exception.",
            Impact = "Equal errors cannot be grouped, and alerts cannot be limited to one kind of error.",
            Recommendation = "Pass the exception object to the logging library instead of its message.",
            Verification = "Share of such records without a type.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.Exceptions,
        }, r => r.IsUnreadable || (r.Entry.StackTrace is null && r.Entry.ExceptionMessage is null) ? RuleVerdict.NotApplicable : RuleVerdict.Of(!string.IsNullOrWhiteSpace(r.Entry.ExceptionType))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-003", Category = QualityCategory.Errors, Severity = QualitySeverity.High, Weight = 3, Applicability = "Exceptions at level Error or above, or without a level",
            Title = "Exceptions without a stack trace", Description = "The type of the exception is known, but not where it was thrown.",
            Impact = "The place in the code has to be guessed. Common exceptions can come from hundreds of places.",
            Recommendation = "Pass the exception object as its own argument. Writing only its message drops the stack trace.",
            Verification = "Share of these exceptions without a stack trace.", Reference = QualityReference.OpenTelemetryConventions, Topic = QualityTopic.Exceptions, Related = ["ERR-004"],
        }, r => r.IsUnreadable || r.Entry.ExceptionType is null || r.Level is not (LogSeverity.Error or LogSeverity.Critical or LogSeverity.Unknown) ? RuleVerdict.NotApplicable : RuleVerdict.Of(!string.IsNullOrWhiteSpace(r.Entry.StackTrace))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-004", Category = QualityCategory.Errors, Severity = QualitySeverity.Medium, Limit = 50, Applicability = "Records with a stack trace",
            Title = "Stack traces that are cut off", Description = "The stack trace ends in the middle of a line or with an ellipsis.",
            Impact = "The inner exception, which is often the real cause, stands at the end and is missing.",
            Recommendation = "Raise the size limit of the transport or the collector, or shorten stack traces from the outside instead of from the end.",
            Verification = "Share of stack traces that are cut off.", Topic = QualityTopic.Exceptions, Related = ["ERR-003"],
            UnavailableReason = "Log Detective shortened these records itself, so it is not known how they end.",
        }, r => r.IsUnreadable || r.Entry.StackTrace is not { Length: > 0 } stack ? RuleVerdict.NotApplicable : r.Entry.ParseProblem == ParseProblem.SizeLimit ? RuleVerdict.Unknown : RuleVerdict.Of(!IsCut(stack))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-005", Category = QualityCategory.Errors, Severity = QualitySeverity.Medium, Applicability = "Exceptions whose message refers to an inner exception",
            Title = "Missing inner exceptions", Description = "The message says that the inner exception has the details, but the record does not contain one.",
            Impact = "The record says that the cause is known, but not what it is.",
            Recommendation = "Write the exception with all inner exceptions. In .NET this is what ToString() does.",
            Verification = "Share of these exceptions without an inner exception.", Topic = QualityTopic.Exceptions,
        }, r =>
        {
            const string hint = "inner exception";
            if (r.IsUnreadable || !r.Entry.HasException || (r.Entry.ExceptionMessage ?? r.Entry.Body).IndexOf(hint, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return RuleVerdict.NotApplicable;
            }

            var text = r.Entry.RawRecord ?? r.Entry.StackTrace ?? string.Empty;
            return RuleVerdict.Of(text.Contains("--->", StringComparison.Ordinal) || text.Contains("---\\u003E", StringComparison.OrdinalIgnoreCase) || text.Contains("Caused by", StringComparison.Ordinal) || text.Contains("InnerException", StringComparison.OrdinalIgnoreCase) ||
                                  text.Contains("inner_exception", StringComparison.OrdinalIgnoreCase));
        }),

        new QualityRule(new QualityRuleInfo
        {
            Id = "ERR-006", Category = QualityCategory.Errors, Severity = QualitySeverity.Low, Level = QualityRuleLevel.Transaction, IsHeuristic = true, Tolerated = 5, Limit = 80, Applicability = "Exceptions with an identifier of an operation",
            Title = "The same exception written several times", Description = "Within one operation the same exception is written again with another message, probably by the next layer.",
            Impact = "One failure looks like several. Error counts and alerts are too high, and reading takes longer.",
            Recommendation = "Write an exception where it is handled, and only there. Other layers pass it on or add their information to it.",
            Verification = "Share of exceptions that repeat an earlier one of the same operation. Retries with the same message do not count.", Reference = null, Topic = QualityTopic.Exceptions,
        }, c =>
        {
            const int window = 50_000;
            var known = new Dictionary<ulong, MessageTemplate?>();
            var order = new Queue<ulong>();
            c.JudgeInOrder(r =>
            {
                if (r.IsUnreadable || !r.Entry.HasException || r.OperationId is not { } id)
                {
                    return RuleVerdict.NotApplicable;
                }

                var key = StableHash.Of($"{id}\n{r.Entry.ExceptionType}\n{r.Entry.ExceptionMessage}");
                if (known.TryGetValue(key, out var first))
                {
                    return RuleVerdict.Of(ReferenceEquals(first, r.Template));
                }

                known[key] = r.Template;
                order.Enqueue(key);
                if (order.Count > window)
                {
                    known.Remove(order.Dequeue());
                }

                return RuleVerdict.Good;
            });
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-007", Category = QualityCategory.Errors, Severity = QualitySeverity.High, Weight = 3, Applicability = "Errors and exceptions, except those of a starting or stopping application",
            Title = "Errors without an identifier", Description = "The error does not say which request or message it belongs to.",
            Impact = "The records that led to the error cannot be found. This is the first thing that is needed after an incident.",
            Recommendation = "Make sure that error handlers run inside of the logging context of the request. Global handlers are often outside of it.",
            Verification = "Share of errors without any identifier.", Reference = QualityReference.TraceContext, Topic = QualityTopic.Correlation, Related = ["COR-001"],
        }, r => r.IsUnreadable || r.IsLifecycle || !(r.IsError || r.Entry.HasException) ? RuleVerdict.NotApplicable : RuleVerdict.Of(r.OperationId is not null)),

        new QualityRule(new QualityRuleInfo
        {
            Id = "ERR-008", Category = QualityCategory.Errors, Severity = QualitySeverity.Medium, Weight = 2, Limit = 50, Applicability = "Errors",
            Title = "Error messages that say nothing", Description = "The message is only a general sentence such as \"Something went wrong\".",
            Impact = "The reader learns that something failed, which the level already said.",
            Recommendation = "Say what was attempted, with what, and why it failed: \"Could not charge order {OrderId}: the payment service did not answer in {Timeout}\".",
            Verification = "Share of errors whose whole message matches the pattern.", Reference = QualityReference.OwaspLogging, Topic = QualityTopic.Exceptions, Related = ["ERR-009", "CTX-012"],
            Settings =
            [
                new("pattern", "General messages", DetectorSettingKind.Pattern,
                    @"^\W*((an?|the|some) )?((unexpected|unknown|internal|unhandled|general|fatal|server) )*(error|exception|failure|problem|issue)s?(( has)? (occurr?ed|happened|(been )?(encountered|thrown|caught|detected)))?( (while|during|when) (processing|handling|executing)( (the|your|a) (request|operation|message))?)?\W*$|^\W*(something went wrong|oops.*|failed|(the )?(operation|request|task|job|process) (has )?failed|error)\W*$",
                    "The whole message must match"),
            ],
        }, c =>
        {
            var pattern = c.Values.Pattern("pattern");
            c.Judge(r => r.IsUnreadable || !r.IsError ? RuleVerdict.NotApplicable : RuleVerdict.Of(!pattern.IsMatch(r.FirstLine)));
        }),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-009", Category = QualityCategory.Errors, Severity = QualitySeverity.Medium, IsHeuristic = true, Weight = 2, Applicability = "Errors without an exception",
            Title = "Errors without any detail", Description = "The error contains no value in its message, no field of its own and no exception.",
            Impact = "All records of this error look the same. It is not visible which customer, file or address was affected.",
            Recommendation = "Add the values that you would ask for first: the identifier of the affected object, the target of the call, the answer.",
            Verification = "Share of errors that carry no value at all.", Reference = QualityReference.OwaspLogging, Topic = QualityTopic.Exceptions, Related = ["ERR-008", "ERR-007"],
        }, r => r.IsUnreadable || !r.IsError || r.Entry.HasException ? RuleVerdict.NotApplicable
            : RuleVerdict.Of(StructureRules.HasValue(r.FirstLine) || r.HttpStatus is not null || r.Fields.Any(f => !f.IsEmpty && f.Kind != FieldKind.Object && f.Node.Role is FieldRole.None or FieldRole.Endpoint or FieldRole.Operation or FieldRole.Payload))),

        QualityRule.ForRecords(new QualityRuleInfo
        {
            Id = "ERR-010", Category = QualityCategory.Errors, Severity = QualitySeverity.High, Weight = 2, Limit = 30, Applicability = "Exceptions, and lines of a stack trace that are records of their own",
            Title = "Stack traces that are split into records", Description = "A line of a stack trace is a record of its own instead of a part of the error before it.",
            Impact = "The error and its stack trace are apart. Counts of records are far too high.",
            Recommendation = "Write one line per event (JSON does this), or configure the collector to join lines. If only Log Detective splits them, set the beginning of a record in a parser profile.",
            Verification = "Share of records that are a single line of a stack trace.", Topic = QualityTopic.Exceptions,
        }, r => IsFrame(r) ? RuleVerdict.Bad() : r.Entry.HasException ? RuleVerdict.Good : RuleVerdict.NotApplicable),
    ];

    private static bool IsFrame(QualityRecord record)
    {
        if (record.Entry.SeverityText is not null || record.Entry.ExceptionMessage is not null)
        {
            return false;
        }

        var line = record.FirstLine.AsSpan().TrimStart();
        return (line.StartsWith("at ") && line.Contains('(')) || line.StartsWith("Caused by: ") || line.StartsWith("---> ") || line.StartsWith("--- End of ") ||
               (line.StartsWith("File \"") && line.Contains(", line ", StringComparison.Ordinal)) || (line.StartsWith("... ") && line.TrimEnd().EndsWith(" more"));
    }

    private static bool IsCut(string stack)
    {
        var text = stack.AsSpan().TrimEnd();
        var last = text[(text.LastIndexOf('\n') + 1)..].Trim();
        return last.EndsWith("...") || last.EndsWith("…") || last.EndsWith("[truncated]", StringComparison.OrdinalIgnoreCase) || last.EndsWith("(truncated)", StringComparison.OrdinalIgnoreCase) ||
               (last.StartsWith("at ") && last.Contains('(') && !last.Contains(')'));
    }
}

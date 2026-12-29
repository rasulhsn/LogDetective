namespace LogDetective.Domain.Relationships;

/// <summary>What shares one clock. Machines have clocks, but logs often name only the service.</summary>
public enum ClockGrouping
{
    /// <summary>One clock per service; records without a service use their source.</summary>
    Service = 0,

    /// <summary>One clock per log source.</summary>
    Source = 1,

    /// <summary>One clock per host; records without a host use their service or source.</summary>
    Host = 2,
}

/// <summary>A moment of an exchange between two parties that has a fixed order.</summary>
public enum ClockEventPhase
{
    RequestSent = 0,
    RequestReceived = 1,
    ResponseSent = 2,
    ResponseReceived = 3,
    MessageSent = 4,
    MessageReceived = 5,
}

/// <summary>Says which records describe a moment of an exchange.</summary>
/// <param name="Condition">An LDQL condition, such as <c>message STARTS WITH "Request starting"</c>.</param>
public sealed record ClockEventRule(ClockEventPhase Phase, string Condition)
{
    /// <summary>Messages of ASP.NET Core and its HTTP client, and the messaging fields of OpenTelemetry.</summary>
    public static IReadOnlyList<ClockEventRule> Standard { get; } =
    [
        new(ClockEventPhase.RequestSent, "message STARTS WITH \"Sending HTTP request\""),
        new(ClockEventPhase.RequestReceived, "message STARTS WITH \"Request starting HTTP\""),
        new(ClockEventPhase.ResponseSent, "message STARTS WITH \"Request finished HTTP\""),
        new(ClockEventPhase.ResponseReceived, "message STARTS WITH \"Received HTTP response\""),
        new(ClockEventPhase.MessageSent, "messaging.operation IN (\"publish\", \"send\", \"create\")"),
        new(ClockEventPhase.MessageReceived, "messaging.operation IN (\"receive\", \"process\", \"deliver\")"),
    ];
}

/// <summary>How the clocks of the sources are compared.</summary>
public sealed record ClockSettings
{
    public ClockGrouping Grouping { get; init; } = ClockGrouping.Service;

    /// <summary>The clock that the others are compared with. Null lets the analysis choose.</summary>
    public string? Reference { get; init; }

    public IReadOnlyList<ClockEventRule> EventRules { get; init; } = ClockEventRule.Standard;

    /// <summary>Fields that identify a message. The first one with a value is used.</summary>
    public IReadOnlyList<string> MessageIdFields { get; init; } = ["message_id", "MessageId", "messageId", "messaging.message.id", "messaging.message_id"];

    /// <summary>Fields that name the message that caused a record.</summary>
    public IReadOnlyList<string> CausationIdFields { get; init; } = ["causation_id", "CausationId", "causationId"];
}

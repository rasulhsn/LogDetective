using LogDetective.Domain.Logs;
using LogDetective.Domain.Relationships;

namespace LogDetective.Application.Relationships;

/// <summary>A record of a transaction and the reason why it belongs to it.</summary>
/// <param name="Time">Timestamp after clock corrections.</param>
/// <param name="Score">1 for confirmed members; the product of the followed relationships for inferred ones.</param>
/// <param name="Hops">Number of inferred relationships between this record and the confirmed core.</param>
/// <param name="Reason">Rule and value, for example <c>Customer: C42</c>.</param>
public sealed record TransactionMember(LogEntry Entry, DateTimeOffset? Time, RelationshipKind Kind, double Score, int Hops, string Reason);

public enum TransactionIssueKind
{
    MissingParent = 0,
    Cycle,
    ClockSkew,
    WithoutTimestamp,
}

/// <summary>Something about the data that limits what can be concluded.</summary>
public sealed record TransactionIssue(TransactionIssueKind Kind, string Message);

/// <summary>A step from a cause to an effect, stated by a directed rule.</summary>
public sealed record TransactionLink(LogEntry From, LogEntry To, RelationshipKind Kind, string Reason);

/// <summary>Records that belong to one operation, reconstructed from every source.</summary>
public sealed class Transaction
{
    public required string Id { get; init; }

    /// <summary>Identifiers that hold the core together, as "rule: value".</summary>
    public required IReadOnlyList<string> Identifiers { get; init; }

    /// <summary>Records related through identifiers of the operation itself, in time order. Undated records come last.</summary>
    public required IReadOnlyList<TransactionMember> Confirmed { get; init; }

    /// <summary>Records of other operations that may be related. Never part of the numbers of this transaction.</summary>
    public required IReadOnlyList<TransactionMember> Inferred { get; init; }

    public required IReadOnlyList<TransactionLink> Links { get; init; }

    public required IReadOnlyList<TransactionIssue> Issues { get; init; }

    public required IReadOnlyList<string> Services { get; init; }

    public DateTimeOffset? Start { get; init; }

    public DateTimeOffset? End { get; init; }

    /// <summary>Time between the first and last observed record. Not a measured duration of the operation.</summary>
    public TimeSpan? ObservedDuration => End - Start;

    public int ErrorCount { get; init; }

    public bool HasErrors => ErrorCount > 0;
}

/// <summary>Everything found in one set of records.</summary>
/// <param name="Unrelated">Records without any identifier the rules know.</param>
/// <param name="Notes">Limits that were reached and rules that could not be used.</param>
public sealed record RelationshipResult(IReadOnlyList<Transaction> Transactions, int Unrelated, IReadOnlyList<ClockObservation> Clocks, IReadOnlyList<string> Notes);

/// <summary>
/// Effects that appear before their cause. The likely explanation is a clock difference; it is reported and never
/// corrected without the user.
/// </summary>
public sealed record ClockObservation(string CauseOrigin, string EffectOrigin, int Count, TimeSpan LargestDifference);

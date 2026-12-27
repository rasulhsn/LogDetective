namespace LogDetective.Application.Fields;

/// <summary>Value types shared by fields and LDQL.</summary>
public enum FieldType
{
    /// <summary>Known only when a record is read.</summary>
    Any = 0,
    Text,
    Number,
    Boolean,
    Time,
    Duration,
    Level,
}

public sealed record FieldDefinition(string Name, FieldType Type, string Description);

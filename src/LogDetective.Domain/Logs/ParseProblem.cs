namespace LogDetective.Domain.Logs;

/// <summary>
/// Why a record was not understood completely. The kinds separate damaged logs from the limits of this application, because
/// only the first say something about the logs.
/// </summary>
public enum ParseProblem
{
    None = 0,

    /// <summary>The text is not valid in its own format, for example broken JSON.</summary>
    InvalidContent,

    /// <summary>The record has a time, but it could not be read.</summary>
    UnreadTime,

    /// <summary>The record was longer than Log Detective reads. Its end is missing here, not in the log.</summary>
    SizeLimit,

    /// <summary>The record does not fit the log format that was chosen for the source.</summary>
    OtherFormat,
}

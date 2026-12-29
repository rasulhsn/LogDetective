namespace LogDetective.Application.Remote;

/// <summary>A small part of a remote file, to recognize it before it is chosen.</summary>
/// <param name="Text">Null when there is nothing to show; <paramref name="Note"/> then says why.</param>
/// <param name="Format">What the content looks like, for example "JSON lines".</param>
/// <param name="Note">Which part of the file is shown.</param>
public sealed record RemotePreview(string? Text, string? Format, string? Encoding, string Note)
{
    /// <summary>True when the text is the end of the file, so its last line is the interesting one.</summary>
    public bool IsEnd { get; init; }
}

public interface IRemotePreviewer
{
    /// <summary>Reads a few kilobytes at most, whatever the size of the file.</summary>
    Task<RemotePreview> PreviewAsync(RemoteLease connection, RemoteEntry file, CancellationToken cancellationToken);
}

using LogDetective.Domain.Sources;

namespace LogDetective.Application.Abstractions;

/// <summary>The disk space used by search indexes.</summary>
public interface IIndexStorage
{
    long SizeOnDisk { get; }

    int Count { get; }

    /// <summary>Deletes all indexes. They are made again when the files are read the next time.</summary>
    void Clear();
}

/// <param name="Total">Bytes of all files that are being indexed.</param>
public sealed record IndexProgress(string File, long Done, long Total);

/// <param name="Skipped">Files that are not indexed because they are small, compressed, or in a format that cannot be read from the middle.</param>
public sealed record IndexResult(int Indexed, int Skipped);

/// <summary>Implemented by connectors that can prepare a source, so that searching it takes less time.</summary>
public interface ISourceIndexer
{
    Task<IndexResult> BuildIndexAsync(LogSourceConfiguration configuration, IProgress<IndexProgress> progress, CancellationToken cancellationToken);
}

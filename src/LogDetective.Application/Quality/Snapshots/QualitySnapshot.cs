using LogDetective.Application.Quality.Scoring;
using LogDetective.Domain.Quality;

namespace LogDetective.Application.Quality;

/// <summary>A saved result in the list of a workspace.</summary>
/// <param name="Size">Bytes on the disk.</param>
public sealed record QualitySnapshotInfo(string Id, string Name, DateTimeOffset SavedAt, double? Score, QualityGrade Grade, string Profile, string Scope, long Records, long Size);

/// <summary>A saved result. It holds numbers and names, but no text of a record.</summary>
public sealed record QualitySnapshot(string Id, string Name, DateTimeOffset SavedAt, QualityAnalysis Analysis)
{
    /// <summary>
    /// Leaves out the texts of examples and values of fields. They are masked already, but a mask can miss something, and a
    /// file that is kept for months should not depend on that. References to the original records stay.
    /// </summary>
    public static QualitySnapshot Create(string name, QualityAnalysis analysis, DateTimeOffset now) => new(Guid.NewGuid().ToString("N"), name.Trim(), now, analysis with
    {
        Rules = analysis.Rules.Select(r => r with { Evidence = r.Evidence.Select(e => e with { Text = string.Empty }).ToList() }).ToList(),
        Fields = analysis.Fields.Select(f => f with { Examples = [] }).ToList(),
    });
}

/// <summary>Saved results on this computer. They belong to a workspace and are deleted with it.</summary>
public interface IQualitySnapshotStore
{
    /// <summary>The newest first.</summary>
    Task<IReadOnlyList<QualitySnapshotInfo>> ListAsync(string workspaceId, CancellationToken cancellationToken);

    /// <summary>Null when it was deleted.</summary>
    /// <exception cref="InvalidDataException">It was saved by a newer version or is damaged.</exception>
    Task<QualitySnapshot?> GetAsync(string id, CancellationToken cancellationToken);

    /// <summary>Saves the result and deletes those that the retention does not keep.</summary>
    /// <returns>How many were deleted.</returns>
    Task<int> SaveAsync(string workspaceId, QualitySnapshot snapshot, SnapshotRetention retention, CancellationToken cancellationToken);

    Task DeleteAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken);

    /// <returns>How many were deleted.</returns>
    Task<int> DeleteExpiredAsync(string workspaceId, SnapshotRetention retention, DateTimeOffset now, CancellationToken cancellationToken);
}

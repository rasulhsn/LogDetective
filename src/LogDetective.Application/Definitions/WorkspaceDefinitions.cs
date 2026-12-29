using LogDetective.Domain.Fields;
using LogDetective.Domain.Parsing;
using LogDetective.Domain.Relationships;
using LogDetective.Domain.Workspaces;

namespace LogDetective.Application.Definitions;

/// <summary>Definitions of the open workspace that engines and connectors need while they run.</summary>
public interface IWorkspaceDefinitions
{
    IReadOnlyList<ParserProfile> ParserProfiles { get; }

    IReadOnlyList<VirtualField> VirtualFields { get; }

    /// <summary>Includes the clock corrections behind the field <c>corrected_timestamp</c>.</summary>
    RelationshipSettings Relationships { get; }
}

/// <summary>
/// Holds a snapshot of the open workspace. Readers on other threads always see one complete snapshot, because a
/// workspace is immutable and only the reference is replaced.
/// </summary>
public sealed class WorkspaceDefinitions : IWorkspaceDefinitions
{
    private volatile Workspace? _workspace;

    public IReadOnlyList<ParserProfile> ParserProfiles => _workspace?.ParserProfiles ?? [];

    public IReadOnlyList<VirtualField> VirtualFields => _workspace?.VirtualFields ?? [];

    public RelationshipSettings Relationships => _workspace?.Relationships ?? new();

    public void Use(Workspace workspace) => _workspace = workspace;
}

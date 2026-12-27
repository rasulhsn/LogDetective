namespace LogDetective.Domain.Workspaces;

/// <summary>How the visualizations of a workspace are shown.</summary>
public sealed record ViewPreferences
{
    public string? GraphLayout { get; init; }

    public string? GraphNodeSize { get; init; }

    public string? GraphNodeColor { get; init; }

    public bool ShowInferred { get; init; } = true;

    /// <summary>Services that were moved by hand, with their position in the map.</summary>
    public IReadOnlyDictionary<string, GraphPosition> GraphPositions { get; init; } = new Dictionary<string, GraphPosition>();

    /// <summary>Group of each service in the map. Services without an entry stand alone.</summary>
    public IReadOnlyDictionary<string, string> GraphGroups { get; init; } = new Dictionary<string, string>();

    public string? TimelineMetric { get; init; }

    public string? TimelineLane { get; init; }
}

public sealed record GraphPosition(double X, double Y);

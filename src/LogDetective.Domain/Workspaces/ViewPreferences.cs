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

    public QualityViewPreferences Quality { get; init; } = new();
}

public sealed record GraphPosition(double X, double Y);

/// <summary>What the user last chose on the log quality page.</summary>
public sealed record QualityViewPreferences
{
    public string? Section { get; init; }

    public string? Scope { get; init; }

    public string? Mode { get; init; }

    public double SamplePercent { get; init; } = 10;

    public int QuickRecords { get; init; } = 20_000;

    /// <summary>The logging library of the code examples. Null: the one that the logs point to.</summary>
    public string? Framework { get; init; }

    /// <summary>Width of the details next to a list, by section.</summary>
    public IReadOnlyDictionary<string, double> DetailWidths { get; init; } = new Dictionary<string, double>();
}

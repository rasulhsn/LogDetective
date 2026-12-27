namespace LogDetective.Application.Settings;

/// <summary>User preferences persisted locally.</summary>
public sealed record AppSettings
{
    public AppTheme Theme { get; init; } = AppTheme.Dark;

    /// <summary>Upper bound of records kept for one query across all sources.</summary>
    public int MaxResults { get; init; } = 200_000;

    public int PageSize { get; init; } = 500;

    public int MaxConcurrentSources { get; init; } = 4;

    public int QueryTimeoutSeconds { get; init; } = 300;

    /// <summary>Default time range key: "all", "5m", "15m", "1h", "24h", "7d".</summary>
    public string DefaultTimeRange { get; init; } = "all";

    /// <summary>How timestamps without timezone information are interpreted.</summary>
    public UnzonedTimestampHandling UnzonedTimestamps { get; init; } = UnzonedTimestampHandling.AssumeLocal;

    public string? LastWorkspaceId { get; init; }

    public bool WarnBeforeSensitiveExport { get; init; } = true;

    /// <summary>AI features are optional and disabled by default (FR-093).</summary>
    public bool AiEnabled { get; init; }
}

public enum AppTheme
{
    Dark = 0,
    Light = 1,
}

public enum UnzonedTimestampHandling
{
    AssumeLocal = 0,
    AssumeUtc = 1,
}

namespace LogDetective.Domain.Sources;

public enum LogSourceType
{
    File = 0,
    SqlServer = 1,
    PostgreSql = 2,
    Loki = 3,
    Elasticsearch = 4,
    Docker = 5,
    WindowsEventLog = 6,
    Kubernetes = 7,
    OpenTelemetry = 8,

    /// <summary>Log files on a server, read over SSH (SFTP).</summary>
    Sftp = 9,

    /// <summary>Served by a plugin.</summary>
    Plugin = 100,
}

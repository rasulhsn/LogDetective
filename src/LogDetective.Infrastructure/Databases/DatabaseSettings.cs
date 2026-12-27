using LogDetective.Application.Sources;

namespace LogDetective.Infrastructure.Databases;

/// <summary>Setting keys of the SQL Server and PostgreSQL connectors (FR-018).</summary>
public static class DatabaseSettings
{
    public const string Host = "host";
    public const string Port = "port";
    public const string Database = "database";
    public const string AuthMode = "authMode";
    public const string Username = "username";
    public const string Secret = "secret";
    public const string Encryption = "encryption";
    public const string TrustServerCertificate = "trustServerCertificate";
    public const string ConnectTimeoutSeconds = "connectTimeoutSeconds";
    public const string Mode = "mode";
    public const string Schema = "schema";
    public const string Table = "table";
    public const string CustomQuery = "customQuery";
    public const string Mapping = "mapping";
    public const string MappingConfirmed = ColumnMapping.ConfirmedSetting;
    public const string PageSize = "pageSize";
    public const string UnzonedTimestamps = "unzonedTimestamps";

    public const string AuthWindows = "windows";
    public const string AuthPassword = "password";
    public const string ModeTable = "table";
    public const string ModeQuery = "query";

    public static IReadOnlyList<SettingDescriptor> For(bool sqlServer)
    {
        var settings = new List<SettingDescriptor>
        {
            new() { Key = Host, Label = "Server", Required = true, Placeholder = sqlServer ? "sql01.example.com or .\\SQLEXPRESS" : "db.example.com", Group = "Connection" },
            new() { Key = Port, Label = "Port", Kind = SettingKind.Number, Placeholder = sqlServer ? "1433 (optional)" : "5432", Group = "Connection" },
            new() { Key = Database, Label = "Database", Required = true, Group = "Connection" },
        };

        if (sqlServer)
        {
            settings.Add(new SettingDescriptor
            {
                Key = AuthMode, Label = "Authentication", Kind = SettingKind.Choice, DefaultValue = AuthWindows, Group = "Connection",
                Options = [new(AuthWindows, "Windows (current user)"), new(AuthPassword, "SQL Server login")],
            });
            settings.Add(new SettingDescriptor { Key = Username, Label = "Login", VisibleWhen = $"{AuthMode}={AuthPassword}", Group = "Connection" });
            settings.Add(new SettingDescriptor
            {
                Key = Secret, Label = "Password", Kind = SettingKind.Secret, VisibleWhen = $"{AuthMode}={AuthPassword}", Group = "Connection",
                Help = "Stored encrypted with Windows DPAPI for your user account.",
            });
            settings.Add(new SettingDescriptor
            {
                Key = Encryption, Label = "Encryption", Kind = SettingKind.Choice, DefaultValue = "mandatory", Group = "Connection",
                Options = [new("mandatory", "Mandatory (recommended)"), new("strict", "Strict (TDS 8)"), new("optional", "Optional")],
            });
            settings.Add(new SettingDescriptor
            {
                Key = TrustServerCertificate, Label = "Trust the server certificate", Kind = SettingKind.Boolean, DefaultValue = "false", Group = "Connection",
                Help = "Only for servers with a self-signed certificate. Never enabled automatically.",
            });
        }
        else
        {
            settings.Add(new SettingDescriptor { Key = Username, Label = "User name", Required = true, Group = "Connection" });
            settings.Add(new SettingDescriptor
            {
                Key = Secret, Label = "Password", Kind = SettingKind.Secret, Group = "Connection",
                Help = "Stored encrypted with Windows DPAPI for your user account.",
            });
            settings.Add(new SettingDescriptor
            {
                Key = Encryption, Label = "SSL mode", Kind = SettingKind.Choice, DefaultValue = "prefer", Group = "Connection",
                Options =
                [
                    new("verify-full", "Verify full (certificate and host name)"), new("verify-ca", "Verify certificate authority"),
                    new("require", "Require (no certificate check)"), new("prefer", "Prefer"), new("disable", "Disable"),
                ],
            });
        }

        settings.Add(new SettingDescriptor { Key = ConnectTimeoutSeconds, Label = "Connection timeout (seconds)", Kind = SettingKind.Number, DefaultValue = "15", Group = "Connection" });

        settings.Add(new SettingDescriptor
        {
            Key = Mode, Label = "Read logs from", Kind = SettingKind.Choice, DefaultValue = ModeTable, Group = "Data",
            Options = [new(ModeTable, "A table or view"), new(ModeQuery, "A custom read-only SELECT")],
        });
        settings.Add(new SettingDescriptor { Key = Schema, Label = "Schema", Discoverable = true, DefaultValue = sqlServer ? "dbo" : "public", Group = "Data" });
        settings.Add(new SettingDescriptor { Key = Table, Label = "Table or view", Discoverable = true, VisibleWhen = $"{Mode}={ModeTable}", Group = "Data" });
        settings.Add(new SettingDescriptor
        {
            Key = CustomQuery, Label = "Custom query", Kind = SettingKind.MultilineText, VisibleWhen = $"{Mode}={ModeQuery}", Group = "Data",
            Placeholder = "SELECT l.*, a.Name AS Service FROM Logs l JOIN Apps a ON a.Id = l.AppId",
            Help = "A single SELECT without ORDER BY. Statements that modify data are rejected, and the query runs in a read-only " +
                   "transaction. Use an account with read-only permissions: that is the real protection.",
        });
        settings.Add(new SettingDescriptor
        {
            Key = Mapping, Label = "Column mapping", Kind = SettingKind.FieldMapping, Group = "Mapping",
            Help = "Map columns to log fields. Unmapped columns are kept as attributes.",
        });
        settings.Add(new SettingDescriptor
        {
            Key = MappingConfirmed, Label = "I have checked this mapping", Kind = SettingKind.Boolean, DefaultValue = "false", Group = "Mapping",
            Help = "Searches run only after the mapping is confirmed.",
        });
        settings.Add(new SettingDescriptor
        {
            Key = UnzonedTimestamps, Label = "Timestamps without zone are", Kind = SettingKind.Choice, DefaultValue = "utc", Group = "Mapping",
            Options = [new("utc", "UTC"), new("local", "Local time of this computer")],
        });
        settings.Add(new SettingDescriptor { Key = PageSize, Label = "Rows per request", Kind = SettingKind.Number, DefaultValue = "1000", Group = "Mapping" });
        return settings;
    }
}

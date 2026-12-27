namespace LogDetective.Domain.Sources;

/// <summary>
/// Provider-specific, non-secret settings of a source. Secrets are never stored here:
/// <see cref="CredentialReference"/> points to an entry in the protected secret store.
/// </summary>
public sealed record LogSourceConfiguration
{
    public IReadOnlyDictionary<string, string> Settings { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string? CredentialReference { get; init; }

    public string? Get(string key) =>
        Settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    public bool GetBool(string key, bool defaultValue = false) =>
        Get(key) is { } value && bool.TryParse(value, out var parsed) ? parsed : defaultValue;

    public int GetInt(string key, int defaultValue) =>
        Get(key) is { } value && int.TryParse(value, out var parsed) ? parsed : defaultValue;

    public LogSourceConfiguration With(string key, string? value)
    {
        var copy = new Dictionary<string, string>(Settings, StringComparer.OrdinalIgnoreCase);
        if (value is null)
        {
            copy.Remove(key);
        }
        else
        {
            copy[key] = value;
        }

        return this with { Settings = copy };
    }

    public static LogSourceConfiguration From(params (string Key, string Value)[] settings)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings)
        {
            dict[key] = value;
        }

        return new LogSourceConfiguration { Settings = dict };
    }
}

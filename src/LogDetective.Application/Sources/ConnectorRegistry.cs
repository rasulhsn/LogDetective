using LogDetective.Application.Abstractions;

namespace LogDetective.Application.Sources;

/// <summary>Resolves connectors registered through dependency injection by their provider id.</summary>
public sealed class ConnectorRegistry
{
    private readonly Dictionary<string, ILogSourceConnector> _connectors;

    public ConnectorRegistry(IEnumerable<ILogSourceConnector> connectors)
    {
        _connectors = new Dictionary<string, ILogSourceConnector>(StringComparer.OrdinalIgnoreCase);
        foreach (var connector in connectors)
        {
            if (!_connectors.TryAdd(connector.ProviderId, connector))
            {
                throw new InvalidOperationException($"Duplicate connector provider id '{connector.ProviderId}'.");
            }
        }
    }

    public IReadOnlyCollection<ILogSourceConnector> All => _connectors.Values;

    public ILogSourceConnector Get(string providerId) =>
        _connectors.TryGetValue(providerId, out var connector)
            ? connector
            : throw new KeyNotFoundException($"No connector is registered for provider '{providerId}'.");

    public bool TryGet(string providerId, out ILogSourceConnector connector) =>
        _connectors.TryGetValue(providerId, out connector!);
}

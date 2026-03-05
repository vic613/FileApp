using CloudServer.Models;
using System.Collections.Concurrent;

namespace CloudServer.Services;

public sealed class ClientConnectionStore
{
    private readonly ConcurrentDictionary<string, ClientConnection> _byClientId = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _clientIdByConnectionId = new(StringComparer.OrdinalIgnoreCase);

    public void Register(string clientId, string connectionId)
    {
        var connectedAt = DateTimeOffset.UtcNow;

        _byClientId.AddOrUpdate(
            clientId,
            _ =>
            {
                _clientIdByConnectionId[connectionId] = clientId;
                return new ClientConnection(clientId, connectionId, connectedAt);
            },
            (_, existing) =>
            {
                _clientIdByConnectionId.TryRemove(existing.ConnectionId, out string? _);
                _clientIdByConnectionId[connectionId] = clientId;
                return new ClientConnection(clientId, connectionId, connectedAt);
            });
    }

    public bool TryGetConnectionId(string clientId, out string connectionId)
    {
        if (_byClientId.TryGetValue(clientId, out var connection))
        {
            connectionId = connection.ConnectionId;
            return true;
        }

        connectionId = string.Empty;
        return false;
    }

    public bool RemoveByConnectionId(string connectionId, out string? clientId)
    {
        if (!_clientIdByConnectionId.TryRemove(connectionId, out clientId))
        {
            return false;
        }

        _byClientId.TryRemove(clientId, out _);
        return true;
    }

    public bool TryGetClientIdByConnectionId(string connectionId, out string clientId)
    {
        if (_clientIdByConnectionId.TryGetValue(connectionId, out var foundClientId) &&
            !string.IsNullOrWhiteSpace(foundClientId))
        {
            clientId = foundClientId;
            return true;
        }

        clientId = string.Empty;
        return false;
    }

    public IReadOnlyCollection<ConnectedClient> Snapshot()
    {
        return _byClientId.Values
            .OrderBy(item => item.ClientId, StringComparer.OrdinalIgnoreCase)
            .Select(item => new ConnectedClient(item.ClientId, item.ConnectionId, item.ConnectedAtUtc))
            .ToArray();
    }

    private sealed record ClientConnection(string ClientId, string ConnectionId, DateTimeOffset ConnectedAtUtc);
}

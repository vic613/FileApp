using CloudServer.Services;
using Microsoft.AspNetCore.SignalR;

namespace CloudServer.Hubs;

public sealed class ClientHub : Hub
{
    private readonly ClientConnectionStore _connections;
    private readonly TransferTracker _transfers;

    public ClientHub(ClientConnectionStore connections, TransferTracker transfers)
    {
        _connections = connections;
        _transfers = transfers;
    }

    public override Task OnConnectedAsync()
    {
        var httpContext = Context.GetHttpContext();
        var clientId = httpContext?.Request.Query["clientId"].ToString();

        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new HubException("Query parameter 'clientId' is required.");
        }

        _connections.Register(clientId, Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _connections.RemoveByConnectionId(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(exception);
    }

    public Task ReportUploadSuccess(string transferId, string remotePath, long bytesSent)
    {
        if (!_connections.TryGetClientIdByConnectionId(Context.ConnectionId, out var reporterClientId))
        {
            return Task.CompletedTask;
        }

        if (!_transfers.TryGet(transferId, out var transfer))
        {
            return Task.CompletedTask;
        }

        if (!string.Equals(transfer.ClientId, reporterClientId, StringComparison.OrdinalIgnoreCase))
        {
            _transfers.Fail(transferId, "Client mismatch while reporting transfer result.");
            return Task.CompletedTask;
        }

        _transfers.CompleteSuccess(transferId, bytesSent, remotePath);
        return Task.CompletedTask;
    }

    public Task ReportUploadFailure(string transferId, string error)
    {
        if (!_connections.TryGetClientIdByConnectionId(Context.ConnectionId, out var reporterClientId))
        {
            return Task.CompletedTask;
        }

        if (!_transfers.TryGet(transferId, out var transfer))
        {
            return Task.CompletedTask;
        }

        if (!string.Equals(transfer.ClientId, reporterClientId, StringComparison.OrdinalIgnoreCase))
        {
            _transfers.Fail(transferId, "Client mismatch while reporting transfer failure.");
            return Task.CompletedTask;
        }

        _transfers.Fail(transferId, $"Client reported failure: {error}");
        return Task.CompletedTask;
    }
}

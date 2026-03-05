namespace CloudServer.Models;

public sealed record DownloadRequest(string? SourcePath = null, int? TimeoutSeconds = null, string? PreferredFileName = null);

public sealed record StartUploadCommand(string TransferId, string RemotePath, string? SourcePath);

public sealed record TransferResult(
    string TransferId,
    string ClientId,
    bool Success,
    string Message,
    long BytesReceived,
    string? StoredPath,
    DateTimeOffset CompletedAtUtc);

public sealed record ConnectedClient(string ClientId, string ConnectionId, DateTimeOffset ConnectedAtUtc);

using CloudServer.Models;
using System.Collections.Concurrent;

namespace CloudServer.Services;

public sealed class TransferTracker
{
    private readonly ConcurrentDictionary<string, TransferState> _transfers = new(StringComparer.OrdinalIgnoreCase);

    public TransferState Create(string clientId, string? sourcePath, string? preferredFileName)
    {
        var transferId = Guid.NewGuid().ToString("N");
        var safeFileName = string.IsNullOrWhiteSpace(preferredFileName)
            ? "payload.bin"
            : Path.GetFileName(preferredFileName);

        var state = new TransferState(transferId, clientId, sourcePath, safeFileName, DateTimeOffset.UtcNow);

        if (!_transfers.TryAdd(transferId, state))
        {
            throw new InvalidOperationException($"Unable to create transfer state for {transferId}.");
        }

        return state;
    }

    public bool TryGet(string transferId, out TransferState state)
    {
        return _transfers.TryGetValue(transferId, out state!);
    }

    public bool CompleteSuccess(string transferId, long bytesReceived, string storedPath)
    {
        if (!_transfers.TryRemove(transferId, out var state))
        {
            return false;
        }

        var result = new TransferResult(
            state.TransferId,
            state.ClientId,
            true,
            "Transfer completed successfully.",
            bytesReceived,
            storedPath,
            DateTimeOffset.UtcNow);

        return state.Completion.TrySetResult(result);
    }

    public bool Fail(string transferId, string message)
    {
        if (!_transfers.TryRemove(transferId, out var state))
        {
            return false;
        }

        var result = new TransferResult(
            state.TransferId,
            state.ClientId,
            false,
            message,
            0,
            null,
            DateTimeOffset.UtcNow);

        return state.Completion.TrySetResult(result);
    }
}

public sealed class TransferState
{
    public TransferState(string transferId, string clientId, string? sourcePath, string preferredFileName, DateTimeOffset createdAtUtc)
    {
        TransferId = transferId;
        ClientId = clientId;
        SourcePath = sourcePath;
        PreferredFileName = preferredFileName;
        CreatedAtUtc = createdAtUtc;
        Completion = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public string TransferId { get; }

    public string ClientId { get; }

    public string? SourcePath { get; }

    public string PreferredFileName { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public TaskCompletionSource<TransferResult> Completion { get; }
}

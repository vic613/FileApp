using CloudServer;
using CloudServer.Hubs;
using CloudServer.Models;
using CloudServer.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.OpenApi.Models;

if (CloudAdminCli.ShouldRun(args))
{
    Environment.ExitCode = await CloudAdminCli.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Cloud Server API",
        Version = "v1",
        Description = "APIs for listing connected clients and triggering on-demand file transfers."
    });
});

builder.Services.AddSignalR();
builder.Services.AddSingleton<ClientConnectionStore>();
builder.Services.AddSingleton<TransferTracker>();

var app = builder.Build();
var sftpRemoteRoot = app.Configuration["Sftp:RemoteRoot"] ?? "/incoming";

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => Results.Ok(new
{
    message = "Cloud server is running.",
    hub = "/client-hub",
    clients = "/api/clients",
    download = "POST /api/downloads/{clientId}",
    transferMode = "Client uploads to SFTP using WinSCP .NET and reports completion."
}));

app.MapHub<ClientHub>("/client-hub");

app.MapGet("/api/clients", (ClientConnectionStore connections) =>
{
    return Results.Ok(connections.Snapshot());
})
.WithName("GetConnectedClients")
.WithSummary("List connected on-prem clients")
.WithDescription("Returns all currently connected clients over SignalR.")
.Produces<IReadOnlyCollection<ConnectedClient>>(StatusCodes.Status200OK);

app.MapPost("/api/downloads/{clientId}", async (
    string clientId,
    [FromBody] DownloadRequest? requestBody,
    IHubContext<ClientHub> hubContext,
    ClientConnectionStore connections,
    TransferTracker transfers,
    CancellationToken cancellationToken) =>
{
    if (!connections.TryGetConnectionId(clientId, out var connectionId))
    {
        return Results.NotFound(new { message = $"Client '{clientId}' is not connected." });
    }

    var commandRequest = requestBody ?? new DownloadRequest();
    var timeoutSeconds = commandRequest.TimeoutSeconds is > 0 and <= 3600
        ? commandRequest.TimeoutSeconds.Value
        : 300;

    var transfer = transfers.Create(clientId, commandRequest.SourcePath, commandRequest.PreferredFileName);
    var remotePath = BuildRemotePath(sftpRemoteRoot, transfer);

    var command = new StartUploadCommand(transfer.TransferId, remotePath, transfer.SourcePath);
    await hubContext.Clients.Client(connectionId).SendAsync("StartUpload", command, cancellationToken);

    try
    {
        var result = await transfer.Completion.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
        return result.Success ? Results.Ok(result) : Results.BadRequest(result);
    }
    catch (TimeoutException)
    {
        transfers.Fail(transfer.TransferId, $"Transfer timed out after {timeoutSeconds} seconds.");
        return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
    }
})
.WithName("TriggerClientDownload")
.WithSummary("Trigger on-demand transfer for a client")
.WithDescription("Requests a connected on-prem client to upload its file to SFTP, then waits for completion.")
.Produces<TransferResult>(StatusCodes.Status200OK)
.Produces<TransferResult>(StatusCodes.Status400BadRequest)
.Produces(StatusCodes.Status404NotFound)
.Produces(StatusCodes.Status504GatewayTimeout);

static string BuildRemotePath(string remoteRoot, TransferState transfer)
{
    var safeRoot = string.IsNullOrWhiteSpace(remoteRoot) ? "/incoming" : remoteRoot.TrimEnd('/');
    var safeClientId = SanitizeSegment(transfer.ClientId);
    var safeFileName = SanitizeSegment(transfer.PreferredFileName);
    var remoteFileName = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{transfer.TransferId}_{safeFileName}";
    return $"{safeRoot}/{safeClientId}/{remoteFileName}";
}

static string SanitizeSegment(string input)
{
    var invalidChars = Path.GetInvalidFileNameChars();
    var cleaned = new string(input.Select(ch => invalidChars.Contains(ch) ? '_' : ch).ToArray());
    return string.IsNullOrWhiteSpace(cleaned) ? "unknown" : cleaned;
}

app.Run();

using Microsoft.AspNetCore.SignalR.Client;
using WinSCP;

const long DefaultPayloadSizeBytes = 100L * 1024 * 1024;

var options = ClientOptions.Parse(args);

if (options.ShowHelp)
{
    Console.WriteLine(ClientOptions.Usage);
    return;
}

if (!string.IsNullOrWhiteSpace(options.ParseError))
{
    Console.WriteLine(options.ParseError);
    Console.WriteLine(ClientOptions.Usage);
    Environment.ExitCode = 1;
    return;
}

if (string.IsNullOrWhiteSpace(options.ClientId))
{
    Console.WriteLine("--clientId is required.");
    Console.WriteLine(ClientOptions.Usage);
    Environment.ExitCode = 1;
    return;
}

var validationError = options.Validate();
if (!string.IsNullOrWhiteSpace(validationError))
{
    Console.WriteLine(validationError);
    Console.WriteLine(ClientOptions.Usage);
    Environment.ExitCode = 1;
    return;
}

var ensureDirectoryError = EnsureParentDirectoryForFilePath(options.FilePath);
if (!string.IsNullOrWhiteSpace(ensureDirectoryError))
{
    Console.WriteLine(ensureDirectoryError);
    Environment.ExitCode = 1;
    return;
}

var ensurePayloadError = EnsurePayloadFileExists(options.FilePath, DefaultPayloadSizeBytes);
if (!string.IsNullOrWhiteSpace(ensurePayloadError))
{
    Console.WriteLine(ensurePayloadError);
    Environment.ExitCode = 1;
    return;
}

using var stopCts = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stopCts.Cancel();
};

var hubUrl = $"{options.ServerUrl.TrimEnd('/')}/client-hub?clientId={Uri.EscapeDataString(options.ClientId)}";
var connection = new HubConnectionBuilder()
    .WithUrl(hubUrl)
    .WithAutomaticReconnect()
    .Build();

connection.Reconnecting += error =>
{
    Console.WriteLine($"Reconnecting to server: {error?.Message}");
    return Task.CompletedTask;
};

connection.Reconnected += newConnectionId =>
{
    Console.WriteLine($"Reconnected. ConnectionId={newConnectionId}");
    return Task.CompletedTask;
};

connection.Closed += async error =>
{
    if (stopCts.IsCancellationRequested)
    {
        return;
    }

    Console.WriteLine($"Connection closed: {error?.Message}. Retrying...");
    await ConnectWithRetryAsync(connection, stopCts.Token);
};

connection.On<StartUploadCommand>("StartUpload", async command =>
{
    var sourcePath = string.IsNullOrWhiteSpace(command.SourcePath)
        ? options.FilePath
        : command.SourcePath;

    await UploadFileBySftpAsync(connection, sourcePath, command, options);
});

await ConnectWithRetryAsync(connection, stopCts.Token);
Console.WriteLine($"Client '{options.ClientId}' connected. Waiting for transfer commands...");

try
{
    await Task.Delay(Timeout.Infinite, stopCts.Token);
}
catch (OperationCanceledException)
{
    // Expected when Ctrl+C is pressed.
}

await connection.DisposeAsync();

static async Task UploadFileBySftpAsync(
    HubConnection connection,
    string sourcePath,
    StartUploadCommand command,
    ClientOptions options)
{
    if (!File.Exists(sourcePath))
    {
        await ReportFailureSafe(connection, command.TransferId, $"Source file not found: {sourcePath}");
        return;
    }

    try
    {
        using var session = new Session
        {
            ExecutablePath = options.ResolveWinScpPath()
        };

        var sessionOptions = options.ToSessionOptions();
        session.Open(sessionOptions);

        var remoteDirectory = GetRemoteDirectory(command.RemotePath);
        EnsureRemoteDirectory(session, remoteDirectory);

        var transferOptions = new TransferOptions
        {
            TransferMode = TransferMode.Binary
        };

        var transferResult = session.PutFiles(sourcePath, command.RemotePath, false, transferOptions);
        transferResult.Check();

        var bytesSent = new FileInfo(sourcePath).Length;
        await ReportSuccessSafe(connection, command.TransferId, command.RemotePath, bytesSent);

        Console.WriteLine($"Transfer {command.TransferId} completed to '{command.RemotePath}'.");
    }
    catch (Exception ex)
    {
        await ReportFailureSafe(connection, command.TransferId, ex.Message);
    }
}

static string GetRemoteDirectory(string remotePath)
{
    var index = remotePath.LastIndexOf('/');
    return index > 0 ? remotePath[..index] : "/";
}

static void EnsureRemoteDirectory(Session session, string remoteDirectory)
{
    if (string.IsNullOrWhiteSpace(remoteDirectory) || remoteDirectory == "/")
    {
        return;
    }

    var segments = remoteDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries);
    var current = string.Empty;

    foreach (var segment in segments)
    {
        current += "/" + segment;
        if (!session.FileExists(current))
        {
            session.CreateDirectory(current);
        }
    }
}

static async Task ReportSuccessSafe(HubConnection connection, string transferId, string remotePath, long bytesSent)
{
    try
    {
        await connection.InvokeAsync("ReportUploadSuccess", transferId, remotePath, bytesSent);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Could not report success to server: {ex.Message}");
    }
}

static async Task ReportFailureSafe(HubConnection connection, string transferId, string message)
{
    Console.WriteLine($"Transfer {transferId} failed: {message}");

    try
    {
        await connection.InvokeAsync("ReportUploadFailure", transferId, message);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Could not report failure to server: {ex.Message}");
    }
}

static string? EnsureParentDirectoryForFilePath(string filePath)
{
    try
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return "File path is empty.";
        }

        var fullPath = Path.GetFullPath(filePath);
        var targetDirectory = Path.GetDirectoryName(fullPath);

        if (Directory.Exists(fullPath) && string.IsNullOrWhiteSpace(targetDirectory))
        {
            targetDirectory = fullPath;
        }

        if (string.IsNullOrWhiteSpace(targetDirectory))
        {
            return null;
        }

        if (!Directory.Exists(targetDirectory))
        {
            Directory.CreateDirectory(targetDirectory);
            Console.WriteLine($"Created local directory: {targetDirectory}");
        }

        return null;
    }
    catch (Exception ex)
    {
        return $"Could not create local directory for file path '{filePath}': {ex.Message}";
    }
}

static string? EnsurePayloadFileExists(string filePath, long sizeBytes)
{
    try
    {
        if (File.Exists(filePath))
        {
            return null;
        }

        using var fs = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        fs.SetLength(sizeBytes);
        Console.WriteLine($"Created placeholder payload: {filePath} ({sizeBytes} bytes)");
        return null;
    }
    catch (Exception ex)
    {
        return $"Could not create payload file '{filePath}': {ex.Message}";
    }
}

static async Task ConnectWithRetryAsync(HubConnection connection, CancellationToken cancellationToken)
{
    while (!cancellationToken.IsCancellationRequested)
    {
        try
        {
            await connection.StartAsync(cancellationToken);
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Connect failed: {ex.Message}. Retrying in 5 seconds...");
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }
    }
}

internal sealed record StartUploadCommand(string TransferId, string RemotePath, string? SourcePath);

internal sealed class ClientOptions
{
    public const string Usage = @"Usage:
  dotnet run --project OnPremClient -- --clientId restaurant-001 --filePath C:\Data\payload.bin --serverUrl http://localhost:5000 --sftpHost sftp.example.com --sftpUser upload-user --sftpPassword secret --sftpHostKey ""ssh-ed25519 255 xx:xx:xx:...""

Options:
  --clientId         Required. Unique id for this on-prem client.
  --filePath         Optional. Default local file path to upload when server requests transfer.
  --serverUrl        Optional. Cloud server URL. Default: http://localhost:5000
  --sftpHost         Required. SFTP server hostname.
  --sftpPort         Optional. Default: 22
  --sftpUser         Required. SFTP username.
  --sftpPassword     Optional. SFTP password.
  --sftpKeyPath      Optional. Private key path for SFTP auth.
  --sftpHostKey      Required unless --allowAnyHostKey is provided.
  --allowAnyHostKey  Optional. Demo-only; disables host key verification.
  --winscpPath       Optional. Path to winscp.exe. Default: winscp.exe in output directory.
  --envFile          Optional. Path to .env file. Default: .env in working directory.
  --help             Show this help.

Environment variable fallback (CLI args override env):
  FILEAPP_CLIENT_ID
  FILEAPP_FILE_PATH
  FILEAPP_SERVER_URL
  FILEAPP_SFTP_HOST
  FILEAPP_SFTP_PORT
  FILEAPP_SFTP_USER
  FILEAPP_SFTP_PASSWORD
  FILEAPP_SFTP_KEY_PATH
  FILEAPP_SFTP_HOST_KEY
  FILEAPP_ALLOW_ANY_HOST_KEY
  FILEAPP_WINSCP_PATH
  FILEAPP_ENV_FILE

Default env-file lookup (if --envFile/FILEAPP_ENV_FILE not provided):
  ./.env
  ./OnPremClient/.env";

    private const string EnvClientId = "FILEAPP_CLIENT_ID";
    private const string EnvFilePath = "FILEAPP_FILE_PATH";
    private const string EnvServerUrl = "FILEAPP_SERVER_URL";
    private const string EnvSftpHost = "FILEAPP_SFTP_HOST";
    private const string EnvSftpPort = "FILEAPP_SFTP_PORT";
    private const string EnvSftpUser = "FILEAPP_SFTP_USER";
    private const string EnvSftpPassword = "FILEAPP_SFTP_PASSWORD";
    private const string EnvSftpKeyPath = "FILEAPP_SFTP_KEY_PATH";
    private const string EnvSftpHostKey = "FILEAPP_SFTP_HOST_KEY";
    private const string EnvAllowAnyHostKey = "FILEAPP_ALLOW_ANY_HOST_KEY";
    private const string EnvWinScpPath = "FILEAPP_WINSCP_PATH";
    private const string EnvEnvFilePath = "FILEAPP_ENV_FILE";
    private const string DefaultEnvFile = ".env";

    public bool ShowHelp { get; init; }

    public string? ParseError { get; init; }

    public string ClientId { get; init; } = string.Empty;

    public string FilePath { get; init; } = @"C:\Data\payload.bin";

    public string ServerUrl { get; init; } = "http://localhost:5000";

    public string SftpHost { get; init; } = string.Empty;

    public int SftpPort { get; init; } = 22;

    public string SftpUser { get; init; } = string.Empty;

    public string? SftpPassword { get; init; }

    public string? SftpPrivateKeyPath { get; init; }

    public string? SftpHostKeyFingerprint { get; init; }

    public bool AllowAnyHostKey { get; init; }

    public string? WinScpExecutablePath { get; init; }

    public static ClientOptions Parse(string[] args)
    {
        if (args.Any(arg => arg is "--help" or "-h"))
        {
            return new ClientOptions { ShowHelp = true };
        }

        var envFileFromArgs = GetValue(args, "--envFile");
        var envFileFromEnv = Environment.GetEnvironmentVariable(EnvEnvFilePath);

        if (!string.IsNullOrWhiteSpace(envFileFromArgs) || !string.IsNullOrWhiteSpace(envFileFromEnv))
        {
            var explicitPath = !string.IsNullOrWhiteSpace(envFileFromArgs) ? envFileFromArgs : envFileFromEnv;
            var explicitLoadError = LoadDotEnv(explicitPath!, failIfMissing: true);
            if (!string.IsNullOrWhiteSpace(explicitLoadError))
            {
                return new ClientOptions { ParseError = explicitLoadError };
            }
        }
        else
        {
            var defaultCandidates = new[]
            {
                DefaultEnvFile,
                Path.Combine("OnPremClient", DefaultEnvFile)
            };

            foreach (var candidate in defaultCandidates)
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                var defaultLoadError = LoadDotEnv(candidate, failIfMissing: false);
                if (!string.IsNullOrWhiteSpace(defaultLoadError))
                {
                    return new ClientOptions { ParseError = defaultLoadError };
                }

                break;
            }
        }

        var port = GetIntValueOrEnv(args, "--sftpPort", EnvSftpPort, 22, 1, 65535);

        return new ClientOptions
        {
            ClientId = GetValueOrEnv(args, "--clientId", EnvClientId) ?? string.Empty,
            FilePath = GetValueOrEnv(args, "--filePath", EnvFilePath) ?? @"C:\Data\payload.bin",
            ServerUrl = GetValueOrEnv(args, "--serverUrl", EnvServerUrl) ?? "http://localhost:5000",
            SftpHost = GetValueOrEnv(args, "--sftpHost", EnvSftpHost) ?? string.Empty,
            SftpPort = port,
            SftpUser = GetValueOrEnv(args, "--sftpUser", EnvSftpUser) ?? string.Empty,
            SftpPassword = GetValueOrEnv(args, "--sftpPassword", EnvSftpPassword),
            SftpPrivateKeyPath = GetValueOrEnv(args, "--sftpKeyPath", EnvSftpKeyPath),
            SftpHostKeyFingerprint = GetValueOrEnv(args, "--sftpHostKey", EnvSftpHostKey),
            AllowAnyHostKey = GetBoolValueOrEnv(args, "--allowAnyHostKey", EnvAllowAnyHostKey),
            WinScpExecutablePath = GetValueOrEnv(args, "--winscpPath", EnvWinScpPath)
        };
    }

    public string? Validate()
    {
        if (!Uri.TryCreate(ServerUrl, UriKind.Absolute, out var serverUri) ||
            (serverUri.Scheme != Uri.UriSchemeHttp && serverUri.Scheme != Uri.UriSchemeHttps))
        {
            return "--serverUrl must be an absolute HTTP/HTTPS URL. Example: http://localhost:5000";
        }

        if (string.IsNullOrWhiteSpace(SftpHost))
        {
            return "--sftpHost is required.";
        }

        if (string.IsNullOrWhiteSpace(SftpUser))
        {
            return "--sftpUser is required.";
        }

        if (string.IsNullOrWhiteSpace(SftpPassword) && string.IsNullOrWhiteSpace(SftpPrivateKeyPath))
        {
            return "Either --sftpPassword or --sftpKeyPath is required.";
        }

        if (!AllowAnyHostKey && string.IsNullOrWhiteSpace(SftpHostKeyFingerprint))
        {
            return "--sftpHostKey is required unless --allowAnyHostKey is specified.";
        }

        if (!string.IsNullOrWhiteSpace(SftpPrivateKeyPath) && !File.Exists(SftpPrivateKeyPath))
        {
            return $"Private key file not found: {SftpPrivateKeyPath}";
        }

        var winScpPath = ResolveWinScpPath();
        if (!File.Exists(winScpPath))
        {
            return $"winscp.exe not found at: {winScpPath}. Provide --winscpPath or copy winscp.exe next to the app.";
        }

        return null;
    }

    public string ResolveWinScpPath()
    {
        if (!string.IsNullOrWhiteSpace(WinScpExecutablePath))
        {
            return WinScpExecutablePath;
        }

        return Path.Combine(AppContext.BaseDirectory, "winscp.exe");
    }

    public SessionOptions ToSessionOptions()
    {
        var sessionOptions = new SessionOptions
        {
            Protocol = Protocol.Sftp,
            HostName = SftpHost,
            PortNumber = SftpPort,
            UserName = SftpUser
        };

        if (!string.IsNullOrWhiteSpace(SftpPassword))
        {
            sessionOptions.Password = SftpPassword;
        }

        if (!string.IsNullOrWhiteSpace(SftpPrivateKeyPath))
        {
            sessionOptions.SshPrivateKeyPath = SftpPrivateKeyPath;
        }

        if (AllowAnyHostKey)
        {
            sessionOptions.SshHostKeyPolicy = SshHostKeyPolicy.GiveUpSecurityAndAcceptAny;
        }
        else
        {
            sessionOptions.SshHostKeyPolicy = SshHostKeyPolicy.Check;
            sessionOptions.SshHostKeyFingerprint = SftpHostKeyFingerprint;
        }

        return sessionOptions;
    }

    private static string? GetValue(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static string? GetValueOrEnv(string[] args, string key, string envName)
    {
        var fromArgs = GetValue(args, key);
        if (!string.IsNullOrWhiteSpace(fromArgs))
        {
            return fromArgs;
        }

        var fromEnv = Environment.GetEnvironmentVariable(envName);
        return string.IsNullOrWhiteSpace(fromEnv) ? null : fromEnv;
    }

    private static int GetIntValueOrEnv(string[] args, string key, string envName, int defaultValue, int min, int max)
    {
        var text = GetValueOrEnv(args, key, envName);
        if (!int.TryParse(text, out var parsed))
        {
            return defaultValue;
        }

        return Math.Clamp(parsed, min, max);
    }

    private static bool GetBoolValueOrEnv(string[] args, string key, string envName)
    {
        if (args.Any(arg => string.Equals(arg, key, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var fromEnv = Environment.GetEnvironmentVariable(envName);
        if (string.IsNullOrWhiteSpace(fromEnv))
        {
            return false;
        }

        if (bool.TryParse(fromEnv, out var parsed))
        {
            return parsed;
        }

        return string.Equals(fromEnv, "1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fromEnv, "yes", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fromEnv, "y", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fromEnv, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static string? LoadDotEnv(string path, bool failIfMissing)
    {
        try
        {
            if (!File.Exists(path))
            {
                return failIfMissing ? $"Env file not found: {path}" : null;
            }

            foreach (var rawLine in File.ReadLines(path))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.StartsWith("export ", StringComparison.OrdinalIgnoreCase))
                {
                    line = line["export ".Length..].Trim();
                }

                var separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                var key = line[..separator].Trim();
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                var value = line[(separator + 1)..].Trim();
                value = TrimWrappingQuotes(value);

                if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))
                {
                    Environment.SetEnvironmentVariable(key, value);
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            return $"Could not load env file '{path}': {ex.Message}";
        }
    }

    private static string TrimWrappingQuotes(string value)
    {
        if (value.Length < 2)
        {
            return value;
        }

        if ((value.StartsWith('"') && value.EndsWith('"')) ||
            (value.StartsWith('\'') && value.EndsWith('\'')))
        {
            return value[1..^1];
        }

        return value;
    }
}

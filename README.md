# Cloud-to-OnPrem File Pull Demo (.NET C# + WinSCP SFTP)

This solution demonstrates how a cloud server can trigger file retrieval from private-network clients without exposing inbound ports on the client side.

## Architecture

- Control plane: On-prem client maintains outbound SignalR connection to cloud server (`/client-hub`).
- Data plane: Client uploads requested file to an SFTP server using WinSCP .NET.
- Completion: Client reports success/failure back to cloud via SignalR.

This keeps private clients non-public while still allowing on-demand cloud-triggered transfer.

## Projects

- `CloudServer`: ASP.NET Core API + SignalR hub + embedded CLI trigger mode.
- `OnPremClient`: Console app simulating an on-prem client with WinSCP SFTP upload.

## Server configuration

Set SFTP destination root in `CloudServer/appsettings.json`:

```json
"Sftp": {
  "RemoteRoot": "/incoming"
}
```

Cloud server will generate remote paths like:

- `/incoming/{clientId}/{timestamp}_{transferId}_{fileName}`

## Run

1. Start server:

```powershell
dotnet run --project CloudServer --urls http://localhost:5158
```

Swagger UI for API testing:

- `http://localhost:5158/swagger`

2. Start one or more clients:

```powershell
dotnet run --project OnPremClient -- --clientId restaurant-001 --filePath C:\Data\payload.bin --serverUrl http://localhost:5158 --sftpHost sftp.example.com --sftpUser upload-user --sftpPassword secret --sftpHostKey "ssh-ed25519 255 xx:xx:xx:..."
```

You can load client settings from environment variables (recommended for secrets).  
CLI args override env values.

PowerShell example:

```powershell
$env:FILEAPP_CLIENT_ID = "restaurant-001"
$env:FILEAPP_FILE_PATH = "C:\Data\payload.bin"
$env:FILEAPP_SERVER_URL = "http://localhost:5158"
$env:FILEAPP_SFTP_HOST = "127.0.0.1"
$env:FILEAPP_SFTP_PORT = "22"
$env:FILEAPP_SFTP_USER = "upload-user"
$env:FILEAPP_SFTP_PASSWORD = "secret"
$env:FILEAPP_SFTP_HOST_KEY = "ssh-ed25519 255 xx:xx:xx:..."
# Optional:
# $env:FILEAPP_SFTP_KEY_PATH = "C:\Keys\id_ed25519.ppk"
# $env:FILEAPP_ALLOW_ANY_HOST_KEY = "false"
# $env:FILEAPP_WINSCP_PATH = "C:\Tools\WinSCP\winscp.exe"

dotnet run --project OnPremClient
```

You can also store values in a `.env` file (default file name: `.env` in current working directory):

```dotenv
FILEAPP_CLIENT_ID=restaurant-001
FILEAPP_FILE_PATH=C:\Data\payload.bin
FILEAPP_SERVER_URL=http://localhost:5158
FILEAPP_SFTP_HOST=sftp.example.com
FILEAPP_SFTP_PORT=22
FILEAPP_SFTP_USER=upload-user
FILEAPP_SFTP_PASSWORD=secret
FILEAPP_SFTP_HOST_KEY=ssh-ed25519 255 xx:xx:xx:...
# FILEAPP_SFTP_KEY_PATH=C:\Keys\id_ed25519.ppk
# FILEAPP_ALLOW_ANY_HOST_KEY=false
# FILEAPP_WINSCP_PATH=C:\Tools\WinSCP\winscp.exe
```

A ready template is available at `OnPremClient/.env`.

Then run:

```powershell
dotnet run --project OnPremClient
```

If the file is not named `.env`, use:

```powershell
dotnet run --project OnPremClient -- --envFile C:\Secure\client.env
```

Or set `FILEAPP_ENV_FILE=C:\Secure\client.env`.

If you keep env file inside project folder, run with:

```powershell
dotnet run --project OnPremClient -- --envFile OnPremClient/.env
```

For demo environments only, you can bypass host key check (not recommended for production):

```powershell
dotnet run --project OnPremClient -- --clientId restaurant-001 --filePath C:\Data\payload.bin --serverUrl http://localhost:5158 --sftpHost sftp.example.com --sftpUser upload-user --sftpPassword secret --allowAnyHostKey
```

3. Verify connected clients:

```powershell
dotnet run --project CloudServer -- --cli --list --serverUrl http://localhost:5158
```

4. Trigger transfer from embedded CLI mode:

```powershell
dotnet run --project CloudServer -- --cli --clientId restaurant-001 --sourcePath C:\Data\payload.bin --preferredName restaurant-001.bin --timeoutSeconds 600 --serverUrl http://localhost:5158
```

5. Or trigger via API directly:

```http
POST /api/downloads/{clientId}
Content-Type: application/json

{
  "sourcePath": "C:\\Data\\payload.bin",
  "timeoutSeconds": 600,
  "preferredFileName": "restaurant-001.bin"
}
```

## Relevant API endpoints

- `GET /api/clients`
- `POST /api/downloads/{clientId}`

## Notes

- `TransferResult.StoredPath` in API/CLI response is the remote SFTP destination path.
- If `winscp.exe` is not found next to app binaries, pass `--winscpPath <full-path-to-winscp.exe>`.

using System.Net.Http.Json;
using System.Text.Json;

namespace CloudServer;

internal static class CloudAdminCli
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static bool ShouldRun(string[] args)
    {
        return args.Any(arg => string.Equals(arg, "--cli", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var options = CliOptions.Parse(args);

        if (options.ShowHelp)
        {
            Console.WriteLine(CliOptions.Usage);
            return 0;
        }

        using var httpClient = new HttpClient
        {
            BaseAddress = new Uri(options.ServerUrl.TrimEnd('/') + "/")
        };

        if (options.ListOnly)
        {
            var response = await httpClient.GetAsync("api/clients");
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"Request failed ({(int)response.StatusCode}): {body}");
                return 1;
            }

            PrintJson(body);
            return 0;
        }

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            Console.WriteLine("--clientId is required unless --list is used.");
            Console.WriteLine(CliOptions.Usage);
            return 1;
        }

        var payload = new
        {
            sourcePath = options.SourcePath,
            timeoutSeconds = options.TimeoutSeconds,
            preferredFileName = options.PreferredFileName
        };

        var requestUri = $"api/downloads/{Uri.EscapeDataString(options.ClientId)}";
        var triggerResponse = await httpClient.PostAsJsonAsync(requestUri, payload);
        var triggerBody = await triggerResponse.Content.ReadAsStringAsync();

        if (!triggerResponse.IsSuccessStatusCode)
        {
            Console.WriteLine($"Download trigger failed ({(int)triggerResponse.StatusCode}):");
            Console.WriteLine(triggerBody);
            return 1;
        }

        PrintJson(triggerBody);
        return 0;
    }

    private static void PrintJson(string raw)
    {
        var parsed = JsonSerializer.Deserialize<object>(raw);
        var pretty = JsonSerializer.Serialize(parsed, JsonOptions);
        Console.WriteLine(pretty);
    }

    private sealed class CliOptions
    {
        public const string Usage = @"CloudServer embedded CLI mode
Usage:
  dotnet run --project CloudServer -- --cli --list --serverUrl http://localhost:5000
  dotnet run --project CloudServer -- --cli --clientId restaurant-001 --sourcePath C:\Data\payload.bin --serverUrl http://localhost:5000

Options:
  --cli              Enables embedded CLI mode (instead of hosting API server).
  --list             List currently connected clients.
  --clientId         Client id to request file from.
  --sourcePath       Optional source path override on client.
  --preferredName    Optional name to store on the server side.
  --timeoutSeconds   Optional timeout (1-3600). Default 300.
  --serverUrl        Optional server URL. Default http://localhost:5000
  --help             Show this help.";

        public bool ShowHelp { get; init; }

        public bool ListOnly { get; init; }

        public string ServerUrl { get; init; } = "http://localhost:5000";

        public string? ClientId { get; init; }

        public string? SourcePath { get; init; }

        public string? PreferredFileName { get; init; }

        public int TimeoutSeconds { get; init; } = 300;

        public static CliOptions Parse(string[] args)
        {
            var cliArgs = args
                .Where(arg => !string.Equals(arg, "--cli", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (cliArgs.Any(arg => arg is "--help" or "-h"))
            {
                return new CliOptions { ShowHelp = true };
            }

            var timeoutText = GetValue(cliArgs, "--timeoutSeconds");
            var timeout = int.TryParse(timeoutText, out var parsedTimeout)
                ? Math.Clamp(parsedTimeout, 1, 3600)
                : 300;

            return new CliOptions
            {
                ListOnly = cliArgs.Any(arg => string.Equals(arg, "--list", StringComparison.OrdinalIgnoreCase)),
                ServerUrl = GetValue(cliArgs, "--serverUrl") ?? "http://localhost:5000",
                ClientId = GetValue(cliArgs, "--clientId"),
                SourcePath = GetValue(cliArgs, "--sourcePath"),
                PreferredFileName = GetValue(cliArgs, "--preferredName"),
                TimeoutSeconds = timeout
            };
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
    }
}

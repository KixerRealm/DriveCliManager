using DriveCliManager.Auth;
using DriveCliManager.Configuration;
using DriveCliManager.Drive;
using DriveCliManager.State;
using DriveCliManager.Sync;
using Google;

namespace DriveCliManager.Cli;

public static class CliApplication
{
    private const int Success = 0;
    private const int UsageError = 1;
    private const int RuntimeError = 2;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return Success;
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
            Console.Error.WriteLine("Cancellation requested. Finishing the current safe point...");
        };

        var command = args[0].ToLowerInvariant();
        ParsedCommand parsed;

        try
        {
            parsed = CommandLineParser.Parse(args.Skip(1));
            if (parsed.HasFlag("help"))
            {
                PrintCommandHelp(command);
                return Success;
            }

            var paths = AppPaths.Create(parsed.GetOption("downloads"), parsed.GetOption("credentials"));
            return command switch
            {
                "sync" => await RunSyncAsync(parsed, paths, cancellation.Token),
                "search" => await RunSearchAsync(parsed, paths, cancellation.Token),
                "upload" => await RunUploadAsync(parsed, paths, cancellation.Token),
                _ => UnknownCommand(command)
            };
        }
        catch (CommandUsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            PrintCommandHelp(command);
            return UsageError;
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return RuntimeError;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operation canceled.");
            return RuntimeError;
        }
        catch (GoogleApiException ex)
        {
            Console.Error.WriteLine($"Google Drive API error: {ex.Message}");
            return RuntimeError;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Unexpected error: {ex.Message}");
            return RuntimeError;
        }
    }

    private static async Task<int> RunSyncAsync(ParsedCommand parsed, AppPaths paths, CancellationToken cancellationToken)
    {
        if (parsed.Arguments.Count > 0)
        {
            throw new CommandUsageException("sync does not accept positional arguments.");
        }

        var defaultParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6);
        var parallelism = parsed.GetIntOption("parallelism", defaultParallelism, 1, 16);
        var client = await CreateDriveClientAsync(paths, cancellationToken);
        var manifestRepository = new ManifestRepository(paths.ManifestPath);
        var syncService = new SyncService(client, manifestRepository, paths.DownloadsDirectory);

        Console.WriteLine($"Downloads directory: {paths.DownloadsDirectory}");
        Console.WriteLine($"Parallel downloads: {parallelism}");
        Console.WriteLine("Listing Google Drive items...");

        var statistics = await syncService.SyncAsync(parallelism, cancellationToken);
        PrintSyncStatistics(statistics);
        return statistics.FailedDownloads == 0 ? Success : RuntimeError;
    }

    private static async Task<int> RunSearchAsync(ParsedCommand parsed, AppPaths paths, CancellationToken cancellationToken)
    {
        if (parsed.Arguments.Count == 0)
        {
            throw new CommandUsageException("search requires a query.");
        }

        var query = string.Join(' ', parsed.Arguments);
        var client = await CreateDriveClientAsync(paths, cancellationToken);
        var manifest = await new ManifestRepository(paths.ManifestPath).LoadAsync(cancellationToken);

        Console.WriteLine($"Searching Drive for: {query}");
        var results = await client.SearchByNameAsync(query, cancellationToken);

        if (results.Count == 0)
        {
            Console.WriteLine("No matching Drive files or folders found.");
            return Success;
        }

        foreach (var item in results.OrderBy(item => item.IsFolder ? 0 : 1).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            var status = LocalSyncStatus.Resolve(item, manifest, paths.DownloadsDirectory);
            var type = item.IsFolder ? "Folder" : "File";
            Console.WriteLine($"{status.Label} {type}: {item.Name}");
            Console.WriteLine($"  Drive Id: {item.Id}");
            if (!string.IsNullOrWhiteSpace(status.RelativePath))
            {
                Console.WriteLine($"  Local: {status.RelativePath}");
            }

            if (!string.IsNullOrWhiteSpace(item.WebViewLink))
            {
                Console.WriteLine($"  Web: {item.WebViewLink}");
            }
        }

        return Success;
    }

    private static async Task<int> RunUploadAsync(ParsedCommand parsed, AppPaths paths, CancellationToken cancellationToken)
    {
        if (parsed.Arguments.Count != 2)
        {
            throw new CommandUsageException("upload requires [local_path] and [drive_path].");
        }

        var localPath = parsed.Arguments[0];
        var drivePath = parsed.Arguments[1];
        if (!File.Exists(localPath))
        {
            throw new FileNotFoundException($"Local file not found: {Path.GetFullPath(localPath)}", localPath);
        }

        var client = await CreateDriveClientAsync(paths, cancellationToken);
        Console.WriteLine($"Uploading {Path.GetFullPath(localPath)} to Drive folder '{drivePath}'...");
        var uploadedFile = await client.UploadFileAsync(localPath, drivePath, cancellationToken);

        Console.WriteLine("Upload complete.");
        Console.WriteLine($"  Name: {uploadedFile.Name}");
        Console.WriteLine($"  Drive Id: {uploadedFile.Id}");
        if (!string.IsNullOrWhiteSpace(uploadedFile.WebViewLink))
        {
            Console.WriteLine($"  Web: {uploadedFile.WebViewLink}");
        }

        return Success;
    }

    private static async Task<GoogleDriveClient> CreateDriveClientAsync(AppPaths paths, CancellationToken cancellationToken)
    {
        var authenticator = new GoogleDriveAuthenticator(paths);
        var service = await authenticator.CreateServiceAsync(cancellationToken);
        return new GoogleDriveClient(service);
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        Console.Error.WriteLine();
        PrintHelp();
        return UsageError;
    }

    private static void PrintSyncStatistics(SyncStatistics statistics)
    {
        Console.WriteLine();
        Console.WriteLine("Sync summary");
        Console.WriteLine($"  Folders created/verified: {statistics.TotalFolders}");
        Console.WriteLine($"  Files discovered: {statistics.TotalFiles}");
        Console.WriteLine($"  Downloaded: {statistics.DownloadedFiles}");
        Console.WriteLine($"  Skipped unchanged: {statistics.SkippedFiles}");
        Console.WriteLine($"  Failed: {statistics.FailedDownloads}");
        Console.WriteLine($"  Time taken: {statistics.Elapsed:g}");

        if (statistics.Failures.Count == 0)
        {
            return;
        }

        Console.WriteLine();
        Console.WriteLine("Failures");
        foreach (var failure in statistics.Failures.Take(20))
        {
            Console.WriteLine($"  - {failure}");
        }

        if (statistics.Failures.Count > 20)
        {
            Console.WriteLine($"  ...and {statistics.Failures.Count - 20} more.");
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("DriveCliManager");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  DriveCliManager sync [--downloads <path>] [--parallelism <1-16>] [--credentials <path>]");
        Console.WriteLine("  DriveCliManager search <query> [--downloads <path>] [--credentials <path>]");
        Console.WriteLine("  DriveCliManager upload <local_path> <drive_path> [--credentials <path>]");
        Console.WriteLine();
        Console.WriteLine("Defaults:");
        Console.WriteLine("  Credentials: ./client_secret.json or DRIVE_CLI_CLIENT_SECRET");
        Console.WriteLine("  Downloads: ./Downloads or DRIVE_CLI_DOWNLOADS");
    }

    private static void PrintCommandHelp(string command)
    {
        switch (command)
        {
            case "sync":
                Console.WriteLine("Usage: DriveCliManager sync [--downloads <path>] [--parallelism <1-16>] [--credentials <path>]");
                Console.WriteLine("Downloads Drive files into the local Downloads directory in parallel.");
                break;
            case "search":
                Console.WriteLine("Usage: DriveCliManager search <query> [--downloads <path>] [--credentials <path>]");
                Console.WriteLine("Searches Drive by name and marks each result as [Downloaded] or [Not Downloaded].");
                break;
            case "upload":
                Console.WriteLine("Usage: DriveCliManager upload <local_path> <drive_path> [--credentials <path>]");
                Console.WriteLine("Uploads a local file to a Drive folder path, creating missing folders.");
                break;
            default:
                PrintHelp();
                break;
        }
    }
}

public sealed class ParsedCommand
{
    public ParsedCommand(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string?> options)
    {
        Arguments = arguments;
        Options = options;
    }

    public IReadOnlyList<string> Arguments { get; }

    public IReadOnlyDictionary<string, string?> Options { get; }

    public bool HasFlag(string name)
    {
        return Options.ContainsKey(name);
    }

    public string? GetOption(string name)
    {
        return Options.TryGetValue(name, out var value) ? value : null;
    }

    public int GetIntOption(string name, int defaultValue, int minValue, int maxValue)
    {
        var rawValue = GetOption(name);
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return defaultValue;
        }

        if (!int.TryParse(rawValue, out var parsed))
        {
            throw new CommandUsageException($"Option --{name} must be a number.");
        }

        if (parsed < minValue || parsed > maxValue)
        {
            throw new CommandUsageException($"Option --{name} must be between {minValue} and {maxValue}.");
        }

        return parsed;
    }
}

public static class CommandLineParser
{
    public static ParsedCommand Parse(IEnumerable<string> args)
    {
        var arguments = new List<string>();
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var tokens = args.ToArray();

        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];

            if (token is "-h" or "--help")
            {
                options["help"] = "true";
                continue;
            }

            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                arguments.Add(token);
                continue;
            }

            var option = token[2..];
            if (string.IsNullOrWhiteSpace(option))
            {
                throw new CommandUsageException("Empty option name.");
            }

            string? value = "true";
            var equalsIndex = option.IndexOf('=', StringComparison.Ordinal);
            if (equalsIndex >= 0)
            {
                value = option[(equalsIndex + 1)..];
                option = option[..equalsIndex];
            }
            else if (index + 1 < tokens.Length && !tokens[index + 1].StartsWith("-", StringComparison.Ordinal))
            {
                value = tokens[++index];
            }

            options[option] = value;
        }

        return new ParsedCommand(arguments, options);
    }
}

public sealed class CommandUsageException : Exception
{
    public CommandUsageException(string message)
        : base(message)
    {
    }
}

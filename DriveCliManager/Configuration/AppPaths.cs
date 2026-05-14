namespace DriveCliManager.Configuration;

public sealed class AppPaths
{
    private AppPaths(
        string baseDirectory,
        string credentialsPath,
        string downloadsDirectory,
        string manifestPath,
        string tokenStoreDirectory)
    {
        BaseDirectory = baseDirectory;
        CredentialsPath = credentialsPath;
        DownloadsDirectory = downloadsDirectory;
        ManifestPath = manifestPath;
        TokenStoreDirectory = tokenStoreDirectory;
    }

    public string BaseDirectory { get; }

    public string CredentialsPath { get; }

    public string DownloadsDirectory { get; }

    public string ManifestPath { get; }

    public string TokenStoreDirectory { get; }

    public static AppPaths Create(string? downloadsOverride, string? credentialsOverride)
    {
        var baseDirectory = Directory.GetCurrentDirectory();
        var credentialsPath = ResolvePath(
            credentialsOverride,
            Environment.GetEnvironmentVariable("DRIVE_CLI_CLIENT_SECRET"),
            Path.Combine(baseDirectory, "client_secret.json"));
        var downloadsDirectory = ResolvePath(
            downloadsOverride,
            Environment.GetEnvironmentVariable("DRIVE_CLI_DOWNLOADS"),
            Path.Combine(baseDirectory, "Downloads"));
        var stateDirectory = Path.Combine(baseDirectory, ".drivecli");
        var manifestPath = Path.Combine(stateDirectory, "manifest.json");
        var tokenStoreDirectory = GetTokenStoreDirectory(baseDirectory);

        return new AppPaths(
            baseDirectory,
            credentialsPath,
            downloadsDirectory,
            manifestPath,
            tokenStoreDirectory);
    }

    private static string ResolvePath(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return Path.GetFullPath(Environment.ExpandEnvironmentVariables(candidate));
            }
        }

        throw new InvalidOperationException("No path candidates were provided.");
    }

    private static string GetTokenStoreDirectory(string baseDirectory)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "DriveCliManager", "Tokens");
        }

        return Path.Combine(baseDirectory, ".drivecli", "tokens");
    }
}

using DriveCliManager.Configuration;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Util.Store;

namespace DriveCliManager.Auth;

public sealed class GoogleDriveAuthenticator
{
    private static readonly string[] Scopes = [DriveService.Scope.Drive];

    private readonly AppPaths _paths;

    public GoogleDriveAuthenticator(AppPaths paths)
    {
        _paths = paths;
    }

    public async Task<DriveService> CreateServiceAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_paths.CredentialsPath))
        {
            throw new FileNotFoundException(
                $"Google OAuth credentials were not found at '{_paths.CredentialsPath}'. Place client_secret.json there, pass --credentials <path>, or set DRIVE_CLI_CLIENT_SECRET.",
                _paths.CredentialsPath);
        }

        Directory.CreateDirectory(_paths.TokenStoreDirectory);

        await using var credentialsStream = File.OpenRead(_paths.CredentialsPath);
        var secrets = GoogleClientSecrets.FromStream(credentialsStream).Secrets;
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            secrets,
            Scopes,
            "drive-cli-manager-user",
            cancellationToken,
            new FileDataStore(_paths.TokenStoreDirectory, fullPath: true));

        return new DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "DriveCliManager"
        });
    }
}

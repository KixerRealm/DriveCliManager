# DriveCliManager

A .NET 8 command-line tool for Google Drive. It authenticates with OAuth 2.0, syncs Drive files locally with parallel downloads, searches Drive, and uploads local files to Drive folders.

## Requirements

- .NET 8 SDK or newer
- Google Cloud project with the Google Drive API enabled
- OAuth 2.0 Desktop app credentials from Google Cloud

## Credentials

Download the OAuth client JSON from Google Cloud and place it in the solution root:

```text
client_secret.json
```

Expected layout:

```text
DriveCliManager.sln
client_secret.json
README.md
DriveCliManager/
```

The file is ignored by Git. You can also pass a custom location:

```powershell
dotnet run --project .\DriveCliManager -- sync --credentials C:\path\to\client_secret.json
```

On first run, the app opens a browser for Google login. The OAuth token is stored locally so later commands do not require logging in again.

## Build

```powershell
dotnet restore
dotnet build
```

## Commands

### sync

Downloads Drive files to the local `Downloads` directory.

```powershell
dotnet run --project .\DriveCliManager -- sync
```

Optional settings:

```powershell
dotnet run --project .\DriveCliManager -- sync --downloads C:\DriveDownloads --parallelism 6
```

After finishing, the command prints total files, downloaded files, skipped files, failures, and total time.

### search

Searches Google Drive by file or folder name.

```powershell
dotnet run --project .\DriveCliManager -- search "invoice"
```

Results are marked as `[Downloaded]` or `[Not Downloaded]`. The app checks the local manifest and local filesystem to decide the status.

### upload

Uploads a local file to a Drive folder path.

```powershell
dotnet run --project .\DriveCliManager -- upload .\report.pdf "Reports/2026"
```

This uploads `report.pdf` into the Drive folder `Reports/2026`. If the folder path does not exist, the app creates the missing folders.

Use `/` to upload to the Drive root:

```powershell
dotnet run --project .\DriveCliManager -- upload .\report.pdf "/"
```

## Implementation Notes

- OAuth is handled in `Auth/GoogleDriveAuthenticator.cs` using the official Google API client.
- Drive operations are handled in `Drive/GoogleDriveClient.cs`.
- Sync logic is in `Sync/SyncService.cs`.
- Local sync state is stored in `.drivecli/manifest.json`.
- Parallel downloads use `Parallel.ForEachAsync`.
- Download counters use `Interlocked.Increment` so statistics stay thread-safe.
- Failure messages are stored in a `ConcurrentBag<string>` during parallel downloads.
- Transient API/network failures are retried with backoff.

## Do Not Commit

These files/folders are local only:

```text
client_secret.json
.drivecli/
Downloads/
bin/
obj/
```

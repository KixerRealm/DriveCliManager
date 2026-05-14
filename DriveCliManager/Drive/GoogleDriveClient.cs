using DriveCliManager.Utilities;
using Google.Apis.Download;
using Google.Apis.Drive.v3;
using Google.Apis.Upload;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace DriveCliManager.Drive;

public sealed class GoogleDriveClient
{
    private const string FileFields = "id,name,mimeType,parents,size,modifiedTime,md5Checksum,webViewLink";
    private const string ListFields = $"nextPageToken, files({FileFields})";

    private readonly DriveService _service;

    public GoogleDriveClient(DriveService service)
    {
        _service = service;
    }

    public async Task<IReadOnlyList<DriveItem>> ListAllItemsAsync(CancellationToken cancellationToken)
    {
        var results = new List<DriveItem>();
        string? pageToken = null;

        do
        {
            var page = await RetryPolicy.ExecuteAsync(async token =>
            {
                var request = _service.Files.List();
                request.Q = "trashed = false";
                request.Spaces = "drive";
                request.PageSize = 1000;
                request.Fields = ListFields;
                request.PageToken = pageToken;
                request.IncludeItemsFromAllDrives = true;
                request.SupportsAllDrives = true;
                request.Corpora = "allDrives";
                return await request.ExecuteAsync(token);
            }, cancellationToken);

            if (page.Files is not null)
            {
                results.AddRange(page.Files.Select(Map));
            }

            pageToken = page.NextPageToken;
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        return results;
    }

    public async Task<IReadOnlyList<DriveItem>> SearchByNameAsync(string query, CancellationToken cancellationToken)
    {
        var results = new List<DriveItem>();
        string? pageToken = null;
        var escapedQuery = EscapeDriveQueryValue(query);

        do
        {
            var page = await RetryPolicy.ExecuteAsync(async token =>
            {
                var request = _service.Files.List();
                request.Q = $"name contains '{escapedQuery}' and trashed = false";
                request.Spaces = "drive";
                request.PageSize = 100;
                request.Fields = ListFields;
                request.PageToken = pageToken;
                request.IncludeItemsFromAllDrives = true;
                request.SupportsAllDrives = true;
                request.Corpora = "allDrives";
                return await request.ExecuteAsync(token);
            }, cancellationToken);

            if (page.Files is not null)
            {
                results.AddRange(page.Files.Select(Map));
            }

            pageToken = page.NextPageToken;
        }
        while (!string.IsNullOrWhiteSpace(pageToken));

        return results;
    }

    public async Task DownloadFileAsync(
        DriveItem item,
        ExportFormat? exportFormat,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        if (item.IsGoogleWorkspaceFile && exportFormat is null)
        {
            throw new NotSupportedException($"Google Workspace file type '{item.MimeType}' cannot be exported: {item.Name}");
        }

        var destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        var tempPath = destinationPath + ".download";

        try
        {
            await RetryPolicy.ExecuteAsync(async token =>
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }

                await using var stream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);

                var progress = item.IsGoogleWorkspaceFile
                    ? await DownloadExportAsync(item.Id, exportFormat!.MimeType, stream, token)
                    : await DownloadBinaryAsync(item.Id, stream, token);

                if (progress.Status != DownloadStatus.Completed)
                {
                    throw progress.Exception ?? new IOException($"Download failed for {item.Name}.");
                }

                return true;
            }, cancellationToken);

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                TryDelete(tempPath);
            }
        }
    }

    public async Task<UploadedDriveFile> UploadFileAsync(
        string localPath,
        string driveFolderPath,
        CancellationToken cancellationToken)
    {
        var absoluteLocalPath = Path.GetFullPath(localPath);
        var parentId = await EnsureFolderPathAsync(driveFolderPath, cancellationToken);
        var fileName = Path.GetFileName(absoluteLocalPath);
        var contentType = ContentTypeGuesser.ForPath(absoluteLocalPath);

        await using var stream = new FileStream(
            absoluteLocalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        var uploaded = await RetryPolicy.ExecuteAsync(async token =>
        {
            stream.Position = 0;
            var metadata = new DriveFile
            {
                Name = fileName,
                Parents = [parentId]
            };

            var request = _service.Files.Create(metadata, stream, contentType);
            request.Fields = FileFields;
            request.SupportsAllDrives = true;
            var progress = await request.UploadAsync(token);
            if (progress.Status != UploadStatus.Completed)
            {
                throw progress.Exception ?? new IOException($"Upload failed for {absoluteLocalPath}.");
            }

            return request.ResponseBody
                ?? throw new IOException("Upload finished but Google Drive did not return file metadata.");
        }, cancellationToken);

        return new UploadedDriveFile(uploaded.Id, uploaded.Name, uploaded.WebViewLink);
    }

    private async Task<string> EnsureFolderPathAsync(string driveFolderPath, CancellationToken cancellationToken)
    {
        var currentParentId = "root";
        foreach (var segment in SplitDrivePath(driveFolderPath))
        {
            var existingFolder = await FindChildFolderAsync(currentParentId, segment, cancellationToken);
            if (existingFolder is not null)
            {
                currentParentId = existingFolder.Id;
                continue;
            }

            currentParentId = await CreateFolderAsync(currentParentId, segment, cancellationToken);
        }

        return currentParentId;
    }

    private async Task<DriveItem?> FindChildFolderAsync(
        string parentId,
        string folderName,
        CancellationToken cancellationToken)
    {
        var escapedFolderName = EscapeDriveQueryValue(folderName);
        var escapedParentId = EscapeDriveQueryValue(parentId);
        var result = await RetryPolicy.ExecuteAsync(async token =>
        {
            var request = _service.Files.List();
            request.Q = $"mimeType = '{DriveMimeTypes.Folder}' and name = '{escapedFolderName}' and '{escapedParentId}' in parents and trashed = false";
            request.Spaces = "drive";
            request.PageSize = 1;
            request.Fields = $"files({FileFields})";
            request.IncludeItemsFromAllDrives = true;
            request.SupportsAllDrives = true;
            return await request.ExecuteAsync(token);
        }, cancellationToken);

        return result.Files?.Select(Map).FirstOrDefault();
    }

    private async Task<string> CreateFolderAsync(
        string parentId,
        string folderName,
        CancellationToken cancellationToken)
    {
        var folder = await RetryPolicy.ExecuteAsync(async token =>
        {
            var metadata = new DriveFile
            {
                Name = folderName,
                MimeType = DriveMimeTypes.Folder,
                Parents = [parentId]
            };

            var request = _service.Files.Create(metadata);
            request.Fields = FileFields;
            request.SupportsAllDrives = true;
            return await request.ExecuteAsync(token);
        }, cancellationToken);

        return folder.Id;
    }

    private Task<IDownloadProgress> DownloadBinaryAsync(
        string fileId,
        Stream destination,
        CancellationToken cancellationToken)
    {
        var request = _service.Files.Get(fileId);
        request.AcknowledgeAbuse = true;
        request.SupportsAllDrives = true;
        return request.DownloadAsync(destination, cancellationToken);
    }

    private Task<IDownloadProgress> DownloadExportAsync(
        string fileId,
        string exportMimeType,
        Stream destination,
        CancellationToken cancellationToken)
    {
        var request = _service.Files.Export(fileId, exportMimeType);
        return request.DownloadAsync(destination, cancellationToken);
    }

    private static DriveItem Map(DriveFile file)
    {
        return new DriveItem(
            file.Id,
            file.Name,
            file.MimeType,
            file.Parents?.ToArray() ?? [],
            file.Size,
            file.ModifiedTimeDateTimeOffset,
            file.Md5Checksum,
            file.WebViewLink);
    }

    private static IReadOnlyList<string> SplitDrivePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path is "/" or "\\")
        {
            return [];
        }

        return path
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string EscapeDriveQueryValue(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best effort cleanup only.
        }
    }
}

public sealed record DriveItem(
    string Id,
    string Name,
    string MimeType,
    IReadOnlyList<string> Parents,
    long? Size,
    DateTimeOffset? ModifiedTime,
    string? Md5Checksum,
    string? WebViewLink)
{
    public bool IsFolder => string.Equals(MimeType, DriveMimeTypes.Folder, StringComparison.OrdinalIgnoreCase);

    public bool IsGoogleWorkspaceFile =>
        MimeType.StartsWith(DriveMimeTypes.GoogleAppsPrefix, StringComparison.OrdinalIgnoreCase) && !IsFolder;
}

public sealed record ExportFormat(string MimeType, string Extension);

public sealed record UploadedDriveFile(string Id, string Name, string? WebViewLink);

public static class DriveMimeTypes
{
    public const string Folder = "application/vnd.google-apps.folder";
    public const string GoogleAppsPrefix = "application/vnd.google-apps.";

    private static readonly IReadOnlyDictionary<string, ExportFormat> ExportFormats =
        new Dictionary<string, ExportFormat>(StringComparer.OrdinalIgnoreCase)
        {
            ["application/vnd.google-apps.document"] = new("application/pdf", ".pdf"),
            ["application/vnd.google-apps.spreadsheet"] = new(
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".xlsx"),
            ["application/vnd.google-apps.presentation"] = new(
                "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                ".pptx"),
            ["application/vnd.google-apps.drawing"] = new("image/png", ".png")
        };

    public static ExportFormat? GetExportFormat(string mimeType)
    {
        return ExportFormats.TryGetValue(mimeType, out var format) ? format : null;
    }
}

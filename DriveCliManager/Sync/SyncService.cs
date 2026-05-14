using System.Collections.Concurrent;
using System.Diagnostics;
using DriveCliManager.Drive;
using DriveCliManager.State;

namespace DriveCliManager.Sync;

public sealed class SyncService
{
    private readonly GoogleDriveClient _driveClient;
    private readonly ManifestRepository _manifestRepository;
    private readonly string _downloadsDirectory;

    public SyncService(
        GoogleDriveClient driveClient,
        ManifestRepository manifestRepository,
        string downloadsDirectory)
    {
        _driveClient = driveClient;
        _manifestRepository = manifestRepository;
        _downloadsDirectory = downloadsDirectory;
    }

    public async Task<SyncStatistics> SyncAsync(int parallelism, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_downloadsDirectory);

        var stopwatch = Stopwatch.StartNew();
        var items = await _driveClient.ListAllItemsAsync(cancellationToken);
        var plan = new DrivePathBuilder(_downloadsDirectory, items).Build();
        var manifest = await _manifestRepository.LoadAsync(cancellationToken);
        manifest.DownloadsDirectory = _downloadsDirectory;

        foreach (var folder in plan.Folders)
        {
            Directory.CreateDirectory(folder.LocalPath);
            manifest.Upsert(CreateManifestEntry(folder.Item, folder.RelativePath, "folder"));
        }

        var downloaded = 0;
        var skipped = 0;
        var failed = 0;
        var failures = new ConcurrentBag<string>();

        await Parallel.ForEachAsync(
            plan.Files,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = parallelism,
                CancellationToken = cancellationToken
            },
            async (filePlan, token) =>
            {
                try
                {
                    if (IsAlreadySynced(filePlan, manifest))
                    {
                        Interlocked.Increment(ref skipped);
                        return;
                    }

                    await _driveClient.DownloadFileAsync(
                        filePlan.Item,
                        filePlan.ExportFormat,
                        filePlan.LocalPath,
                        token);

                    manifest.Upsert(CreateManifestEntry(filePlan.Item, filePlan.RelativePath, "file"));
                    Interlocked.Increment(ref downloaded);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"{filePlan.Item.Name} ({filePlan.Item.Id}): {ex.Message}");
                    Interlocked.Increment(ref failed);
                }
            });

        await _manifestRepository.SaveAsync(manifest, cancellationToken);
        stopwatch.Stop();

        return new SyncStatistics
        {
            TotalFolders = plan.Folders.Count,
            TotalFiles = plan.Files.Count,
            DownloadedFiles = downloaded,
            SkippedFiles = skipped,
            FailedDownloads = failed,
            Elapsed = stopwatch.Elapsed,
            Failures = failures.OrderBy(message => message, StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    private bool IsAlreadySynced(DownloadPlanItem filePlan, SyncManifest manifest)
    {
        var entry = manifest.Get(filePlan.Item.Id);
        if (entry is null || !string.Equals(entry.RelativePath, filePlan.RelativePath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!File.Exists(filePlan.LocalPath))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filePlan.Item.Md5Checksum))
        {
            return string.Equals(entry.Md5Checksum, filePlan.Item.Md5Checksum, StringComparison.OrdinalIgnoreCase);
        }

        return entry.ModifiedTime == filePlan.Item.ModifiedTime;
    }

    private static ManifestEntry CreateManifestEntry(DriveItem item, string relativePath, string itemType)
    {
        return new ManifestEntry
        {
            DriveId = item.Id,
            Name = item.Name,
            MimeType = item.MimeType,
            ItemType = itemType,
            RelativePath = relativePath,
            Size = item.Size,
            Md5Checksum = item.Md5Checksum,
            ModifiedTime = item.ModifiedTime,
            SyncedAt = DateTimeOffset.UtcNow
        };
    }
}

public sealed class SyncStatistics
{
    public int TotalFolders { get; init; }

    public int TotalFiles { get; init; }

    public int DownloadedFiles { get; init; }

    public int SkippedFiles { get; init; }

    public int FailedDownloads { get; init; }

    public TimeSpan Elapsed { get; init; }

    public IReadOnlyList<string> Failures { get; init; } = [];
}

public sealed record SyncPlan(
    IReadOnlyList<FolderPlanItem> Folders,
    IReadOnlyList<DownloadPlanItem> Files);

public sealed record FolderPlanItem(DriveItem Item, string RelativePath, string LocalPath);

public sealed record DownloadPlanItem(
    DriveItem Item,
    string RelativePath,
    string LocalPath,
    ExportFormat? ExportFormat);

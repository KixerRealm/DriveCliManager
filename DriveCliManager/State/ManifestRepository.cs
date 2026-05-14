using System.Text.Json;
using DriveCliManager.Drive;

namespace DriveCliManager.State;

public sealed class ManifestRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new();

    private readonly string _manifestPath;

    public ManifestRepository(string manifestPath)
    {
        _manifestPath = manifestPath;
    }

    public async Task<SyncManifest> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_manifestPath))
        {
            return new SyncManifest();
        }

        await using var stream = File.OpenRead(_manifestPath);
        var manifest = await JsonSerializer.DeserializeAsync<SyncManifest>(stream, JsonOptions, cancellationToken);
        return manifest ?? new SyncManifest();
    }

    public async Task SaveAsync(SyncManifest manifest, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_manifestPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _manifestPath + ".tmp";
        await using (var stream = new FileStream(
                         tempPath,
                         FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         bufferSize: 81920,
                         useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken);
        }

        File.Move(tempPath, _manifestPath, overwrite: true);
    }
}

public sealed class SyncManifest
{
    private readonly object _gate = new();

    public string DownloadsDirectory { get; set; } = string.Empty;

    public Dictionary<string, ManifestEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public ManifestEntry? Get(string driveId)
    {
        lock (_gate)
        {
            return Entries.TryGetValue(driveId, out var entry) ? Clone(entry) : null;
        }
    }

    public void Upsert(ManifestEntry entry)
    {
        lock (_gate)
        {
            Entries[entry.DriveId] = Clone(entry);
        }
    }

    private static ManifestEntry Clone(ManifestEntry entry)
    {
        return new ManifestEntry
        {
            DriveId = entry.DriveId,
            Name = entry.Name,
            MimeType = entry.MimeType,
            ItemType = entry.ItemType,
            RelativePath = entry.RelativePath,
            Size = entry.Size,
            Md5Checksum = entry.Md5Checksum,
            ModifiedTime = entry.ModifiedTime,
            SyncedAt = entry.SyncedAt
        };
    }
}

public sealed class ManifestEntry
{
    public string DriveId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string MimeType { get; set; } = string.Empty;

    public string ItemType { get; set; } = "file";

    public string RelativePath { get; set; } = string.Empty;

    public long? Size { get; set; }

    public string? Md5Checksum { get; set; }

    public DateTimeOffset? ModifiedTime { get; set; }

    public DateTimeOffset SyncedAt { get; set; }
}

public sealed record LocalSyncStatus(string Label, string? RelativePath)
{
    public static LocalSyncStatus Resolve(DriveItem item, SyncManifest manifest, string downloadsDirectory)
    {
        var entry = manifest.Get(item.Id);
        if (entry is null)
        {
            return new LocalSyncStatus("[Not Downloaded]", null);
        }

        var localPath = Path.Combine(downloadsDirectory, entry.RelativePath);
        var exists = item.IsFolder ? Directory.Exists(localPath) : File.Exists(localPath);
        var metadataMatches = item.IsFolder || MetadataMatches(item, entry);

        return exists && metadataMatches
            ? new LocalSyncStatus("[Downloaded]", entry.RelativePath)
            : new LocalSyncStatus("[Not Downloaded]", entry.RelativePath);
    }

    private static bool MetadataMatches(DriveItem item, ManifestEntry entry)
    {
        if (!string.Equals(entry.Name, item.Name, StringComparison.Ordinal) ||
            !string.Equals(entry.MimeType, item.MimeType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(item.Md5Checksum))
        {
            return string.Equals(entry.Md5Checksum, item.Md5Checksum, StringComparison.OrdinalIgnoreCase);
        }

        return entry.ModifiedTime == item.ModifiedTime;
    }
}

using DriveCliManager.Drive;
using DriveCliManager.Utilities;

namespace DriveCliManager.Sync;

public sealed class DrivePathBuilder
{
    private const string RootParentKey = "";

    private readonly string _downloadsDirectory;
    private readonly IReadOnlyDictionary<string, DriveItem> _itemsById;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<DriveItem>> _childrenByParentId;

    public DrivePathBuilder(string downloadsDirectory, IEnumerable<DriveItem> items)
    {
        _downloadsDirectory = downloadsDirectory;
        _itemsById = items.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        _childrenByParentId = BuildChildIndex(_itemsById.Values);
    }

    public SyncPlan Build()
    {
        var pathInfos = BuildPathInfos();
        var folders = _itemsById.Values
            .Where(item => item.IsFolder)
            .Where(item => pathInfos.ContainsKey(item.Id))
            .Select(item =>
            {
                var relativePath = pathInfos[item.Id].RelativePath;
                return new FolderPlanItem(item, relativePath, Path.Combine(_downloadsDirectory, relativePath));
            })
            .ToArray();

        var files = _itemsById.Values
            .Where(item => !item.IsFolder)
            .Where(item => pathInfos.ContainsKey(item.Id))
            .Select(item =>
            {
                var pathInfo = pathInfos[item.Id];
                return new DownloadPlanItem(
                    item,
                    pathInfo.RelativePath,
                    Path.Combine(_downloadsDirectory, pathInfo.RelativePath),
                    pathInfo.ExportFormat);
            })
            .ToArray();

        return new SyncPlan(folders, files);
    }

    private Dictionary<string, PathInfo> BuildPathInfos()
    {
        var results = new Dictionary<string, PathInfo>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        WalkChildren(RootParentKey, parentRelativePath: string.Empty, results, visited, depth: 0);

        foreach (var orphan in _itemsById.Values.Where(item => !results.ContainsKey(item.Id)))
        {
            var leafPlan = CreateLeafPlan(orphan);
            var leafName = AppendDriveId(leafPlan.LeafName, orphan.Id);
            results[orphan.Id] = new PathInfo(leafName, leafPlan.ExportFormat);
        }

        return results;
    }

    private void WalkChildren(
        string parentId,
        string parentRelativePath,
        IDictionary<string, PathInfo> results,
        ISet<string> visited,
        int depth)
    {
        if (depth > 100 || !_childrenByParentId.TryGetValue(parentId, out var children))
        {
            return;
        }

        var childPlans = children
            .Where(child => !visited.Contains(child.Id))
            .Select(CreateLeafPlan)
            .GroupBy(plan => plan.LeafName, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group =>
            {
                var grouped = group.ToArray();
                return grouped.Length == 1
                    ? grouped
                    : grouped.Select(plan => plan with { LeafName = AppendDriveId(plan.LeafName, plan.Item.Id) });
            })
            .ToArray();

        foreach (var childPlan in childPlans)
        {
            var relativePath = string.IsNullOrWhiteSpace(parentRelativePath)
                ? childPlan.LeafName
                : Path.Combine(parentRelativePath, childPlan.LeafName);

            results[childPlan.Item.Id] = new PathInfo(relativePath, childPlan.ExportFormat);
            visited.Add(childPlan.Item.Id);
        }

        foreach (var folderPlan in childPlans.Where(plan => plan.Item.IsFolder))
        {
            WalkChildren(
                folderPlan.Item.Id,
                results[folderPlan.Item.Id].RelativePath,
                results,
                visited,
                depth + 1);
        }
    }

    private LeafPlan CreateLeafPlan(DriveItem item)
    {
        var exportFormat = item.IsGoogleWorkspaceFile ? DriveMimeTypes.GetExportFormat(item.MimeType) : null;
        var leafName = FileNameSanitizer.SanitizeSegment(item.Name);
        if (exportFormat is not null)
        {
            leafName = EnsureExtension(leafName, exportFormat.Extension);
        }

        return new LeafPlan(item, leafName, exportFormat);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<DriveItem>> BuildChildIndex(IEnumerable<DriveItem> items)
    {
        var allItems = items.ToArray();
        var itemIds = allItems.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index = new Dictionary<string, List<DriveItem>>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in allItems)
        {
            var parentId = item.Parents.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(parentId) || !itemIds.Contains(parentId))
            {
                parentId = RootParentKey;
            }

            if (!index.TryGetValue(parentId, out var siblings))
            {
                siblings = [];
                index[parentId] = siblings;
            }

            siblings.Add(item);
        }

        return index.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<DriveItem>)pair.Value
                .OrderBy(item => item.IsFolder ? 0 : 1)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string EnsureExtension(string fileName, string extension)
    {
        return fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            ? fileName
            : fileName + extension;
    }

    private static string AppendDriveId(string pathOrName, string driveId)
    {
        var directory = Path.GetDirectoryName(pathOrName);
        var extension = Path.GetExtension(pathOrName);
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(pathOrName);
        var suffix = driveId.Length <= 8 ? driveId : driveId[..8];
        var uniqueName = $"{nameWithoutExtension} ({suffix}){extension}";

        return string.IsNullOrWhiteSpace(directory)
            ? uniqueName
            : Path.Combine(directory, uniqueName);
    }

    private sealed record LeafPlan(DriveItem Item, string LeafName, ExportFormat? ExportFormat);

    private sealed record PathInfo(string RelativePath, ExportFormat? ExportFormat);
}

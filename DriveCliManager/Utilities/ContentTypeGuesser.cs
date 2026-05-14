namespace DriveCliManager.Utilities;

public static class ContentTypeGuesser
{
    private static readonly IReadOnlyDictionary<string, string> ContentTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".csv"] = "text/csv",
            [".doc"] = "application/msword",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".gif"] = "image/gif",
            [".html"] = "text/html",
            [".jpeg"] = "image/jpeg",
            [".jpg"] = "image/jpeg",
            [".json"] = "application/json",
            [".md"] = "text/markdown",
            [".pdf"] = "application/pdf",
            [".png"] = "image/png",
            [".ppt"] = "application/vnd.ms-powerpoint",
            [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            [".txt"] = "text/plain",
            [".xls"] = "application/vnd.ms-excel",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            [".zip"] = "application/zip"
        };

    public static string ForPath(string path)
    {
        return ContentTypes.TryGetValue(Path.GetExtension(path), out var contentType)
            ? contentType
            : "application/octet-stream";
    }
}

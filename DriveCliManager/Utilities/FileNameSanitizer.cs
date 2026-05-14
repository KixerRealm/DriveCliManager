namespace DriveCliManager.Utilities;

public static class FileNameSanitizer
{
    public static string SanitizeSegment(string value)
    {
        var invalidChars = Path.GetInvalidFileNameChars().ToHashSet();
        var cleaned = new string(value.Select(character => invalidChars.Contains(character) ? '_' : character).ToArray())
            .Trim()
            .TrimEnd('.');

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = "_";
        }

        return cleaned;
    }
}

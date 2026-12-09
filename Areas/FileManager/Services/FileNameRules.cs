namespace WebFileManager.Services;

/// <summary>
/// A refusal by the file manager's own rules (root, path, file type, name). Its message is written for the user and
/// the API returns it as 403. Other <see cref="UnauthorizedAccessException"/>s come from the operating system, can
/// contain absolute server paths and are never shown to the client.
/// </summary>
public sealed class FileManagerAccessDeniedException(string message) : UnauthorizedAccessException(message);

/// <summary>
/// Names of files and folders that the client sends. A name is one path segment: no "." or "..", no separators,
/// no characters that Windows or Linux refuse, no ":" (NTFS alternate data streams: "x.html:a.jpg" would create
/// x.html), no trailing dot or space (Windows silently drops them, so "x.html." becomes x.html) and no reserved
/// device names (CON, NUL, COM1, …).
/// </summary>
public static class FileNameRules
{
    public const int MaxNameLength = 255;

    private static readonly HashSet<char> InvalidChars =
    [
        .. Path.GetInvalidFileNameChars(),
        // Path.GetInvalidFileNameChars on Linux contains only '\0' and '/'; the rest is refused on every platform
        // so that files can move between servers.
        '\\', '/', ':', '*', '?', '"', '<', '>', '|'
    ];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static bool IsValid(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
        {
            return false;
        }

        if (name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') || name.StartsWith(' '))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (char.IsControl(c) || InvalidChars.Contains(c))
            {
                return false;
            }
        }

        var stem = name.Split('.')[0];
        return !ReservedNames.Contains(stem);
    }

    /// <summary>The last segment of what the client sent (as before: "a/b.txt" means "b.txt"), refused when invalid.</summary>
    public static string Require(string? name)
    {
        var normalized = (name ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        var segment = normalized[(normalized.LastIndexOf('/') + 1)..];
        if (!IsValid(segment))
        {
            throw new FileManagerAccessDeniedException($"Neplatný název '{Truncate(name)}'.");
        }

        return segment;
    }

    /// <summary>
    /// The name of an item that already exists (delete, copy, ZIP, thumbnail). Only what would leave the folder is
    /// refused (empty, "." and ".."), so a file with an odd name stored earlier can still be deleted.
    /// </summary>
    public static string RequireExisting(string? name)
    {
        var normalized = (name ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        var segment = normalized[(normalized.LastIndexOf('/') + 1)..];
        if (segment.Length == 0 || segment is "." or ".." || segment.Any(char.IsControl))
        {
            throw new FileManagerAccessDeniedException($"Neplatný název '{Truncate(name)}'.");
        }

        return segment;
    }

    private static string Truncate(string? value)
    {
        var text = value ?? string.Empty;
        return text.Length <= 60 ? text : text[..60] + "…";
    }
}

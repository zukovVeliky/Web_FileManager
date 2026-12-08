namespace WebFileManager.Services;

/// <summary>
/// File types the file manager may store under wwwroot. Everything there is served from the site's own
/// domain, so active content (HTML, SVG, scripts, server config, executables) is never accepted, whatever
/// the browser sends in onlyImages/allowExt. Applies to upload, rename, ZIP extraction and the text editor.
/// </summary>
public static class FileTypePolicy
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // images (no svg: it can carry script; no tif/tiff since 2026-11-18: the image library does not read them)
        "jpg", "jpeg", "png", "gif", "webp", "bmp",
        // documents
        "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "odt", "ods", "odp", "rtf", "txt", "csv",
        // audio and video
        "mp4", "webm", "mov", "m4v", "mp3", "m4a", "wav", "ogg",
        // archives
        "zip"
    };

    // The built-in text editor may only write plain-text formats.
    private static readonly HashSet<string> EditableTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "csv", "tsv", "log", "json"
    };

    public static bool IsAllowed(string? fileName) => AllowedExtensions.Contains(ExtensionOf(fileName));

    public static bool IsEditableText(string? fileName) => EditableTextExtensions.Contains(ExtensionOf(fileName));

    public static string RejectionMessage(string? fileName)
        => $"Soubor '{Path.GetFileName(fileName)}' má nepovolený typ. Povolené jsou obrázky (bez SVG), dokumenty, audio, video a ZIP.";

    private static string ExtensionOf(string? fileName)
        => Path.GetExtension(Path.GetFileName(fileName ?? string.Empty)).TrimStart('.');
}

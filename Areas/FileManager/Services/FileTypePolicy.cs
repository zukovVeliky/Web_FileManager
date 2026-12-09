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

    /// <summary>All extensions that may be stored, sorted (for the info endpoint and documentation).</summary>
    public static IReadOnlyList<string> AllowedExtensionList { get; } = AllowedExtensions.Order(StringComparer.Ordinal).ToArray();

    /// <summary>Extensions the built-in text editor may save, sorted.</summary>
    public static IReadOnlyList<string> EditableTextExtensionList { get; } = EditableTextExtensions.Order(StringComparer.Ordinal).ToArray();

    public static bool IsAllowed(string? fileName) => AllowedExtensions.Contains(ExtensionOf(fileName));

    public static bool IsEditableText(string? fileName) => EditableTextExtensions.Contains(ExtensionOf(fileName));

    public static string RejectionMessage(string? fileName)
        => $"Soubor '{Path.GetFileName(fileName)}' má nepovolený typ. Povolené jsou obrázky (bez SVG), dokumenty, audio, video a ZIP.";

    /// <summary>Raster images: they are previewed and their content is checked on upload.</summary>
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "jpg", "jpeg", "png", "gif", "webp", "bmp"
    };

    /// <summary>How many leading bytes <see cref="ContentMatchesExtension"/> needs.</summary>
    public const int SniffLength = 16;

    /// <summary>
    /// A file with an image extension must start like a raster image (JPEG, PNG, GIF, WebP or BMP; a PNG named .jpg is
    /// fine). An HTML page or script renamed to .jpg is refused: some browsers and proxies still guess the type from
    /// the content. Other types are not checked.
    /// </summary>
    public static bool ContentMatchesExtension(string? fileName, ReadOnlySpan<byte> header)
        => !ImageExtensions.Contains(ExtensionOf(fileName)) || LooksLikeRasterImage(header);

    public static string ContentRejectionMessage(string? fileName)
        => $"Soubor '{Path.GetFileName(fileName)}' nemá obsah obrázku, který odpovídá jeho příponě.";

    private static bool LooksLikeRasterImage(ReadOnlySpan<byte> h)
        => h.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])                                    // JPEG
           || h.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])   // PNG
           || h.StartsWith("GIF87a"u8) || h.StartsWith("GIF89a"u8)                                 // GIF
           || (h.Length >= 12 && h.StartsWith("RIFF"u8) && h.Slice(8, 4).SequenceEqual("WEBP"u8))  // WebP
           || h.StartsWith("BM"u8);                                                                // BMP

    private static string ExtensionOf(string? fileName)
        => Path.GetExtension(Path.GetFileName(fileName ?? string.Empty)).TrimStart('.');
}

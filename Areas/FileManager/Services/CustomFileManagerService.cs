using System.Diagnostics;
using System.IO.Compression;
using PDFtoImage;
using WebFileManager.Services.Imaging;

namespace WebFileManager.Services;

/// <summary>
/// File operations of the file manager. Every path from the client is resolved against a root folder under wwwroot
/// and refused (<see cref="FileManagerAccessDeniedException"/>) when it leads outside of it. Item names are single
/// path segments checked by <see cref="FileNameRules"/>; new files must pass <see cref="FileTypePolicy"/>.
/// </summary>
public class CustomFileManagerService
{
    /// <summary>ZIP extraction: at most this many entries …</summary>
    public const int MaxZipEntries = 10_000;

    /// <summary>… and at most this many bytes after decompression (protection against ZIP bombs).</summary>
    public const long MaxZipUncompressedBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Thumbnails are made only from files up to this size; larger files get no thumbnail.</summary>
    public const long ThumbnailMaxSourceBytes = 50L * 1024 * 1024;

    private const string DefaultRootFolder = FileManagerRoots.DefaultRoot;
    private static readonly string[] ReadOnlyRootPrefixes = ["lib"];
    private static readonly HashSet<string> ThumbnailImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp"
    };

    /// <summary>
    /// Decoding images and rendering PDF pages needs up to hundreds of MB each; a folder full of photos asks for
    /// dozens of thumbnails at once. Only a few are made at the same time, the rest wait.
    /// </summary>
    private static readonly SemaphoreSlim ThumbnailSlots = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));

    private readonly IWebHostEnvironment _env;
    private readonly ILogger<CustomFileManagerService>? _logger;

    /// <summary>Folders the file manager may write to: the default root and those registered by the host (FileManagerRoots).</summary>
    private readonly IReadOnlyList<FileManagerRoot> _koreny;

    public CustomFileManagerService(IWebHostEnvironment env, ILogger<CustomFileManagerService>? logger = null, IEnumerable<FileManagerRoot>? koreny = null)
    {
        _env = env;
        _logger = logger;
        _koreny = FileManagerRoots.All(koreny);
    }

    public Task<List<FileManagerEntry>> ListAsync(string? relativePath, string? root = null)
    {
        var rootContext = ResolveRootContext(root);
        var safePath = NormalizeRelative(relativePath);
        var absolute = GetAbsolutePath(safePath, rootContext);

        var entries = new List<FileManagerEntry>();
        var directory = new DirectoryInfo(absolute);
        if (!directory.Exists)
        {
            // Reading never creates folders (it used to, also in the read-only lib and through a plain GET).
            return Task.FromResult(entries);
        }

        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            if (item is DirectoryInfo)
            {
                entries.Add(new FileManagerEntry(item.Name, CombineRelative(safePath, item.Name), true, 0, item.LastWriteTimeUtc, null));
            }
            else if (item is FileInfo file)
            {
                entries.Add(new FileManagerEntry(
                    file.Name,
                    CombineRelative(safePath, file.Name),
                    false,
                    file.Length,
                    file.LastWriteTimeUtc,
                    BuildFileUrl(rootContext, safePath, file.Name)));
            }
        }

        entries = entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult(entries);
    }

    public Task CreateFolderAsync(string? relativePath, string folderName, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return Task.CompletedTask;
        }

        var rootContext = ResolveRootContext(root, requireWrite: true);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        var absolute = ResolveChild(basePath, folderName, rootContext, existing: false);
        Directory.CreateDirectory(absolute);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string relativePath, bool isDirectory, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var absolute = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        if (IsRootFolder(absolute, rootContext))
        {
            throw new FileManagerAccessDeniedException("Kořenovou složku správce souborů nelze smazat.");
        }

        if (isDirectory)
        {
            if (!Directory.Exists(absolute))
            {
                return Task.FromResult(false);
            }

            Directory.Delete(absolute, true);
            return Task.FromResult(true);
        }

        if (!File.Exists(absolute))
        {
            return Task.FromResult(false);
        }

        File.Delete(absolute);
        return Task.FromResult(true);
    }

    public Task<bool> RenameAsync(string relativePath, string newName, bool isDirectory, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            return Task.FromResult(false);
        }

        var safeName = FileNameRules.Require(newName);
        if (!isDirectory && !FileTypePolicy.IsAllowed(safeName))
        {
            throw new FileManagerAccessDeniedException(FileTypePolicy.RejectionMessage(safeName));
        }

        var rootContext = ResolveRootContext(root, requireWrite: true);
        var absolute = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        if (IsRootFolder(absolute, rootContext))
        {
            throw new FileManagerAccessDeniedException("Kořenovou složku správce souborů nelze přejmenovat.");
        }

        var parent = Path.GetDirectoryName(absolute) ?? rootContext.AbsolutePath;
        var target = ResolveChild(parent, safeName, rootContext, existing: false);
        var onlyCaseChanges = string.Equals(absolute, target, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(absolute, target, StringComparison.Ordinal))
        {
            return Task.FromResult(isDirectory ? Directory.Exists(absolute) : File.Exists(absolute));
        }

        if (isDirectory)
        {
            if (!Directory.Exists(absolute))
            {
                return Task.FromResult(false);
            }

            if (!onlyCaseChanges && (Directory.Exists(target) || File.Exists(target)))
            {
                throw new FileManagerConflictException($"Položka s názvem '{safeName}' už existuje.");
            }

            Directory.Move(absolute, target);
            return Task.FromResult(true);
        }

        if (!File.Exists(absolute))
        {
            return Task.FromResult(false);
        }

        if (!onlyCaseChanges && (Directory.Exists(target) || File.Exists(target)))
        {
            throw new FileManagerConflictException($"Položka s názvem '{safeName}' už existuje.");
        }

        File.Move(absolute, target);
        return Task.FromResult(true);
    }

    public async Task<bool> UploadAsync(string? relativePath, Stream content, string fileName, string? root = null)
    {
        var stored = await UploadWithResultAsync(relativePath, content, fileName, root);
        return stored is not null;
    }

    public async Task<UploadStoredFileInfo?> UploadWithResultAsync(string? relativePath, Stream content, string fileName, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(Path.GetFileName(fileName ?? string.Empty)))
        {
            return null;
        }

        var safeName = FileNameRules.Require(fileName);
        if (!FileTypePolicy.IsAllowed(safeName))
        {
            throw new FileManagerAccessDeniedException(FileTypePolicy.RejectionMessage(safeName));
        }

        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var folder = GetAbsolutePath(safePath, rootContext);
        Directory.CreateDirectory(folder);

        // The first bytes decide whether an "image" really is one (an HTML page renamed to .jpg is refused).
        var header = new byte[FileTypePolicy.SniffLength];
        var headerLength = await ReadAtMostAsync(content, header);
        if (!FileTypePolicy.ContentMatchesExtension(safeName, header.AsSpan(0, headerLength)))
        {
            throw new FileManagerAccessDeniedException(FileTypePolicy.ContentRejectionMessage(safeName));
        }

        var (target, targetStream) = CreateUniqueFile(folder, safeName);
        try
        {
            await using (targetStream)
            {
                await targetStream.WriteAsync(header.AsMemory(0, headerLength));
                await content.CopyToAsync(targetStream);
            }
        }
        catch
        {
            TryDeleteFile(target);
            throw;
        }

        // Only after the file is closed: it used to run while the upload was still open, failed on the locked file and
        // the error was swallowed.
        TryOptimizeUploadedImage(target, rootContext.UrlPath, safePath);

        var finalName = Path.GetFileName(target);
        return new UploadStoredFileInfo(
            finalName,
            BuildFileUrl(rootContext, safePath, finalName),
            CombineRelative(safePath, finalName));
    }

    public string GetParent(string? relativePath)
    {
        var safePath = NormalizeRelative(relativePath);
        if (string.IsNullOrWhiteSpace(safePath))
        {
            return string.Empty;
        }

        var parent = Path.GetDirectoryName(safePath) ?? string.Empty;
        return parent.Replace('\\', '/');
    }

    public string BuildFileUrl(string? relativePath, string fileName, string? root = null)
        => BuildFileUrl(ResolveRootContext(root), NormalizeRelative(relativePath), fileName);

    private static string BuildFileUrl(RootContext rootContext, string safePath, string fileName)
    {
        var rootUrl = rootContext.UrlPath.Trim('/');
        var rel = CombineRelative(safePath, fileName).Replace("\\", "/").Trim('/');
        if (string.IsNullOrWhiteSpace(rootUrl))
        {
            return string.IsNullOrWhiteSpace(rel) ? "/" : $"/{rel}";
        }

        return string.IsNullOrWhiteSpace(rel) ? $"/{rootUrl}" : $"/{rootUrl}/{rel}";
    }

    private RootContext ResolveRootContext(string? root, bool requireWrite = false)
    {
        var webRootAbsolute = Path.GetFullPath(_env.WebRootPath).TrimEnd(Path.DirectorySeparatorChar);
        var defaultContext = new RootContext(
            Path.GetFullPath(Path.Combine(webRootAbsolute, DefaultRootFolder.Replace('/', Path.DirectorySeparatorChar))),
            DefaultRootFolder);

        var normalizedRoot = NormalizeRootParameter(root);
        if (string.IsNullOrWhiteSpace(normalizedRoot))
        {
            return EnsureDefault(defaultContext);
        }

        var relativeRoot = normalizedRoot;
        if (relativeRoot.Equals("wwwroot", StringComparison.OrdinalIgnoreCase))
        {
            relativeRoot = string.Empty;
        }
        else if (relativeRoot.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
        {
            relativeRoot = relativeRoot.Substring("wwwroot/".Length);
        }

        // The root is resolved first and checked afterwards: "media/soubory/../.." used to pass the text
        // prefix check and then resolve to the whole wwwroot. A root outside wwwroot is refused, not silently replaced.
        var absoluteCandidate = Path.GetFullPath(
            Path.Combine(webRootAbsolute, relativeRoot.Replace('/', Path.DirectorySeparatorChar))).TrimEnd(Path.DirectorySeparatorChar);
        if (!IsSameOrInside(absoluteCandidate, webRootAbsolute))
        {
            throw new FileManagerAccessDeniedException("Zvolená kořenová složka vede mimo web.");
        }

        relativeRoot = Path.GetRelativePath(webRootAbsolute, absoluteCandidate).Replace('\\', '/');
        if (relativeRoot == ".")
        {
            relativeRoot = string.Empty;
        }

        // "wwwroot" (the main file manager page) means the default root, as IsRootAllowed always treated an empty root.
        // It used to open the whole wwwroot (css, js, lib) for reading and writing.
        if (relativeRoot.Length == 0)
        {
            if (requireWrite && !normalizedRoot.Equals("wwwroot", StringComparison.OrdinalIgnoreCase))
            {
                throw new FileManagerAccessDeniedException("Zápis do zvolené kořenové složky není povolen.");
            }

            return EnsureDefault(defaultContext);
        }

        if (!IsRootAllowed(relativeRoot, allowReadOnly: !requireWrite))
        {
            if (requireWrite)
            {
                throw new FileManagerAccessDeniedException("Zápis do zvolené kořenové složky není povolen.");
            }

            return EnsureDefault(defaultContext);
        }

        var context = new RootContext(absoluteCandidate, relativeRoot.Trim('/'));
        if (Directory.Exists(absoluteCandidate))
        {
            return context;
        }

        if (requireWrite)
        {
            Directory.CreateDirectory(absoluteCandidate);
            return context;
        }

        // A registered (writable) root that does not exist yet is shown empty; it is created by the first write.
        // Only an unknown read-only folder falls back to the default root, as before.
        return IsRootAllowed(relativeRoot, allowReadOnly: false) ? context : EnsureDefault(defaultContext);
    }

    private static RootContext EnsureDefault(RootContext defaultContext)
    {
        if (!Directory.Exists(defaultContext.AbsolutePath))
        {
            Directory.CreateDirectory(defaultContext.AbsolutePath);
        }

        return defaultContext;
    }

    /// <summary>
    /// The absolute path of a path inside the root. A path outside the root is refused. It used to fall back to the root
    /// itself, and because the default root ("media/soubory") kept its forward slash, every subfolder of it fell back too:
    /// deleting a subfolder deleted the whole media/soubory.
    /// </summary>
    private string GetAbsolutePath(string relativePath, RootContext? rootContext = null)
    {
        var context = rootContext ?? ResolveRootContext(null);
        var root = Path.GetFullPath(context.AbsolutePath).TrimEnd(Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(root, relativePath)).TrimEnd(Path.DirectorySeparatorChar);
        if (IsSameOrInside(combined, root))
        {
            return combined;
        }

        throw new FileManagerAccessDeniedException("Cesta vede mimo povolenou složku.");
    }

    /// <summary>
    /// An item <paramref name="name"/> directly in <paramref name="folder"/>. Names like ".." used to be combined as they
    /// were: delete-multiple with directoryNames [".."] deleted the parent of the root (e.g. all of wwwroot/media), copy
    /// and zip read it.
    /// </summary>
    private static string ResolveChild(string folder, string? name, RootContext context, bool existing)
    {
        var segment = existing ? FileNameRules.RequireExisting(name) : FileNameRules.Require(name);
        var combined = Path.GetFullPath(Path.Combine(folder, segment)).TrimEnd(Path.DirectorySeparatorChar);
        var root = Path.GetFullPath(context.AbsolutePath).TrimEnd(Path.DirectorySeparatorChar);
        if (!combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new FileManagerAccessDeniedException("Cesta vede mimo povolenou složku.");
        }

        return combined;
    }

    private static bool IsSameOrInside(string path, string folder)
        => path.Equals(folder, StringComparison.OrdinalIgnoreCase)
           || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool IsRootFolder(string absolute, RootContext context)
        => string.Equals(
            Path.GetFullPath(absolute).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(context.AbsolutePath).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelative(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        return relativePath.Replace("\\", "/").Trim('/');
    }

    private static string CombineRelative(string basePath, string name)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return name;
        }

        return $"{basePath.TrimEnd('/')}/{name}";
    }

    private static string NormalizeRootParameter(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return string.Empty;
        }

        var value = root.Trim();

        // Historical clients sent the root as plain Base64. Only a value that decodes to valid UTF-8 made of
        // path characters is taken as Base64, so a folder name like "fotky123" stays what it is.
        var isLikelyBase64 = value.Length >= 8
            && value.Length % 4 == 0
            && System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z0-9+/]+={0,2}$");

        if (isLikelyBase64)
        {
            try
            {
                var decodedBytes = Convert.FromBase64String(value);
                var decoded = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(decodedBytes);
                if (!string.IsNullOrWhiteSpace(decoded)
                    && System.Text.RegularExpressions.Regex.IsMatch(decoded, "^[\\w\\s./\\\\\\-\\u00C0-\\u024F]+$"))
                {
                    value = decoded;
                }
            }
            catch
            {
                // Keep raw value.
            }
        }

        return value.Replace("\\", "/").Trim('/');
    }

    private static string GetUniqueFilePath(string folder, string fileName)
    {
        var target = Path.Combine(folder, fileName);
        if (!File.Exists(target) && !Directory.Exists(target))
        {
            return target;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name}-{i}{ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// Creates a new file with a free name (name.ext, name-1.ext, …). CreateNew makes two uploads of the same name at the
    /// same time end in two files; with File.Create the second one overwrote the first.
    /// </summary>
    private static (string Path, FileStream Stream) CreateUniqueFile(string folder, string fileName)
    {
        for (var attempt = 0; ; attempt++)
        {
            var target = GetUniqueFilePath(folder, fileName);
            try
            {
                return (target, new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true));
            }
            catch (IOException) when (attempt < 20 && File.Exists(target))
            {
                // Somebody else took the name in the meantime: try the next one.
            }
        }
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total));
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Incomplete file could not be deleted: {Path}", path);
        }
    }

    /// <summary>
    /// An image uploaded where a registered folder asks for it (e.g. photo galleries, media/events/{id}/gallery) is
    /// reduced on the long edge and always saved again, so EXIF and other metadata (camera, GPS position) never reach the
    /// public site (only new uploads, only where FileManagerRoot.ShrinkImages says so). Other folders keep
    /// the file as uploaded. A failure keeps the upload as it is and is logged.
    /// </summary>
    private void TryOptimizeUploadedImage(string absolutePath, string rootPath, string relativePath)
    {
        var path = FileManagerRoots.Normalize(rootPath + "/" + relativePath);
        var koren = _koreny.FirstOrDefault(k => k.ShrinkImages is not null
            && (path.Equals(k.Path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(k.Path + "/", StringComparison.OrdinalIgnoreCase))
            && k.ShrinkImages(path));
        if (koren is null)
        {
            return;
        }

        var extension = Path.GetExtension(absolutePath).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
        {
            return;
        }

        var tempPath = absolutePath + ".optimized";
        try
        {
            using var loaded = ImageTools.Load(absolutePath);
            using var source = ImageTools.ShrinkToFit(loaded, koren.MaxDimension, koren.MaxDimension);
            File.WriteAllBytes(tempPath, extension switch
            {
                ".png" => ImageTools.ToPng(source),
                ".webp" => ImageTools.ToWebp(source, 82),
                _ => ImageTools.ToJpeg(source, 82)
            });
            File.Move(tempPath, absolutePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Gallery photo could not be reduced or cleaned of metadata, kept as uploaded: {Path}", absolutePath);
            try { File.Delete(tempPath); } catch { /* nothing to clean up */ }
        }
    }

    private static string SlugifyFileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(normalized.Length);
        var previousDash = false;

        foreach (var ch in normalized)
        {
            var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                previousDash = false;
                continue;
            }

            if (previousDash)
            {
                continue;
            }

            sb.Append('-');
            previousDash = true;
        }

        return sb.ToString().Trim('-');
    }

    public Task<bool> DeleteMultipleAsync(string? relativePath, List<string> fileNames, List<string> directoryNames, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);

        // All names are checked before anything is deleted.
        var files = (fileNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => ResolveChild(basePath, n, rootContext, existing: true)).ToList();
        var directories = (directoryNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => ResolveChild(basePath, n, rootContext, existing: true)).ToList();

        foreach (var filePath in files)
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }

        foreach (var dirPath in directories)
        {
            if (Directory.Exists(dirPath) && !IsRootFolder(dirPath, rootContext))
            {
                Directory.Delete(dirPath, true);
            }
        }

        return Task.FromResult(true);
    }

    public Task<bool> CopyAsync(string? relativePath, string? targetPath, List<string> fileNames, List<string> directoryNames, bool move = false, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var sourceBase = GetAbsolutePath(safePath, rootContext);
        var targetBase = targetPath is null
            ? GetAbsolutePath(GetParent(safePath), rootContext) // one level up
            : GetAbsolutePath(NormalizeRelative(targetPath), rootContext);

        var directories = (directoryNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => ResolveChild(sourceBase, n, rootContext, existing: true)).ToList();
        var files = (fileNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => ResolveChild(sourceBase, n, rootContext, existing: true)).ToList();

        // A folder copied into itself or its own subfolder used to recurse until the stack overflowed, which ends the
        // whole web application process; moved there, it deleted itself. Both are refused before anything changes.
        foreach (var sourceDir in directories)
        {
            if (IsSameOrInside(targetBase, sourceDir))
            {
                throw new FileManagerAccessDeniedException("Složku nelze kopírovat ani přesunout do sebe sama.");
            }
        }

        if (string.Equals(sourceBase, targetBase, StringComparison.OrdinalIgnoreCase))
        {
            // Same folder: nothing to do (as before).
            return Task.FromResult(true);
        }

        Directory.CreateDirectory(targetBase);

        foreach (var sourceDir in directories)
        {
            if (!Directory.Exists(sourceDir))
            {
                continue;
            }

            var targetDir = GetUniqueDirectoryPath(targetBase, Path.GetFileName(sourceDir));
            if (move && TryMoveDirectory(sourceDir, targetDir))
            {
                continue;
            }

            CopyDirectory(sourceDir, targetDir);
            if (move)
            {
                Directory.Delete(sourceDir, true);
            }
        }

        foreach (var sourceFile in files)
        {
            if (!File.Exists(sourceFile))
            {
                continue;
            }

            var uniqueTarget = GetUniqueFilePath(targetBase, Path.GetFileName(sourceFile));
            if (move)
            {
                File.Move(sourceFile, uniqueTarget);
            }
            else
            {
                File.Copy(sourceFile, uniqueTarget);
            }
        }

        return Task.FromResult(true);
    }

    private static bool TryMoveDirectory(string source, string target)
    {
        try
        {
            Directory.Move(source, target);
            return true;
        }
        catch (IOException)
        {
            // Different volume or similar: copy and delete instead.
            return false;
        }
    }

    public Task<string> CreateZipAsync(string? relativePath, List<string> fileNames, List<string> directoryNames, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        var files = (fileNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => ResolveChild(basePath, n, rootContext, existing: true)).ToList();
        var directories = (directoryNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => ResolveChild(basePath, n, rootContext, existing: true)).ToList();

        var zipName = $"Zip_{DateTime.Now:yyyy_MM_dd_HHmmss}.zip";
        var (zipPath, zipStream) = CreateUniqueFile(basePath, zipName);
        try
        {
            using (zipStream)
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                foreach (var filePath in files)
                {
                    if (File.Exists(filePath))
                    {
                        zip.CreateEntryFromFile(filePath, Path.GetFileName(filePath));
                    }
                }

                foreach (var dirPath in directories)
                {
                    if (Directory.Exists(dirPath))
                    {
                        AddDirectoryToZip(zip, dirPath, Path.GetFileName(dirPath), zipPath);
                    }
                }
            }
        }
        catch
        {
            TryDeleteFile(zipPath);
            throw;
        }

        return Task.FromResult(Path.GetFileName(zipPath));
    }

    /// <summary>
    /// Extracts a ZIP into a new folder named after it. Entries leading outside that folder, with a disallowed file type
    /// or an invalid name, and entries whose file already exists are skipped. More than <see cref="MaxZipEntries"/>
    /// entries or <see cref="MaxZipUncompressedBytes"/> bytes end with <see cref="InvalidDataException"/> and nothing is kept.
    /// </summary>
    public Task<bool> ExtractZipAsync(string? relativePath, string zipFileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        var zipPath = ResolveChild(basePath, zipFileName, rootContext, existing: true);

        if (!File.Exists(zipPath) || !string.Equals(Path.GetExtension(zipPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxZipEntries)
        {
            throw new InvalidDataException($"Archiv má víc než {MaxZipEntries} položek a nerozbalí se.");
        }

        if (archive.Entries.Sum(e => e.Length) > MaxZipUncompressedBytes)
        {
            throw new InvalidDataException($"Archiv by po rozbalení zabral víc než {MaxZipUncompressedBytes / (1024 * 1024)} MB a nerozbalí se.");
        }

        var extractDir = Path.GetFileNameWithoutExtension(zipPath);
        if (!FileNameRules.IsValid(extractDir))
        {
            extractDir = "zip";
        }

        var extractPath = GetUniqueDirectoryPath(basePath, extractDir);
        Directory.CreateDirectory(extractPath);
        var extractRoot = Path.GetFullPath(extractPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        try
        {
            long budget = MaxZipUncompressedBytes;
            foreach (var entry in archive.Entries)
            {
                var segments = entry.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length == 0 || !segments.All(FileNameRules.IsValid))
                {
                    continue;
                }

                var target = Path.GetFullPath(Path.Combine([extractPath, .. segments]));
                if (!target.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                if (!FileTypePolicy.IsAllowed(entry.Name) || File.Exists(target) || Directory.Exists(target))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                budget -= ExtractEntry(entry, target, budget);
            }
        }
        catch
        {
            try { Directory.Delete(extractPath, true); } catch { /* best effort */ }
            throw;
        }

        return Task.FromResult(true);
    }

    /// <summary>Copies one entry, counting the real bytes: the sizes in the ZIP header can lie.</summary>
    private static long ExtractEntry(ZipArchiveEntry entry, string target, long budget)
    {
        long written = 0;
        using var input = entry.Open();
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > budget)
            {
                throw new InvalidDataException($"Archiv by po rozbalení zabral víc než {MaxZipUncompressedBytes / (1024 * 1024)} MB a nerozbalí se.");
            }

            output.Write(buffer, 0, read);
        }

        return written;
    }

    public async Task<byte[]?> GetImageThumbnailAsync(string? relativePath, string fileName, int maxWidth = 300, int maxHeight = 300, string? root = null)
    {
        var imagePath = GetAbsolutePathForRead(relativePath, fileName, root);
        var extension = Path.GetExtension(imagePath);
        var isPdf = string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
        if (!isPdf && !ThumbnailImageExtensions.Contains(extension))
        {
            return null;
        }

        var info = new FileInfo(imagePath);
        if (!info.Exists || info.Length == 0 || info.Length > ThumbnailMaxSourceBytes)
        {
            return null;
        }

        maxWidth = Math.Clamp(maxWidth, 16, 1600);
        maxHeight = Math.Clamp(maxHeight, 16, 1600);

        await ThumbnailSlots.WaitAsync();
        try
        {
            var data = await File.ReadAllBytesAsync(imagePath);
            if (isPdf)
            {
                return CreatePdfThumbnail(data, maxWidth, maxHeight);
            }

            using var thumbnail = ImageTools.LoadFitted(data, maxWidth, maxHeight, enlarge: true);
            return ImageTools.ToJpeg(thumbnail, 80);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Thumbnail could not be made: {Path}", imagePath);
            return null;
        }
        finally
        {
            ThumbnailSlots.Release();
        }
    }

    private static byte[]? CreatePdfThumbnail(byte[] pdfBytes, int maxWidth, int maxHeight)
    {
        // Rendered straight to a bitmap and fitted: no detour through an intermediate JPEG.
        using var page = Conversion.ToImage(pdfBytes, page: 0, password: null, options: new RenderOptions
        {
            Width = maxWidth,
            Height = null,
            WithAspectRatio = true
        });
        using var thumbnail = ImageTools.FitInside(page, maxWidth, maxHeight);
        return ImageTools.ToJpeg(thumbnail, 80);
    }

    /// <summary>
    /// Converts a DOCX into a temporary PDF with an installed LibreOffice (soffice). Returns the path relative to the
    /// root (e.g. "_temp/xxx.pdf") or null on error. Not used by the component itself; kept for hosts.
    /// </summary>
    public async Task<string?> ConvertDocxToTempPdfAsync(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        var sourcePath = ResolveChild(basePath, fileName, rootContext, existing: true);

        if (!File.Exists(sourcePath))
        {
            return null;
        }

        var rootPath = rootContext.AbsolutePath;
        var tempDir = Path.Combine(rootPath, "_temp");
        Directory.CreateDirectory(tempDir);
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);

        // ArgumentList quotes every argument: a file name with quotes can no longer add soffice options.
        var psi = new ProcessStartInfo
        {
            FileName = "soffice",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "--headless", "--convert-to", "pdf", "--outdir", tempDir, sourcePath })
        {
            psi.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
            {
                return null;
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return null;
            }

            if (process.ExitCode != 0)
            {
                return null;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "DOCX to PDF conversion failed: {Path}", sourcePath);
            return null;
        }

        var pdfFile = Directory.GetFiles(tempDir, baseName + "*.pdf")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        if (pdfFile == null || !File.Exists(pdfFile))
        {
            return null;
        }

        return Path.GetRelativePath(rootPath, pdfFile).Replace("\\", "/");
    }

    public Task<UploadStoredFileInfo?> ExportPdfFirstPageToJpgAsync(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var sourcePath = ResolveChild(basePath, fileName, rootContext, existing: true);

        if (!File.Exists(sourcePath) || !string.Equals(Path.GetExtension(sourcePath), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<UploadStoredFileInfo?>(null);
        }

        if (new FileInfo(sourcePath).Length > WebImageMaxSourceBytes)
        {
            throw new InvalidDataException("Soubor je pro převod příliš velký (víc než 50 MB).");
        }

        var safeBaseName = SlugifyFileName(Path.GetFileNameWithoutExtension(sourcePath));
        if (string.IsNullOrWhiteSpace(safeBaseName))
        {
            safeBaseName = "pdf-export";
        }

        var pdfBytes = File.ReadAllBytes(sourcePath);

        // Was 1600 px wide at full JPEG quality (a poster 0.5–0.9 MB); now the larger "export" variant of
        // "Obrázek pro web": longer side 2000 px, quality 85.
        var jpeg = PdfPageJpeg(pdfBytes, ExportLongEdge, ExportQuality).Bytes;
        var targetPath = WriteNewFile(basePath, safeBaseName + ".jpg", jpeg);

        var finalName = Path.GetFileName(targetPath);
        return Task.FromResult<UploadStoredFileInfo?>(new UploadStoredFileInfo(
            finalName,
            BuildFileUrl(rootContext, safePath, finalName),
            CombineRelative(safePath, finalName)));
    }

    /// <summary>Longest edge of an "Obrázek pro web" copy: the widest image the public web shows (thumbnail width 1600).</summary>
    public const int WebImageLongEdge = 1600;
    public const int WebImageQuality = 80;
    private const long WebImageMaxSourceBytes = 50L * 1024 * 1024;
    private static readonly HashSet<string> WebImageSources = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".pdf" };

    public static bool CanMakeWebImage(string? fileName) => WebImageSources.Contains(Path.GetExtension(fileName ?? string.Empty));

    /// <summary>
    /// "Obrázek pro web": a new JPEG next to the source (image or the first page of a PDF), at most
    /// <see cref="WebImageLongEdge"/> px on the longer side, quality <see cref="WebImageQuality"/>, upright, without metadata.
    /// The source stays untouched. Transparent areas of a PNG become white.
    /// </summary>
    public Task<WebImageResult?> CreateWebImageAsync(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var sourcePath = ResolveChild(basePath, fileName, rootContext, existing: true);
        if (!CanMakeWebImage(sourcePath) || !File.Exists(sourcePath))
        {
            return Task.FromResult<WebImageResult?>(null);
        }

        var sourceBytes = new FileInfo(sourcePath).Length;
        if (sourceBytes > WebImageMaxSourceBytes)
        {
            throw new InvalidDataException("Soubor je pro převod příliš velký (víc než 50 MB).");
        }

        var data = File.ReadAllBytes(sourcePath);
        var jpeg = WebImageJpeg(data, string.Equals(Path.GetExtension(sourcePath), ".pdf", StringComparison.OrdinalIgnoreCase));

        var safeBaseName = SlugifyFileName(Path.GetFileNameWithoutExtension(sourcePath));
        if (string.IsNullOrWhiteSpace(safeBaseName))
        {
            safeBaseName = "obrazek";
        }

        var targetPath = WriteNewFile(basePath, safeBaseName + "-web.jpg", jpeg.Bytes);

        var finalName = Path.GetFileName(targetPath);
        return Task.FromResult<WebImageResult?>(new WebImageResult(
            finalName,
            BuildFileUrl(rootContext, safePath, finalName),
            CombineRelative(safePath, finalName),
            sourceBytes,
            jpeg.Bytes.LongLength,
            jpeg.Width,
            jpeg.Height));
    }

    private string WriteNewFile(string folder, string fileName, byte[] content)
    {
        var (path, stream) = CreateUniqueFile(folder, fileName);
        try
        {
            using (stream)
            {
                stream.Write(content);
            }
        }
        catch
        {
            TryDeleteFile(path);
            throw;
        }

        return path;
    }

    /// <summary>The JPEG of "Obrázek pro web" from an image or a PDF (first page).</summary>
    public static (byte[] Bytes, int Width, int Height) WebImageJpeg(byte[] data, bool isPdf)
    {
        if (isPdf)
        {
            return PdfPageJpeg(data, WebImageLongEdge, WebImageQuality);
        }

        using var image = ImageTools.LoadFitted(data, WebImageLongEdge, WebImageLongEdge, enlarge: false);
        return (ImageTools.ToJpeg(image, WebImageQuality), image.Width, image.Height);
    }

    /// <summary>"Exportovat do JPG": the first page of a PDF, longer side at most this, a bit larger and sharper than the web image.</summary>
    public const int ExportLongEdge = 2000;
    public const int ExportQuality = 85;

    /// <summary>The first page of a PDF as a JPEG, longer side <paramref name="longEdge"/>, without metadata.</summary>
    public static (byte[] Bytes, int Width, int Height) PdfPageJpeg(byte[] pdf, int longEdge, int quality)
    {
        // Rendered twice as large and then shrunk, so text on posters stays sharp. Only the page's longer side is given
        // (both would stretch it), which also keeps a very tall page bounded.
        var size = Conversion.GetPageSize(pdf, page: 0, password: null);
        var options = size.Width >= size.Height
            ? new RenderOptions { Width = longEdge * 2, WithAspectRatio = true }
            : new RenderOptions { Height = longEdge * 2, WithAspectRatio = true };
        using var page = Conversion.ToImage(pdf, page: 0, password: null, options: options);
        using var fitted = ImageTools.ShrinkToFit(page, longEdge, longEdge);
        return (ImageTools.ToJpeg(fitted, quality), fitted.Width, fitted.Height);
    }

    /// <summary>Deletes a file inside the root (e.g. the result of <see cref="ConvertDocxToTempPdfAsync"/>). A path outside the root returns false.</summary>
    public Task<bool> DeleteTempRelativeFileAsync(string? relativePath, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return Task.FromResult(false);
        }

        try
        {
            var rootContext = ResolveRootContext(root, requireWrite: true);
            var absolute = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
            if (IsRootFolder(absolute, rootContext) || !File.Exists(absolute))
            {
                return Task.FromResult(false);
            }

            File.Delete(absolute);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Temporary file could not be deleted: {Path}", relativePath);
            return Task.FromResult(false);
        }
    }

    public string GetFileExtension(string fileName)
    {
        return Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
    }

    /// <summary>Raster images the component can preview (no SVG, no TIFF).</summary>
    public bool IsImageFile(string fileName)
    {
        var ext = GetFileExtension(fileName);
        return ext is "jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp";
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        // Iterative, so a deep tree cannot overflow the stack.
        var pending = new Stack<(string Source, string Target)>();
        pending.Push((sourceDir, targetDir));
        while (pending.Count > 0)
        {
            var (source, target) = pending.Pop();
            Directory.CreateDirectory(target);

            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), false);
            }

            foreach (var subDir in Directory.GetDirectories(source))
            {
                pending.Push((subDir, Path.Combine(target, Path.GetFileName(subDir))));
            }
        }
    }

    private static string GetUniqueDirectoryPath(string folder, string dirName)
    {
        var target = Path.Combine(folder, dirName);
        if (!Directory.Exists(target) && !File.Exists(target))
        {
            return target;
        }

        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(folder, $"{dirName}_({i})");
            if (!Directory.Exists(candidate) && !File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void AddDirectoryToZip(ZipArchive zip, string dirPath, string entryName, string zipPath)
    {
        var pending = new Stack<(string Path, string Entry)>();
        pending.Push((dirPath, entryName));
        while (pending.Count > 0)
        {
            var (path, entry) = pending.Pop();
            foreach (var file in Directory.GetFiles(path))
            {
                if (string.Equals(Path.GetFullPath(file), zipPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                zip.CreateEntryFromFile(file, entry + "/" + Path.GetFileName(file));
            }

            foreach (var subDir in Directory.GetDirectories(path))
            {
                pending.Push((subDir, entry + "/" + Path.GetFileName(subDir)));
            }
        }
    }

    public string GetAbsolutePathForRead(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        return ResolveChild(basePath, fileName, rootContext, existing: true);
    }

    public string GetAbsolutePathForWrite(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var basePath = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        var target = File.Exists(Path.Combine(basePath, Path.GetFileName(fileName ?? string.Empty)))
            ? ResolveChild(basePath, fileName, rootContext, existing: true)
            : ResolveChild(basePath, fileName, rootContext, existing: false);
        Directory.CreateDirectory(basePath);
        return target;
    }

    private bool IsRootAllowed(string relativeRoot, bool allowReadOnly)
    {
        var normalized = relativeRoot.Replace("\\", "/").Trim('/');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            normalized = DefaultRootFolder;
        }

        if (MatchesAnyPrefix(normalized, _koreny.Select(k => k.Path)))
        {
            return true;
        }

        return allowReadOnly && MatchesAnyPrefix(normalized, ReadOnlyRootPrefixes);
    }

    private static bool MatchesAnyPrefix(string value, IEnumerable<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            var normalizedPrefix = prefix.Replace("\\", "/").Trim('/');
            if (value.Equals(normalizedPrefix, StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith(normalizedPrefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record RootContext(string AbsolutePath, string UrlPath);
}

/// <summary>The target name is taken by another file or folder (API: 409 with the message).</summary>
public sealed class FileManagerConflictException(string message) : IOException(message);

public record FileManagerEntry(
    string Name,
    string RelativePath,
    bool IsDirectory,
    long Size,
    DateTimeOffset Modified,
    string? Url);

public record UploadStoredFileInfo(
    string FileName,
    string Url,
    string RelativePath);

public record WebImageResult(
    string FileName,
    string Url,
    string RelativePath,
    long SourceBytes,
    long Bytes,
    int Width,
    int Height);

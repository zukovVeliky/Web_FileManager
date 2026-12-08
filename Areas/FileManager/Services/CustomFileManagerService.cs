using System.IO.Compression;
using System.Diagnostics;
using PDFtoImage;
using WebFileManager.Services.Imaging;


namespace WebFileManager.Services;

public class CustomFileManagerService
{
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<CustomFileManagerService>? _logger;
    private const string DefaultRootFolder = FileManagerRoots.DefaultRoot;
    private static readonly string[] ReadOnlyRootPrefixes = ["lib"];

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
        Directory.CreateDirectory(absolute);

        var entries = new List<FileManagerEntry>();
        foreach (var dir in Directory.GetDirectories(absolute))
        {
            var name = Path.GetFileName(dir);
            entries.Add(new FileManagerEntry(
                name,
                CombineRelative(safePath, name),
                true,
                0,
                Directory.GetLastWriteTimeUtc(dir),
                null));
        }

        foreach (var file in Directory.GetFiles(absolute))
        {
            var info = new FileInfo(file);
            var name = info.Name;
            entries.Add(new FileManagerEntry(
                name,
                CombineRelative(safePath, name),
                false,
                info.Length,
                info.LastWriteTimeUtc,
                BuildFileUrl(safePath, name, root)));
        }

        entries = entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Task.FromResult(entries);
    }

    public Task CreateFolderAsync(string? relativePath, string folderName, string? root = null)
    {
        var safeName = Path.GetFileName(folderName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            return Task.CompletedTask;
        }

        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var absolute = GetAbsolutePath(CombineRelative(safePath, safeName), rootContext);
        Directory.CreateDirectory(absolute);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string relativePath, bool isDirectory, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var absolute = GetAbsolutePath(NormalizeRelative(relativePath), rootContext);
        if (isDirectory)
        {
            if (IsRootFolder(absolute, rootContext))
            {
                throw new UnauthorizedAccessException("Kořenovou složku správce souborů nelze smazat.");
            }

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
        var safeName = Path.GetFileName(newName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            return Task.FromResult(false);
        }

        if (!isDirectory && !FileTypePolicy.IsAllowed(safeName))
        {
            throw new UnauthorizedAccessException(FileTypePolicy.RejectionMessage(safeName));
        }

        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var absolute = GetAbsolutePath(safePath, rootContext);
        var parent = Path.GetDirectoryName(absolute) ?? rootContext.AbsolutePath;
        var target = Path.Combine(parent, safeName);

        if (isDirectory)
        {
            if (IsRootFolder(absolute, rootContext))
            {
                throw new UnauthorizedAccessException("Kořenovou složku správce souborů nelze přejmenovat.");
            }

            if (!Directory.Exists(absolute))
            {
                return Task.FromResult(false);
            }
            Directory.Move(absolute, target);
            return Task.FromResult(true);
        }

        if (!File.Exists(absolute))
        {
            return Task.FromResult(false);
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
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            return null;
        }

        if (!FileTypePolicy.IsAllowed(safeName))
        {
            throw new UnauthorizedAccessException(FileTypePolicy.RejectionMessage(safeName));
        }

        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var folder = GetAbsolutePath(safePath, rootContext);
        Directory.CreateDirectory(folder);
        var target = GetUniqueFilePath(folder, safeName);

        await using (var targetStream = File.Create(target))
        {
            await content.CopyToAsync(targetStream);
        }

        // Only after the file is closed: it used to run while the upload was still open, failed on the locked file and
        // the error was swallowed.
        TryOptimizeUploadedImage(target, rootContext.UrlPath, safePath);

        var finalName = Path.GetFileName(target);
        return new UploadStoredFileInfo(
            finalName,
            BuildFileUrl(safePath, finalName, root),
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
    {
        var rootContext = ResolveRootContext(root);
        var safePath = NormalizeRelative(relativePath);
        var combined = CombineRelative(safePath, fileName);
        var rootUrl = rootContext.UrlPath.Trim('/');
        var rel = combined.Replace("\\", "/").Trim('/');
        if (string.IsNullOrWhiteSpace(rootUrl))
        {
            return string.IsNullOrWhiteSpace(rel) ? "/" : $"/{rel}";
        }

        return string.IsNullOrWhiteSpace(rel) ? $"/{rootUrl}" : $"/{rootUrl}/{rel}";
    }

    private RootContext ResolveRootContext(string? root, bool requireWrite = false)
    {
        var defaultAbsolute = Path.GetFullPath(Path.Combine(_env.WebRootPath, DefaultRootFolder.Replace('/', Path.DirectorySeparatorChar)));
        var defaultContext = new RootContext(defaultAbsolute, DefaultRootFolder);
        var webRootAbsolute = Path.GetFullPath(_env.WebRootPath);

        var normalizedRoot = NormalizeRootParameter(root);
        if (string.IsNullOrWhiteSpace(normalizedRoot))
        {
            Directory.CreateDirectory(defaultContext.AbsolutePath);
            return defaultContext;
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
        var webRootTrimmed = webRootAbsolute.TrimEnd(Path.DirectorySeparatorChar);
        if (!absoluteCandidate.Equals(webRootTrimmed, StringComparison.OrdinalIgnoreCase)
            && !absoluteCandidate.StartsWith(webRootTrimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Zvolený kořen vede mimo web.");
        }

        relativeRoot = Path.GetRelativePath(webRootTrimmed, absoluteCandidate).Replace('\\', '/');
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
                throw new UnauthorizedAccessException("Zapis do zvoleneho root neni povolen.");
            }

            Directory.CreateDirectory(defaultContext.AbsolutePath);
            return defaultContext;
        }

        if (!IsRootAllowed(relativeRoot, allowReadOnly: !requireWrite))
        {
            if (requireWrite)
            {
                throw new UnauthorizedAccessException("Zapis do zvoleneho root neni povolen.");
            }

            Directory.CreateDirectory(defaultContext.AbsolutePath);
            return defaultContext;
        }

        // If requested root does not exist (or is not a directory), fallback to default root.
        if (!Directory.Exists(absoluteCandidate))
        {
            if (requireWrite)
            {
                Directory.CreateDirectory(absoluteCandidate);
                return new RootContext(absoluteCandidate, relativeRoot.Replace("\\", "/").Trim('/'));
            }

            Directory.CreateDirectory(defaultContext.AbsolutePath);
            return defaultContext;
        }

        return new RootContext(absoluteCandidate, relativeRoot.Replace("\\", "/").Trim('/'));
    }

    /// <summary>
    /// The absolute path of a path inside the root. A path outside the root is refused. It used to fall back to the root
    /// itself, and because the default root ("media/soubory") kept its forward slash, every subfolder of it fell back too:
    /// deleting a subfolder deleted the whole media/soubory (found and fixed 2026-11-19).
    /// </summary>
    private string GetAbsolutePath(string relativePath, RootContext? rootContext = null)
    {
        var context = rootContext ?? ResolveRootContext(null);
        var root = Path.GetFullPath(context.AbsolutePath).TrimEnd(Path.DirectorySeparatorChar);
        var combined = Path.GetFullPath(Path.Combine(root, relativePath)).TrimEnd(Path.DirectorySeparatorChar);
        if (combined.Equals(root, StringComparison.OrdinalIgnoreCase)
            || combined.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return combined;
        }

        throw new UnauthorizedAccessException("Cesta vede mimo povolenou složku.");
    }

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

        var trimmed = relativePath.Replace("\\", "/").Trim('/');
        return trimmed;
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

        var isLikelyBase64 = value.Length >= 8
            && value.Length % 4 == 0
            && System.Text.RegularExpressions.Regex.IsMatch(value, "^[A-Za-z0-9+/]+={0,2}$");

        if (isLikelyBase64)
        {
            try
            {
                var decodedBytes = Convert.FromBase64String(value);
                var decoded = System.Text.Encoding.UTF8.GetString(decodedBytes);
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
        if (!File.Exists(target))
        {
            return target;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var i = 1;
        while (true)
        {
            var candidate = Path.Combine(folder, $"{name}-{i}{ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
            i++;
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
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);

        foreach (var fileName in fileNames)
        {
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            var filePath = Path.Combine(basePath, Path.GetFileName(fileName));
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }

        foreach (var dirName in directoryNames)
        {
            if (string.IsNullOrWhiteSpace(dirName)) continue;
            var dirPath = Path.Combine(basePath, Path.GetFileName(dirName));
            if (Directory.Exists(dirPath) && dirPath != rootContext.AbsolutePath)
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
        
        string targetBase;
        if (targetPath is null)
        {
            // KopĂ­rovĂˇnĂ­ o ĂşroveĹ vĂ˝Ĺˇ
            var parent = GetParent(safePath);
            targetBase = GetAbsolutePath(parent, rootContext);
        }
        else
        {
            targetBase = GetAbsolutePath(NormalizeRelative(targetPath), rootContext);
        }

        // KopĂ­rovĂˇnĂ­ adresĂˇĹ™ĹŻ
        foreach (var dirName in directoryNames)
        {
            if (string.IsNullOrWhiteSpace(dirName)) continue;
            var sourceDir = Path.Combine(sourceBase, Path.GetFileName(dirName));
            var targetDir = Path.Combine(targetBase, Path.GetFileName(dirName));
            
            if (Directory.Exists(sourceDir) && sourceDir != targetDir)
            {
                CopyDirectory(sourceDir, GetUniqueDirectoryPath(targetBase, Path.GetFileName(dirName)));
                if (move)
                {
                    Directory.Delete(sourceDir, true);
                }
            }
        }

        // KopĂ­rovĂˇnĂ­ souborĹŻ
        foreach (var fileName in fileNames)
        {
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            var sourceFile = Path.Combine(sourceBase, Path.GetFileName(fileName));
            var targetFile = Path.Combine(targetBase, Path.GetFileName(fileName));
            
            if (File.Exists(sourceFile) && sourceFile != targetFile)
            {
                var uniqueTarget = GetUniqueFilePath(targetBase, Path.GetFileName(fileName));
                File.Copy(sourceFile, uniqueTarget);
                if (move)
                {
                    File.Delete(sourceFile);
                }
            }
        }

        return Task.FromResult(true);
    }

    public Task<string> CreateZipAsync(string? relativePath, List<string> fileNames, List<string> directoryNames, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var zipName = $"Zip_{DateTime.Now:yyyy_MM_dd_HHmmss}.zip";
        var zipPath = GetUniqueFilePath(basePath, zipName);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        
        // PĹ™idĂˇnĂ­ souborĹŻ
        foreach (var fileName in fileNames)
        {
            if (string.IsNullOrWhiteSpace(fileName)) continue;
            var filePath = Path.Combine(basePath, Path.GetFileName(fileName));
            if (File.Exists(filePath))
            {
                zip.CreateEntryFromFile(filePath, Path.GetFileName(fileName));
            }
        }

        // PĹ™idĂˇnĂ­ adresĂˇĹ™ĹŻ
        foreach (var dirName in directoryNames)
        {
            if (string.IsNullOrWhiteSpace(dirName)) continue;
            var dirPath = Path.Combine(basePath, Path.GetFileName(dirName));
            if (Directory.Exists(dirPath))
            {
                AddDirectoryToZip(zip, dirPath, Path.GetFileName(dirName));
            }
        }

        return Task.FromResult(Path.GetFileName(zipPath));
    }

    public Task<bool> ExtractZipAsync(string? relativePath, string zipFileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var zipPath = Path.Combine(basePath, Path.GetFileName(zipFileName));
        
        if (!File.Exists(zipPath))
        {
            return Task.FromResult(false);
        }

        var extractDir = Path.GetFileNameWithoutExtension(zipFileName);
        var extractPath = GetUniqueDirectoryPath(basePath, extractDir);
        Directory.CreateDirectory(extractPath);

        // Extract entry by entry: disallowed file types are skipped and every target must stay inside extractPath.
        var extractRoot = Path.GetFullPath(extractPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                var target = Path.GetFullPath(Path.Combine(extractPath, entry.FullName));
                if (!target.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                if (!FileTypePolicy.IsAllowed(entry.Name))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: false);
            }
        }

        return Task.FromResult(true);
    }

    public Task<byte[]?> GetImageThumbnailAsync(string? relativePath, string fileName, int maxWidth = 300, int maxHeight = 300, string? root = null)
    {
        var rootContext = ResolveRootContext(root);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var imagePath = Path.Combine(basePath, Path.GetFileName(fileName));

        if (!File.Exists(imagePath))
        {
            return Task.FromResult<byte[]?>(null);
        }

        try
        {
            var extension = Path.GetExtension(fileName);
            if (string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<byte[]?>(CreatePdfThumbnail(imagePath, maxWidth, maxHeight));
            }

            using var thumbnail = ImageTools.LoadFitted(File.ReadAllBytes(imagePath), maxWidth, maxHeight, enlarge: true);
            return Task.FromResult<byte[]?>(ImageTools.ToJpeg(thumbnail, 80));
        }
        catch
        {
            return Task.FromResult<byte[]?>(null);
        }
    }

    private static byte[]? CreatePdfThumbnail(string pdfPath, int maxWidth, int maxHeight)
    {
        var pdfBytes = File.ReadAllBytes(pdfPath);
        using var jpgStream = new MemoryStream();

        Conversion.SaveJpeg(
            jpgStream,
            pdfBytes,
            page: 0,
            password: null,
            options: new RenderOptions
            {
                Width = maxWidth,
                Height = null,
                WithAspectRatio = true
            });

        using var originalImage = ImageTools.Load(jpgStream.ToArray());
        using var thumbnail = ImageTools.FitInside(originalImage, maxWidth, maxHeight);
        return ImageTools.ToJpeg(thumbnail, 80);
    }

    /// <summary>
    /// PĹ™evod DOCX -> doÄŤasnĂ© PDF pomocĂ­ nainstalovanĂ©ho LibreOffice (soffice).
    /// VracĂ­ relativnĂ­ cestu z koĹ™ene media/soubory (napĹ™. "_temp/xxx.pdf") nebo null pĹ™i chybÄ›.
    /// </summary>
    public async Task<string?> ConvertDocxToTempPdfAsync(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var sourcePath = Path.Combine(basePath, Path.GetFileName(fileName));

        if (!File.Exists(sourcePath))
        {
            return null;
        }

        var rootPath = rootContext.AbsolutePath;
        var tempDir = Path.Combine(rootPath, "_temp");
        Directory.CreateDirectory(tempDir);

        // VĂ˝stupnĂ­ nĂˇzev PDF
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var targetPdfPath = GetUniqueFilePath(tempDir, baseName + ".pdf");

        // LibreOffice zapisuje PDF do cĂ­lovĂ©ho adresĂˇĹ™e se jmĂ©nem podle zdrojovĂ©ho souboru,
        // proto si zapamatujeme oÄŤekĂˇvanĂ˝ prefix.
        var expectedPdfName = Path.GetFileName(targetPdfPath);

        // SpuĹˇtÄ›nĂ­ LibreOffice v headless reĹľimu
        var psi = new ProcessStartInfo
        {
            FileName = "soffice",
            Arguments = $"--headless --convert-to pdf --outdir \"{tempDir}\" \"{sourcePath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
            {
                return null;
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(cts.Token);

            if (process.ExitCode != 0)
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        // NajĂ­t v temp sloĹľce vygenerovanĂ© PDF
        var pdfFile = Directory.GetFiles(tempDir, baseName + "*.pdf")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        if (pdfFile == null || !File.Exists(pdfFile))
        {
            return null;
        }

        // VrĂˇtĂ­me relativnĂ­ cestu z media/soubory
        var rel = pdfFile.Substring(rootPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return rel.Replace("\\", "/");
    }

    public Task<UploadStoredFileInfo?> ExportPdfFirstPageToJpgAsync(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        var sourcePath = Path.Combine(basePath, Path.GetFileName(fileName));

        if (!File.Exists(sourcePath) || !string.Equals(Path.GetExtension(fileName), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<UploadStoredFileInfo?>(null);
        }

        var safeBaseName = SlugifyFileName(Path.GetFileNameWithoutExtension(fileName));
        if (string.IsNullOrWhiteSpace(safeBaseName))
        {
            safeBaseName = "pdf-export";
        }

        var targetPath = GetUniqueFilePath(basePath, safeBaseName + ".jpg");
        var pdfBytes = File.ReadAllBytes(sourcePath);

        // 8. 12. 2026: was 1600 px wide at full JPEG quality (a poster 0.5–0.9 MB); now the larger "export" variant of
        // "Obrázek pro web": longer side 2000 px, quality 85.
        File.WriteAllBytes(targetPath, PdfPageJpeg(pdfBytes, ExportLongEdge, ExportQuality).Bytes);

        var finalName = Path.GetFileName(targetPath);
        return Task.FromResult<UploadStoredFileInfo?>(new UploadStoredFileInfo(
            finalName,
            BuildFileUrl(safePath, finalName, root),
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
        var sourcePath = Path.Combine(basePath, Path.GetFileName(fileName));
        if (!CanMakeWebImage(fileName) || !File.Exists(sourcePath))
        {
            return Task.FromResult<WebImageResult?>(null);
        }

        var sourceBytes = new FileInfo(sourcePath).Length;
        if (sourceBytes > WebImageMaxSourceBytes)
        {
            throw new InvalidDataException("Soubor je pro převod příliš velký (víc než 50 MB).");
        }

        var data = File.ReadAllBytes(sourcePath);
        var jpeg = WebImageJpeg(data, string.Equals(Path.GetExtension(fileName), ".pdf", StringComparison.OrdinalIgnoreCase));

        var safeBaseName = SlugifyFileName(Path.GetFileNameWithoutExtension(fileName));
        if (string.IsNullOrWhiteSpace(safeBaseName))
        {
            safeBaseName = "obrazek";
        }

        var targetPath = GetUniqueFilePath(basePath, safeBaseName + "-web.jpg");
        File.WriteAllBytes(targetPath, jpeg.Bytes);

        var finalName = Path.GetFileName(targetPath);
        return Task.FromResult<WebImageResult?>(new WebImageResult(
            finalName,
            BuildFileUrl(safePath, finalName, root),
            CombineRelative(safePath, finalName),
            sourceBytes,
            jpeg.Bytes.LongLength,
            jpeg.Width,
            jpeg.Height));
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

    public Task<bool> DeleteTempRelativeFileAsync(string? relativePath, string? root = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return Task.FromResult(false);
        }

        var rootPath = ResolveRootContext(root).AbsolutePath;
        var safe = relativePath.Replace("\\", "/").TrimStart('/');
        var absolute = Path.Combine(rootPath, safe.Replace("/", Path.DirectorySeparatorChar.ToString()));

        if (File.Exists(absolute))
        {
            try
            {
                File.Delete(absolute);
                return Task.FromResult(true);
            }
            catch
            {
                return Task.FromResult(false);
            }
        }

        return Task.FromResult(false);
    }

    public string GetFileExtension(string fileName)
    {
        return Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
    }

    public bool IsImageFile(string fileName)
    {
        var ext = GetFileExtension(fileName);
        return ext is "jpg" or "jpeg" or "png" or "gif" or "bmp" or "svg" or "webp";
    }

    private void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var fileName = Path.GetFileName(file);
            File.Copy(file, Path.Combine(targetDir, fileName), true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var dirName = Path.GetFileName(subDir);
            CopyDirectory(subDir, Path.Combine(targetDir, dirName));
        }
    }

    private string GetUniqueDirectoryPath(string folder, string dirName)
    {
        var target = Path.Combine(folder, dirName);
        if (!Directory.Exists(target))
        {
            return target;
        }

        var i = 1;
        while (true)
        {
            var candidate = Path.Combine(folder, $"{dirName}_({i})");
            if (!Directory.Exists(candidate))
            {
                return candidate;
            }
            i++;
        }
    }

    private void AddDirectoryToZip(ZipArchive zip, string dirPath, string entryName)
    {
        foreach (var file in Directory.GetFiles(dirPath))
        {
            var relativePath = Path.Combine(entryName, Path.GetFileName(file));
            zip.CreateEntryFromFile(file, relativePath);
        }

        foreach (var subDir in Directory.GetDirectories(dirPath))
        {
            var subDirName = Path.GetFileName(subDir);
            AddDirectoryToZip(zip, subDir, Path.Combine(entryName, subDirName));
        }
    }

    public string GetAbsolutePathForRead(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        return Path.Combine(basePath, Path.GetFileName(fileName));
    }

    public string GetAbsolutePathForWrite(string? relativePath, string fileName, string? root = null)
    {
        var rootContext = ResolveRootContext(root, requireWrite: true);
        var safePath = NormalizeRelative(relativePath);
        var basePath = GetAbsolutePath(safePath, rootContext);
        Directory.CreateDirectory(basePath);
        return Path.Combine(basePath, Path.GetFileName(fileName));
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







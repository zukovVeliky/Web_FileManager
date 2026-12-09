using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Net.Http.Headers;
using WebFileManager.Services;

namespace WebFileManager.Controllers;

/// <summary>
/// API of the file manager. Routes, parameters and response shapes are a frozen contract (docs/KONTRAKT.md,
/// docs/api-contract.json, checked by tests/WebFileManager.Tests/ContractTests.cs).
/// </summary>
[ApiController]
[Route("api/filemanager")]
[Authorize(Policy = FileManagerSetup.PolicyName)]
[SameOriginWrites]
[ApiResponseHeaders]
public class FileManagerApiController : ControllerBase
{
    /// <summary>Limit of a JSON request (all POST actions except upload and save-text).</summary>
    public const long MaxJsonRequestBytes = 1L * 1024 * 1024;

    /// <summary>Limit of a text saved by the built-in editor.</summary>
    public const long MaxSaveTextRequestBytes = 10L * 1024 * 1024;

    private const long DefaultMaxUploadBytes = 2L * 1024L * 1024L * 1024L;

    private readonly CustomFileManagerService _fileService;
    private readonly ILogger<FileManagerApiController> _logger;
    private readonly long _maxUploadBytes;

    public FileManagerApiController(
        CustomFileManagerService fileService,
        IWebHostEnvironment env,
        ILogger<FileManagerApiController> logger,
        IConfiguration configuration)
    {
        _fileService = fileService;
        _logger = logger;
        _maxUploadBytes = configuration.GetValue<long?>("UploadLimits:MaxRequestBodyBytes") ?? DefaultMaxUploadBytes;
        if (_maxUploadBytes <= 0)
        {
            _maxUploadBytes = DefaultMaxUploadBytes;
        }
    }

    private string UserName => User?.Identity?.Name ?? "anonymous";

    [HttpGet("list")]
    public Task<IActionResult> List([FromQuery] string? path, [FromQuery] string? root)
    {
        var decodedPath = DecodeUrlParam(path);
        var decodedRoot = DecodeUrlParam(root);
        return Run("List", "Načtení souborů selhalo.", new { Root = decodedRoot, Path = decodedPath }, async () =>
            Ok(await _fileService.ListAsync(decodedPath, decodedRoot)));
    }

    /// <summary>Rules and limits for clients and agents: what may be uploaded, how large, where (added in 2.1.0).</summary>
    [HttpGet("info")]
    public IActionResult Info() => Ok(new
    {
        version = FileManagerSetup.Version,
        maxUploadBytes = _maxUploadBytes,
        maxSaveTextBytes = MaxSaveTextRequestBytes,
        maxZipEntries = CustomFileManagerService.MaxZipEntries,
        maxZipUncompressedBytes = CustomFileManagerService.MaxZipUncompressedBytes,
        allowedExtensions = FileTypePolicy.AllowedExtensionList,
        imageExtensions = FileTypePolicy.ImageExtensions.Order().ToArray(),
        editableTextExtensions = FileTypePolicy.EditableTextExtensionList,
        defaultRoot = FileManagerRoots.DefaultRoot
    });

    [HttpPost("create-folder")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> CreateFolder([FromBody] CreateFolderRequest request)
        => Run("CreateFolder", "Vytvoření složky selhalo.", request, async () =>
        {
            await _fileService.CreateFolderAsync(request.Path, request.FolderName, request.Root);
            Audit("CreateFolder", request.Root, request.Path, request.FolderName);
            return Ok();
        });

    [HttpPost("rename")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> Rename([FromBody] RenameRequest request)
        => Run("Rename", "Přejmenování selhalo.", request, async () =>
        {
            var result = await _fileService.RenameAsync(request.Path, request.NewName, request.IsDirectory, request.Root);
            if (result)
            {
                Audit("Rename", request.Root, request.Path, request.NewName);
            }

            return result ? Ok() : BadRequest();
        });

    [HttpPost("delete")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> Delete([FromBody] DeleteRequest request)
        => Run("Delete", "Mazání selhalo.", request, async () =>
        {
            var result = await _fileService.DeleteAsync(request.Path, request.IsDirectory, request.Root);
            if (result)
            {
                Audit("Delete", request.Root, request.Path, request.IsDirectory ? "dir" : "file");
            }

            return result ? Ok() : BadRequest();
        });

    [HttpPost("delete-multiple")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> DeleteMultiple([FromBody] DeleteMultipleRequest request)
        => Run("DeleteMultiple", "Hromadné mazání selhalo.", request, async () =>
        {
            await _fileService.DeleteMultipleAsync(request.Path, request.FileNames ?? [], request.DirectoryNames ?? [], request.Root);
            Audit("DeleteMultiple", request.Root, request.Path, Names(request.FileNames, request.DirectoryNames));
            return Ok();
        });

    [HttpPost("copy")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> Copy([FromBody] CopyRequest request)
        => Run("Copy", "Kopírování selhalo.", request, async () =>
        {
            await _fileService.CopyAsync(request.SourcePath, request.TargetPath, request.FileNames ?? [], request.DirectoryNames ?? [], request.Move, request.Root);
            Audit(request.Move ? "Move" : "Copy", request.Root, request.SourcePath, $"-> {request.TargetPath}: {Names(request.FileNames, request.DirectoryNames)}");
            return Ok();
        });

    [HttpPost("zip")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> CreateZip([FromBody] ZipRequest request)
        => Run("CreateZip", "Vytvoření ZIP selhalo.", request, async () =>
        {
            var zipName = await _fileService.CreateZipAsync(request.Path, request.FileNames ?? [], request.DirectoryNames ?? [], request.Root);
            Audit("CreateZip", request.Root, request.Path, zipName);
            return Ok(new { ZipName = zipName });
        });

    [HttpPost("unzip")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> ExtractZip([FromBody] UnzipRequest request)
        => Run("ExtractZip", "Rozbalení ZIP selhalo.", request, async () =>
        {
            var result = await _fileService.ExtractZipAsync(request.Path, request.ZipFileName, request.Root);
            if (result)
            {
                Audit("ExtractZip", request.Root, request.Path, request.ZipFileName);
            }

            return result ? Ok() : BadRequest(new { message = "Archiv ZIP nebyl nalezen." });
        });

    [HttpPost("export-pdf-jpg")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> ExportPdfJpg([FromBody] ExportPdfJpgRequest request)
        => Run("ExportPdfJpg", "Export PDF do JPG selhal.", request, async () =>
        {
            var exported = await _fileService.ExportPdfFirstPageToJpgAsync(request.Path, request.FileName, request.Root);
            if (exported is null)
            {
                return BadRequest(new { message = "PDF soubor nebyl nalezen nebo nejde exportovat." });
            }

            Audit("ExportPdfJpg", request.Root, request.Path, exported.FileName);
            return Ok(new
            {
                fileName = exported.FileName,
                url = exported.Url,
                relativePath = exported.RelativePath
            });
        });

    [HttpPost("web-image")]
    [RequestSizeLimit(MaxJsonRequestBytes)]
    public Task<IActionResult> WebImage([FromBody] ExportPdfJpgRequest request)
        => Run("WebImage", "Obrázek pro web se nepodařilo vytvořit. Soubor je možná poškozený.", request, async () =>
        {
            var created = await _fileService.CreateWebImageAsync(request.Path, request.FileName, request.Root);
            if (created is null)
            {
                return BadRequest(new { message = "Soubor nebyl nalezen nebo z něj nejde udělat obrázek pro web (JPG, PNG, WebP, PDF)." });
            }

            Audit("WebImage", request.Root, request.Path, created.FileName);
            return Ok(new
            {
                fileName = created.FileName,
                url = created.Url,
                relativePath = created.RelativePath,
                sourceBytes = created.SourceBytes,
                bytes = created.Bytes,
                width = created.Width,
                height = created.Height
            });
        });

    /// <summary>
    /// A JPEG thumbnail (image or the first page of a PDF). When it cannot be made, a raster image is returned as it is
    /// (as before); any other file gets 404, so the endpoint no longer serves SVG, HTML or arbitrary files.
    /// Responses carry an ETag and may be cached by the browser.
    /// </summary>
    [HttpGet("thumbnail")]
    public async Task<IActionResult> GetThumbnail([FromQuery] string? path, [FromQuery] string fileName, [FromQuery] string? root)
    {
        var decodedPath = DecodeUrlParam(path);
        var decodedFileName = DecodeUrlParam(fileName) ?? fileName;
        var decodedRoot = DecodeUrlParam(root);

        FileInfo source;
        try
        {
            source = new FileInfo(_fileService.GetAbsolutePathForRead(decodedPath, decodedFileName, decodedRoot));
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Thumbnail denied. User={User}, Root={Root}, Path={Path}, File={File}", UserName, decodedRoot, decodedPath, decodedFileName);
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ClientMessage(ex) });
        }

        if (!source.Exists)
        {
            return NotFound();
        }

        // The thumbnail only changes with the file: size and time of the last change identify it.
        var etag = new EntityTagHeaderValue($"\"{source.Length:x}-{source.LastWriteTimeUtc.Ticks:x}\"");
        Response.Headers.CacheControl = "private, max-age=300, must-revalidate";
        Response.Headers.ETag = etag.ToString();
        if (Request.GetTypedHeaders().IfNoneMatch.Any(x => x.Compare(etag, useStrongComparison: false)))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        try
        {
            var thumbnail = await _fileService.GetImageThumbnailAsync(decodedPath, decodedFileName, root: decodedRoot);
            if (thumbnail != null)
            {
                return File(thumbnail, "image/jpeg");
            }
        }
        catch (Exception ex)
        {
            // Some hostings fail to make thumbnails (rights, paths); the fallback below keeps the UI working.
            _logger.LogWarning(ex, "Thumbnail generation failed. User={User}, Root={Root}, Path={Path}, File={File}", UserName, decodedRoot, decodedPath, decodedFileName);
        }

        var contentType = GetRasterImageContentType(source.Name);
        if (contentType is null)
        {
            Response.Headers.Remove(HeaderNames.ETag);
            return NotFound();
        }

        return PhysicalFile(source.FullName, contentType);
    }

    [HttpPost("upload")]
    public async Task<IActionResult> Upload()
    {
        string? path = null;
        string? root = null;
        string? onlyImagesRaw = null;
        string? allowExtRaw = null;
        List<IFormFile>? uploadedFiles = null;

        try
        {
            path = Request.Query["path"].FirstOrDefault();
            root = Request.Query["root"].FirstOrDefault();
            onlyImagesRaw = Request.Query["onlyImages"].FirstOrDefault() ?? Request.Query["onlyIMG"].FirstOrDefault();
            allowExtRaw = Request.Query["allowExt"].FirstOrDefault() ?? Request.Query["extensions"].FirstOrDefault();
            uploadedFiles = Request.Form?.Files?.ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Upload request read failed. User={User}", UserName);
            return BadRequest(new { message = "Požadavek s nahrávanými soubory nejde načíst (možná je příliš velký)." });
        }

        if (uploadedFiles == null || uploadedFiles.Count == 0)
        {
            return BadRequest(new { message = "Nebyly předány soubory k nahrání." });
        }

        var decodedPath = DecodeUrlParam(path) ?? string.Empty;
        var decodedRoot = DecodeUrlParam(root);
        var onlyImages = IsTruthy(DecodeUrlParam(onlyImagesRaw));
        var allowedExtensions = ParseAllowedExtensions(DecodeUrlParam(allowExtRaw));

        return await Run("Upload", "Nahrání selhalo.", new { Root = decodedRoot, Path = decodedPath }, async () =>
        {
            var uploaded = new List<object>();
            foreach (var file in uploadedFiles)
            {
                if (file.Length <= 0)
                {
                    continue;
                }

                var extension = Path.GetExtension(file.FileName).TrimStart('.').ToLowerInvariant();
                if (allowedExtensions is not null && !allowedExtensions.Contains(extension))
                {
                    _logger.LogWarning("Upload rejected by extension list. User={User}, File={File}, Ext={Ext}, Root={Root}, Path={Path}", UserName, file.FileName, extension, decodedRoot, decodedPath);
                    return BadRequest(new { message = $"Soubor '{file.FileName}' nemá povolenou příponu." });
                }

                if (onlyImages && !FileTypePolicy.ImageExtensions.Contains(extension))
                {
                    _logger.LogWarning("Upload rejected (not image). User={User}, File={File}, Ext={Ext}, Root={Root}, Path={Path}", UserName, file.FileName, extension, decodedRoot, decodedPath);
                    return BadRequest(new { message = $"Soubor '{file.FileName}' není podporovaný obrázek." });
                }

                if (file.Length > _maxUploadBytes)
                {
                    return BadRequest(new { message = $"Soubor '{file.FileName}' překročil maximální velikost pro nahrání." });
                }

                await using var stream = file.OpenReadStream();
                var stored = await _fileService.UploadWithResultAsync(decodedPath, stream, file.FileName, decodedRoot);
                if (stored is not null)
                {
                    Audit("Upload", decodedRoot, decodedPath, $"{stored.FileName} ({file.Length} B)");
                    uploaded.Add(new
                    {
                        fileName = stored.FileName,
                        url = stored.Url,
                        relativePath = stored.RelativePath
                    });
                }
            }

            if (uploaded.Count == 0)
            {
                return BadRequest(new { message = "Nepodařilo se uložit žádný soubor. Zkontrolujte velikost souboru a zkuste to znovu." });
            }

            return Ok(new { uploaded });
        });
    }

    [HttpPost("save-text")]
    [RequestSizeLimit(MaxSaveTextRequestBytes)]
    public Task<IActionResult> SaveText([FromBody] SaveTextRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            return Task.FromResult<IActionResult>(BadRequest(new { message = "Název souboru není zadán." }));
        }

        if (!FileTypePolicy.IsEditableText(request.FileName))
        {
            return Task.FromResult<IActionResult>(BadRequest(new { message = "Textovým editorem lze ukládat jen txt, md, csv, tsv, log a json." }));
        }

        return Run("SaveText", "Chyba při ukládání souboru.", request with { Content = null }, async () =>
        {
            var absolutePath = _fileService.GetAbsolutePathForWrite(request.Path, request.FileName, request.Root);
            await System.IO.File.WriteAllTextAsync(absolutePath, request.Content ?? string.Empty, new UTF8Encoding(false));
            Audit("SaveText", request.Root, request.Path, request.FileName);
            return Ok(new { success = true });
        });
    }

    /// <summary>
    /// Runs an action with the common error handling: own refusals 403 with their message, a name conflict 409,
    /// invalid data 400, anything else 500 with a general message. Details go to the log only.
    /// </summary>
    private async Task<IActionResult> Run(string action, string failureMessage, object? logState, Func<Task<IActionResult>> body)
    {
        try
        {
            return await body();
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "{Action} denied. User={User}, Request={@Request}", action, UserName, logState);
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ClientMessage(ex) });
        }
        catch (FileManagerConflictException ex)
        {
            _logger.LogInformation("{Action} conflict. User={User}, Request={@Request}", action, UserName, logState);
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidDataException ex)
        {
            _logger.LogWarning(ex, "{Action} refused invalid data. User={User}, Request={@Request}", action, UserName, logState);
            return BadRequest(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed. User={User}, Request={@Request}", action, UserName, logState);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = failureMessage });
        }
    }

    /// <summary>Only the component's own refusals are shown; a refusal by the operating system contains server paths.</summary>
    private static string ClientMessage(UnauthorizedAccessException ex)
        => ex is FileManagerAccessDeniedException ? ex.Message : "Přístup k souboru nebo složce byl odepřen.";

    /// <summary>Audit trail of every change: who did what where (log category WebFileManager.Controllers.FileManagerApiController).</summary>
    private void Audit(string action, string? root, string? path, string? detail)
        => _logger.LogInformation("Audit {Action}: User={User}, Root={Root}, Path={Path}, Detail={Detail}", action, UserName, root, path, detail);

    private static string Names(List<string>? files, List<string>? directories)
    {
        var all = (files ?? []).Concat((directories ?? []).Select(d => d + "/")).ToList();
        return all.Count <= 10 ? string.Join(", ", all) : string.Join(", ", all.Take(10)) + $" … (+{all.Count - 10})";
    }

    private static string? DecodeUrlParam(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith("b64:", StringComparison.OrdinalIgnoreCase))
        {
            var decoded = TryDecodeBase64Url(trimmed.Substring(4));
            return decoded ?? string.Empty;
        }

        // Backward compatibility for historical plain Base64 values.
        if (LooksLikeLegacyBase64(trimmed))
        {
            var decodedLegacy = TryDecodeBase64(trimmed);
            if (!string.IsNullOrWhiteSpace(decodedLegacy))
            {
                return decodedLegacy;
            }
        }

        return trimmed;
    }

    private static bool LooksLikeLegacyBase64(string value)
    {
        if (value.Length < 8 || value.Length % 4 != 0)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '+' || c == '/' || c == '='))
            {
                return false;
            }
        }

        return true;
    }

    private static string? TryDecodeBase64Url(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return string.Empty;
        }

        var normalized = payload.Replace('-', '+').Replace('_', '/');
        var padLen = normalized.Length % 4 == 0 ? 0 : 4 - (normalized.Length % 4);
        normalized = normalized.PadRight(normalized.Length + padLen, '=');
        return TryDecodeBase64(normalized);
    }

    /// <summary>
    /// Strict UTF-8: random bytes are not text. A plain folder name such as "fotky123" looks like Base64 and used to be
    /// "decoded" into garbage; now it stays as it is unless it decodes to valid UTF-8 without control characters.
    /// </summary>
    private static string? TryDecodeBase64(string payload)
    {
        try
        {
            var bytes = Convert.FromBase64String(payload);
            var decoded = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return IsSafeDecodedValue(decoded) ? decoded : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSafeDecodedValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (char.IsControl(c) && !char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsTruthy(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var value = raw.Trim();
        return !value.Equals("0", StringComparison.OrdinalIgnoreCase)
            && !value.Equals("false", StringComparison.OrdinalIgnoreCase)
            && !value.Equals("off", StringComparison.OrdinalIgnoreCase)
            && !value.Equals("no", StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<string>? ParseAllowedExtensions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var items = raw
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().TrimStart('.').ToLowerInvariant())
            .Where(x => x.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return items.Count == 0 ? null : items;
    }

    /// <summary>Only raster images are ever served as they are; SVG (it can carry script) and the rest are not.</summary>
    private static string? GetRasterImageContentType(string fileName)
        => Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            _ => null
        };
}

public record CreateFolderRequest(string? Path, string FolderName, string? Root = null);
public record RenameRequest(string Path, string NewName, bool IsDirectory, string? Root = null);
public record DeleteRequest(string Path, bool IsDirectory, string? Root = null);
public record DeleteMultipleRequest(string? Path, List<string> FileNames, List<string> DirectoryNames, string? Root = null);
public record CopyRequest(string? SourcePath, string? TargetPath, List<string> FileNames, List<string> DirectoryNames, bool Move = false, string? Root = null);
public record ZipRequest(string? Path, List<string> FileNames, List<string> DirectoryNames, string? Root = null);
public record UnzipRequest(string? Path, string ZipFileName, string? Root = null);
public record ExportPdfJpgRequest(string? Path, string FileName, string? Root = null);
public record SaveTextRequest(string? Path, string FileName, string? Content, string? Root = null);

/// <summary>
/// The API is authenticated by cookie and has no antiforgery token, so a state-changing request
/// is accepted only when the browser says it comes from this site: Sec-Fetch-Site (modern browsers), then Origin,
/// or Referer as fallback. SameSite=Lax already blocks most cross-site posts; this also covers sibling subdomains.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class SameOriginWritesAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
        {
            return;
        }

        // "same-site" is a sibling subdomain: refused like any other site. "none" is a request the user typed or
        // bookmarked, which cannot be a POST from a page.
        var fetchSite = request.Headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Equals("cross-site", StringComparison.OrdinalIgnoreCase)
            || fetchSite.Equals("same-site", StringComparison.OrdinalIgnoreCase))
        {
            Refuse(context);
            return;
        }

        // Origin "null" (sandboxed frame, data: or file: page) fails Uri parsing below and is refused.
        var source = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(source))
        {
            source = request.Headers.Referer.ToString();
        }

        if (string.IsNullOrEmpty(source))
        {
            return;
        }

        if (!Uri.TryCreate(source, UriKind.Absolute, out var origin)
            || !string.Equals(origin.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
        {
            Refuse(context);
        }
    }

    private static void Refuse(ActionExecutingContext context)
        => context.Result = new ObjectResult(new { message = "Požadavek z jiného webu byl odmítnut." }) { StatusCode = StatusCodes.Status403Forbidden };
}

/// <summary>
/// Headers on every API response: the browser must not guess content types, and file lists must not be cached
/// by shared proxies (thumbnails set their own private caching).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ApiResponseHeadersAttribute : ResultFilterAttribute
{
    public override void OnResultExecuting(ResultExecutingContext context)
    {
        var headers = context.HttpContext.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        if (!headers.ContainsKey(HeaderNames.CacheControl))
        {
            headers.CacheControl = "no-store";
        }
    }
}

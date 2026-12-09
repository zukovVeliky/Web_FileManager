# Deployment Checklist (Component-Only), 2.1.0

## Povinně zkopírovat 1:1
- `Areas/FileManager`
- `wwwroot/lib/Filemanager`
- `components.settings.json`

## Balíčky
- `SkiaSharp` 3.119.2, `PDFtoImage` 5.2.1
- Linux: `SkiaSharp.NativeAssets.Linux` ve stejné verzi jako SkiaSharp

## Program.cs
```csharp
using WebFileManager.Services;

builder.Services.AddRazorPages();
builder.Services.AddControllers();
builder.Services.AddWebFileManager(policy => policy.RequireRole("Administrator", "Editor"));
// volitelně: builder.Services.AddFileManagerRoot(new FileManagerRoot("media/events"));

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapRazorPages();
```

## Limit uploadu (stejná hodnota všude)
```csharp
var max = builder.Configuration.GetValue<long?>("UploadLimits:MaxRequestBodyBytes") ?? 2L * 1024 * 1024 * 1024;
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = max);
builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = max);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = max);
```
appsettings.json: `"UploadLimits": { "MaxRequestBodyBytes": 2147483648 }`. Na IIS navíc `requestLimits maxAllowedContentLength` ve web.config.

## Layout
- musí renderovat sekce `Styles` a `Scripts`
- picker potřebuje `~/lib/bootstrap` a `~/lib/jquery` v hostiteli

## Ověření
- `/FileManager` bez přihlášení přesměruje na přihlášení, po přihlášení renderuje UI
- `GET /api/filemanager/list` bez přihlášení 401, po přihlášení JSON
- upload, nová složka, přejmenování a mazání fungují
- upload `.html` nebo `.svg` skončí chybou s hláškou o nepovoleném typu
- `GET /api/filemanager/list?root=..%2F..` vrátí 403
- POST s hlavičkou `Origin: https://jiny.example` vrátí 403
- Obrázek pro web u PNG vytvoří `*-web.jpg`, Exportovat do JPG u PDF vytvoří `*.jpg`
- `GET /api/filemanager/info` vrátí verzi `2.1.0` a limity
- odpovědi API mají hlavičku `X-Content-Type-Options: nosniff`
- na Linuxu se picker (`/FileManager?picker=1`) načte se styly a editor textu zvýrazňuje syntaxi

## Doporučeno
- `X-Content-Type-Options: nosniff` i pro statické soubory z `media/*`
- sledovat auditní záznamy `Audit …` v logu kategorie `WebFileManager.Controllers.FileManagerApiController`

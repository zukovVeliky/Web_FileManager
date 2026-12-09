# Web_FileManager

Souborový správce pro ASP.NET Core (.NET 10, Razor Pages + Web API) jako „copy package“: tři položky se zkopírují do hostitelského projektu a zaregistrují v `Program.cs`.

Verze **2.1.0** (bezpečnostní revize, testy a dokumentace, viz [změny](docs/CHANGELOG.md#210-prosinec-2026)). Verze 2.0.0 proti 1.x (commit `09966fa`) přidává ochranu přístupu, pravidla typů souborů, obrázky přes SkiaSharp, náhledy PDF, „Obrázek pro web“, export PDF do JPG, průběh nahrávání a výběr souboru v okně (picker). Úplný seznam je v [docs/CHANGELOG.md](docs/CHANGELOG.md), přechod z 1.x v [docs/MIGRACE-1-NA-2.md](docs/MIGRACE-1-NA-2.md).

## Co umí

- procházení, nahrávání (s průběhem a opakováním), nové složky, přejmenování, mazání (i hromadné), kopírování a přesun, ZIP a rozbalení ZIP
- náhledy obrázků a první strany PDF, náhled obrázku s metadaty, textový editor (Ace) pro txt, md, csv, tsv, log a json
- **Obrázek pro web**: z JPG, PNG, WebP nebo PDF udělá vedle zdroje kopii `nazev-web.jpg` (delší strana nejvýš 1600 px, kvalita 80, bez metadat)
- **Exportovat do JPG**: první strana PDF jako `nazev.jpg` (delší strana 2000 px, kvalita 85)
- **picker**: okno pro výběr souboru, které vrátí URL do `window.opener` (CKEditor, avatar, vlastní formuláře)
- zmenšení a očištění nahraných fotek od metadat (EXIF, GPS) ve složkách, kde to hostitel zapne

## Co je v repozitáři

```text
.
├─ Areas/FileManager
│  ├─ Controllers/FileManagerApiController.cs   API /api/filemanager + SameOriginWrites
│  ├─ Pages/FileManager.cshtml(.cs)             stránka /FileManager (i picker)
│  ├─ Pages/_ViewImports.cshtml, _ViewStart.cshtml
│  ├─ Services/CustomFileManagerService.cs      práce se soubory
│  ├─ Services/FileManagerSetup.cs              AddWebFileManager(), politika přístupu
│  ├─ Services/FileManagerRoots.cs              povolené kořenové složky
│  ├─ Services/FileTypePolicy.cs                povolené typy souborů
│  ├─ Services/FileNameRules.cs                 povolené názvy souborů a složek
│  ├─ Services/Imaging/ImageTools.cs            obrázky přes SkiaSharp
│  ├─ Services/ComponentSettings/*              components.settings.json
│  └─ docs/*                                    nasazení a integrace
├─ wwwroot/lib/Filemanager                      js, css, ace, ikony
├─ components.settings.json
├─ docs/                                        kontrakt, API, bezpečnost, vývoj, změny, migrace
├─ tests/WebFileManager.Tests                   automatické testy (nekopíruje se)
├─ samples/DemoHost                             ukázkový hostitel pro vývoj (nekopíruje se)
└─ AGENTS.md, CLAUDE.md                         pokyny pro AI agenty
```

Do hostitele se kopírují jen první tři položky. Testy a ukázka slouží k vývoji komponenty, viz [docs/VYVOJ.md](docs/VYVOJ.md).

## Integrace

### 1) Zkopíruj beze změn
- `Areas/FileManager`
- `wwwroot/lib/Filemanager`
- `components.settings.json`

Nepřejmenovávej složky, route `/FileManager`, API `/api/filemanager`, namespace `WebFileManager.*` ani `instanceId` `main-filemanager-page`.

### 2) Balíčky NuGet
```xml
<PackageReference Include="SkiaSharp" Version="3.119.2" />
<PackageReference Include="PDFtoImage" Version="5.2.1" />
```
Na Linuxu přidej i `SkiaSharp.NativeAssets.Linux` (případně `.NoDependencies`) ve stejné verzi jako SkiaSharp.

### 3) Program.cs
```csharp
using WebFileManager.Services;

builder.Services.AddRazorPages();
builder.Services.AddControllers();
// autentizace hostitele (cookie, Identity, …) musí být nastavená
builder.Services.AddWebFileManager(policy => policy.RequireRole("Administrator", "Editor"));
// volitelně další složky pod wwwroot, kam smí správce zapisovat:
builder.Services.AddFileManagerRoot(new FileManagerRoot(
    "media/events",
    ShrinkImages: path => path.Contains("/gallery/"),   // fotky galerie zmenšit a očistit od metadat
    MaxDimension: 1920));

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapRazorPages();
```

`AddWebFileManager` zaregistruje službu, nastavení komponenty a politiku `WebFileManager`. Tou chrání stránku `/FileManager` i celé API. Bez parametru stačí přihlášený uživatel.

Limit velikosti uploadu čte API z `UploadLimits:MaxRequestBodyBytes` (výchozí 2 GiB). Stejný limit musí hostitel nastavit Kestrelu, IIS a `FormOptions.MultipartBodyLengthLimit`, viz [Areas/FileManager/docs/DEPLOYMENT.md](Areas/FileManager/docs/DEPLOYMENT.md).

### 4) Layout
- Běžný režim používá layout `/Pages/Shared/_Layout.cshtml` (nastavený v `FileManager.cshtml` i `_ViewStart.cshtml`). Layout musí renderovat sekce `Styles` a `Scripts`.
- Picker (`?picker=1`) má vlastní stránku bez layoutu a očekává v hostiteli `~/lib/bootstrap/dist/...` a `~/lib/jquery/dist/jquery.min.js`. Bootstrap Icons načítá z CDN jsDelivr.

## Kořenové složky

| Složka | Čtení | Zápis |
|---|---|---|
| `media/soubory` (výchozí, `root` prázdný nebo `wwwroot`) | ano | ano |
| složky přidané `AddFileManagerRoot` (a jejich podsložky) | ano | ano |
| `lib` (např. pro výběr obrázku z knihoven) | ano | ne |
| cokoli jiného pod wwwroot | ne | ne |
| cesta mimo wwwroot (`..`) | ne, 403 | ne, 403 |

Kořenovou složku samotnou nejde smazat ani přejmenovat.

## Parametry stránky (URL query)
Hodnoty jdou poslat jako text nebo `b64:<base64url(utf8)>`.

- `picker` | `select`: `1/true/yes` zapne picker
- `onlyImages` | `onlyIMG`: jen obrázky
- `allowExt` | `extensions`: přípony oddělené čárkou (`jpg,png,pdf`)
- `root` | `setPath` | `r`: kořenová složka (viz tabulka výše)
- `callback` | `f`: funkce ve `window.opener`, kterou picker zavolá jako `callback(url, nazevSouboru)`; výchozí `ZachyceniURLCKeditor`

Chybějící `root`, `onlyImages`, `allowExt` a `callback` doplní stránka z `components.settings.json`.

Příklad otevření pickeru:
```js
window.ZachyceniURL_obrazek = (url, name) => { document.querySelector('#obrazek').value = url; };
window.open('/FileManager?picker=1&onlyImages=1&allowExt=jpg,jpeg,png,webp&callback=ZachyceniURL_obrazek',
    'FileManagerPicker', 'width=1280,height=820,resizable=yes,scrollbars=yes');
```

## components.settings.json
- `components.fileManager.defaults` a `instances[]` (`instanceId`, `pageScope`, `settings.root|onlyImages|allowExt|callback`)
- souběžně sekce pro další komponenty: `components.avatar.*`, `components.ckEditor.*`

Od 2.0.0 je výchozí `root` `wwwroot` (= `media/soubory`) a `ckEditor.setPath` `media/soubory`.

## Dokumentace
- [docs/KONTRAKT.md](docs/KONTRAKT.md): co se nesmí změnit (adresy, parametry, odpovědi, .NET rozhraní); strojově [docs/api-contract.json](docs/api-contract.json)
- [docs/CHANGELOG.md](docs/CHANGELOG.md): všechny změny
- [docs/MIGRACE-1-NA-2.md](docs/MIGRACE-1-NA-2.md): přechod z 1.x a z 2.0.0
- [docs/API.md](docs/API.md): API a odpovědi
- [docs/BEZPECNOST.md](docs/BEZPECNOST.md): co komponenta hlídá a co musí zajistit hostitel
- [docs/ZNAME-PROBLEMY.md](docs/ZNAME-PROBLEMY.md): známá omezení a náměty
- [docs/VYVOJ.md](docs/VYVOJ.md): vývoj, testy, ukázkový hostitel, vydání
- [docs/prezentace.html](docs/prezentace.html): přehled verze 2.1.0 jako webová stránka (otevři v prohlížeči)
- [AGENTS.md](AGENTS.md): pravidla a mapa repozitáře pro AI agenty
- [Areas/FileManager/docs/DEPLOYMENT.md](Areas/FileManager/docs/DEPLOYMENT.md): kontrolní seznam nasazení

## Související projekty
- https://github.com/zukovVeliky/Web_Avatar
- https://github.com/zukovVeliky/Web_CkEditor
- https://github.com/zukovVeliky/Web_FTP

## Pro AI asistenty
Když dostaneš úkol „integruj filemanager“:
1. Zkopíruj přesně tři položky (`Areas/FileManager`, `wwwroot/lib/Filemanager`, `components.settings.json`).
2. Přidej balíčky SkiaSharp a PDFtoImage.
3. V `Program.cs` zavolej `AddWebFileManager(...)` s pravidlem přístupu hostitele a případně `AddFileManagerRoot(...)`.
4. Ověř: `/FileManager` bez přihlášení přesměruje na přihlášení, po přihlášení se načte; `GET /api/filemanager/list` vrátí JSON.
5. Neprováděj refaktoring cest ani namespace.
6. Pravidla a limity zjistíš za běhu z `GET /api/filemanager/info`.

Když máš upravovat samotnou komponentu, řiď se [AGENTS.md](AGENTS.md): zmrazený kontrakt, povinné kontroly cest a `dotnet test tests/WebFileManager.Tests` před každým commitem.

# Zmrazený kontrakt (co se nesmí změnit)

Hostitelské aplikace, editory (CKEditor, avatar, formuláře) a skripty na komponentu spoléhají na níže uvedené adresy, názvy a tvary dat. V rámci hlavní verze 2 se nesmí přejmenovat, odstranit ani změnit jejich význam. **Přidávat** lze: nový endpoint, nové pole v odpovědi, nový volitelný parametr.

Strojově čitelná podoba je v [api-contract.json](api-contract.json). Test [ContractTests.cs](../tests/WebFileManager.Tests/ContractTests.cs) porovnává kontrakt s kódem: změna routy, chybějící vlastnost požadavku nebo veřejné metody, přejmenovaná stránka či callback test shodí. Nový endpoint musí být nejdřív zapsaný v `api-contract.json`, jinak test také selže.

## 1. Stránka `/FileManager`

| Co | Hodnota |
|---|---|
| Route | `/FileManager` (area `FileManager`) |
| `instanceId` v `components.settings.json` | `main-filemanager-page` |
| Režim picker | `?picker=1` (alias `select`) |
| Jen obrázky | `onlyImages` (alias `onlyIMG`) |
| Povolené přípony | `allowExt` (alias `extensions`), např. `jpg,png,pdf` |
| Kořenová složka | `root` (aliasy `setPath`, `r`) |
| Callback | `callback` (alias `f`), výchozí `ZachyceniURLCKeditor` |
| Kódování hodnot | prostý text nebo `b64:` + base64url(UTF-8) |
| Volání callbacku | `window.opener[callback](absolutniUrl, nazevSouboru)` |

Od 2.1.0 musí být `callback` prostý název funkce (`^[A-Za-z_$][A-Za-z0-9_$]*$`) a nesmí jít o vestavěnou funkci typu `eval`. Existující integrace tím nejsou dotčené.

## 2. API `/api/filemanager`

Všechny endpointy chrání politika `WebFileManager`. Chybové tělo má vždy tvar `{ "message": "…" }`.

| Metoda | Cesta | Vstup | Výstup |
|---|---|---|---|
| GET | `list` | query `path`, `root` | `[{ name, relativePath, isDirectory, size, modified, url }]` |
| POST | `create-folder` | `{ path, folderName, root }` | 200 |
| POST | `rename` | `{ path, newName, isDirectory, root }` | 200 / 400 / 409 |
| POST | `delete` | `{ path, isDirectory, root }` | 200 / 400 |
| POST | `delete-multiple` | `{ path, fileNames[], directoryNames[], root }` | 200 |
| POST | `copy` | `{ sourcePath, targetPath, fileNames[], directoryNames[], move, root }` | 200 |
| POST | `zip` | `{ path, fileNames[], directoryNames[], root }` | `{ zipName }` |
| POST | `unzip` | `{ path, zipFileName, root }` | 200 / 400 |
| POST | `upload` | query `path`, `root`, `onlyImages`/`onlyIMG`, `allowExt`/`extensions`; multipart pole `files` | `{ uploaded: [{ fileName, url, relativePath }] }` |
| GET | `thumbnail` | query `path`, `fileName`, `root` | `image/jpeg` (nebo rastrový obrázek sám) |
| POST | `save-text` | `{ path, fileName, content, root }` | `{ success }` |
| POST | `web-image` | `{ path, fileName, root }` | `{ fileName, url, relativePath, sourceBytes, bytes, width, height }` |
| POST | `export-pdf-jpg` | `{ path, fileName, root }` | `{ fileName, url, relativePath }` |
| GET | `info` *(od 2.1.0)* | – | `{ version, maxUploadBytes, maxSaveTextBytes, maxZipEntries, maxZipUncompressedBytes, allowedExtensions, imageExtensions, editableTextExtensions, defaultRoot }` |

Stavové kódy: 400 špatný vstup nebo data, 401 nepřihlášený, 403 zamítnutí (politika, cesta, typ, název, cizí web), 409 název už existuje (od 2.1.0), 500 neočekávaná chyba.

**Tvar URL souborů** (`url` v odpovědích) je `/<kořen>/<relativní cesta>` bez URL kódování, například `/media/soubory/akce/foto.png`. Takové adresy už jsou uložené v obsahu webů, proto se jejich tvar nemění.

## 3. .NET rozhraní

- Namespace: `WebFileManager.Controllers`, `WebFileManager.Services`, `WebFileManager.Services.ComponentSettings`, `WebFileManager.Services.Imaging`, `WebFileManager.Areas.FileManager.Pages`.
- Registrace: `AddWebFileManager(Action<AuthorizationPolicyBuilder>? policy = null)` a `AddFileManagerRoot(FileManagerRoot root)`.
- Politika: `FileManagerSetup.PolicyName` = `"WebFileManager"`.
- `FileManagerRoot(Path, ShrinkImages, MaxDimension)`, `FileManagerRoots.DefaultRoot` = `"media/soubory"`.
- Veřejné metody `CustomFileManagerService` a záznamy `FileManagerEntry`, `UploadStoredFileInfo`, `WebImageResult`. Úplný seznam je v `api-contract.json`.

## 4. Soubory a konfigurace

- Do hostitele se kopírují `Areas/FileManager`, `wwwroot/lib/Filemanager` a `components.settings.json`.
- Statické soubory leží pod `/lib/Filemanager` (malé `l`).
- Výchozí kořen je `media/soubory`, jen ke čtení je `lib`.
- Konfigurační klíč `UploadLimits:MaxRequestBodyBytes` (výchozí 2 GiB).

## Co kontraktem není

Vzhled, CSS třídy a ID prvků ve stránce, texty hlášek, interní (private) metody a formát logů. Hostitel na ně nemá spoléhat a mohou se měnit i v drobné verzi.

## Jak kontrakt změnit

Jen v nové hlavní verzi (3.0.0) a vědomě:

1. upravit `api-contract.json` a tento soubor,
2. zapsat změnu do [CHANGELOG.md](CHANGELOG.md) a do migrační příručky,
3. upravit kód tak, aby prošel `ContractTests`.

# Změny

## 2.0.0 (prosinec 2026)

Souhrn úprav od verze 1.x (commit `09966fa`, květen 2026). Komponenta mezitím běžela v produkční administraci městského webu. Tady jsou její změny převedené zpět do samostatného balíčku.

### Nové funkce
- **Obrázek pro web** (kontextová nabídka u JPG, PNG, WebP a PDF; API `POST /web-image`): vedle zdroje vznikne `nazev-web.jpg`. Delší strana má nejvýš 1600 px, kvalita 80, obrázek je správně otočený a bez metadat. U PNG se průhlednost změní na bílou. Zdroj zůstane beze změny. Zdroj nad 50 MB se odmítne. Po vytvoření se nový soubor označí a hláška ukáže rozměry a velikost proti původnímu souboru.
- **Exportovat do JPG** (kontextová nabídka u PDF; API `POST /export-pdf-jpg`): první strana PDF jako `nazev.jpg`. Delší strana má 2000 px, kvalita 85. Stránka se vykreslí ve dvojnásobné velikosti a pak zmenší, aby text na plakátech zůstal ostrý. Dřív vznikal JPG široký 1600 px v plné kvalitě, tedy 0,5–0,9 MB na plakát.
- **Náhledy PDF**: miniatura první strany (PDFtoImage).
- **Picker** (`/FileManager?picker=1`): samostatné okno bez layoutu, které vybraný soubor předá funkci `callback` ve `window.opener`. Používá se pro editor, avatary a formuláře. Chybějící parametry doplní z `components.settings.json` a zapíše do adresy (`b64:`).
- **Průběh nahrávání**: každý soubor má vlastní pruh s procenty a přenesenými bajty. Soubory se nahrávají jeden po druhém a při chybě se pokus dvakrát zopakuje (po 1 s a 2 s). Na konci se ukáže souhrn chyb.
- **Upload vrací výsledek**: `{"uploaded":[{"fileName","url","relativePath"}]}` místo prázdné odpovědi. Ve službě přibyla metoda `UploadWithResultAsync`.
- **Zmenšení fotek ve vybraných složkách**: když `FileManagerRoot.ShrinkImages` vrátí pro cestu `true`, nahraný JPG, PNG nebo WebP se zmenší na `MaxDimension` (výchozí 1920 px) a uloží znovu bez metadat (EXIF, GPS). Při chybě zůstane soubor beze změny a chyba se zaloguje.
- **Registrace jedním voláním**: `AddWebFileManager(policy)` a `AddFileManagerRoot(...)`, viz README.

### Bezpečnost
- **Přístup jen přes politiku** `WebFileManager`: chrání stránku i celé API. Ve verzi 1.x bylo API dostupné bez přihlášení.
- **Ochrana proti požadavkům z jiného webu** (`[SameOriginWrites]`): měnicí požadavek s hlavičkou `Origin`/`Referer` z jiného hostitele dostane 403. API nemá antiforgery token a cookie SameSite=Lax nekryje sousední subdomény.
- **Povolené typy souborů** (`FileTypePolicy`): platí pro upload, přejmenování, rozbalení ZIP a textový editor.
  - Povolené jsou obrázky (jpg, jpeg, png, gif, webp, bmp), dokumenty (pdf, doc(x), xls(x), ppt(x), odt, ods, odp, rtf, txt, csv), audio a video (mp4, webm, mov, m4v, mp3, m4a, wav, ogg) a zip.
  - Nikdy se nepřijme HTML, SVG, skripty, konfigurace serveru ani spustitelné soubory, ať prohlížeč pošle cokoli.
  - Textový editor ukládá jen txt, md, csv, tsv, log a json.
- **Kořenové složky**: zapisovat jde jen do `media/soubory` a do složek, které hostitel přidá. `lib` jde jen číst.
  - Kořen se nejdřív převede na absolutní cestu a teprve potom zkontroluje. Dřív `media/soubory/../..` prošlo textovou kontrolou a otevřelo celý wwwroot.
  - Kořen `wwwroot` dřív otevíral css, js i lib ke čtení i zápisu. Teď znamená výchozí složku.
- **Cesty uvnitř kořene**: cesta mimo kořen skončí chybou 403. Dřív se tiše použil sám kořen. Protože výchozí kořen měl lomítko, „spadla“ na kořen každá podsložka a smazání podsložky smazalo celou výchozí složku. Opraveno.
- Kořenovou složku nejde smazat ani přejmenovat.
- **ZIP**: rozbaluje se po položkách do nové složky pojmenované podle archivu. Položka mimo tuto složku (zip slip) a nepovolený typ souboru se přeskočí. Nic se nepřepisuje.
- **Limit uploadu** z konfigurace `UploadLimits:MaxRequestBodyBytes` (výchozí 2 GiB). Upload kontroluje i `onlyImages` a `allowExt` na serveru.
- **Chyby**: každá akce vrací 403 se srozumitelnou zprávou při zamítnutí a 500 s obecnou zprávou při chybě. Podrobnosti (uživatel, kořen, cesta) jdou jen do logu. Výjimky se už neposílají klientovi.

### Obrázky
- `System.Drawing` (jen Windows) nahradil **SkiaSharp** (`Services/Imaging/ImageTools.cs`). Čte jen JPEG, PNG, GIF (první snímek), WebP a BMP. Ostatní formáty, včetně TIFF, odmítne ještě před dekódováním a hlídá maximální počet pixelů. Uložené obrázky nemají metadata.
- TIFF a SVG už nejsou obrázky pro náhled (`IsImageFile`).
- Odstraněna nepoužívaná `GetIconUrl` (odkazovala na neexistující `lib/FileManager/Icony`).

### Nastavení
- Výchozí složka `UzivatelskeSoubory` se změnila na **`media/soubory`** (`FileManagerRoots.DefaultRoot`, `ckEditor.setPath`).
- `components.settings.json`: `fileManager.root` je `wwwroot` (= výchozí složka).
- Konstruktor `CustomFileManagerService(IWebHostEnvironment, ILogger?, IEnumerable<FileManagerRoot>?)`.

### Stránka a klient
- `FileManager.cshtml`: režim picker s vlastními odkazy na CSS a JS a pruhem průběhu nahrávání. Na vývojovém serveru stránka blokuje WebSockety Browser Link a obnovy na jiném lokálním portu, které rušily okno pickeru.
- `filemanager.js`: položky kontextové nabídky Obrázek pro web a Exportovat do JPG, upload přes XHR s průběhem a opakováním.
- `windows-filemanager.css`: styly pruhů průběhu (`.fm-upload-progress-*`).

# Bezpečnost

## Model hrozeb
Správce souborů zapisuje do `wwwroot`. Co se tam uloží, server vydává na doméně webu. Komponenta proto hlídá tři věci:
1. **kdo** smí soubory spravovat (politika hostitele),
2. **kam** smí zapisovat (jen povolené kořenové složky),
3. **co** smí uložit (žádný aktivní obsah, který by běžel v prohlížeči nebo na serveru).

Počítá se i s tím, že přihlášený editor může být útočník nebo že jeho účet někdo zneužije. Ani s platným přihlášením se nesmí dostat mimo povolené složky ani shodit aplikaci.

## Co hlídá komponenta
- **Přístup**: stránka i API vyžadují politiku `WebFileManager` (`AddWebFileManager`).
- **Požadavky z jiného webu**: `[SameOriginWrites]` odmítne POST s `Sec-Fetch-Site: cross-site|same-site`, s `Origin: null` a s `Origin`/`Referer` jiného hostitele.
- **Složky**: zápis jen do `media/soubory` a do složek z `AddFileManagerRoot`, čtení navíc z `lib`. Kořen i cesta se před kontrolou převedou na absolutní cestu. Každý název položky musí být jeden segment (žádné `.`, `..`, lomítka). Cokoli mimo povolené složky skončí chybou 403. Kořenovou složku nejde smazat ani přejmenovat. Složku nejde kopírovat ani přesunout do sebe sama.
- **Názvy** (`FileNameRules`): bez `:`, řídicích a zakázaných znaků, koncové tečky nebo mezery a rezervovaných jmen Windows.
- **Typy souborů** (`FileTypePolicy`): jen obrázky bez SVG, dokumenty, audio, video a ZIP. Platí pro upload, přejmenování a rozbalení ZIP. U obrázků se kontroluje i obsah. Textový editor ukládá jen prosté textové formáty.
- **ZIP**: rozbaluje se do nové složky s limitem 10 000 položek a 2 GiB. Položky mimo složku, nepovolené typy, neplatné názvy a duplicity se přeskočí.
- **Obrázky**: dekóduje se jen JPEG, PNG, GIF, WebP a BMP s limitem 100 Mpx. Náhledy se dělají jen ze souborů do 50 MB a jen několik najednou. Obrázky, které komponenta vytvoří, nemají metadata.
- **Odpovědi**: `X-Content-Type-Options: nosniff`, seznamy se necachují, endpoint náhledů nikdy nevrátí SVG ani HTML.
- **Chyby**: klient dostane jen hlášku komponenty nebo obecnou zprávu. Podrobnosti s uživatelem a cestou jdou do logu.
- **Audit**: každá úspěšná změna se zapíše do logu (`Audit <akce>: User=…, Root=…, Path=…`).
- **Limity požadavků**: JSON 1 MB, `save-text` 10 MB, upload podle `UploadLimits:MaxRequestBodyBytes`.

## Co musí zajistit hostitel
- autentizaci a rozumné pravidlo politiky (kdo smí spravovat soubory)
- cookie s `SameSite=Lax` nebo `Strict`, `HttpOnly` a HTTPS
- limit velikosti požadavku (Kestrel, IIS, `FormOptions`) shodný s `UploadLimits:MaxRequestBodyBytes`
- aby nahrané soubory ve wwwroot nešlo spouštět na serveru (na IIS žádné handlery pro `media/*`)
- doporučeně hlavičku `X-Content-Type-Options: nosniff` i pro statické soubory (`media/*`)
- žádné symbolické odkazy ani junction uvnitř kořenových složek, které vedou ven: komponenta kontroluje cesty textově a odkazu by věřila
- zálohy složek se soubory
- sledovat auditní log (kategorie `WebFileManager.Controllers.FileManagerApiController`)

## Revize 2.1.0 (prosinec 2026)
Kompletní průchod kódem serveru i klienta. Nalezené a opravené problémy:

| Závažnost | Problém | Oprava |
|---|---|---|
| vysoká | `delete-multiple`/`copy`/`zip` s názvem `..` pracovaly s rodičem kořene (smazání `wwwroot/media`) | `ResolveChild`, test `TraversalTests` |
| vysoká | kopírování složky do vlastní podsložky: nekonečná rekurze → pád celého procesu (DoS jedním kliknutím) | kontrola cíle, iterativní kopírování |
| střední | thumbnail vracel SVG jako `image/svg+xml` a libovolné soubory | jen rastrové obrázky, jinak 404 |
| střední | hlášky OS s absolutními cestami serveru v odpovědi 403 | `FileManagerAccessDeniedException` |
| střední | ZIP bomba (bez limitu položek a velikosti), duplicitní položka → 500 | limity a počítání skutečných bajtů |
| střední | JSON požadavky s limitem uploadu (až 2 GiB do paměti) | `RequestSizeLimit` |
| nízká | názvy s `:` (NTFS ADS), koncovou tečkou, rezervovaná jména | `FileNameRules` |
| nízká | HTML přejmenované na `.jpg` | kontrola obsahu obrázků |
| nízká | GET `list` zakládal složky (i v `lib`) | čtení nic nevytváří |
| nízká | souběžný upload stejného jména přepsal soubor | `FileMode.CreateNew` |
| nízká | `callback` pickeru mohl být libovolná globální funkce | kontrola názvu |
| nízká | `DeleteTempRelativeFileAsync` bez kontroly cesty, `soffice` s neošetřenými argumenty | resolvery, `ArgumentList` |

Všechny opravy mají testy v `tests/WebFileManager.Tests`.

## Hlášení zranitelností
Zranitelnost prosím nehlas veřejným issue. Použij soukromé hlášení na GitHubu (Security → Report a vulnerability).

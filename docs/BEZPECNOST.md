# Bezpečnost

## Co hlídá komponenta
- **Přístup**: stránka i API vyžadují politiku `WebFileManager` (`AddWebFileManager`).
- **Požadavky z jiného webu**: `[SameOriginWrites]` odmítne POST, jehož `Origin`/`Referer` míří na jiného hostitele.
- **Složky**: zápis jen do `media/soubory` a do složek z `AddFileManagerRoot`, čtení navíc z `lib`. Kořen i cesta se před kontrolou převedou na absolutní cestu. Cokoli mimo povolené složky skončí chybou 403. Kořenovou složku nejde smazat ani přejmenovat.
- **Typy souborů** (`FileTypePolicy`): jen obrázky bez SVG, dokumenty, audio, video a ZIP. Platí pro upload, přejmenování a rozbalení ZIP. Textový editor ukládá jen prosté textové formáty.
- **ZIP**: rozbaluje se do nové složky, položky mimo ni a nepovolené typy se přeskočí.
- **Obrázky**: dekóduje se jen JPEG, PNG, GIF, WebP a BMP s limitem 100 Mpx. Obrázky, které komponenta vytvoří (náhledy, obrázek pro web, export, zmenšené fotky), nemají metadata.
- **Chyby**: klient dostane jen obecnou zprávu. Podrobnosti s uživatelem a cestou jdou do logu.

## Co musí zajistit hostitel
- autentizaci a rozumné pravidlo politiky (kdo smí spravovat soubory)
- cookie s `SameSite=Lax` nebo `Strict` a HTTPS
- limit velikosti požadavku (Kestrel, IIS, `FormOptions`) shodný s `UploadLimits:MaxRequestBodyBytes`
- aby nahrané soubory ve wwwroot nešlo spouštět na serveru (na IIS žádné handlery pro `media/*`)
- zálohy složek se soubory

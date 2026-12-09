# Přechod z 1.x na 2.0.0

1. **Zkopíruj znovu všechny tři položky** (`Areas/FileManager`, `wwwroot/lib/Filemanager`, `components.settings.json`). Pokud máš ve `components.settings.json` vlastní instance, přenes je do nového souboru.
2. **Balíčky**: přidej `SkiaSharp` 3.119.2 a `PDFtoImage` 5.2.1. `System.Drawing.Common` komponenta už nepotřebuje.
3. **Program.cs**: místo ruční registrace
   ```csharp
   builder.Services.AddScoped<WebFileManager.Services.CustomFileManagerService>();
   builder.Services.AddSingleton<IComponentSettingsProvider, JsonComponentSettingsProvider>();
   ```
   zavolej `builder.Services.AddWebFileManager(policy => ...)` a ověř, že hostitel má autentizaci a volá `UseAuthentication()` a `UseAuthorization()`. **Bez přihlášení teď API vrací 401 a stránka přesměruje na přihlášení.**
4. **Složka souborů**: výchozí je `wwwroot/media/soubory` místo `wwwroot/UzivatelskeSoubory`. Buď soubory přesuň (a oprav odkazy na ně v obsahu webu), nebo starou složku přidej jako kořen:
   ```csharp
   builder.Services.AddFileManagerRoot(new FileManagerRoot("UzivatelskeSoubory"));
   ```
   a otevírej správce s `?root=UzivatelskeSoubory`.
5. **Jiné složky**: zapisovat jde jen do výchozí složky a do složek přidaných `AddFileManagerRoot`. Integrace, které posílaly vlastní `root`, musí mít tu složku zaregistrovanou. Jinak dostanou 403.
6. **Typy souborů**: SVG, HTML, JS a podobné typy už nejde nahrát ani na ně přejmenovat. Pokud je web potřebuje, nahraj je mimo správce souborů (nasazením).
7. **Upload** vrací JSON `{"uploaded":[...]}`. Klient, který čekal prázdnou odpověď 200, funguje dál. Nová data může použít.
8. **Limit uploadu**: nastav `UploadLimits:MaxRequestBodyBytes` a stejnou hodnotu Kestrelu, IIS a `FormOptions` (viz `Areas/FileManager/docs/DEPLOYMENT.md`).

## Z 2.0.0 na 2.1.0

Kontrakt se nemění. Stačí znovu zkopírovat `Areas/FileManager` a `wwwroot/lib/Filemanager` (`components.settings.json` se nezměnil). Úprava `Program.cs` ani balíčků není potřeba.

Co si ověřit:
- **Callback pickeru** musí být prostý název funkce (písmena, číslice, `_`, `$`). Integrace typu `callback=ZachyceniURL_obrazek` fungují beze změny.
- **Názvy souborů** s `:`, koncovou tečkou nebo rezervovaným jménem (`CON`, `NUL` …) už nejde nahrát, přejmenovat na ně ani je vytvořit. Existující soubory s takovými názvy jde dál mazat, kopírovat a zabalit.
- **Soubory s příponou obrázku**, které obrázkem nejsou, se nenahrají.
- **Klient, který čte stav 500 při kolizi názvu** u přejmenování, dostane nově 409.
- **Neexistující registrovaný kořen** se zobrazí prázdný místo obsahu výchozí složky.
- Na **Linuxu** se picker i editor nově načtou správně (dřív `~/Lib`).

# Známá omezení a náměty

- **Velká písmena v cestách pickeru**: `FileManager.cshtml` v režimu picker odkazuje na `~/Lib/Filemanager/...`, složka se ale jmenuje `lib`. Na Windows/IIS to nevadí, na Linuxu (rozlišuje velikost písmen) se styly a skripty pickeru nenačtou. Námět: sjednotit na `~/lib/Filemanager`.
- **Picker závisí na hostiteli**: čeká `~/lib/bootstrap` a `~/lib/jquery` a Bootstrap Icons z CDN jsDelivr. Námět: buď je přibalit, nebo popsat jako požadavek.
- **Pevná cesta k layoutu**: běžný režim nastavuje `Layout = "/Pages/Shared/_Layout.cshtml"` přímo ve stránce, nestačí tedy upravit `_ViewStart.cshtml`.
- **Texty bez diakritiky**: část hlášek v API a v `filemanager.js` je bez háčků a čárek (např. „Nahravam“, „Zapis do zvoleneho root neni povolen“). Námět: sjednotit, případně připravit překlady.
- **Kódování komentářů**: některé české komentáře v `CustomFileManagerService.cs` jsou z dřívějška poškozené kódováním (např. „VracĂ­“).
- **ZIP s duplicitní položkou** skončí chybou 500 (soubor se nepřepisuje). Námět: přeskočit nebo přejmenovat.
- **Testy**: repozitář nemá automatické testy. Námět: testy `ResolveRootContext`, `GetAbsolutePath` a `FileTypePolicy` (průchod `..`, kořen `wwwroot`, zakázané přípony).
- **Upload po jednom souboru**: `maxParallel = 1` v `filemanager.js`. Je to bezpečné pro sdílené hostingy, ale pomalejší při mnoha souborech.

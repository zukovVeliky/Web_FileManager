# Známá omezení a náměty

## Omezení
- **Picker závisí na hostiteli**: čeká `~/lib/bootstrap` a `~/lib/jquery` a Bootstrap Icons z CDN jsDelivr. Námět: buď je přibalit, nebo picker přepsat bez jQuery a Bootstrapu.
- **Pevná cesta k layoutu**: běžný režim nastavuje `Layout = "/Pages/Shared/_Layout.cshtml"` přímo ve stránce, nestačí tedy upravit `_ViewStart.cshtml`. Námět: layout číst z `components.settings.json`.
- **Symbolické odkazy**: kontrola cest je textová. Symbolický odkaz nebo junction uvnitř kořene, který vede ven, by komponenta následovala. Správce souborů je sám vytvořit neumí, mohl by je ale založit administrátor serveru.
- **URL souborů nejsou kódované**: `url` v odpovědích obsahuje název tak, jak je (mezery, `#`, `%`). Prohlížeče si s mezerami poradí, `#` v názvu ale URL rozbije. Kódování by změnilo tvar adres, které už jsou uložené v obsahu webů, proto je to námět pro 3.0.
- **Upload po jednom souboru**: `maxParallel = 1` v `filemanager.js`. Je to bezpečné pro sdílené hostingy, ale pomalejší při mnoha souborech.
- **Překlady**: texty jsou jen česky.

## Vyřešeno ve 2.1.0
- `~/Lib` vs `lib` v pickeru a v cestě editoru Ace (Linux)
- texty bez diakritiky, poškozené kódování komentářů
- ZIP s duplicitní položkou končil chybou 500
- chyběly automatické testy

Podrobnosti jsou v [CHANGELOG.md](CHANGELOG.md).

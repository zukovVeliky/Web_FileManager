# Vývoj komponenty

Pracovní příručka pro ty, kdo komponentu upravují. Jak ji vložit do hostitelské aplikace, popisuje [README](../README.md).

## Co potřebuješ
- .NET SDK 10
- Node.js (jen na kontrolu syntaxe `filemanager.js`, není povinný)

## Rychlý start

```bash
dotnet test tests/WebFileManager.Tests     # testy, musí projít před každým commitem
dotnet run --project samples/DemoHost      # ukázka na http://localhost:5000
```

V ukázce se přihlásíš na `/login`. Pustí tě kohokoli jako editora, takže je jen pro vývoj. Ukázka soubory nekopíruje, ale odkazuje přímo na `Areas/FileManager` a `wwwroot/lib/Filemanager` v repozitáři. Změna v C# se projeví po novém spuštění, změna v JS a CSS po obnovení stránky. Nahrané soubory se ukládají do `samples/DemoHost/wwwroot/media`, která je v `.gitignore`.

Stránka v ukázce nabízí:
- správce souborů ve výchozí složce `media/soubory`,
- registrovanou složku `media/events`, kde se fotky v podsložce `gallery` zmenšují a čistí od metadat,
- složku `lib` jen ke čtení,
- tlačítko, které otevře picker a vybraný obrázek vloží do formuláře.

## Jak je komponenta postavená

```text
prohlížeč (filemanager.js)
   │  fetch /api/filemanager/*      (cookie hostitele; POST jen ze stejného webu)
   ▼
FileManagerApiController            politika WebFileManager, SameOriginWrites, Run(): chyby → 400/403/409/500, audit
   ▼
CustomFileManagerService            ResolveRootContext → GetAbsolutePath → ResolveChild
   │                                FileTypePolicy + FileNameRules pro nové soubory
   ▼
wwwroot/<kořen>/…                   soubory, které hostitel servíruje jako statické
```

**Bezpečnostní hranici tvoří služba, ne controller.** Každá cesta od klienta projde jedním ze tří resolverů:

| Resolver | Na co | Co hlídá |
|---|---|---|
| `ResolveRootContext(root, requireWrite)` | parametr `root` | kořen leží uvnitř wwwroot a je povolený: výchozí, registrovaný, případně `lib` jen ke čtení |
| `GetAbsolutePath(path, ctx)` | složka uvnitř kořene | výsledná absolutní cesta zůstane v kořeni |
| `ResolveChild(folder, name, ctx, existing)` | název položky | jeden segment, ne `.` ani `..`; u nových názvů navíc `FileNameRules` |

Zamítnutí vyhazuje `FileManagerAccessDeniedException`. Controller vrátí 403 a text výjimky. Ostatní výjimky typu `UnauthorizedAccessException` pocházejí z operačního systému, obsahují cesty na serveru, a proto klient dostane jen obecnou hlášku.

## Testy

| Soubor | Co pokrývá |
|---|---|
| `TraversalTests` | únik z kořene (`..`, `.`, kořen mimo wwwroot), složka do sebe sama, `lib` jen ke čtení |
| `ServiceTests` | upload, přejmenování, kopírování a přesun, ZIP (zip slip, ZIP bomba, duplicity), náhledy, obrázek pro web |
| `PolicyTests` | povolené typy, pravidla názvů, kontrola obsahu obrázků |
| `HttpTests` | celé API přes HTTP: 401/403, CSRF hlavičky, tvary odpovědí, ETag/304, SVG, 409 |
| `ContractTests` | shoda kódu s [api-contract.json](api-contract.json) |

Testy kompilují přímo zdrojáky z `Areas/FileManager`, takže vždy ověřují skutečný kód. Každý test pracuje ve vlastní dočasné složce.

## Přidání funkce

1. Metoda ve službě, která všechny cesty vede přes resolvery. Zápis volá `ResolveRootContext(..., requireWrite: true)`.
2. Akce v controlleru přes `Run(...)`: u JSON těla `[RequestSizeLimit(MaxJsonRequestBytes)]`, po úspěchu `Audit(...)`.
3. Endpoint zapsat do `docs/api-contract.json`, [KONTRAKT.md](KONTRAKT.md) a [API.md](API.md).
4. Testy na službu i přes HTTP, včetně pokusu o únik z kořene.
5. Klient: volání `api(...)`. Chyby se uživateli zobrazí přes `showError`.
6. Záznam do [CHANGELOG.md](CHANGELOG.md) a zvýšení verze (`FileManagerSetup.Version` a `componentVersion` v kontraktu).

## Verze a vydání

Komponenta se řídí sémantickým verzováním:
- **oprava** (2.1.x): bez změny chování API,
- **drobná verze** (2.x.0): nové funkce a endpointy, kontrakt se jen rozšiřuje,
- **hlavní verze** (3.0.0): změna kontraktu, vždy s migrační příručkou.

Postup vydání:
1. Projdou testy a ukázka se spustí.
2. Zkontroluje se diff: repozitář je veřejný, nesmí v něm být přístupy, domény, cesty serverů ani e-maily.
3. Pull request do `main` a po sloučení značka `vX.Y.Z`.

## Vztah k interní verzi

Komponenta vznikla z produkčního správce souborů jiné aplikace, kde se vyvíjí dál. Veřejná verze se od interní liší jen odpojením od platformy (registrace, politika přístupu, namespace, vlastní kopie `ImageTools`). Při přenosu oprav mezi verzemi je potřeba tyto rozdíly ohlídat. Bezpečnostní opravy z 2.1.0 je vhodné přenést i do interní verze.

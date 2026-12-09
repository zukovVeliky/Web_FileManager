# AGENTS.md: instructions for AI coding agents

Machine-oriented guide to this repository. Humans: start with [README.md](README.md) and [docs/VYVOJ.md](docs/VYVOJ.md).
User-facing texts, documentation and commit messages are **Czech**; code identifiers and code comments are **English**.

## What this is

`Web_FileManager` is a file manager component for ASP.NET Core (.NET 10, Razor Pages + Web API), distributed as a
"copy package": a host copies `Areas/FileManager`, `wwwroot/lib/Filemanager` and `components.settings.json` and
calls `AddWebFileManager(...)` in `Program.cs`. There is no NuGet package and no project file at the repository root.

## Map

| Path | Role |
|---|---|
| `Areas/FileManager/Controllers/FileManagerApiController.cs` | REST API `/api/filemanager/*`, error mapping, `SameOriginWrites` (CSRF), `ApiResponseHeaders` |
| `Areas/FileManager/Services/CustomFileManagerService.cs` | all file-system work; the security boundary (`ResolveRootContext`, `GetAbsolutePath`, `ResolveChild`) |
| `Areas/FileManager/Services/FileTypePolicy.cs` | allowed extensions, editable text types, image content sniffing |
| `Areas/FileManager/Services/FileNameRules.cs` | valid item names; `FileManagerAccessDeniedException` |
| `Areas/FileManager/Services/FileManagerRoots.cs`, `FileManagerSetup.cs` | registration, roots, policy, `Version` |
| `Areas/FileManager/Services/Imaging/ImageTools.cs` | SkiaSharp image decoding/encoding (format allow-list, pixel limit) |
| `Areas/FileManager/Pages/FileManager.cshtml(.cs)` | page `/FileManager`, picker mode |
| `wwwroot/lib/Filemanager/js/filemanager.js` | the whole client (vanilla JS, one IIFE) |
| `docs/api-contract.json` | **frozen contract**, machine-readable |
| `tests/WebFileManager.Tests` | xUnit tests; compile the component sources directly |
| `samples/DemoHost` | runnable host for manual testing (links the component files) |

## Commands

```bash
dotnet test tests/WebFileManager.Tests          # all tests (~1 s after build); must pass before any commit
dotnet run --project samples/DemoHost           # demo at http://localhost:5000, sign in via /login (dev only)
node --check wwwroot/lib/Filemanager/js/filemanager.js   # syntax check of the client
```

## Hard rules

1. **Do not break the contract** in `docs/api-contract.json` / `docs/KONTRAKT.md`: routes, query/body property names,
   response fields, page route and query aliases, `instanceId`, callback signature, namespaces, public members,
   `/lib/Filemanager` path, default root `media/soubory`. Additions are fine but must be added to `api-contract.json`
   (ContractTests fail on any unlisted endpoint).
2. **Every path from a client goes through the service's resolvers.** Never `Path.Combine` a client value and use it
   directly. Folder paths: `GetAbsolutePath(NormalizeRelative(x), ctx)`. Item names: `ResolveChild(folder, name, ctx, existing)`.
   Roots: `ResolveRootContext(root, requireWrite)`. Any new write must use `requireWrite: true`.
3. **New files must pass** `FileTypePolicy.IsAllowed` (and content sniffing for images) and `FileNameRules.Require`.
   Never add `svg`, `html`, `htm`, `js`, `config` or executables to the allowed list.
4. **Refusals throw `FileManagerAccessDeniedException`** (user-readable Czech message, mapped to 403). Name conflicts
   throw `FileManagerConflictException` (409), bad data `InvalidDataException` (400). Never return `ex.Message` of other
   exceptions to the client: OS messages contain server paths.
5. Controller actions run through `Run(...)`; state-changing actions call `Audit(...)` on success.
6. Recursion over directory trees must be iterative (a `StackOverflowException` kills the whole host process).
7. The repository is **public**: no credentials, server names, internal domains, personal e-mails or paths of the
   author's machines in code, docs, tests or commit messages. Review `git diff --cached` before committing.
8. Git identity for commits is the repository owner's GitHub noreply address (already in the repo's local config).
   Work on a branch and open a PR; never push to `main` directly.

## Adding a feature (checklist)

1. Service method in `CustomFileManagerService` using the resolvers (rule 2).
2. Controller action via `Run(...)`, `[RequestSizeLimit]` for JSON bodies, `Audit(...)` on success.
3. Add the endpoint to `docs/api-contract.json`, `docs/KONTRAKT.md` and `docs/API.md`.
4. Tests: service-level (`ServiceTests`/`TraversalTests`) and HTTP-level (`HttpTests`), including a traversal attempt.
5. Client in `filemanager.js`: call `api(...)`; errors reach the user through `showError` / the context-menu handler.
6. `docs/CHANGELOG.md` entry; bump `FileManagerSetup.Version` and `componentVersion` in the contract (minor for features).

## Known traps

- `root` `""`/`"wwwroot"` means `media/soubory`, not the whole wwwroot.
- Plain-Base64 legacy decoding of `path`/`root` exists for old clients; strict UTF-8 keeps names like `fotky123` intact.
- Thumbnails are generated with a semaphore (few at a time); keep heavy image work inside it.
- PDFtoImage APIs raise CA1416 platform warnings; they are suppressed in the test and demo projects.
- The page in picker mode has no layout and expects the host's `~/lib/bootstrap` and `~/lib/jquery`.

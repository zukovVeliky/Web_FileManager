# Integration Notes

Tato komponenta je distribuována jako „copy package“ (verze 2.0.0).

## Cílové umístění (bez změn)
- server: `Areas/FileManager`
- klient: `wwwroot/lib/Filemanager`
- config: `components.settings.json`

## Neměnit
- názvy složek
- route `/FileManager`
- API base `/api/filemanager`
- namespace `WebFileManager.*`

## Napojení na hostitele
- přístup: `AddWebFileManager(policy => …)`, politika `WebFileManager`
- další složky pro zápis: `AddFileManagerRoot(new FileManagerRoot("cesta", ShrinkImages, MaxDimension))`
- picker: `/FileManager?picker=1&callback=MojeFunkce`, výběr zavolá `window.opener.MojeFunkce(url, nazev)`

## Parametry a API
- URL parametry a kořenové složky: root `README.md`
- API: `docs/API.md`
- změny proti 1.x: `docs/CHANGELOG.md`, přechod: `docs/MIGRACE-1-NA-2.md`

## Externí reference
- https://github.com/zukovVeliky/Web_FileManager
- https://github.com/zukovVeliky/Web_Avatar
- https://github.com/zukovVeliky/Web_CkEditor
- https://github.com/zukovVeliky/Web_FTP

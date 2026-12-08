# API `/api/filemanager`

Všechny požadavky vyžadují politiku `WebFileManager` (bez přihlášení 401, bez oprávnění 403). Měnicí požadavky (POST) s hlavičkou `Origin` nebo `Referer` z jiného hostitele dostanou 403.

Parametry `path` a `root` v query jdou poslat jako text nebo `b64:<base64url(utf8)>`. `root` prázdný nebo `wwwroot` = výchozí složka `media/soubory`; jinak složka relativní k wwwroot (viz README, Kořenové složky).

## Odpovědi při chybě
| Stav | Kdy | Tělo |
|---|---|---|
| 400 | špatný vstup, soubor nenalezen, nepovolená přípona při uploadu | `{ "message": "…" }` |
| 403 | cesta nebo kořen mimo povolené složky, nepovolený typ souboru, požadavek z jiného webu | `{ "message": "…" }` |
| 500 | neočekávaná chyba (podrobnosti jen v logu) | `{ "message": "…" }` |

## Endpointy

| Metoda a cesta | Vstup | Výstup |
|---|---|---|
| `GET /list?path=&root=` | | `[{ name, relativePath, isDirectory, size, modified, url }]` |
| `POST /create-folder` | `{ path, folderName, root }` | 200 |
| `POST /rename` | `{ path, newName, isDirectory, root }` | 200 / 400 |
| `POST /delete` | `{ path, isDirectory, root }` | 200 / 400 |
| `POST /delete-multiple` | `{ path, fileNames[], directoryNames[], root }` | 200 |
| `POST /copy` | `{ sourcePath, targetPath, fileNames[], directoryNames[], move, root }` | 200 |
| `POST /zip` | `{ path, fileNames[], directoryNames[], root }` | `{ zipName }` |
| `POST /unzip` | `{ path, zipFileName, root }` | 200 / 400 |
| `POST /upload?path=&root=&onlyImages=&allowExt=` | multipart, pole `files` | `{ uploaded: [{ fileName, url, relativePath }] }` |
| `GET /thumbnail?path=&fileName=&root=` | | JPEG náhled (obrázek nebo 1. strana PDF); když náhled selže, vrátí původní soubor |
| `POST /save-text` | `{ path, fileName, content, root }` | 200; jen txt, md, csv, tsv, log, json |
| `POST /web-image` | `{ path, fileName, root }` | `{ fileName, url, relativePath, sourceBytes, bytes, width, height }` |
| `POST /export-pdf-jpg` | `{ path, fileName, root }` | `{ fileName, url, relativePath }` |

`path` u souborových akcí je složka relativní ke kořeni (`""` = kořen), u `rename` a `delete` cesta k položce.

## Příklad
```bash
curl -b cookies.txt -F files=@foto.png "https://web.example/api/filemanager/upload?path=akce"
# {"uploaded":[{"fileName":"foto.png","url":"/media/soubory/akce/foto.png","relativePath":"akce/foto.png"}]}

curl -b cookies.txt -H "Content-Type: application/json" \
  -d '{"path":"akce","fileName":"foto.png"}' https://web.example/api/filemanager/web-image
# {"fileName":"foto-web.jpg","url":"/media/soubory/akce/foto-web.jpg",...,"width":1600,"height":1067}
```

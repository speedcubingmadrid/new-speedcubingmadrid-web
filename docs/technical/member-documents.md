# Members-only documents

Documents for members only (accounts, assembly minutes, ...), as uploaded files and as links to Google Drive folders or files (the board keeps the minutes and the accounts in Drive, D-068). Code: `src/Modules/Ams.Membership/Documents/`.

## Endpoints

| Method and path | Who | Answer |
| --- | --- | --- |
| `GET /api/members/documents` | signed in **and** member (`isMember`, same state reader as `/api/me/membership`) | `200 { items: [{ id, title, category, date, size, contentType }], links: [{ id, title, category, url }] }`, items newest document date first, links by title. 401 signed out; 403 `members_only` registered but not a member |
| `GET /api/members/documents/{id}/file` | same | streams the file. 404 `not_found` for an unknown id or a missing file |
| `GET /api/admin/member-documents` | board | `{ items: [{ id, title, category, date, fileName, size, contentType, uploadedAt, uploadedBy }], maxBytes }` |
| `POST /api/admin/member-documents` | board, CSRF | multipart: `title`, `category`, `date` (`yyyy-MM-dd`) and `file`. 201 with the item |
| `PUT /api/admin/member-documents/{id}` | board, CSRF | JSON `{ title, category, date }` (the file cannot be replaced). 200 with the item |
| `DELETE /api/admin/member-documents/{id}` | board, CSRF | 204; the manifest entry and the file are removed |
| `GET /api/admin/member-links` | board | `{ items: [{ id, title, category, url, createdAt, createdBy }] }` by category then title |
| `POST /api/admin/member-links` | board, CSRF | JSON `{ title, category, url }`. 201 with the item |
| `PUT /api/admin/member-links/{id}` | board, CSRF | JSON `{ title, category, url }`. 200 with the item |
| `DELETE /api/admin/member-links/{id}` | board, CSRF | 204; only the link is removed, never anything in Drive |

All responses carry `Cache-Control: private, no-store`. Downloads are `Content-Disposition: attachment`, `X-Content-Type-Options: nosniff`, with the content type proven from the bytes. `content_editor` gets 403 on the admin endpoints.

Fields: `title` 3-150 characters, `category` one of `actas`, `cuentas`, `otros`, `date` between 1990-01-01 and one year ahead. Links: `title` and `category` as above, `url` an absolute `https` address on `drive.google.com` or `docs.google.com` (no user info, default port, at most 500 characters; `NormalizeLinkUrl`), else `url_invalid`. The address is a capability ("anyone with the link" share), so it is only returned to members and to the board, never written to the public pages, the repository or the audit log.

Error codes (400): `title_invalid`, `category_invalid`, `date_invalid`, `url_invalid`, `file_required`, `file_type_not_allowed`, `invalid_request` (not multipart); 413 `file_too_large`.

## Storage

`MemberDocuments:Path` (`MemberDocuments__Path`): directory with the files and `manifest.json`. Containers use `/data/member-documents` on the named volume `ams_member_docs` (`deploy/docker-compose.yml`, owned by the non-root `app` user in `api.Dockerfile`; INFRA-REVIEW: back it up with the database). Empty (local `dotnet run`): `App_Data/member-documents` under the working directory, git-ignored. It is never under a public or static folder; Caddy and the web never serve it, only the API does, after the member check.

Nothing is seeded in development: sign in to the panel (dev login, board), open "Documentos de socios" and upload a PDF; then sign in as a member to download it.

Files are stored as `{id:N}.{ext}` (server-generated). `manifest.json` is a JSON array of `{ id, title, category, date, fileName, storedName, size, contentType, uploadedAt, uploadedBy }`. `links.json` (same directory, same lock and atomic write) is a JSON array of `{ id, title, category, url, createdAt, createdBy }`.

## Security rules (implemented in `MemberDocumentStore` and `MemberDocumentEndpoints`)

- **No client-controlled paths.** Routes take a GUID (`{id:guid}`), resolved through the manifest. The stored name is checked to be a plain file name that stays inside the root (`PathOf`): `..`, separators, absolute paths and names starting with `.` give 404, even if the manifest were tampered with. The download name is sanitised (no path, control or odd characters, 100 characters) and carries the extension proven by the bytes.
- **Type by magic bytes**, never by name or declared type: PDF (`%PDF-`), PNG, JPEG, and ZIP containers recognised by their entries: DOCX (`[Content_Types].xml` + `word/document.xml`), XLSX (`[Content_Types].xml` + `xl/workbook.xml`), ODT/ODS (`mimetype` entry). Only entry names and the tiny `mimetype` entry are read, nothing is extracted. Anything else (executables, HTML, plain ZIPs) is `file_type_not_allowed`.
- **Size limit while streaming**: 20 MB. The multipart body is parsed with `MultipartReader` and copied to a temp file; the copy stops at the first byte over the limit (the request body limit is also set to the limit plus 256 KB, and `Content-Length` is pre-checked). Nothing bigger is buffered or kept; the temp file is deleted.
- **Atomic, serialised manifest**: one `SemaphoreSlim` serialises every read-modify-write; the manifest is written to a temp file and renamed over `manifest.json`. An upload becomes visible only after the file was moved and the manifest written; a failing manifest write removes the file. A manifest that cannot be parsed is never overwritten (500 until repaired from backup).
- **Audit** (no personal values, no titles): `member_document.uploaded` (category, size, content type), `member_document.updated` (category), `member_document.deleted` (category, size); entity `member_document`. Links: `member_link.created`, `member_link.updated`, `member_link.deleted` (category only, never the address); entity `member_link`. Both use actor e-mail from the admin cookie.

## Tests

`tests/Ams.Api.IntegrationTests/Membership/MemberDocumentsTests.cs` (derived host `AdminMembersHost` with a temporary `MemberDocuments:Path`): permission matrix, Drive links (board only, members only, URL rules, audit without the address), upload of every allowed type, rejected types, 20 MB limit, field validation, edit/delete with audit, download headers, traversal ids and a tampered manifest. Panel helpers: `panel/src/lib/documents.test.ts`. Web grouping: `web/src/lib/client/membership.test.ts`.

Back to [technical index](README.md).

# Galleries

Phase 3, D-090, D-092. Module `Ams.Content` (schema `content`), folder `src/Modules/Ams.Content/Galleries/`. Functional side:
[galleries](../functional/galleries.md). PR G1 (server, panel), PR G2 (web pages), PR G3 (year folders, photographers, folder navigation).

## Flow

```mermaid
flowchart LR
  Board[Board uploads photos] --> Drive["Drive: Web AMS/Galerías/&lt;year&gt;/&lt;gallery&gt;/[&lt;photographer&gt;/]"]
  Drive -->|03:00 sync-galleries| Sync[GallerySyncService]
  Sync -->|PhotoProcessor: WebP 400/1600, no metadata| Volume[(ams_galleries volume)]
  Sync --> DB[(content.galleries / gallery_photos)]
  Panel[Panel: publish, hide, cover, order] --> DB
  Members[Members] -->|/api/members/galleries| API[GalleryEndpoints] --> Volume
```

## Pieces

| Piece | Role |
| --- | --- |
| `IGoogleDrive.ListFoldersAsync`, `ListImagesAsync`, `DownloadAsync` (`Ams.Google`) | Drive API v3 `files.list` (`supportsAllDrives`, paged, `orderBy=name`) and `files.get?alt=media` (size-capped), as `Google:AdminSubject` with the `drive` scope already delegated for "Guardar en Drive". Fake: `FakeGoogleDrive` (folders and images in memory, MD5 like Drive) |
| `PhotoProcessor` | SkiaSharp 4.159.0 (+ `NativeAssets.Linux.NoDependencies`): decodes (scaled down by the codec when it can, so a 24 MP JPEG needs about 25 MB), applies the EXIF orientation (all 8 values), scales to 1600 and 400 px on the long side (never enlarges, Mitchell), encodes WebP quality 80. Re-encoding drops EXIF, GPS, XMP and ICC. Refuses non-images and images over 100 MP |
| `GalleryStore` | Files `{Galleries:Path}/{galleryId:N}/{photoId:N}-s.webp` and `-l.webp` (GUIDs only, atomic write by temp file + move) |
| `GallerySyncService` (`IContentJobs`) | Job `sync-galleries`, 03:00 Madrid, Hangfire `heavy` queue. Per gallery: list the folder and each of its subfolders (the subfolder name is the photo's `photographer`; deeper folders ignored; a photo moved between them only changes `photographer`); delete photos whose Drive file is gone (rows, files, cover); download new files and files whose MD5 changed (same photo id, order, hidden flag and cover kept); save after each photo. Unreadable or too large files are skipped and named in `last_sync_error`; a folder that cannot be listed sets `last_sync_error` and changes nothing. Does nothing while `Google:GalleriesFolderId` or the service account key is missing |
| `GalleryService` | Panel management and the members' view (published galleries, visible photos only; cover = chosen one or the first visible). Gallery folders = subfolders of each **year folder** (name `2000`-`2100`, `YearOf`) of `Google:GalleriesFolderId`; other folders there are ignored |
| `GalleryEndpoints` | API below |

## API

Members (`/api/members/galleries`, member cookie, member now = `IMembershipApi.IsMemberAsync`, the rule of the members'
documents; 401 anonymous, 403 `members_only`):

| Endpoint | Answer |
| --- | --- |
| `GET /` | Published galleries with at least one visible photo, newest year and date first: year, slug, title, date, description, photo count, photographer count, cover `{id, width, height, version}` (`no-store`). The web groups them by year |
| `GET /{year}/{slug}` | A published gallery (`no-store`; 404 otherwise): `photographers` `[{slug, name, photos}]` (by name; slugs unique within the gallery, `PhotographerSlugs`) and the visible `photos` `{id, width, height, version, photographer}` (photographer slug or null): loose photos first, then by photographer, each group in the panel order |
| `GET /{year}/{slug}/photos/{photoId}/{s\|l}?v=<version>` | The WebP (`private, max-age=604800`, `nosniff`); 404 when hidden, unpublished or unknown. `version` = first 8 characters of the Drive MD5, so a replaced photo gets a new URL |

Panel (`/api/admin/galleries`, policy `content_editor`, which the board also passes; CSRF; JSON answers `no-store`):

| Endpoint | Answer |
| --- | --- |
| `GET /` | `{driveConfigured, items}`: each gallery with published, photos, hidden photos, cover, last sync and its error |
| `GET /folders` | Gallery folders `{id, name, year}` (`Galerías/<year>/<name>`) not used by a gallery, newest year first; 409 `galleries_not_configured` / `drive_unavailable` |
| `POST /` | `{title, date, description?, driveFolderId}` → 201 `{id, year, slug}` (year from the folder; slug from the title, unique within the year); 400 `title_invalid`, `date_invalid`, `description_invalid`, `drive_folder_invalid` (not a gallery folder), `date_not_in_year`; 409 `drive_folder_in_use`, `galleries_not_configured`. Audited `content.gallery_created` |
| `GET /{id}` | Detail with the year, the folder name (`2027 / Getafe Open`) and every photo (file name, photographer, size, position, hidden, version) |
| `PUT /{id}` | `{title, date, description?, published?}` → 204 (400 `date_not_in_year`). Audited `content.gallery_updated` (with `published`) |
| `DELETE /{id}` | Deletes the gallery and its files (Drive untouched). Audited `content.gallery_deleted` |
| `PUT /{id}/cover` | `{photoId}` (a visible photo, or null) → 204. Audited |
| `PUT /{id}/order` | `{photoIds}`: every photo once → 204; 400 `order_invalid`. Audited |
| `PUT /{id}/photos/{photoId}` | `{hidden}` → 204 (hiding the cover clears it). Audited `content.gallery_photo_hidden` / `_shown` |
| `GET /{id}/photos/{photoId}/{s\|l}` | The WebP, hidden ones too (panel thumbnails) |

## Web pages (PR G2, G3)

One island, `galleries/GalleryBrowser` (`client:only`), in the same shell for every level (`pages/galerias/index.astro` and
`[...path].astro`): it parses the address (`parseGalleryPath`), fetches, sets the title and shows the breadcrumbs
(`nav "Ruta"`) and the level:

| Route | Data | Shows |
| --- | --- | --- |
| `/galerias` | `GET /api/members/galleries` | One card per year (`groupByYear`: cover of its newest gallery, gallery count) |
| `/galerias/<year>` | same list | That year's galleries (cover, date, photos, photographers); 404 text if none |
| `/galerias/<year>/<slug>` | `GET /api/members/galleries/<year>/<slug>` | Photographer cards (first photo as cover) and the loose photos under «Más fotos» |
| `/galerias/<year>/<slug>/<photographer>` | same detail | That photographer's photos (`photosOf`); 404 text for an unknown one |

Cards use the small version with `width`/`height` from `smallSize`, so nothing jumps; a photo opens a modal `<dialog>` viewer
(arrows, Escape, previous/next, click outside) over the photos of that level.

Both are personal paths (`lib/cache.ts`: never micro-cached, `private, no-store`) and `noindex`, and `/galerias` is in the
robots `Disallow` list. 401 → login (`handleUnauthorized`), 403 → "solo para socios" with Hazte socio, 404 → "no hemos
encontrado esta galería". Pure helpers in `lib/client/galleries.ts` (path parsing and links, grouping by year, photos of a
photographer, URLs with the version, small size, wrap-around, keys, counts), unit tested. Styles in `styles/galleries.css`, imported by the two pages only. The menu item **Galería** (members only)
now links to `/galerias` instead of the "no disponible" toast.

## Data

`content.galleries`: id, year (of its Drive year folder), slug (unique per year, `ux_galleries_year_slug`), title, date, description, drive_folder_id (unique), published, cover_photo_id,
created_at, updated_at, last_synced_at, last_sync_error. `content.gallery_photos`: id, gallery_id (FK cascade), drive_file_id
(unique per gallery), md5, photographer (subfolder name, null for loose photos), file_name, width, height, position, hidden, created_at, updated_at. Migrations `AddGalleries`, `GalleryYearsAndPhotographers` (existing galleries take the year of their date).

## Storage and operations

- Volume `ams_galleries` at `/data/galleries` (`Galleries__Path`), created owned by `app` in the API image. **Not backed up**:
  the next sync rebuilds every photo from Drive (Drive is the source). About 300 KB per photo for both versions.
- `Galleries:MaxFileBytes` (default 40 MB): larger Drive files are skipped.
- The API image is now published for `linux-x64` only (native libraries of SkiaSharp and QuestPDF for that platform; the
  image went from about 600 MB of application files to 77 MB).
- Memory: one photo at a time (heavy queue, one worker), decoded at reduced scale; within the API's 600 MB limit.

## Deviations from the spec (D-090)

- **Volume instead of the Lightsail bucket** with signed URLs: every gallery is members-only, so the API must check each
  request anyway; no AWS SDK, no extra cost; Drive keeps the originals.
- **Folder listing and MD5** instead of the Drive Changes API: simpler, stateless and cheap at this size (one `files.list`
  per gallery per night).
- **Members only**, no public galleries (user decision 2027-01-01, as D-049's menu).
- **Publish step**: new galleries start unpublished so photos can be hidden before members see them.

## Setup

Drive folder and `.env`: see [google-groups-and-drive](google-groups-and-drive.md#galleries-folder).

## Tests

`tests/Ams.Api.IntegrationTests/Content/GalleryTests.cs`: processing (sizes, no enlargement, WebP, EXIF and a GPS text gone,
orientations 1/3/6/8 checked by pixel colour, non-images refused), slugs, photographer slugs, year folder names, and the
whole flow against `FakeGoogleDrive` (content editor role, year and non-year folders, date outside the year, create,
photographer subfolders, sync with an unreadable HEIC, unpublished invisible, hide, cover, order, publish,
members' list/detail/photo, 401/403, replaced/deleted/new files and a photo moved to another photographer on the next night, wrong year 404, Drive failure, delete, audit).
`MigrationsTests` checks the tables. Web: `lib/client/galleries.test.ts`, `menu.test.ts`, `cache.test.ts`, `seo.test.ts`; e2e `04-members-area` (non-member invitation, member through the menu to `/galerias`, unknown gallery); the four levels, breadcrumbs and viewer were checked by hand against seeded rows. Panel: `lib/galleries.test.ts`, `Layout.test.ts`; e2e `05-admin` opens Galerías (dev
stack without Drive: the "falta configurar" notice).

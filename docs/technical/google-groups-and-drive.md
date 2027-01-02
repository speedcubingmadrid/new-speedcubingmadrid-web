# Members' Google Group and "Guardar en Drive"

Phase 1. Both use the service account with domain-wide delegation that already serves the admin sign-in and Gmail ([admin-auth](admin-auth.md#google-sign-in)), impersonating `Google:AdminSubject` (`no-reply@`). Code: `src/Integrations/Ams.Google` (`GoogleGroupMembers.cs`, `GoogleDrive.cs`, fakes `FakeGoogleGroupMembers`, `FakeGoogleDrive`), `Ams.Membership/Billing/MembersGroupSync.cs`, `Ams.Membership/Domain/GroupSyncPlanner.cs`, `Ams.Membership/Admin/DriveExport.cs`.

## Members' Google Group

The members' group holds the addresses of the current members, so the board can write to all members from Gmail.

- **Who is in it.** Every account in a paid period (states member, scheduled cancellation, payment pending), with the **same addresses as the membership e-mails** (`NotificationRecipientsRule.Addresses`): adults their own e-mail; minors their guardians (every guardian with an account plus the guardian e-mail of the member data), and from 14 with own access also their own e-mail.
- **When.** Job `members-group-sync`, every hour at :20 (Madrid), so a join or an end shows in the group within the hour. It does nothing unless `Google:SyncGroups=true` (off by default and on staging).
- **Which group.** Chosen by `App:Mode`: `Google:MembersGroupProduction` (default `notificaciones-socios@speedcubingmadrid.org`, the group in real use) on production, `Google:MembersGroupStaging` (default `socios-dev@speedcubingmadrid.org`) everywhere else. Nothing changes at the cutover but the mode. The staging setting cannot be the production group (startup fails). The API refuses to touch `notificaciones-socios@` unless `App:Mode=Production` (logged error, no Google call), so tests never mail real members. Adding a member through the Directory API sends no welcome e-mail; mail reaches the group only when someone writes to it.
- **What it changes** (`GroupSyncPlanner`): adds the wanted addresses that are missing; removes only addresses **the web itself added** (`membership.group_sync_addresses`) that are no longer wanted. Addresses the board added by hand are never removed, unless they are also a member's address, which the first run adopts (they then leave when the membership ends). An address someone took out by hand comes back while it is still wanted.
- **Safety.** A run that would remove more than half of the managed addresses (and more than 10) removes none and logs an error (`removals_held`): that looks like a bug, not like real cancellations. One refused address (for example an outside address if the group does not accept them) does not stop the others (`some_addresses_failed`). Google down: nothing changes (`google_unavailable`).
- **Run log.** `membership.group_sync_runs`: group, time, added, removed, failed, error code. No addresses. The job's last state also shows in the panel's Sistema.
- **Data protection.** `group_sync_addresses` holds e-mail addresses (personal data) only while they are in the group; an erasure is refused while the person is a member, and the next run after a membership ends removes the address from Google and from the table.

## "Guardar en Drive"

"Exportar" (members) and "Informe de IVA" offer **Guardar en Drive** next to **Descargar** when the server has `Google:ExportFolderId` (and the service account key). `GET /api/admin/me` returns `driveExport: true` then.

- `POST /api/admin/members/export/drive` (body of the member export) and `POST /api/admin/reports/vat/export/drive` (body of the VAT export), both `board` + `recent_auth`. Same validation, sensitive-column rules, reason and audit as the downloads (audit `destination: "drive"`).
- The workbook is built as xlsx and uploaded to Drive (`files.create`, multipart, `supportsAllDrives=true`) with the target type Google Sheet, so Drive converts it (no Sheets API). Name: `Socios <yyyy-MM-dd HH.mm>` or `Informe IVA <year> [<q>T] (<yyyy-MM-dd HH.mm>)`, Madrid time. Answer `{name, url}`; the panel shows a link that opens the sheet.
- Errors: 409 `drive_not_configured`, 502 `drive_failed` (the panel suggests downloading instead).
- The folder must be inside a shared drive that only the board can open: the sheets inherit its sharing. The folder id stays out of the public repo (server `.env`).

## Google setup (Admin console, done by a Workspace admin)

1. **Delegation scopes.** Admin console → Security → Access and data control → API controls → Domain-wide delegation → the web's service account (client id `101492246658286619614`) → Edit. Keep the current scopes and add:
   - `https://www.googleapis.com/auth/admin.directory.group.member` (group sync)
   - `https://www.googleapis.com/auth/drive` (Drive export)
2. **Cloud project.** Enable the **Google Drive API** in the same Cloud project as the service account (Admin SDK and Gmail are already on): Google Cloud console (console.cloud.google.com) → pick the project at the top → APIs & Services → Library → "Google Drive API" → Enable. Direct link: `https://console.cloud.google.com/apis/library/drive.googleapis.com`.
3. **Role of `no-reply@`.** Its custom admin role only reads groups. Edit the role (Admin console → Account → Admin roles) and add the Admin API privilege **Groups → Update** (or give the user the built-in "Groups Admin" role), so it can add and remove members.
4. **The members groups.** `socios-dev@` (staging) and `notificaciones-socios@` (production) must exist. Members use outside addresses (Gmail, Hotmail...), so the group must accept members outside the organisation: Admin console → Apps → Google Workspace → Groups for Business → "Group owners can allow external members" on, and in the group's settings "Allow external members" on. Recommended: who can post = owners/managers (the board); who can see members = managers.
5. **Shared drive.** Create the shared drive "Web AMS" with the folder `Exportaciones/` (or `Exportaciones/Socios/`), members: the board and `no-reply@` (role Content manager). Copy the folder id (the last part of its URL).
6. **Server `.env`.** `Google__ExportFolderId=<folder id>`; `Google__SyncGroups=true` on both servers (the group follows `App__Mode`). Recreate the api container (`up -d api`).

Before turning `SyncGroups` on in production, check the group: the first run adds every current member and adopts the ones already there; members who left long ago and were added by hand stay until someone removes them in Google.

## Galleries folder

Galleries (phase 3, [galleries](galleries.md)) read photos from Drive with the same service account, impersonation and `drive`
scope; nothing new in the Admin console.

1. In the shared drive **«Web AMS»** (members: the board and `no-reply@` as Content manager), create the folder
   **`Galerías`**. Inside it, one folder per year (`2027`), one folder per gallery inside the year and, optionally, one
   folder per photographer inside the gallery (see [galleries](../functional/galleries.md#folders-in-drive)); content editors who upload photos need access to it too (Contributor).
2. Copy the id of `Galerías` (last part of its URL) to the server `.env`: `Google__GalleriesFolderId=<folder id>`, and
   recreate the api container (`up -d api`). Staging and production can use different folders.
3. In the panel, **Galerías → Nueva galería** lists the gallery folders as «2027 / Getafe Open».

# Admin panel: members (board)

Only the board role sees the member screens.

## Signing in

The panel (`/admin/`) is entered with **"Entrar con Google"**, using the association account (`nombre@speedcubingmadrid.org`). Who gets in depends on the Google Groups:

- members of **juntadirectiva@** get the Junta directiva role (every screen);
- members of **editores-web@** get the Editor de contenido role (content only).

Personal Google accounts and association accounts outside both groups are refused with a message explaining why. To give or take away access, the Google Workspace administrator adds or removes the person in the group; the panel checks the groups again every hour, so a person removed from both groups is signed out within the hour. Since 2027-01-01 Google requires two-step verification for these accounts. The session ends after 30 minutes without activity and, in any case, after 8 hours. In local development there is also an "Entrar (desarrollo)" button; it does not exist on the real website.

- **Home** (Inicio): active members, scheduled cancellations, payment pending, joined and ended in the last 30 days, minors. Below, **Pendientes**, each with its count ("Nada pendiente" when empty) and newest first:
  - **Peticiones de borrado**: open data-deletion requests, with a link to Privacidad.
  - **Solicitudes de Familiares**: pending requests to join or leave the División Familiares, with a link to Familiares.
  - **Conflictos de WCA ID**: someone tried to use a WCA ID that another account already has (the same cases as the mail "WCA ID ya vinculado"): date, WCA ID, what happened and both people (links to their files). After fixing it on the files, **Marcar como revisado** removes it from the list (it stays in the audit log).
  - **Posibles personas repetidas**: accounts with the same name, surnames and birth date (case, accents and spaces ignored), for example the same child created by two guardians; the birth date itself is not shown, only the age. If they are the same person, keep one (add the other guardian on its file) and erase the other from its file; otherwise **No es la misma persona** (with a confirmation) hides that group for good.
  - **Mayores de 18 sin acceso propio**: tutored accounts already 18 or older that still cannot sign in by themselves, with their age and guardians (who were mailed at the birthday and must give them own access).
  - At most 50 items per list. Content editors see none of this.
- **Members list**: search (name, user name, e-mail, WCA ID), filters (state, origin Stripe/manual/migrated, minor, joined between dates), 50 per page.
- **Member file**: periods, payments (with origin and method), consents and their history, subscription status. NIF, phone and guardian data stay hidden until the board presses "Ver" and types a reason (3-200 characters); every view is logged.
- **WCA account**: the person file shows "Cuenta de la WCA": "No vinculada" or "Vinculada (usuario n.º …)" with the tag "entra con la WCA" (that account has no password on the site). The WCA ID stays editable by the board. When a WCA ID is already on another account the board gets the mail "WCA ID ya vinculado" with both user names: open both files in Personas and correct the WCA ID of the wrong one (see [accounts](accounts.md#wca-account)).
- **Historical "member since"**: editable with a reason; if someone else edited the file meanwhile the board is asked to reload.
- **Manual membership** (cash, transfer, Bizum): payment date, amount and method create a 12-month period. An adult without NIF is refused ("debe añadirlo en «Mi cuenta» antes del alta"). If the person is already a member the action is refused, except to renew in the last 30 days (the new year starts when the current one ends). Optional welcome mail.
- **Manual termination**: at the end of the period or immediately, with a reason; with a Stripe subscription the board chooses to cancel it (default) or leave it. Optional notice mail.
- **Withdrawal (14 days)**: see [below](#withdrawal-14-days).
- **Resend welcome mail**: at most once per hour per person.
- **Invitation to renew**: 30 days before a manual membership ends the member gets a mail; paying online then starts charging exactly when the paid year ends.
- **Export** to Excel or CSV with chosen filters and columns. Sensitive columns need an explicit tick and a reason. The file states who generated it, when, the filters and the columns; the action is audited. When the server has a Drive folder set up, **Guardar en Drive** creates the same export as a Google Sheet in the board's export folder and shows a link to open it (same rules for sensitive columns; always the Excel layout).

### Withdrawal (14 days)

A member may withdraw within 14 calendar days of a payment (join or renewal) and get the whole fee back. The request arrives by e-mail, contact form or letter, with or without the model form of the fee terms; any clear statement sent within the 14 days counts. The board:

1. Checks the payment date in the member file (14 calendar days, counting from the day after the payment; the request counts when it was sent).
2. Refunds the **whole** payment in the Stripe dashboard (Payments → the payment → Refund), within 14 days of receiving the request. The refund then shows in the file and in the member's receipts as "Reembolsado".
3. Ends the membership in the panel with **Manual termination → immediately**, reason "Desistimiento", Stripe action **cancel** (default), notice mail on.
4. Answers the person confirming the refund.

A refund alone does not end the membership (D-033), so step 3 is needed. A manual membership (cash, transfer, Bizum) is refunded by the same method it was paid with.

## Members' documents

- **Carpetas de Google Drive** (board, top of "Documentos de socios"): links to Drive folders or files that only members see, such as the folders with the assembly minutes and the annual accounts (decision 2026-12-14). Each link has a title, a category (Actas, Cuentas, Otros) and a `https://drive.google.com/...` or `https://docs.google.com/...` address; other addresses are refused. Links can be edited or removed (removing one never touches Drive). In Drive the folder must be shared as "anyone with the link"; the web only hides the address from non-members. Additions, edits and removals are audited without the address.
- **Documentos de socios** (board): documents that only members can read, such as accounts and assembly minutes. The board uploads a file (PDF, Word, Excel, OpenDocument, PNG or JPG, up to 20 MB) with a title, a category (Actas, Cuentas, Otros) and the date of the document; the list shows newest first. Each document can be edited (title, category, date) or deleted after a confirmation; to change the file, delete it and upload the new one. Members see them in "Área socios > Documentos de socios" on the public site; people who are only registered, and visitors, never do. Uploads, edits and deletions are audited.

## Informe de IVA

- **Informe de IVA** (board): pick a year and a quarter (or the whole year; by default the quarter that has just ended). The screen shows the totals (per quarter for a whole year: number of charges and refunds, amount, taxable base, VAT, Stripe fee and net) and every movement of the period: each payment on the day it was paid and each refund, in negative, on the day it was made. Failed payments are left out. The VAT rate is the one Stripe calculated, or else the configured one, which is 0 % because the board treats the fee as VAT-exempt. **Descargar** gives an Excel or CSV file with the same data and who generated it; ticking "Incluir el NIF del pagador" adds the payer's NIF and asks a reason, which is recorded. **Guardar en Drive** (when set up) creates it as a Google Sheet in the board's export folder instead. It asks to confirm your sign-in like the member export. Payments of erased accounts no longer appear (their legal copy is in Registros legales).

## Liga AMS

The menu entry **Liga** opens three pages:

- **Gestionar** (board): seasons, competitions and categories, start and close, standings, adjustments and "no participa". See [Liga AMS](league.md).
- **Familiares** (board): requests to join or leave the División Familiares, each with the member's WCA profile; approve from a season or reject with a reason. See [Liga AMS](league.md#familiares-requests).
- **Socios sin WCA** (board): members without a WCA ID, in two lists (no WCA account linked, with "Enviar recordatorio" per person and "Enviar recordatorio a todos"; WCA account linked and waiting for the ID), and the pending "¿Eres tú?" matches with **Descartar**. See [Liga AMS](league.md#members-without-a-wca-id).

## Galerías

Board and content editors: the list of galleries (date, photos, published or not, last reading of Drive, "Revisar" when
something could not be read), **Nueva galería** (a Drive folder «Galerías/año/galería», title, a date within that year, description) and each gallery's
page: its data, the **Publicada** switch, **Borrar galería**, and the photos (with their photographer) with arrows to reorder, **Ocultar / Mostrar**
and **Portada**. See [galleries](galleries.md).

## Confirming identity, signing out, system and history

- **Confirming identity.** Viewing sensitive data (birth date, NIF, phone, guardian) and exporting members require having signed in within the last 15 minutes. When the sign-in is older, the panel shows "Por seguridad, confirma que sigues siendo tú" with "Continuar" and "Cancelar". "Continuar" confirms and the action the board was doing is repeated automatically, with nothing else to press. "Cancelar" leaves things as they were. (With Google sign-in "Continuar" sends the person to Google to type the password again and back to the same panel page; the action is then repeated by hand. It must be the same Google account. With the development login it is instant.)
- **Signing out.** "Salir" ends the session and shows the login screen ("Entrar con Google") straight away.
- **Sistema** (board): the scheduled jobs with their schedule, last run (time and result) and next run; when the last nightly backup finished (or a warning when there is no record); the last 100 audit entries (who, action, entity, identifier, time, never sensitive values); a link to the Hangfire dashboard.
- **Privacidad** (board): requests from members to delete their data (pending / resolved). For each one: read the reason (this is logged), close it without erasing (rejected or handled, with an internal note) or **erase the account** (type the account's user name to confirm; asks to confirm your sign-in again; refused while the person is still a member). See [accounts](accounts.md#copy-and-erasure-of-your-data).
- **Borrar cuenta** (board, at the end of the person file): the same erasure without a request from the person, for duplicate or test accounts or a request received by another channel. Type the user name and a reason (kept in the audit log); asks to confirm your sign-in again; refused while the person is a member or has an active subscription (end the membership first) and for your own account. Afterwards the panel returns to Personas. Everything of the account is deleted, including its payments and consents: they disappear from the lists and statistics; the legally required copy is kept encrypted (6 years).
- **Registros legales** (board): when an account is erased, what the law requires to keep (name, NIF and membership dates, payments with the payer's data, consents) is stored encrypted and deleted 6 years after the last fact. The list shows only the erasure date, the account id and when the record will be deleted. **Ver…** asks a reason (3-200 characters) and a recent sign-in, then shows the decrypted content; **Exportar todos (JSON)** downloads every kept record, decrypted, for an auditor (also with a reason and a recent sign-in). Both are recorded in the audit log with the reason.
- **Historial** tab in the person's file: everything recorded about that person (edits, who looked at sensitive data and why, membership actions), newest first, 50 per page.

## Web roles (board)

In the person file, **"Seguridad de la cuenta"** shows whether the person has two-step verification (and how many recovery codes are left), whether the account is locked by failed attempts (and until when) and how many sessions are open, with four buttons. Each asks for a reason (3-200 characters, kept in the audit log) and, if the board member signed in a while ago, to confirm their identity again:

- **Restablecer verificación en dos pasos**, for a person who lost the phone and the recovery codes. **Before using it, check who the person is by another channel** (video call, a phone number already on file, in person). The dialog says so and asks to type the user name of the account. It removes the authenticator and all recovery codes, closes all the sessions of the person and e-mails them ("La junta ha desactivado la verificación en dos pasos de tu cuenta a petición tuya"); they can then sign in with the password only and turn it on again. You cannot use it on your own account.
- **Desbloquear cuenta**, enabled only while the account is locked (5 wrong passwords or codes lock it for 15 minutes).
- **Cerrar todas las sesiones**, signs the person out of every device (password and two-step verification stay as they are).
- **Desvincular la WCA**, enabled only while the account signs in with the WCA. For a person who linked the wrong WCA account, or whose account was created with the WCA and who wants to enter with e-mail and password (they cannot do it alone). It removes the WCA link and the WCA ID from the file, signs the person out of every device and e-mails them ("Se ha desvinculado tu cuenta de la WCA") with a link to choose a password. They can link their WCA account again later. Use it only at the person's request or when the link is clearly wrong.

Below it, **"Tutelas"** (shown for minors, and for anyone who has or had a guardianship) lists who tutors the account and whom it tutors, active and ended, with the dates and "por la Junta" when the board did it. Both actions need a reason and a recent sign-in, are audited and mail the guardians:

- **Añadir tutor** (minors only): the user name of an adult account. For when the guardian cannot invite (for example the only guardian died or lost parental authority). Refused when the person is the child itself or one of its wards.
- **Terminar** a guardianship (any, even the last one: the panel warns). A minor left with no active guardian shows an orange "nadie puede gestionar su cuenta" notice until a guardian is added. Erasing an account that is the only guardian of a minor leaves the minor in that state too.

Only the board sees these buttons; content editors cannot use them.

In the person file, "Roles en la web" has two checkboxes, Junta directiva and Editor de contenido, and "Guardar roles". A person with at least one role with the Junta directiva role sees a padlock button on the public website (right end of the menu row); the button only takes them to the panel, where they still sign in with the admin access. The People list shows the roles as chips. Roles are also copied automatically when someone signs in to the panel with the same e-mail as their member account. Roles copied this way follow the Google Groups (taken away at the next panel sign-in if the person left the group); roles ticked here by hand are never removed automatically. You cannot remove your own Junta directiva role. Every change is audited (role names only).

# Data protection

What personal data the system holds, how it is protected, how a person gets a copy ("Mis datos"), how erasure and retention work, and which legal questions are still open. Code: `src/Modules/Ams.Membership/Privacy/`, `src/Modules/Ams.Identity/Privacy/`, `src/Modules/Ams.Messaging/Application/MessagingApi.cs`, `src/Integrations/Ams.Pdf/`. Public texts drafted from this page: [legal texts](../functional/legal.md). Related: [data-model](data-model.md), [auditing and logging](auditing-and-logging.md), [payments fiscal data](payments-fiscal-data.md), [membership admin](membership-admin.md), [security](security.md).

## Principles

- **Minimise**: optional data is optional (NIF and phone for adults), mail content is blanked after delivery, IPs are never stored raw (SHA-256 hash only).
- **Encrypt what identifies**: field-level encryption (ASP.NET Data Protection, one purpose per column) for NIF, phone, birth date, guardian data, payer NIF, TOTP secret and the e-mail log; the key ring lives **outside the database** (`DataProtection:KeysPath`, volume `ams_keys`, backed up separately, see [operations](operations.md)). Encrypted columns cannot be filtered in SQL (Q-002), so age rules run in memory.
- **No sensitive value in logs**: `[Sensitive]` properties are masked by the Serilog policy, messages carry ids and counts only. An integration test runs the data flows with every log level on and asserts that none of the test values appears (see below).
- **Audit without values**: audit rows keep field names, reasons and counts, never the values (see [auditing and logging](auditing-and-logging.md)); append-only by database trigger.

## Data inventory

| Table | Personal data | Sensitivity | At rest | Retention | Export | Erasure |
| --- | --- | --- | --- | --- | --- | --- |
| `identity.accounts` | first/last name, username, contact e-mail, WCA id, country, avatar, **birth date** | high (birth date, minors) | birth date encrypted | until erasure; ex-members 5 y after last period | yes | anonymised (`erased.<hex>`, "Cuenta eliminada", rest null), row kept, `deleted_at` set |
| `identity.credentials` | login e-mail, password hash, security stamp, **TOTP secret** | high | TOTP encrypted, password hashed (PBKDF2-SHA512, 210 000) | until erasure | login e-mail and flags only (no secrets) | deleted |
| `identity.sessions`, `known_devices` | IP hash, user agent, device id | medium | hashed IP | sessions idle 31 days are not listed; deleted with the account | created/seen/user agent | deleted |
| `identity.email_tokens` | token hash, new e-mail | medium | token SHA-256 | expire in 1 h, 24 h | no | deleted |
| `identity.external_logins`, `account_roles`, `guardianships`, `wca_conflicts`, `duplicate_dismissals` | WCA link, web roles, guardian links, panel home pendings (account ids and the public WCA ID only) | low | plain | until erasure | yes | deleted |
| `membership.members` | **NIF, phone, guardian name/NIF/e-mail/phone**, Stripe customer id, level, source | high (minors, tutors) | NIF, phone, guardian data encrypted | until erasure | yes (incl. guardian data) | row deleted |
| `membership.consents` | type, answer, text version, date, who answered, guardian flag, IP hash | medium | IP hashed | until erasure (append-only otherwise) | yes (also those given for others) | the person's rows **deleted** (copied to the legal record); `ip_hash` nulled on rows they gave for others |
| `membership.membership_periods`, `subscriptions` | dates, Stripe ids, board end reason | low | plain | until erasure | yes | **deleted** (periods copied to the legal record) |
| `membership.payments` | amounts, receipt number/URL, Stripe ids, **payer name, payer NIF** | high (fiscal) | payer NIF encrypted | until erasure | yes | the person's payments **deleted** (copied with the payer identity to the legal record); payments they made for someone else stay without payer name, NIF, receipt link and payer link |
| `membership.stripe_events` | raw webhook body (names, e-mails) | medium | plain jsonb | archive only | no | payloads of the person's customer/account blanked to `{}` |
| `membership.deletion_requests` | reason (free text), handler e-mail | medium | reason encrypted | until erasure | yes | **deleted** (the open one is first closed as `erased`, which is audited) |
| `membership.retention_notices` | account id + date (warning sent, erased marker) | low | plain | kept | no | kept |
| `messaging.email_log` | recipients, subject, reply-to, template model | high while queued | all four encrypted | content blanked after delivery; rows older than 90 days blanked | metadata only (template, category, status, dates) | **deleted** (a queued mail is then never sent) |
| `messaging.email_bounces` | an address that bounced | low | recipient encrypted | deleted after 365 days by the bounce job | no | rows of the person's addresses deleted (login and contact e-mail, guardian e-mail, addresses still in their e-mail log) |
| `audit.audit_log` | actor id and e-mail (board), IP, user agent, field names/reasons | medium | plain, append-only | **6 years**, then deleted by `audit-retention` | not exported | kept |
| `audit.legal_records` | what the law requires after an erasure: name, birth date, NIF, guardian name/NIF, periods, payments with payer name/NIF, consent history | high | whole snapshot encrypted (Data Protection) | until 6 years after the last fact it holds (`keep_until`), then deleted by `audit-retention` | no | written by the erasure; read in the panel ("Registros legales") or exported for an auditor, with a reason, `recent_auth` and an audit row |
| `league.participants`, `standings`, `competition_results`, `sor_ams_snapshots`, `manual_adjustments`, `opt_outs`, `jobs` (board account id of who asked); `league.person_ranks` (cache by WCA ID) | account id, public WCA ID and public WCA name, league results and WCA world ranks (all public on the WCA), board adjustment reasons | low (public WCA data) | plain | league history (kept across seasons, reglamento 6) | public pages `/liga` (WCA name and ID, points; phase 2, PR 4) | **decided** (board 2026-12-31, D-084): kept after an erasure (public WCA data, history) |
| `competitions.results_snapshots` | WCA IDs with places (public WCA results) | low | plain | kept | no | n/a (not linked to accounts) |
| member documents (files) | none personal by design (board uploads) | low | volume | n/a | no | n/a |
| Hangfire (`hangfire.*`) | job arguments are ids only | low | plain | Hangfire defaults | no | n/a |

The public list (`GET /api/members/public`) shows first name, last name, WCA id and the dates of the period of people who are active, **14 or older**, and have the `publish_data` consent granted; never birth dates, e-mail or NIF; people without a known birth date are never shown ([public list](../functional/public-members-list.md)).

## Access by role

- **Content editors** reach no member data: every `/api/admin/**` endpoint except the four panel-session ones (`/me`, `/csrf`, `/logout`, `/reauth`) requires the `board` policy. `AdminDataAccessTests` reads the routing table of the running host and asserts this for every endpoint (so a new endpoint is checked automatically) and calls each one as a content editor (403) and anonymously (401).
- **Sensitive reads** (reveal NIF/phone/guardian/birth date) and **exports** need `recent_auth` (sign-in younger than 15 min, 403 `reauth_required` otherwise), a reason of 3-200 characters, and write `sensitive.view` / `members.exported` audit rows (columns and filters, never values). The VAT report export follows the same rules for the payer NIF (`reports.vat_exported`). "Guardar en Drive" applies the same rules and puts the sheet in a board-only shared-drive folder; the members' Google Group holds the members' (or guardians') e-mail addresses while they are members ([google-groups-and-drive](google-groups-and-drive.md)). Exports leave the sensitive columns off by default and carry metadata (who, when, filters).
- **Consents** are separate per purpose, dated, versioned (text version), record who pressed the button, and are answered by the guardian below 14 (`given_by_guardian`). They are an append-only history.

## "Mis datos": export

`GET /api/me/export` (signed-in member, never acting-as; 5 per hour per account, `privacy-export` limiter, `Privacy:ExportPerHour`) answers the account's own data only:

- JSON (default, `Content-Disposition: attachment`, `no-store`): `schemaVersion`, `generatedAt`, `identity` (account, login flags, roles, sessions summary, known devices, external logins, guardianships), `membership` (profile with NIF/phone, **guardian data**, consents history, consents given for others, periods, subscriptions, payments with payer data, payments made for others), `emails` (template, category, status, dates; no address, subject or body), `deletionRequests`.
- `?format=pdf`: the same JSON rendered as a PDF (`IStructuredPdfRenderer`, Spanish labels in `PersonalDataPdf`).
- Not exported: password hash, TOTP secret, tokens, IP hashes, other people's data, the raw audit log.
- Every export writes `account.data_exported` (format only).
- Errors: 400 `format_invalid`, 401, 404 `not_found` (erased), 429 `rate_limited`.

### PDF library and licence

`QuestPDF 2026.7.3` (NuGet, published well over two weeks before use) in the `Ams.Pdf` integration project (central package management). **Licence**: QuestPDF "Community" licence, free for non-profit organisations, individuals, open-source projects and companies under 1 M USD revenue; the code sets `QuestPDF.Settings.License = LicenseType.Community`. The AMS is a non-profit association, so the Community licence applies; **if the association ever exceeds the thresholds or the licence terms change, buy a licence or swap the renderer** (the interface is two methods). QuestPDF bundles its fonts and native Skia binaries, so no system fonts are needed in the API image. Fallback if the licence is ever a problem: PDFsharp/MigraDoc (MIT) behind the same interface.

## Deletion request and erasure

```mermaid
flowchart LR
    M[Member: POST /api/me/deletion-request] --> R[(deletion_requests: open)]
    R --> B[Mail to Membership:BoardEmail + confirmation to the member]
    R --> P[Panel: Privacidad]
    P -->|close without erasing| H[handled: rejected / handled]
    P -->|terminate membership first if member| T[board terminates the membership]
    T --> E[POST /api/admin/privacy/accounts/id/erase]
    E --> X[AccountErasureService]
    X --> C[request closed as erased]
```

- `POST /api/me/deletion-request {reason?}` (reason up to 300 characters, encrypted): 202 `{status:"open", id, requestedAt}`; 409 `already_requested` (one open request per account, partial unique index); audit `deletion_request.created`; mails `membership/deletion-request-board` (no personal data, link to the panel) to `Membership:BoardEmail` (skipped and logged when empty) and `membership/deletion-request-received` to the member. `GET /api/me/deletion-request` returns `{status: "none"|"open", id, requestedAt}`.
- Board (all `board`): `GET /api/admin/deletion-requests?status=open|handled|all` (no reason in the list), `GET /api/admin/deletion-requests/{id}` (reads the reason and writes `sensitive.view`), `POST /api/admin/deletion-requests/{id}/resolve {outcome: "rejected"|"handled", note}` (409 `not_open`).
- **Erasure**: `POST /api/admin/privacy/accounts/{id}/erase {confirm, reason}` needs `recent_auth`, the **typed confirmation** (`confirm` must equal the account's user name, else 400 `confirmation_mismatch`) and a reason (400 `reason_required`). Refusals: 404 `not_found` (unknown or already erased), 409 `cannot_erase_self` (the admin's own linked account), 409 `membership_active` (the person is a current member or has a live subscription: terminate the membership first from the member file). The response lists counts only. An open deletion request of the account is closed as `erased`.
- `AccountErasureService` (board decision 2026-12-12: everything is deleted except the audit log) order: **legal record** written first (`ILegalRecordStore`, Audit module: encrypted JSON with name, birth date, NIF, guardian name/NIF, periods, payments with payer identity, consents; `keep_until` = last of those facts + 6 years; nothing is stored when there is no fact or it is already older), bounce records of the person's addresses deleted (matched after decryption: the column has a random IV), then one Membership transaction with `SET LOCAL ams.erasure = 'on'` (the consents trigger only allows deletes under it): payments, consents, periods, subscriptions and deletion requests deleted, payments made for others detached, raw Stripe payloads blanked, `members` row deleted; `email_log` rows deleted; **then** Identity (sessions revoked first so open cookies stop at once, then sessions/tokens/devices/roles/logins/guardianships/credentials deleted, account row anonymised and soft-deleted), erased marker, public list cache dropped, audit `account.erased` (counts incl. `paymentsDeleted`, `bouncesDeleted`, `legalRecordId`, source, reason). The endpoint closes an open deletion request (audited) **before** erasing. Every step is idempotent, Identity runs last: a failure in the middle is repaired by running it again.
- **Kept on purpose**: the anonymised account row (no personal field; ids in other modules stay valid), the erased marker, Stripe webhook rows emptied to `{}` (their ids stop a late re-delivery from being processed again), the encrypted legal record (6 years after the last fact) and the audit log (6 years). Board statistics no longer count the erased person's payments.
- Not done by the system: deleting the customer at **Stripe** (Stripe keeps its own records for its legal obligations); if the person asks for it, delete the customer in the Stripe dashboard (user-side step). Mail already delivered stays in the recipients' mailboxes.

## Retention jobs

- `audit-retention` (Audit module, daily 03:30): deletes `audit.legal_records` past `keep_until` and `audit.audit_log` rows older than 6 years (`AuditRetentionJobs.Years`). The audit trigger allows a `DELETE` only when the transaction set `ams.audit_purge = 'on'` **and** the row is older than 6 years; `UPDATE` and `TRUNCATE` stay forbidden.

Hangfire, Europe/Madrid, idempotent, capped per run, counts only in the logs, dry-run supported. Section `Privacy` ([configuration](configuration.md)).

| Rule | Status | Job | Flag (default) | Notes |
| --- | --- | --- | --- | --- |
| Ex-members anonymised 5 years after the **last period ended** | **confirmed** by the board | `privacy-retention` 03:15 | `Privacy:Retention:ExMembers:Enabled` (**true**), `Years` (5), `DryRun` (**true** by default, D-055), `MaxPerRun` (100) | Same erasure as above (`source: retention_ex_member`). Skipped: accounts with a web role, a live subscription, or any period reaching past the cutoff. Anonymisation is irreversible: it only counts until the board reviews a dry run and sets `DryRun=false`. |
| Accounts without membership a year without signing in: **deactivated** | **confirmed** by the board (2026-12-12) | `privacy-retention` | same section: `DeactivateAfterYears` (1), `DeactivateGraceDays` (30), same `Enabled`/`DryRun`/`MaxPerRun` | Notice `membership/deactivation-notice` (retention notice kind `deactivation_notice`); 30 days later, without a sign-in or reactivation, Identity deactivates the account (sessions closed, reactivation link mailed). Accounts already 2 years inactive are left to the erasure rule. |
| Accounts inactive for 2 years | **confirmed** by the board (2026-12-12) | `privacy-retention` | `Privacy:Retention:InactiveAccounts:Enabled` (**true**), `Years` (2), `GraceDays` (30), `DryRun` (**true** by default: review the first counts on production, then set it to `false`), `MaxPerRun` | Only accounts with no period, payment or subscription (members follow the rule above) and no web role. First run mails `membership/inactive-account-notice` once and records a `retention_notices` row; after the grace period, and if the person did not come back, the account is erased (`source: retention_inactive`). |
| E-mail log content 90 days | **confirmed** by the board (2026-12-12) | `email-log-retention` 03:30 | `Privacy:Retention:EmailLog:Enabled` (**true**), `Days` (90), `DryRun`, `BatchSize` | Blanks recipients/subject/reply-to/model of non-queued rows older than the period (`scrubbed_at`); rows stay (template, status, dates, deduplication keys). |
| Server logs 90 days | **confirmed** by the board (2026-12-12) | Caddy log rolling | `deploy/Caddyfile` | The access log (masked IPs) rolls daily at 00:00 (or at 10 MB) and rolled files are deleted after 90 days (`roll_keep_for 2160h`, `roll_keep -1`, uncompressed for the analytics job). Container stdout (application logs, no personal data by design) is capped by size (`json-file`, 5 × 10 MB). |

Hangfire storage and `stripe_events` payloads have no retention rule yet (see open questions).

## Test of "no sensitive data in logs"

`SensitiveLogsTests` hosts the API with a capturing Serilog sink (`ILogEventSink` registered in DI), **Verbose level for application, ASP.NET Core and EF Core commands**, and runs: sign-up with password, confirmation token, failed and good login, profile with NIF/phone/birth date, guardian data, consents, a rejected profile write, JSON and PDF export, deletion request, password change, password recovery, a payment with payer name/NIF, board reveal, sensitive export and erasure. It then asserts that none of the NIFs, phones, birth dates (two formats), guardian name/e-mail, passwords, tokens, payer data, deletion reason, e-mail address and names appears in any log event (message, properties or exception), and checks that application and EF command events really went through the sink (positive controls).

## Tests

`tests/Ams.Api.IntegrationTests/Privacy/`: `PersonalDataExportTests` (contents per module, secrets absent, other accounts absent, guardian data, valid PDF, audit, 401/400, rate limit), `DeletionRequestTests` (recorded, encrypted reason, audit, board and member mails through a recording `IEmailService`, duplicates, board list/detail/resolve, roles), `ErasureTests` (anonymised fields, sessions gone, payments kept with personal fields detached, consents/periods/mail/Stripe payloads, bounce records of every address of the person, audit kept, `recent_auth`, confirmation, self and active-membership guards, idempotence), `RetentionJobTests` (5-year rule idempotent with exclusions, dry run, flags off by default, inactive warning then erasure after grace, e-mail log), `AdminDataAccessTests`, `SensitiveLogsTests`. Unit tests: `PrivacyTests` in `Ams.Membership.Tests`.

## Open questions (legal retention, for the advisor)

**Board decisions of 2026-12-12** (answers below marked _Board_; the advisor validates them): NIF mandatory for every adult member and every guardian; erasure on request removes everything of the account except the audit log, where the sensitive values that must be kept are stored **encrypted** (decrypted only when the board looks them up or an auditor asks: later task); anything kept for a legal reason is kept **at most 6 years** and then deleted; a guardian declaration plus the guardian's NIF is enough; a simple cookie banner is added anyway; the fee is VAT-exempt; no 14-day withdrawal for now; voice in the assembly from 14, voice and vote from 18; retention terms proposed in question 4 confirmed.

**Advisor answer of 2026-12-14:** every board decision is confirmed (lawful basis, NIF, guardian declaration, encrypted legal record, 6-year cap, retention terms, cookie notice, VAT exemption, voting ages, Telegram and photo texts, Stripe transfers) **except the withdrawal right**, which must be granted (question 12). No DPO is required; no data may go to the AES or the WCA without a specific consent; contact mails are kept until answered, 6 years if they hold commercial or tax data; backups only need to be stated in the policy; bounce records 365 days are fine. Still unanswered: question 11 (DPAs, Stripe's role, Google transfer framework), the 6-year audit log for board staff, and the fee-terms questions (price-change notice, non-payment wording).

1. **How long must payment rows be kept with the payer's identity?** Today the payer name/NIF are removed together with the account (5 years after the last period, or on request). If the law (accounting 6 years, tax 4-5 years, associations' books) needs the payer identity for longer, raise `ExMembers:Years` for payments only or keep a minimal ledger identity; also decide whether erasure on request may drop the payer identity before that term. _Board:_ at most 6 years; on erasure the payer identity survives only in the encrypted legal record. **Implemented (B9).** Advisor to validate.
2. **Does an erasure request override fiscal retention?** The implementation keeps the payment amounts and receipt numbers and detaches personal fields; the advisor must confirm this satisfies art. 17(3)(b) GDPR for the association. _Board:_ erase everything except the audit log (encrypted copy of what must be kept, 6 years max). Advisor to validate.
3. **Consents after erasure**: kept without IP hash as proof of lawful processing; confirm. _Board:_ deleted with the account; the proof lives in the audit log. Advisor to validate.
4. **Inactive accounts: 2 years and a 30-day warning** and **logs 90 days** are not confirmed by the board (flags off). **Resolved (board 2026-12-12): confirmed;** switch the flags on and cap server logs at 90 days (pending).
5. **`stripe_events` raw payloads and Hangfire history**: no age-based purge yet; propose 90 days for processed events.
6. **Stripe customer deletion** on erasure is manual (user-side).
7. **Audit log** keeps the board's e-mail and IPs forever (append-only): confirm that is acceptable or define a purge procedure run by the database owner. _Board:_ purge after 6 years; sensitive values encrypted. **Implemented (B9, `audit-retention`).**
8. **Backups** (30 days) still contain erased data until they rotate: state it in the privacy policy. **Advisor 2026-12-14: stating it is enough** (done).
9. **Guardian accounts (phase 1)**: when guardianships exist, decide whether the guardian's own export includes the ward's data.
10. **Legal basis of membership data (B7)**: the forms ask a mandatory `data_processing` consent to join; the drafts present the basis as the membership relationship (art. 6.1.b) and legal obligation (6.1.c), with consent only for the optional items. **Decided by the board 2026-12-12:** it becomes an information notice ("He leído la información…"); the type and its records stay (proof of information). Advisor: only proofread the wording.
11. **Processors and transfers (B7)**: confirm the DPAs with AWS (Lightsail, eu-south-2), Stripe (processor or independent controller for payments) and Google Workspace, and the transfer framework for Stripe and Google (_Board:_ Stripe handles its own transfers; **advisor 2026-12-14: confirmed for Stripe**; Google still open). The Gmail transport is live since C5 (2026-12-11); bounce records (365 days) are now listed in the privacy policy.
12. **Withdrawal right (Q-013)**: the fee terms draft grants a 14-day withdrawal as the safest reading; confirm whether it applies to an association membership and any exception. _Board:_ no withdrawal for now. **Advisor 2026-12-14: not lawful**, art. 103 TRLGDCU has no exception for associations. **Resolved:** 14 calendar days after each payment (join and renewal, the safest reading), whole fee refunded, model form in the fee terms, reminder in the welcome and renewal-receipt mails; the board refunds in Stripe and terminates immediately in the panel.
13. **Guardian authorisation (Q-015)**: for under-14s the person using the account is taken as the guardian and declares it in the `data_processing` consent text; confirm that is enough, or whether the AMS needs another check. **Resolved (board 2026-12-12):** the declaration plus the guardian's NIF (now mandatory) is enough.
14. **Cookies (B7)**: confirm that `__Host-ams`, `__Host-ams-csrf`, `__Host-ams-device` (1 year, new-device alert) and `__Host-ams-admin` are all strictly necessary (art. 22.2 LSSI-CE) so that no banner is needed; `sessionStorage` is described as non-cookie storage. **Resolved (board 2026-12-12):** a simple information notice is shown anyway (B11, done).
16. **League history after an erasure (phase 2)**: **decided by the board on 2026-12-31**: league data is kept in every season (public WCA data; removing it would leave gaps in the history). See [league](league.md#erasure) (D-084).

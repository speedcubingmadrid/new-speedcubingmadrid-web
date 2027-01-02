# Data model

One PostgreSQL 17 database, **one schema per module**, no foreign keys across schemas (only ids). See [architecture](architecture.md) for the module rules.

## Schemas

| Schema | Owner module | Tables today |
| --- | --- | --- |
| `identity` | Identity | `accounts`, `credentials`, `sessions`, `external_logins`, `guardianships`, `email_tokens`, `known_devices`, `account_roles`, `recovery_codes`, `wca_conflicts`, `duplicate_dismissals`, `outbox_messages`, `__ef_migrations_history` (see below) |
| `membership` | Membership | `members`, `consents`, `membership_periods`, `subscriptions`, `payments`, `stripe_events`, `deletion_requests`, `retention_notices`, `group_sync_addresses`, `group_sync_runs`, `outbox_messages`, `__ef_migrations_history` (see below) |
| `content` | Content | `galleries`, `gallery_photos` ([galleries](galleries.md#data)), `outbox_messages`, `__ef_migrations_history` |
| `messaging` | Messaging | `email_log` (+ `scrubbed_at`), `email_bounces`, `outbox_messages`, `__ef_migrations_history` (see below) |
| `competitions` | Competitions | `competitions`, `results_snapshots`, `outbox_messages`, `__ef_migrations_history` (see below) |
| `audit` | Audit | `audit_log`, `legal_records`, `alert_state`, `__ef_migrations_history` |
| `league` | League | `seasons`, `season_competitions`, `participants`, `sor_ams_snapshots`, `max_rankings_snapshots`, `competition_results`, `standings`, `manual_adjustments`, `opt_outs`, `person_ranks`, `jobs`, `family_requests`, `removed_competitions`, `wca_reminders`, `competition_reminders`, `wca_matches`, `__ef_migrations_history` (no outbox; see [league.md](league.md#data)) |
| `hangfire` | Hangfire.PostgreSql | managed by Hangfire (created on first start) |

## Conventions

- `UseSnakeCaseNamingConvention()` (EFCore.NamingConventions): tables and columns in `snake_case`.
- `HasDefaultSchema(<schema>)` in every `DbContext`; history table `<schema>.__ef_migrations_history`.
- Timestamps are UTC `timestamptz` (`DateTimeOffset`, never `DateTime`). Time comes from an injected `TimeProvider`.
- Explicit `HasMaxLength` on strings; `xmin` as concurrency token where rows are edited concurrently; no lazy loading.
- Sensitive columns (`nif`, `birth_date`, `guardian_*`, `phone`, `totp_secret`) are encrypted with `HasEncryptedConversion(provider, purpose)` (ASP.NET Data Protection, one purpose per column, e.g. `Ams.Identity.accounts.birth_date`). Encrypted columns cannot be filtered in SQL (Q-002) and need a generous `HasMaxLength` (cipher text is about 3x the plain text plus ~100 characters). The key ring is persisted outside the database (`DataProtection:KeysPath`), see [configuration](configuration.md).

## `<schema>.outbox_messages`

Present in every module that publishes events (D-005).

| Column | Type | Notes |
| --- | --- | --- |
| `id` | uuid PK | v7 |
| `type` | varchar(500) | `Namespace.EventType, AssemblyName` |
| `payload` | jsonb | event serialized with System.Text.Json |
| `occurred_at` | timestamptz | from the event (TimeProvider) |
| `processed_at` | timestamptz null | set when published |
| `attempts` | int | failed attempts |
| `error` | varchar(2000) null | last error message |
| `dead_lettered` | bool | true after `Outbox:MaxAttempts` failures |

Partial index `ix_outbox_messages_pending` on `occurred_at` where `processed_at IS NULL AND NOT dead_lettered`.

## `audit.legal_records`

| Column | Type | Notes |
| --- | --- | --- |
| `id` | uuid | v7 |
| `entity`, `entity_id` | varchar(100) | e.g. `account` + the account id (index) |
| `kind` | varchar(100) | `erased_account` |
| `payload` | text | JSON snapshot, **encrypted** (Data Protection) |
| `created_at` | timestamptz | |
| `keep_until` | timestamptz | deleted by `audit-retention` after it (index) |

## `audit.audit_log`

Append-only (D-007). See [auditing and logging](auditing-and-logging.md).

| Column | Type | Notes |
| --- | --- | --- |
| `id` | bigint identity always | |
| `occurred_at` | timestamptz | |
| `action` | varchar(100) | dotted name, `sensitive.view` for sensitive reads |
| `entity` | varchar(100) | |
| `entity_id` | varchar(100) null | |
| `actor_id` | uuid null | authenticated account |
| `acting_as_id` | uuid null | account acted on behalf of |
| `ip_address` | varchar(45) null | |
| `user_agent` | varchar(400) null | |
| `data` | jsonb null | non-sensitive context |

Indexes: `occurred_at`, `(entity, entity_id)`, `actor_id`. Triggers `audit_log_no_update_delete` (rows) and `audit_log_no_truncate` (statement) call `audit.forbid_audit_log_change()`, which raises SQLSTATE `23000`, except a `DELETE` of a row older than 6 years in a transaction that set `ams.audit_purge = 'on'` (the `audit-retention` job). The database owner could still drop the trigger; restricting the application role's privileges is an infrastructure hardening item.

## `identity` schema

One `accounts` row per person; sign-in methods hang off it (D-009: consents and guardian data live in `membership`). Foreign keys exist **inside** the schema only. Entities are `internal` (`src/Modules/Ams.Identity/Infrastructure/Entities.cs`); details and rules in [identity](identity.md).

```mermaid
erDiagram
    accounts ||--o| credentials : "has (unique account_id)"
    accounts ||--o{ sessions : has
    credentials ||--o{ sessions : "created by"
    accounts ||--o{ external_logins : has
    accounts ||--o{ email_tokens : has
    accounts ||--o{ known_devices : has
    accounts ||--o{ account_roles : has
    accounts ||--o{ guardianships : "guardian_account_id"
    accounts ||--o{ guardianships : "ward_account_id"
    accounts {
        uuid id PK
        varchar username UK "fixed, 3-30 [a-z0-9._]"
        varchar first_name
        varchar last_name
        varchar birth_date "ENCRYPTED, null until profile complete"
        varchar contact_email
        varchar wca_id UK "partial unique, null allowed"
        int wca_user_id UK "partial unique, set when a WCA account is linked"
        varchar wca_name "name on the linked WCA account"
        timestamptz wca_not_yet_at "Todavía no he competido"
        varchar country
        varchar avatar_url
        uuid last_acting_account_id
        boolean has_children "Tengo hijos"
        timestamptz created_at
        timestamptz deleted_at
    }
    credentials {
        uuid id PK
        uuid account_id UK
        varchar login_email UK "lower-case"
        varchar normalized_login_email UK
        bool email_confirmed
        text password_hash "null for WCA-only"
        varchar security_stamp
        varchar concurrency_stamp
        bool two_factor_enabled
        timestamptz lockout_end
        bool lockout_enabled
        int access_failed_count
        varchar totp_secret "ENCRYPTED"
        timestamptz created_at
    }
    sessions {
        uuid id PK
        uuid account_id FK
        uuid credential_id FK
        timestamptz created_at
        timestamptz last_seen_at
        varchar ip_hash
        varchar user_agent
        varchar device_id
        uuid acting_as_account_id "child account the guardian acts on"
        varchar device_id
        timestamptz revoked_at
    }
    external_logins {
        uuid id PK
        uuid account_id FK
        varchar provider "wca"
        bool had_password "password before the link: can be unlinked"
        varchar provider_key
    }
    guardianships {
        uuid id PK
        uuid guardian_account_id FK
        uuid ward_account_id FK
        varchar status "active, ended (invited unused)"
        timestamptz since
        timestamptz until
        uuid added_by
        varchar ended_reason
    }
    email_tokens {
        uuid id PK
        uuid account_id FK
        varchar purpose "confirm_email, reset_password, change_email, guardian_invite, ward_access, ..."
        varchar token_hash UK "SHA-256 hex"
        varchar new_email
        timestamptz expires_at
        timestamptz used_at
    }
    account_roles {
        uuid id PK
        uuid account_id FK
        varchar role "board, content_editor"
        timestamptz granted_at
        varchar granted_by_email
        varchar source "manual, admin_login"
    }
    known_devices {
        uuid id PK
        uuid account_id FK
        varchar device_id
        varchar user_agent
        timestamptz first_seen_at
        timestamptz last_seen_at
    }
```

Constraints worth knowing:

- `accounts.username` unique (`ix_accounts_username`) plus check `^[a-z0-9._]{3,30}$`; `accounts.wca_id` unique **partial** index (`WHERE wca_id IS NOT NULL`); `accounts.wca_user_id` unique partial index `ix_accounts_wca_user_id` (migration `AddWcaAccountLink`, which also adds `wca_not_yet_at`); `accounts.wca_name` and `external_logins.had_password` come from `AddWcaNameAndUnlink`; `BackfillWcaHadPassword` sets `had_password` for links made before it (data only).
- `credentials`: unique `login_email`, unique `normalized_login_email`, unique `account_id`; check `login_email = lower(login_email)`; FK to `accounts` with `RESTRICT`.
- `external_logins`: unique `(provider, provider_key)` and `(account_id, provider)`. `guardianships`: unique `(guardian, ward)` while `status <> 'ended'`. `known_devices`: unique `(account_id, device_id)`. `email_tokens`: unique `token_hash`.
- `sessions`, `external_logins`, `email_tokens`, `known_devices`, `recovery_codes` cascade on account delete; `guardianships` and `credentials` do not (restrict).
- `recovery_codes` (M5, 2FA): `account_id`, `code_hash` (SHA-256 of the normalised recovery code; unique per account), `created_at`, `used_at`. `credentials` also gained `totp_last_step` (bigint, last accepted TOTP step). See [identity.md](identity.md#two-step-verification-m5-totp).
- Encrypted columns (`accounts.birth_date`, `credentials.totp_secret`) hold Data Protection cipher text; purposes `Ams.Identity.accounts.birth_date` and `Ams.Identity.credentials.totp_secret`. `guardianships` is used since phase 1b ([guardianships](guardianships.md)); invitations to it are `email_tokens` rows (`guardian_invite`, `ward_access`). `sessions.acting_as_account_id` (migration `AddGuardianshipActingAs`, `ON DELETE SET NULL`) holds the child account a guardian is acting on. `external_logins` holds `(wca, <WCA user id>)` rows of accounts that sign in with the WCA ([wca-account](wca-account.md)); `credentials.password_hash` is null for them.
- `account_roles`: unique `(account_id, role)`, checks on `role` (`board`, `content_editor`) and `source` (`manual`, `admin_login`), cascade on account delete (migration `AddAccountRoles`). Web roles only drive the "Admin" button of the public site; admin authorisation is the separate admin session ([admin-auth.md](admin-auth.md#web-roles-vs-admin-session)).
- `wca_conflicts` (panel home, migration `AddAdminPendings`): `id`, `kind` (`signup`, `link`, `mismatch`, `nightly`), `wca_id`, `owner_account_id`, `attempted_account_id` (null for a WCA sign-up), `created_at`, `reviewed_at`, `reviewed_by_email`. Written by `WcaAccountService.ReportConflictAsync` with plain SQL (`INSERT ... WHERE NOT EXISTS` an identical unreviewed row, so the nightly job does not repeat it). FKs cascade to `accounts`.
- `duplicate_dismissals` (panel home): PK `(account_a, account_b)` with `account_a` the smaller id, `dismissed_at`, `dismissed_by_email`; FKs cascade to `accounts`.
- There are no ASP.NET Identity role, claim, user-login or user-token tables: staff authorisation comes from the admin session (Google groups with M2.9).

## `messaging` schema

`email_log` (migration `AddEmailLog`): the persistent e-mail queue and send log. Details and lifecycle in [messaging.md](messaging.md).

`email_bounces` (migration `AddEmailBounces`): failed recipients read from bounce notices (`id`, `gmail_message_id` indexed, `recipient` encrypted and nullable, `status`, `permanent`, `bounced_at`, `created_at` indexed). See [messaging.md](messaging.md#gmail-transport-and-bounces).

| Column | Type | Notes |
| --- | --- | --- |
| `id` | uuid PK | Version 7. |
| `template`, `category` | varchar(200), varchar(50) | E.g. `identity/reset-password`, `security`. |
| `account_id` | uuid null | No FK; indexed. |
| `recipients`, `subject`, `reply_to`, `model_json` | text | Encrypted (purposes `Ams.Messaging.email_log.<column>`); subject, reply_to and model are emptied once the mail is sent. |
| `status` | varchar(20) | Check: `queued`, `sent`, `failed`, `skipped`. |
| `attempts` | int | |
| `last_error` | varchar(200) null | Exception type name only. |
| `deduplication_key` | varchar(200) null | Unique index where not null. |
| `created_at`, `sent_at` | timestamptz | `sent_at` null until sent; `created_at` indexed. |

## `competitions.competitions`

Local mirror of WCA competitions (migration `AddCompetitionsTable`). Written only by the sync job, see [wca-integration](wca-integration.md).

| Column | Type | Notes |
| --- | --- | --- |
| `wca_id` | varchar(64) PK | WCA competition id, e.g. `MadridOpen2027` |
| `name`, `city` | varchar(200) | `city` is the WCA string (`Town, Province` or just `Madrid`) |
| `country_iso2` | char(2) | |
| `start_date`, `end_date` | date | local dates; index `ix_competitions_start_date` on `start_date` |
| `announced_at` | timestamptz null | from the WCA |
| `cancelled_at` | timestamptz null | set = hidden from listings, row kept |
| `is_madrid` | bool | computed by `MadridDetector` at every sync (Q-010) |
| `url` | varchar(500) null | WCA competition URL |
| `raw` | jsonb | WCA payload without delegates/organizers (no personal emails) |
| `first_seen_at`, `last_synced_at` | timestamptz | |

## `competitions.results_snapshots`

Official results of a competition as fetched from the WCA for the League (phase 2). One row per fetch, never updated:
`id`, `competition_wca_id`, `source` (`results`), `payload` (jsonb: rounds with event, round type, round order and the
places as WCA ID + position; no names or times), `result_count`, `fetched_at`. Index on (`competition_wca_id`, `fetched_at`).
The League keeps the id of the snapshot each processing used.

## `membership` schema

Profile data of an account and its consent history (D-009: Membership owns them; Identity never depends on Membership). No foreign key to `identity.accounts` (only the id). Entities are `internal` (`src/Modules/Ams.Membership/Infrastructure/Entities.cs`); API, rules and endpoints in [membership](membership.md).

```mermaid
erDiagram
    members {
        uuid account_id PK "id of identity.accounts, no FK"
        varchar nif "ENCRYPTED, null"
        varchar phone "ENCRYPTED, null"
        varchar guardian_name "ENCRYPTED, null"
        varchar guardian_nif "ENCRYPTED, null"
        varchar guardian_email "ENCRYPTED, null"
        varchar guardian_phone "ENCRYPTED, null"
        timestamptz guardian_kept_at "member chose keep at 18"
        date historical_since "board-editable, M3"
        varchar level "socio or fundador, M3"
        varchar source "stripe, manual or migrated, M3"
        timestamptz created_at
        timestamptz updated_at
    }
    consents {
        uuid id PK "v7"
        uuid account_id "subject, no FK"
        varchar type "data_processing, telegram, photos, publish_data, newsletter"
        boolean granted
        varchar text_version "v1"
        uuid given_by_account_id "who pressed the button"
        boolean given_by_guardian "subject was under 14"
        timestamptz given_at
        varchar ip_hash "SHA-256 of the IP, null"
    }
```

- `consents` is **append-only**: a database trigger (same pattern as `audit.audit_log`) rejects `UPDATE`, `DELETE` and `TRUNCATE`. The current state of a type is the newest row. Exception: the account erasure, in a transaction with `SET LOCAL ams.erasure = 'on'`, may delete rows and clear `ip_hash` (migration `AllowConsentErasure`, board decision 2026-12-12).
- Encrypted columns use Data Protection purposes `Ams.Membership.members.<column>`; SQL cannot filter them (Q-002).
- `members` rows are created lazily on the first profile or guardian write. `level`, `source`, `historical_since` and the M3 additions listed in the billing section below are written by the payments flow. Deviation from the spec column list: `guardian_hidden_at` is replaced by `guardian_kept_at` (the "hidden" state at 18 is derived from the age; only the keep choice is stored) and `phone` is added (the spec encrypts it).
- Index `ix_consents_account_id_type_given_at`; check constraint on `consents.type`.

### Membership billing tables (M3.2)

Migration `AddBillingTables`. Entities in `src/Modules/Ams.Membership/Infrastructure/BillingEntities.cs`. No foreign keys, not even inside the schema (ids only, so a payment row can be corrected without cascades). Rules that use them: [membership](membership.md#periods-states-and-reminders-m32-and-m33); Stripe side: [stripe](stripe.md).

```mermaid
erDiagram
    members ||--o{ membership_periods : "account_id (no FK)"
    members ||--o{ subscriptions : "account_id (no FK)"
    members ||--o{ payments : "account_id (no FK)"
    payments ||--o| membership_periods : "payment_id (no FK)"
    members {
        uuid account_id PK
        varchar stripe_customer_id UK "partial unique, reused by every checkout"
        varchar historical_since_reason "board, with historical_since"
        varchar checkout_session_id "last checkout opened"
        timestamptz checkout_started_at
        timestamptz checkout_reminder_24h_sent_at
        timestamptz checkout_reminder_7d_sent_at
    }
    membership_periods {
        uuid id PK "v7"
        uuid account_id
        timestamptz starts_at "UK with account_id"
        timestamptz ends_at "exclusive, check ends_at > starts_at"
        varchar cause "join, renewal, manual, migrated"
        uuid payment_id
        timestamptz closed_at "set by expiry job or board"
        varchar end_cause "expired, cancelled, terminated"
        varchar end_reason "board text"
        timestamptz renewal_reminder_sent_at
        timestamptz created_at
        xid xmin "concurrency token"
    }
    subscriptions {
        uuid id PK "v7"
        uuid account_id
        varchar stripe_customer_id
        varchar stripe_subscription_id UK
        varchar status "Stripe status, checked"
        bool cancel_at_period_end
        timestamptz current_period_end "from subscription items"
        timestamptz ended_at
        timestamptz last_payment_failed_at
        timestamptz created_at
        timestamptz updated_at
        xid xmin "concurrency token"
    }
    payments {
        uuid id PK "v7"
        uuid account_id "the member"
        uuid paid_by_account_id "guardian, if they paid"
        varchar kind "membership, donation"
        varchar source "stripe, manual"
        varchar method "manual only: cash, transfer, bizum"
        varchar stripe_invoice_id UK
        varchar stripe_charge_id UK
        varchar stripe_payment_intent_id
        varchar stripe_balance_transaction_id
        varchar receipt_number
        varchar receipt_url
        numeric amount_gross "EUR, 2 decimals"
        numeric stripe_fee
        numeric amount_net
        char currency "eur"
        numeric tax_rate "percent, null if none"
        numeric tax_amount
        numeric refunded_amount "0 to amount_gross"
        timestamptz refunded_at "last refund, nullable"
        varchar payer_name
        varchar payer_nif "ENCRYPTED"
        timestamptz paid_at
        varchar status "paid, partially_refunded, refunded, failed"
        uuid recorded_by_account_id "board, manual only"
    }
    stripe_events {
        varchar id PK "Stripe event id"
        varchar type
        jsonb payload "raw body"
        timestamptz received_at
        timestamptz processed_at
        varchar error
    }
```

- **Unique:** `stripe_events.id` (PK), `payments.stripe_invoice_id`, `payments.stripe_charge_id` (several NULLs are fine, so manual payments carry none), `subscriptions.stripe_subscription_id`, `membership_periods (account_id, starts_at)`, partial `members.stripe_customer_id`.
- **Checks:** period `ends_at > starts_at` and the value lists of `cause`/`end_cause`; subscription `status` is a Stripe status; payment `kind`, `source`, `status`, non-negative amounts with `refunded_amount <= amount_gross`, and a Stripe payment of kind membership must carry its invoice id.
- **Indexes for jobs:** partial `ix_membership_periods_open_ends_at` (open periods by end date, expiry job), partial `ix_stripe_events_unprocessed` (retry of unprocessed events), `(account_id, ends_at)` and `(account_id, paid_at)`.
- **Encryption:** `payments.payer_nif` with purpose `Ams.Membership.payments.payer_nif` (same converter as `members`).
- **Money:** euros as `numeric(12,2)` (Stripe cents divided by 100 in the handler); `currency` is `char(3)` lower case. Spec ambiguity: the spec does not give types; decimals keep accounting exports simple.
- **Concurrency:** `xmin` on `membership_periods` and `subscriptions` (webhook handlers and the board can touch the same row).
- **Deviations from the spec table:** `membership_periods.cause` describes how a period started (the spec list mixed starts and ends) and `closed_at`/`end_cause`/`end_reason` describe how it ended; `members` gets `stripe_customer_id` (one Stripe customer per account is reused), `historical_since_reason`, and the open-checkout columns the abandoned-payment reminder needs (the spec lists the reminder but no place to remember the checkout); `payments` adds `source`, `method`, `stripe_payment_intent_id`, `stripe_balance_transaction_id`, `receipt_url`, `currency`, `recorded_by_account_id`, `updated_at`; `subscriptions` adds `cancel_at_period_end`, `ended_at`, `last_payment_failed_at`.

### Privacy tables (M5)

Migration `AddPrivacyTables` (Membership) and `AddEmailLogScrubbedAt` (Messaging). Rules and flows in [data-protection](data-protection.md).

| Table / column | Notes |
| --- | --- |
| `membership.deletion_requests` | `id`, `account_id` (no FK), `requested_at`, `reason` (**encrypted**, purpose `Ams.Membership.deletion_requests.reason`), `status` (`open`, `handled`), `handled_at`, `handled_by_email`, `outcome` (`erased`, `rejected`, `handled`), `handled_note`. Partial unique index `ux_deletion_requests_open_per_account` (one open request per account). |
| `membership.retention_notices` | `id`, `account_id`, `kind` (`inactive_account` warning sent, `erased` marker), `notified_at`. Unique `(account_id, kind)`. Ids and dates only. |
| `messaging.email_log.scrubbed_at` | Set when the personal columns were blanked by an erasure or by the 90-day rule; null otherwise. |

## Migrations

Each module has its own migrations in `src/Modules/Ams.<Module>/Infrastructure/Migrations`. `dotnet-ef` is a local tool (`.config/dotnet-tools.json`):

```powershell
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = "Development"   # gives the design-time host a connection string; no DB access is needed to add a migration
dotnet ef migrations add AddSomething `
  -p src/Modules/Ams.Membership -s src/Ams.Api `
  -c MembershipDbContext -o Infrastructure/Migrations
```

- Build first (or drop `--no-build`). Always pass `-c`: the startup project registers several contexts.
- Review the generated code. Hand-written SQL (triggers, data fixes) goes in `migrationBuilder.Sql(...)` and needs a matching `Down`.
- The folder is treated as generated code by analyzers (`src/Modules/.editorconfig`).
- Migrations run automatically at startup (`MigrationRunner`, advisory lock, fail fast). Never edit a migration that has been deployed; add a new one.
- To undo an unapplied migration: `dotnet ef migrations remove -p ... -s ... -c ...`.
- Add the new schema/table to `tests/Ams.Api.IntegrationTests/MigrationsTests.cs`.

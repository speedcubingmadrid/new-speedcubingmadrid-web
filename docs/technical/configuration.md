# Configuration

Configuration comes from `appsettings.json`, `appsettings.{Environment}.json`, then **environment variables** (highest priority). In an environment variable, `:` becomes `__` (double underscore): `App:Mode` is `App__Mode`. Secrets live only in environment variables / `.env` / GitHub Secrets, never in the repository.

Related: [architecture](architecture.md) · [auditing and logging](auditing-and-logging.md)

## Application

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `App:Mode` / `App__Mode` | `Staging` | `Staging` or `Production`. Validated at startup. Staging restricts outgoing mail to the allow list. |
| `App:CommitSha` / `App__CommitSha` | `unknown` | Commit the running images were built from. `docker-compose.yml` sets it to `IMAGE_TAG`; shown by `GET /api/system/info` and checked by the deploy. |
| `ConnectionStrings:Default` / `ConnectionStrings__Default` | none (Development: local `ams` database) | Npgsql connection string, required. Used by every module, the migration runner, Hangfire and `/health/ready`. |
| `DataProtection:KeysPath` / `DataProtection__KeysPath` | unset in Development (framework default location); compose sets `/keys/dataprotection` | Directory for the Data Protection key ring (field encryption). Must be a persistent volume outside the database and backed up separately; losing it makes encrypted columns unreadable. **Required outside Development**: `ModeGuard` refuses to start without it. |
| `App:PublicBaseUrl` / `App__PublicBaseUrl` | `https://localhost` | Public origin of the website; used to build the links in account e-mails (`/confirmar-correo`, `/recuperar`, `/acceder`). Set it per environment. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` enables OpenAPI and the dev `appsettings`. |

## ModeGuard (Stripe)

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Stripe:SecretKey` / `Stripe__SecretKey` | unset | Also inspected by `ModeGuard` in the host. Startup aborts if `App:Mode=Staging` and the key contains `_live_`, or `App:Mode=Production` and it contains `_test_`. |
| `Stripe:PublishableKey` / `Stripe__PublishableKey` | unset | Same check. |

## Stripe

Bound to `StripeOptions` (`Ams.Stripe`), validated at startup. Details: [stripe](stripe.md).

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Stripe:SecretKey` / `Stripe__SecretKey` | unset | `sk_test_...` / `rk_test_...` (live only with `App:Mode=Production`; a live key in any other mode aborts startup). Unset is accepted at startup, but every Stripe call then fails with `StripeNotConfiguredException`. |
| `Stripe:WebhookSecret` / `Stripe__WebhookSecret` | unset | `whsec_...` signing secret of the webhook endpoint (or of `stripe listen`). Needed to accept webhooks (M3.5). |
| `Stripe:PriceLookupKey` / `Stripe__PriceLookupKey` | `membership_yearly` | Lookup key of the yearly membership price. |
| `Stripe:PortalReturnUrl` / `Stripe__PortalReturnUrl` | unset | Absolute URL the Customer Portal returns to (e.g. `https://<host>/cuenta/socio`). Validated when set. |
| `Stripe:WebhookToleranceSeconds` / `Stripe__WebhookToleranceSeconds` | `300` | Maximum age of a webhook signature timestamp (1 to 3600). |
| `Stripe:MaxNetworkRetries` / `Stripe__MaxNetworkRetries` | `2` | SDK retries on network errors and 409/429/5xx. |

## WCA sign-in

`Wca:OAuth:ClientId`, `ClientSecret` (secret), `AuthorizeUrl`, `TokenUrl`, `MeUrl`, `Simulator` (env `Wca__OAuth__*`): see [wca-integration](wca-integration.md#oauth-sign-in-with-the-wca). Without a client id (and without the simulator) the WCA sign-in is off. `Wca__OAuth__Simulator=true` aborts startup when `App:Mode=Production`.

## HTTP host

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `ForwardedHeaders:TrustedNetworks` / `ForwardedHeaders__TrustedNetworks` | `172.16.0.0/12` | Comma-separated CIDRs of the reverse proxy network (Docker). `X-Forwarded-For/Proto` are honoured only from these and loopback. |
| `OpenApi:Enabled` / `OpenApi__Enabled` | `false` (true in Development) | Serve `/openapi/v1.json` outside Development (e.g. in CI). |
| `AllowedHosts` | `*` | Standard ASP.NET host filtering. |

## Logging

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Serilog:MinimumLevel:Default` / `Serilog__MinimumLevel__Default` | `Information` | Standard Serilog.Settings.Configuration keys (levels, `Override`). Output is always compact JSON on stdout. |

## Background work

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Hangfire:Enabled` / `Hangfire__Enabled` | `true` | `false` disables storage, servers and dashboard (used by tests). E-mails are then sent inline by `EnqueueAsync` (see [messaging.md](messaging.md)). |
| `Outbox:PollInterval` / `Outbox__PollInterval` | `00:00:02` | Time between outbox polls (`TimeSpan`). |
| `Outbox:BatchSize` / `Outbox__BatchSize` | `20` | Messages locked per store per batch. |
| `Outbox:MaxAttempts` / `Outbox__MaxAttempts` | `5` | Failed attempts before a message is dead-lettered. |

Hangfire worker counts are fixed in code: `default` queue 5, `heavy` queue 1.

## Mail

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Mail:Transport` / `Mail__Transport` | `File` | `File` (writes `.txt` files), `Smtp` (Mailpit/plain SMTP, development) or `Gmail` (Gmail API with the service account; staging and production; also enables the hourly bounce reader). |
| `Mail:From` / `Mail__From` | `no-reply@speedcubingmadrid.org` | Sender address. With Gmail it must be the Workspace user the service account impersonates (its mailbox receives the bounces). |
| `Mail:FromName` / `Mail__FromName` | `Asociación Madrileña de Speedcubing` | Display name of the sender. |
| `Mail:DefaultReplyTo` / `Mail__DefaultReplyTo` | `notificaciones-web@speedcubingmadrid.org` | `Reply-To` of mails that set none (all but the contact form). Empty = no header. |
| `Mail:FileDirectory` / `Mail__FileDirectory` | `<temp>/ams-mail` | Output directory of the File transport. |
| `Mail:SmtpHost` / `Mail__SmtpHost` | `localhost` | SMTP transport host. |
| `Mail:SmtpPort` / `Mail__SmtpPort` | `1025` | SMTP transport port. |
| `Mail:AllowList` / `Mail__AllowList` | empty | Comma-separated addresses or `@domain` entries that may receive mail **when `App:Mode=Staging`**; all other recipients are dropped (and logged). Empty = nobody. Ignored in Production. |

## Alerts

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Alerts:BoardEmail` / `Alerts__BoardEmail` | empty | Recipient of operational alerts. Empty = alerts are only logged. |
| `Membership:BoardEmail` / `Membership__BoardEmail` | empty | Recipient of the board's daily membership summary (reminders job, 04:30). Empty = the summary is skipped and a warning is logged. |
| `Reports:VatRatePercent` / `Reports__VatRatePercent` | `0` | VAT rate (percent) the VAT report applies to payments without a Stripe tax rate. 0 = VAT-exempt fee (board, 2026-12-12); change only with treasury/the accountant. |
| `Alerts:ServerErrors:Threshold` | `5` | 5xx responses inside the window that trigger an alert. |
| `Alerts:ServerErrors:Window` | `00:01:00` | Sliding window. |
| `Alerts:ServerErrors:Throttle` | `00:30:00` | Minimum time between two 5xx alerts. |
| `Security:AlertEmail` / `Security__AlertEmail` | empty | Recipient of the security digest and the monthly access review. Empty falls back to `Membership:BoardEmail`, then `Alerts:BoardEmail`; all empty = only logged. |
| `Security:FailedLoginThreshold` | `10` | Failed sign-ins since the last processed audit row that count as a spike. |
| `Security:QuietPeriod` | `00:30:00` | Minimum time between two security digests; events in between join the next one. |
| `Security:InitialLookback` | `00:15:00` | First run only: how far back the digest looks. |
| `Security:MaxRowsPerRun` / `Security:MaxLinesPerCategory` | `1000` / `15` | Rows read per run / detail lines per category in the mail. |
| `Alerts:Memory:Enabled` | `true` | `MemoryWatchdog` (Linux only; does nothing on Windows or without `/proc/meminfo`). |
| `Alerts:Memory:ThresholdPercent` | `80` | Used memory percentage. |
| `Alerts:Memory:Duration` | `00:10:00` | Time above the threshold before alerting. |
| `Alerts:Memory:PollInterval` | `00:00:30` | Sampling period. |
| `Alerts:Memory:Throttle` | `01:00:00` | Minimum time between two memory alerts. |

(Replace `:` with `__` for environment variables, e.g. `Alerts__ServerErrors__Threshold`.)

## Privacy and retention

See [data-protection](data-protection.md). Defaults follow D-055.

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Privacy:ExportPerHour` | `5` | "Mis datos" exports per account per hour (429 above). |
| `Privacy:Retention:ExMembers:Enabled` | `true` | Anonymise ex-members N years after their last period ended (confirmed by the board). |
| `Privacy:Retention:ExMembers:Years` / `MaxPerRun` | `5` / `100` | Years after the last period / accounts per daily run. |
| `Privacy:Retention:ExMembers:DryRun` | `true` | Only log how many would be anonymised. On by default (irreversible action, D-055); set `false` after reviewing a dry run. |
| `Privacy:Retention:InactiveAccounts:Enabled` | `true` | Warn and then erase non-member accounts with no activity (confirmed by the board 2026-12-12). |
| `Privacy:Retention:InactiveAccounts:Years` / `GraceDays` / `MaxPerRun` / `DryRun` | `2` / `30` / `100` / `true` | Inactivity, days between the warning mail and the erasure, cap per run, count only (on by default: set `false` after reviewing the first counts). |
| `Privacy:Retention:InactiveAccounts:DeactivateAfterYears` / `DeactivateGraceDays` | `1` / `30` | Non-member accounts this long without signing in get the deactivation notice; deactivated after the grace days (same `Enabled`, `DryRun` and `MaxPerRun`). |
| `Privacy:Retention:EmailLog:Enabled` | `true` | Blank addresses/subject/model of `email_log` rows older than `Days` (confirmed by the board 2026-12-12). |
| `Privacy:Retention:EmailLog:Days` / `BatchSize` / `DryRun` | `90` / `500` / `false` | Age, rows per daily run, count only. |

## Identity

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Identity:Hibp:Enabled` / `Identity__Hibp__Enabled` | `true` | Check new passwords against Have I Been Pwned (k-anonymity range API). Integration tests set it to `false`. |
| `Identity:Hibp:BaseUrl` / `Identity__Hibp__BaseUrl` | `https://api.pwnedpasswords.com` | Absolute base URL; the request is `{BaseUrl}/range/{first 5 SHA-1 hex}`. Validated at startup. |
| `Identity:Hibp:Timeout` / `Identity__Hibp__Timeout` | `00:00:02` | Per-check timeout (`TimeSpan`, must be positive). On timeout or error the check **fails open** (warning logged). |

| `Identity:RateLimits:AuthIpPerMinute` / `Identity__RateLimits__AuthIpPerMinute` | `20` | `auth-ip` policy: requests per minute per client IP on `/api/auth/*` and `/api/altcha/challenge`. |
| `Identity:RateLimits:ForgotPerHour` | `5` | `forgot` policy: `forgot-password` requests per hour per IP. |
| `Identity:RateLimits:AuthAccountPerMinute` | `10` | `auth-account` policy: password/e-mail changes per minute per account. |
| `Altcha:Enabled` / `Altcha__Enabled` | `true` | `false` makes ALTCHA verification accept anything (tests, offline development). |
| `Altcha:HmacKey` / `Altcha__HmacKey` | empty (random per process) | Secret used to sign challenges. **Set it in staging/production** (env var / `.env`); without it challenges stop validating after a restart. |
| `Altcha:MaxNumber` / `Altcha__MaxNumber` | `100000` | Difficulty: upper bound of the number the browser searches. |
| `Altcha:Expiry` / `Altcha__Expiry` | `00:05:00` | Challenge validity. |

Password length, lockout and hashing parameters are fixed in code, see [identity](identity.md#passwords-m23). Session cookie names and lifetimes (12 h sliding, 30 days with remember me) are fixed in code, see [identity](identity.md#sessions-and-cookies-m24).

## Contact form

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `Contact:To` / `Contact__To` | `notificaciones-web@speedcubingmadrid.org` | Recipient of `POST /api/contact` messages (the board's notifications group). The sender gets a copy and the message carries `Reply-To` = sender. See [contact](contact.md). |
| `Contact:RateLimitPerHour` / `Contact__RateLimitPerHour` | `5` | `contact` rate-limit policy: submissions per client IP per hour (fixed window). Integration tests raise it. |

## Members' documents

| Key / env var | Default | Meaning |
| --- | --- | --- |
| `MemberDocuments:Path` / `MemberDocuments__Path` | empty (`App_Data/member-documents` under the working directory) | Directory holding the members-only files and `manifest.json`. Containers set `/data/member-documents` (named volume `ams_member_docs`). Never a public or static folder. See [member-documents](member-documents.md). |

## Galleries

| Key | Default | Meaning |
| --- | --- | --- |
| `Galleries:Path` / `Galleries__Path` | `/data/galleries` | Directory of the WebP versions of the gallery photos (named volume `ams_galleries`). Not backed up: rebuilt from Drive. Never a public folder. |
| `Galleries:MaxFileBytes` | `41943040` (40 MB) | Larger Drive files are skipped and reported in the panel. |

## Development defaults

`appsettings.Development.json` points `ConnectionStrings:Default` to `localhost:5432` database `ams` with a throw-away development password (not a secret), uses the SMTP transport on `localhost:1025` (Mailpit) and enables OpenAPI. Override with environment variables when your local database differs.

## Tests

Integration tests start a PostgreSQL container (Testcontainers; Docker required) and configure the host through environment variables: `ConnectionStrings__Default`, `Hangfire__Enabled=false`, `App__Mode=Staging`, `Mail__Transport=File`, `Mail__FileDirectory`, `Outbox__PollInterval=00:00:00.200`, `Outbox__MaxAttempts=3`, `Identity__Hibp__Enabled=false`. Auth tests derive a host from the shared one (`WithWebHostBuilder`) that replaces `IEmailTransport` with an in-memory capture and sets the `Identity:RateLimits:*` limits very high (the rate-limit tests use low values).

## AdminAuth

| Key | Default | Meaning |
| --- | --- | --- |
| `AdminAuth:DevLogin` (`AdminAuth__DevLogin`) | `false` | Enables `/api/dev/admin-login` (dev sign-in form for the admin panel). The host refuses to start with `App:Mode=Production` and this on. Set in `deploy/docker-compose.dev.yml` only. |
| `AdminAuth:RecentAuthMinutes` (`AdminAuth__RecentAuthMinutes`) | `15` | Maximum age of the last (re-)authentication for sensitive actions (`recent_auth` policy); 1-480. |
| `Backup:HeartbeatFile` (`Backup__HeartbeatFile`) | empty (compose: `/data/status/backup-last-success`) | File written by `backup-db.sh` (`$STATUS_DIR/backup-last-success`, ISO UTC) shown in the Sistema screen; empty = no heartbeat. The compose files mount the host `STATUS_DIR` read-only at `/data/status` (default `/opt/ams/status`; dev: `<repo>/.local/status`). |

## Google

Read late (options), so a host without them starts and simply does not offer Google sign-in. See [admin-auth](admin-auth.md#google-sign-in).

| Key | Default | Meaning |
| --- | --- | --- |
| `Google:ClientId` (`Google__ClientId`) | empty | OAuth client of the admin sign-in (not secret). |
| `Google:ClientSecret` (`Google__ClientSecret`) | empty | Its secret. Server `.env` only. |
| `Google:ServiceAccountKeyPath` (`Google__ServiceAccountKeyPath`) | empty | JSON key of the service account inside the container: `/keys/google-service-account.json` (installed with `deploy/scripts/install-google-key.sh`). Google sign-in is offered only when this and the client id and secret are set. |
| `Google:HostedDomain` | `speedcubingmadrid.org` | Only accounts of this Workspace domain may sign in. |
| `Google:AdminSubject` | `no-reply@speedcubingmadrid.org` | User the service account impersonates (custom "groups read" admin role). |
| `Google:BoardGroup` | `juntadirectiva@speedcubingmadrid.org` | Members get the `board` role. |
| `Google:ContentEditorGroup` | `editores-web@speedcubingmadrid.org` | Members get the `content_editor` role. |
| `Google:SyncGroups` (`Google__SyncGroups`) | `false` | Hourly sync of the members' Google Group (`members-group-sync`). On in staging (test group) and production. See [google-groups-and-drive](google-groups-and-drive.md). |
| `Google:MembersGroupProduction` | `notificaciones-socios@speedcubingmadrid.org` | Members' group used when `App:Mode=Production`. |
| `Google:MembersGroupStaging` | `socios-dev@speedcubingmadrid.org` | Members' group used otherwise (staging, local). Cannot be the production group (startup fails), and the sync refuses the production group outside production. |
| `Google:ExportFolderId` (`Google__ExportFolderId`) | empty | Drive folder (board-only shared drive) for "Guardar en Drive". Empty = the option is hidden. Server `.env` only (kept out of the public repo). |
| `Google:GalleriesFolderId` (`Google__GalleriesFolderId`) | empty | Drive folder «Galerías» (shared drive «Web AMS»); its subfolders are the galleries. Empty = galleries cannot be created and `sync-galleries` does nothing. Server `.env` only. See [galleries](galleries.md). |
| `Google:DriveBaseUrl` | `https://www.googleapis.com` | Tests only. |
| `Google:DirectoryBaseUrl` | `https://admin.googleapis.com` | Tests only. |

## Analytics

See [analytics.md](analytics.md). Compose variables: `STATUS_DIR` (host status directory), `Analytics__Enabled` (default `false`; `true` in the dev override).

| Key | Default | Meaning |
| --- | --- | --- |
| `Analytics:Enabled` (`Analytics__Enabled`) | `false` | Master switch of the weekly `analytics-report` mail job. |
| `Analytics:ReportDir` | empty (compose: `/data/status/analytics`) | Directory with the GoAccess `summary.json`. |
| `Analytics:BoardEmail` | empty | Recipient of the weekly summary; empty = nothing is mailed. |
| `Analytics:ReportUrl` | empty | Optional link to the HTML report, shown in the mail. |
| `Analytics:MaxAgeDays` | `8` | A summary older than this is not mailed. |

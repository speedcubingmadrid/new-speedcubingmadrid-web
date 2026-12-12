# Messaging (e-mail queue and templates)

Module `Ams.Messaging` (M2.10). Staging and production send through the **Gmail API** and read bounce notices every hour (see [Gmail transport and bounces](#gmail-transport-and-bounces)). Every automatic e-mail of the web goes through `IEmailService`; modules never talk to `IEmailTransport` directly any more. What each mail says and who gets it: [functional/emails.md](../functional/emails.md).

```mermaid
flowchart LR
    caller["Caller (Identity, Membership, contact form)"] -->|EnqueueAsync| svc[EmailService]
    svc -->|insert, encrypted| log[("messaging.email_log")]
    svc -->|schedule| hf[Hangfire job SendEmailJob]
    hf -->|read row| log
    hf --> render["EmailRenderer (Scriban + MJML)"]
    render --> transport["IEmailTransport (File / SMTP / Gmail, staging allow-list)"]
    hf -->|status, attempts| log
```

## Public contract

`Ams.Messaging.Contracts.IEmailService.EnqueueAsync(TemplatedEmail)` (see the XML docs of the record):

| Field | Meaning |
| --- | --- |
| `Template` | Template id, e.g. `identity/reset-password`. |
| `To` | Recipients of **one** mail (use one call per separate copy). |
| `Subject` | Spanish text, also rendered with the model (`"[Contacto web] {{ subject }}"`). |
| `Model` | Variables, snake_case keys; strings, numbers, booleans, nested dictionaries/lists. Tokens only inside links. |
| `AccountId`, `Category` | For the log (`security`, `membership`, `contact`, ...). |
| `ReplyTo` | Optional. |
| `DeduplicationKey` | Optional idempotency key; a second enqueue with the same key returns `false` and queues nothing (e.g. `renewal-notice:{periodId}`). |

The row is committed by Messaging's own `DbContext`, **not** in the caller's transaction: a rolled-back business transaction can still leave a queued mail, and a mail is never lost because the caller's transaction was slow. Callers that must stay indistinguishable between branches (non-enumeration, D-024) must not enqueue inline; see Identity below.

## Table `messaging.email_log`

| Column | Notes |
| --- | --- |
| `id` | uuid v7 (also the Hangfire job argument). |
| `template`, `category` | Plain text, no personal data. |
| `account_id` | Nullable, no foreign key (other schema). |
| `recipients` | **Encrypted** (Data Protection, purpose `Ams.Messaging.email_log.recipients`), JSON array. |
| `subject`, `reply_to`, `model_json` | **Encrypted**. Emptied (`""`, `null`, `{}`) as soon as the mail is sent: the log keeps *that* a mail went out, not what it said. A failed row keeps them for diagnosis and a manual re-send. |
| `status` | `queued`, `sent`, `failed`, `skipped` (check constraint; `skipped` is reserved for rules that decide not to send). |
| `attempts`, `last_error` | `last_error` is the exception **type name** only (never addresses or text). |
| `deduplication_key` | Unique index (partial: only non-null keys). |
| `created_at`, `sent_at` | UTC. |

The staging allow-list drops recipients inside the transport, so a mail whose recipients are all dropped still ends as `sent` (the drop is logged as a warning).

## Sending and retries

- **Production** (`Hangfire:Enabled=true`): `HangfireEmailDispatcher` enqueues `SendEmailJob.RunAsync(emailId)` on the `default` queue right after the insert.
- `SendEmailJob` renders, sends through `IEmailTransport` and updates the row. A transport error rethrows so Hangfire retries (`[AutomaticRetry]`: 5 attempts in total, delays 30 s, 2 min, 10 min, 1 h); after the 5th the row is `failed` and an error is logged. A missing template or a render error is permanent: the row is `failed` at once, no retry. Re-running a job whose row is not `queued` does nothing, so a duplicate delivery of the job never sends twice.
- **Without Hangfire** (`Hangfire:Enabled=false`, integration tests, tools): `InlineEmailDispatcher` renders and sends **before `EnqueueAsync` returns**, with a single attempt, in a fresh DI scope. A failure marks the row `failed` and is logged; it is never thrown at the caller. This is how tests assert sent mail deterministically (swap `IEmailTransport` for a capturing fake, see below). Retries and the Hangfire job are covered by calling `SendEmailJob.RunAsync` directly.
- **One sender per row.** `SendEmailJob.AttemptAsync` opens a transaction and takes `pg_try_advisory_xact_lock(hashtext('email:<id>'))` before reading the row. A second concurrent dispatch of the same mail (Hangfire retry plus the sweeper, two workers) does not get the lock, logs at debug level and returns; the winner reads the row, sends and commits `sent` (or the retry state) together with the lock release. Together with "a row that is not `queued` is ignored", a mail cannot be sent twice.

## Sweeper (`email-sweeper`)

If Hangfire storage is down when a mail is inserted, the row stays `queued` with no job. The recurring job `email-sweeper` (`MessagingJobs.SweeperJobId`/`IMessagingJobs.SweepQueuedAsync`, every 10 minutes, `default` queue, registered in `HangfireSetup`) hands such rows back to the dispatcher, oldest first, at most 200 per run:

| Row | Swept when |
| --- | --- |
| `queued`, `attempts = 0` | older than 10 minutes (its first job never ran) |
| `queued`, `attempts > 0` | older than 2 hours (a retry is waiting in Hangfire for up to 1 h; after 2 h all retries are over, so the job was lost) |
| `sent`, `failed`, `skipped` | never |

Re-dispatching a row whose Hangfire job is in fact alive is harmless (lock plus status check). A warning is logged with the count when anything was swept: it means jobs are being lost and Hangfire storage should be looked at. Without Hangfire (tests) the dispatcher is the inline one, so a sweep sends synchronously.

## Templates

Embedded resources under `src/Modules/Ams.Messaging/Templates/**` (the csproj globs `*.mjml`, `*.txt`, `*.json`, so new files need no project change):

| File | Content |
| --- | --- |
| `_layout.mjml` | Shared wrapper: header with the association name, footer ("Este correo se ha enviado desde la web de la AMS", link to `base_url`). Placeholder brand, to be restyled later. |
| `_layout.txt` | Plain-text signature wrapper. |
| `{id}.mjml` | **Inner body only**: `<mj-section><mj-column>...` elements, inserted into the layout as `{{ body }}`. |
| `{id}.txt` | Plain-text twin (same content; links on their own line, so tokens can be copied). |
| `{id}.sample.json` | Sample model for the render test. Mandatory. |

Rendering (`EmailRenderer`):

- Scriban (`{{ var }}`, `{{ if }}`, `{{ for }}`) with **strict variables**: a variable missing from the model is a render error, not an empty string. Model keys may be null.
- The HTML pass sees every model string **HTML-escaped**, so templates are safe by default; the `.txt` and the subject use raw values. Subjects are forced onto one line (header-injection guard). To keep line breaks of a multi-line value in HTML use `{{ message | string.replace "\n" "<br />" }}` (see `contact/board`).
- Always available: `base_url` (`App:PublicBaseUrl`, no trailing slash) and `year` (Madrid time). `when` is a Scriban keyword: do not use it as a variable name.
- MJML is compiled by `Mjml.Net`; any MJML error fails the render. Error messages never include model values.

### Adding a template

1. Create `Templates/<area>/<name>.mjml`, `.txt` and `.sample.json` (every variable the templates use must appear in the sample, with realistic values; use `null` for optional ones).
2. Enqueue with `new TemplatedEmail("<area>/<name>", ...)`.
3. Run `dotnet test tests/Ams.Messaging.Tests`: `EmailRendererTests.Every_template_renders_with_its_sample_model` renders every template found (membership ones included) and fails if the `.txt` or sample is missing or any variable is undefined.

## Identity (non-enumeration)

`IdentityMailer` keeps its in-memory channel on the request path (a channel write costs the same whether or not a mail is sent), and a background consumer does the `IEmailService` insert. So response times still do not depend on whether a mail is queued (D-024). The old "lost on shutdown" limitation is reduced to a hard crash within milliseconds of a response: on a normal shutdown the channel is drained into `email_log` first. If the insert fails 3 times in a row the error type is logged and the mail is dropped.

## Contact form

`POST /api/contact` now enqueues two mails (`contact/board` with `Reply-To` = sender, `contact/copy`). The response no longer fails when the mail server is down. Unlike before, the message passes through `email_log` (encrypted, emptied once sent), see [contact.md](contact.md).

## Local development and tests

- Mailpit: `Mail__Transport=Smtp` in `deploy/docker-compose.dev.yml`; open http://localhost:8025 to see the HTML and text parts. The File transport (default outside Development) writes the text part only.
- Integration tests run with `Hangfire__Enabled=false`: inline dispatcher, mail is sent before the HTTP response. Replace `IEmailTransport` with a capturing fake (`CapturingEmailTransport`, `AuthHost`) to read subjects, links and `Reply-To`. Mails raised from domain events (alerts such as "new device" or "password changed") can still arrive after the response, so to check one specific mail use `Mail.WaitForAsync(address, predicate)`; `Mail.WaitAsync(address, count)` is only safe when the count is the exact number of mails the address receives. `EmailQueueTests` covers encryption at rest, dedup, failure recording, retries and the job.
- Hosts that need a recording `IEmailService` (to test callers without rendering) register their own fake after the module (`services.RemoveAll<IEmailService>()`).

## Gmail transport and bounces

**Sending** (`Mail:Transport=Gmail`, `Infrastructure/GmailEmailTransport.cs`): `EmailMime` builds the message with MimeKit: `From: "Asociación Madrileña de Speedcubing" <no-reply@speedcubingmadrid.org>` (`Mail:FromName`, `Mail:From`), `Reply-To` = the message's own (contact form: the sender) or `Mail:DefaultReplyTo` (`notificaciones-web@`, so replies reach the board and not the unattended sender), `Message-ID` on the sender's domain, `Auto-Submitted: auto-generated` (RFC 3834: vacation responders stay quiet), `multipart/alternative` text + HTML. `Ams.Google.IGmailClient.SendAsync` posts it to `users.messages.send` as `Mail:From`, impersonated by the service account (scope `gmail.send`, domain-wide delegation; same JSON key as the admin sign-in, see [admin-auth](admin-auth.md#google-sign-in)). Any error (no key, 4xx, 5xx, network) is a `GoogleApiException`: the send job retries it like any transport error. Error messages carry the status only, never the answer body. Workspace sends with the domain's SPF/DKIM; checking deliverability is D8.

**Bounces** (`Application/BounceReader.cs`, Hangfire job `email-bounces`, every hour at :17, only with the Gmail transport): lists the sender's mailbox with `from:(mailer-daemon OR postmaster) newer_than:3d` (scope `gmail.readonly`, at most 100 per run), downloads each notice not seen before and stores one row per failed recipient in `messaging.email_bounces`:

| Column | Notes |
| --- | --- |
| `gmail_message_id` | Notice id; a notice is never downloaded twice. A notice with no readable recipient is stored once with a null recipient (logged as a warning). |
| `recipient` | Failed address, lower-case, **encrypted** (purpose `Ams.Messaging.email_bounces.recipient`). |
| `status`, `permanent` | DSN status (`5.1.1` no such user); `permanent` = 5.x.x or no status. |
| `bounced_at`, `created_at` | Date of the notice; when it was read. Rows older than 365 days are deleted by the job. |

`BounceParser` reads RFC 3464 reports (`message/delivery-status`: `Action: failed` groups only; `delayed` is ignored) and falls back to Gmail's `X-Failed-Recipients` header. Nothing uses the list yet: the panel screen "direcciones que rebotan" and skipping bouncing addresses come later. An account erasure deletes the rows of the person's addresses (`IMessagingApi.ForgetBouncesAsync`: login and contact e-mail, guardian e-mail and the addresses still in the account's e-mail log, compared case-insensitively after decryption); other rows expire after 365 days. A guardian e-mail shared by siblings loses its bounce record when one of them is erased: accepted, it is only a delivery hint.

## Configuration

`Mail:*` (transport, sender, display name, default reply-to, allow-list) as in [configuration.md](configuration.md); `Google:*` for the service account key; `Hangfire:Enabled`; `App:PublicBaseUrl` for `base_url`.

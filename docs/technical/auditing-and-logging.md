# Auditing and logging

Related: [architecture](architecture.md) · [data model](data-model.md) · [configuration](configuration.md)

## Application logs

- Serilog writes **compact JSON to stdout** (collected by Docker's log driver). Levels and overrides come from the `Serilog` configuration section.
- Every request carries a **correlation id**: the inbound `X-Correlation-Id` if it matches `^[A-Za-z0-9_-]{1,64}$`, otherwise a new one. It is echoed in the response header, used as `HttpContext.TraceIdentifier`, added to every log event as `CorrelationId`, and included in every ProblemDetails response as `correlationId`. Support can find a failing request from the id the user reports.
- Request logging records method, **path without query string**, status and duration. Never put tokens or personal data in URLs or in log messages.
- Unhandled exceptions become a generic `500` ProblemDetails; the exception goes to the log with the correlation id.
- Use structured message templates (`"Member {MemberId} renewed"`), never string interpolation.

### Never log sensitive data

Passwords, tokens, NIF/NIE, birth dates, guardian data, phone numbers and TOTP secrets must not appear in logs.

- Annotate such properties with `[Sensitive]` (`Ams.SharedKernel.Security`). `SensitiveDestructuringPolicy` replaces their value with `***` whenever an object is logged with destructuring (`{@Registration}`). Objects without `[Sensitive]` properties are destructured normally.
- The policy only applies to `@` destructuring. Plain `{Value}` calls `ToString()`, so do not log DTOs/entities without `@`, and do not log individual sensitive values at all.
- Encrypted columns ([data model](data-model.md)) protect data at rest; `[Sensitive]` protects logs. Use both on sensitive fields.

## Audit log

`audit.audit_log` is the append-only record of who did what (D-007).

- `IAuditLog.RecordAsync(action, entity, entityId, data)` (abstraction in `Ams.SharedKernel.Auditing`, EF implementation in `Ams.Audit`). The actor (`actor_id`), the account acted on behalf of (`acting_as_id`), IP and user agent are filled automatically from `ICurrentUser`; outside an HTTP request (background jobs) they are empty.
- Action names are stable dotted strings (`member.updated`, `payment.refunded`). `data` is a small JSON object with **non-sensitive** context (ids, field names, not values).
- The write happens in its own `SaveChanges` on the audit schema, not in the caller's transaction: an audit entry may exist for an operation that later fails, but a committed operation cannot silently lack its entry if the caller records after committing.
- Append-only is enforced by database triggers: `UPDATE`, `DELETE` and `TRUNCATE` raise `integrity_constraint_violation` (SQLSTATE 23000). The only exception is the daily `audit-retention` job: in a transaction with `SET LOCAL ams.audit_purge = 'on'` it may delete rows **older than 6 years** (board decision 2026-12-12). Integration tests cover both.

### Legal records

`ILegalRecordStore.StoreAsync(entity, entityId, kind, record, keepUntil)` (abstraction in `Ams.SharedKernel.Auditing`, table `audit.legal_records`): an encrypted JSON snapshot of what the law requires to keep after an account erasure. Unlike audit `data`, it may hold sensitive values because the whole payload is encrypted (purpose `Ams.Audit.legal_records.payload`). `audit-retention` deletes it after `keep_until`.

Reading (B12, board, `LegalRecordEndpoints`, never cached): `GET /api/admin/legal-records` lists the records still kept **without content** (id, entity, entity id, kind, created, keep until); `POST /api/admin/legal-records/{id}/reveal {reason}` returns the decrypted JSON (`recent_auth`; 400 `reason_required`, 404 `not_found`; writes `sensitive.view` on `legal_record` with the reason); `POST /api/admin/legal-records/export {reason}` returns `registros-legales-<yyyyMMdd-HHmm>.json` with `generatedAt`, `generatedBy` (admin e-mail), `reason` and every kept record decrypted (`recent_auth`; audit `legal_records.exported` with reason and count). Panel page "Registros legales".

### Sensitive access log

`ISensitiveAccessLog.ViewedAsync(entity, entityId, reason)` writes an audit entry with `action = 'sensitive.view'` and `data = {"reason": "..."}`. Call it whenever an admin reads decrypted sensitive data (NIF, birth date, guardian data) so every disclosure is traceable.

### `ICurrentUser`

Account id, acting-as id, roles, IP and user agent. The API implementation reads the HTTP context (`NameIdentifier` and `acting_as` claims, provisional until the Identity module defines authentication). The IP is the one resolved after forwarded headers, i.e. trusted only from the proxy network (`ForwardedHeaders:TrustedNetworks`).

## Alerts

Alert mails go to `Alerts:BoardEmail` through `IEmailTransport` (so the Staging allow list applies) and never contain request bodies or personal data. See [configuration](configuration.md) for thresholds.

- **5xx burst**: the 5xx middleware feeds `ErrorBurstDetector` (sliding window). When `Threshold` errors occur within `Window`, one mail is sent, then none for `Throttle`. The mail names only the last request path.
- **Memory**: `MemoryWatchdog` reads `/proc/meminfo` and alerts when used memory stays above the threshold for `Duration` (Linux only; see Q-005 for the host-level alternatives).
- If `Alerts:BoardEmail` is empty the alert is logged as a warning instead.
- **Security digest and monthly access review** (`Ams.Audit`): a Hangfire job reads new audit rows every 10 minutes and mails one digest (failed-login spikes, lockouts, admin sign-ins, role changes, sensitive views and exports, rejected webhooks); a monthly mail counts sensitive accesses per admin. Details, dedup rules and the audit actions other modules must write (`SecurityAuditActions`): [security](security.md#board-security-alerts).

## Where to look

| Question | Look at |
| --- | --- |
| Why did request X fail? | Logs filtered by `CorrelationId` |
| Who changed/viewed this record? | `audit.audit_log` by `(entity, entity_id)` |
| Did an event handler fail? | `<schema>.outbox_messages` where `attempts > 0` or `dead_lettered` |

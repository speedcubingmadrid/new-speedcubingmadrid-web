# Membership admin API and public list (M4, Membership side)

Code: `src/Modules/Ams.Membership/Admin/**` and `PublicList/**`. Auth, CSRF and the `board` / `recent_auth` policies come from [admin-auth.md](admin-auth.md). Every `/api/admin` response is `no-store`; errors are ProblemDetails with a stable `code`.

## Endpoints (all `board`; reveal and export also `recent_auth`)

| Method and path | Purpose |
| --- | --- |
| `GET /api/admin/members?state=&origin=&minor=&joinedFrom=&joinedTo=&q=&page=&pageSize=` | Paged list (`PagedResult`). `state`: `member`, `scheduled_cancellation`, `payment_pending`, `expired`. `origin`: `stripe`, `manual`, `migrated`. Sorted by last name, first name (es-ES). |
| `GET /api/admin/dashboard` | `activeMembers`, `scheduledCancellations`, `paymentPending`, `joinedLast30Days`, `endedLast30Days`, `minors`, `pendingDeletionRequests` (open deletion requests, for the "Pendientes" of the home). |
| `GET /api/admin/members/{id}` | Membership file: state, historical since (+ reason), periods, payments, consents (current + history), `hasNif/hasPhone/hasGuardian`, subscription, `terminationScheduled`, `version`. 404 `not_found` (no account) or `not_a_member` (no period and no payment). |
| `POST .../{id}/reveal` `{fields:["nif","phone","guardian"], reason}` | Sensitive values. Reason 3-200 chars. Writes `sensitive.view` with the reason, never the values. |
| `PUT .../{id}/historical-since` `{date, reason, version}` | 2000-01-01..today, reason 3-500. 409 `concurrency_conflict` when `version` is stale. |
| `POST .../{id}/manual-membership` `{paidOn, amount, method: cash/transfer/bizum, note?, sendWelcome}` | See below. |
| `POST .../{id}/terminate` `{effective: period_end/immediate, reason, stripeAction: cancel/none, sendEmail}` | See below. `keep` is accepted as an alias of `none`. |
| `POST .../{id}/resend-welcome` | Welcome mail again (once per hour per account). |
| `POST /api/admin/members/export` | Streamed xlsx/csv with a `Content-Disposition` file name, see below. |
| `GET /api/admin/reports/vat?year=&quarter=` | VAT report as JSON (no payer NIF), see [VAT report](#vat-report). |
| `POST /api/admin/reports/vat/export` `{year, quarter?, format: xlsx/csv, includeNif, reason?}` | The same report as a file (`recent_auth`). |
| `POST /api/admin/members/export/drive`, `POST /api/admin/reports/vat/export/drive` | The same exports as a Google Sheet in Drive, see [google-groups-and-drive](google-groups-and-drive.md#guardar-en-drive). |

Error codes: `state_invalid`, `origin_invalid`, `reason_required`, `invalid_fields`, `date_required`, `date_out_of_range`, `version_required`, `amount_invalid`, `method_invalid`, `note_too_long`, `effective_invalid`, `stripe_action_invalid`, `already_member` (409), `subscription_active` (409), `not_member` (409), `no_payment` (409), `concurrency_conflict` (409), `provider_unavailable` (502); export: `format_invalid`, `column_unknown`, `sensitive_not_allowed`.

## Design notes

- **List in memory (Q-002).** Membership facts of every account that ever had a period are loaded, the state is derived with `MembershipStateCalculator`, names and ages are joined through `IIdentityApi.GetPeopleAsync`. Measured with 5 000 members (integration test, dev machine): list about 120 ms, dashboard about 150 ms (the test asserts < 500 ms).
- **Origin** is `stripe` if the account has (or had) a subscription, else `manual` / `migrated` from the period causes.
- **File version.** `members` has no `xmin`; the version is the `updated_at` ticks of the member row (`"0"` when there is no row) and the PUT is a conditional `UPDATE ... WHERE updated_at = @version`.
- **Manual membership.** Period `cause=manual` starting at `PeriodCalculator.RenewalStart` (never overlaps), payment `source=manual` with `recorded_by` = the admin's linked account, outbox `MembershipStarted` or `MembershipRenewed` (contiguous). 409 `already_member` when a period covers the date and ends more than 30 days later (early renewal window); 409 `subscription_active` when a live Stripe subscription would double charge. Creates the `members` row if missing, after checking the account exists in Identity.
- **Termination.** Stripe first (`CancelSubscriptionAsync`, at period end or immediately; `stripeAction: none` skips it); a Stripe failure changes nothing (502). `immediate` closes open periods now (`end_cause=terminated`, `end_reason`) and publishes `MembershipEnded(cause=terminated)`. `period_end` stores the reason on the open period (and suppresses the renewal notice); the expiry job then closes it as `terminated`. Periods that start in the future are not touched.
- **Invitation to renew a manual membership.** `CheckoutService` lets a member whose latest period is `manual` or `migrated` and who has no live subscription open a Checkout with `trial_end` = end of the paid time (first charge that day). Stripe needs the trial end at least 48 h ahead, so inside the last 48 h the charge moves to the earliest allowed instant (a gap of 48 h or less is ignored by the continuity rule).
- **Export.** Columns: `firstName, lastName, username, email, wcaId, state, memberSince, memberUntil, renewsAutomatically, isMinor, age, origin, level`; sensitive: `nif, phone, guardianName, guardianNif, guardianEmail, guardianPhone`. Sensitive columns need `includeSensitive=true` and a reason. A `members.exported` audit row (columns, filters, row count; never values or the search text) and a `sensitive.view` row are written before streaming. xlsx (ClosedXML 0.105.0) has a `Socios` sheet and a `Metadatos` sheet; csv is `;`-separated UTF-8 with BOM and the metadata as leading `# ...` lines. Text cells starting with `=`, `+`, `-` or `@` get a leading apostrophe (formula injection), which also affects phone numbers starting with `+`.

## VAT report

Phase 1 (`Admin/VatReport.cs`, `VatReportService`). Panel screen "Informe de IVA" (`pages/VatReportPage.tsx`, `api/reports.ts`, `lib/vat.ts`).

- **Period.** `year` 2000-2100 and an optional `quarter` 1-4 (none = the whole year), Madrid calendar (`[start, end)` of the year or quarter converted to UTC). Errors: `year_invalid`, `quarter_invalid`; export also `format_invalid`, `reason_required`.
- **Rows.** One `charge` row per non-failed payment whose `paid_at` is in the period, and one `refund` row (negative amounts) per payment whose `refunded_at` is in the period. A refund row gives back its share of the VAT (`round(vat * refunded / gross, 2)`) but no Stripe fee (Stripe keeps it). Rows carry date, kind (cuota/donación), source and method, receipt, payer name (`payer_name`, else the name of the guardian who paid, else the member), member name, gross, base, VAT rate and amount, Stripe fee, net, cumulative refunded amount, currency. Sorted by date, charges before refunds.
- **VAT.** Stripe's tax when the payment has a `tax_rate` (Stripe Tax on); otherwise `Reports:VatRatePercent` (default **0**: the board treats the fee as VAT-exempt, 2026-12-12) taken out of a tax-inclusive price: `vat = round(gross * r / (100 + r), 2)`, `base = gross - vat`.
- **Totals.** Per quarter (`1T`..`4T`) when the whole year is asked, plus `total`: number of charges and refunds and the sums of gross, base, VAT, fee and net.
- **Export.** xlsx (sheets `Movimientos`, `Totales`, `Metadatos`) or CSV (`;`, UTF-8 with BOM, metadata as `# ...` lines, the totals after a blank line), file `informe-iva-<year>[-<q>T].<ext>`. The **payer NIF** column only with `includeNif` and a reason (3-200): the NIF Stripe collected, else the paying guardian's own NIF (or the guardian NIF of the member file), else the member's NIF. Audit row `reports.vat_exported` (format, period, row count, reason; never values) and, with the NIF, a `sensitive.view` row. Same formula-injection guard as the member export.
- **Limits.** Payments of erased accounts are deleted (B9), so a period re-run after an erasure no longer shows them (their copy is in the legal records). Several partial refunds count in the period of the last one. Non-EUR rows are shown as stored (see [payments-fiscal-data.md](payments-fiscal-data.md#currency)). "Guardar en Drive": [google-groups-and-drive](google-groups-and-drive.md#guardar-en-drive).

## Public list

`GET /api/members/public` (anonymous): `{ totalActive, shown, members:[{firstName,lastName,wcaId,memberSince,memberUntil}] }`. Active means inside a paid period; shown also needs age 14 or more and a granted latest `publish_data` consent (unknown birth date: not shown). `memberSince` is the start of the current period. Sorted by last name then first name (es-ES). `PublicMembersCache` keeps the data 1 h in memory and drops it on `MembershipStarted/Renewed/Ended`, on consent changes and on admin grant/termination; entries keep their period instants so an expired member leaves the list on time. Response `Cache-Control: public, max-age=300`.

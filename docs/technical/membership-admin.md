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

Error codes: `state_invalid`, `origin_invalid`, `reason_required`, `invalid_fields`, `date_required`, `date_out_of_range`, `version_required`, `amount_invalid`, `method_invalid`, `note_too_long`, `effective_invalid`, `stripe_action_invalid`, `already_member` (409), `subscription_active` (409), `not_member` (409), `no_payment` (409), `concurrency_conflict` (409), `provider_unavailable` (502); export: `format_invalid`, `column_unknown`, `sensitive_not_allowed`.

## Design notes

- **List in memory (Q-002).** Membership facts of every account that ever had a period are loaded, the state is derived with `MembershipStateCalculator`, names and ages are joined through `IIdentityApi.GetPeopleAsync`. Measured with 5 000 members (integration test, dev machine): list about 120 ms, dashboard about 150 ms (the test asserts < 500 ms).
- **Origin** is `stripe` if the account has (or had) a subscription, else `manual` / `migrated` from the period causes.
- **File version.** `members` has no `xmin`; the version is the `updated_at` ticks of the member row (`"0"` when there is no row) and the PUT is a conditional `UPDATE ... WHERE updated_at = @version`.
- **Manual membership.** Period `cause=manual` starting at `PeriodCalculator.RenewalStart` (never overlaps), payment `source=manual` with `recorded_by` = the admin's linked account, outbox `MembershipStarted` or `MembershipRenewed` (contiguous). 409 `already_member` when a period covers the date and ends more than 30 days later (early renewal window); 409 `subscription_active` when a live Stripe subscription would double charge. Creates the `members` row if missing, after checking the account exists in Identity.
- **Termination.** Stripe first (`CancelSubscriptionAsync`, at period end or immediately; `stripeAction: none` skips it); a Stripe failure changes nothing (502). `immediate` closes open periods now (`end_cause=terminated`, `end_reason`) and publishes `MembershipEnded(cause=terminated)`. `period_end` stores the reason on the open period (and suppresses the renewal notice); the expiry job then closes it as `terminated`. Periods that start in the future are not touched.
- **Invitation to renew a manual membership.** `CheckoutService` lets a member whose latest period is `manual` or `migrated` and who has no live subscription open a Checkout with `trial_end` = end of the paid time (first charge that day). Stripe needs the trial end at least 48 h ahead, so inside the last 48 h the charge moves to the earliest allowed instant (a gap of 48 h or less is ignored by the continuity rule).
- **Export.** Columns: `firstName, lastName, username, email, wcaId, state, memberSince, memberUntil, renewsAutomatically, isMinor, age, origin, level`; sensitive: `nif, phone, guardianName, guardianNif, guardianEmail, guardianPhone`. Sensitive columns need `includeSensitive=true` and a reason. A `members.exported` audit row (columns, filters, row count; never values or the search text) and a `sensitive.view` row are written before streaming. xlsx (ClosedXML 0.105.0) has a `Socios` sheet and a `Metadatos` sheet; csv is `;`-separated UTF-8 with BOM and the metadata as leading `# ...` lines. Text cells starting with `=`, `+`, `-` or `@` get a leading apostrophe (formula injection), which also affects phone numbers starting with `+`.

## Public list

`GET /api/members/public` (anonymous): `{ totalActive, shown, members:[{firstName,lastName,wcaId,memberSince,memberUntil}] }`. Active means inside a paid period; shown also needs age 14 or more and a granted latest `publish_data` consent (unknown birth date: not shown). `memberSince` is the start of the current period. Sorted by last name then first name (es-ES). `PublicMembersCache` keeps the data 1 h in memory and drops it on `MembershipStarted/Renewed/Ended`, on consent changes and on admin grant/termination; entries keep their period instants so an expired member leaves the list on time. Response `Cache-Control: public, max-age=300`.

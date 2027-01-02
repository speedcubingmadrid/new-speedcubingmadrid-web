# Liga AMS: engine, data, panel and public API

The Liga AMS and Liga Familiares (phase 2) are computed by a **pure engine** in `src/Modules/Ams.League/Domain`: no
database, HTTP, files, clock or randomness. It receives snapshots (ranks, results, membership periods, standings) and
returns results; with the same inputs it always returns the same output, so any recalculation is repeatable.
`EnginePurityTests` fails the build if the engine starts depending on I/O, a clock or `Random`.

The rules come from the **Reglamento Liga AMS** ([PDF](../../web/public/docs/reglamento-liga-ams.pdf)). Where the
older notes and the reglamento differ, the reglamento wins.

Status: engine (PR 1), data layer with the WCA import (PR 2), panel (PR 3), public pages and "Mi cuenta" (PR 4a) and
Familiares requests (PR 4b), the nightly job with mid-season joins (PR 5a) and members without a WCA ID (PR 5b) done. The history import of the seasons played on WordPress is done with the rest of the data migration at the production cutover (phase 5).

## Pieces

| Class | Rule |
| --- | --- |
| `SorAms` | Member level and the season's max rankings |
| `Eligibility` | Who counts for a competition (membership periods, 48-hour gaps) |
| `CompetitionScoring` | SOR, positions, ties and points of one competition |
| `Standings` | Season table, ties, promotion and relegation zones, close movements |
| `Divisions` | Season validation, divisions at the start, mid-season placement |

```mermaid
flowchart LR
    R[WCA personal ranks] --> M[SorAms.MaxRankings]
    M --> S[SorAms.Of]
    S --> D[Divisions.BySorAms / Continue]
    P[Membership periods] --> E[Eligibility.WasMemberAt]
    C[Competition rounds] --> CS[CompetitionScoring.Score]
    E --> CS
    D --> CS
    CS --> ST[Standings.Compute]
    ST --> RD[Standings.ResultingDivisions]
    RD --> D
```

## SOR AMS

- For each of the season's events:
  - The average rank, if the person has one.
  - Only a single: `maxAverage + singleRank`.
  - No result: `maxAverage + maxSingle + 1`.
- The values are summed; lower is better.
- Familiares uses its own event list (by default 333, 222 and pyram).
- `maxAverage` and `maxSingle` are the worst rank among the members, per event and kind. If no member has a result of that
  kind, the caller supplies a fallback ("un ránking superior al peor a nivel nacional"). The data layer decides that value.

## Eligibility

A member counts for a competition when:

- Their membership periods are merged across gaps of **48 hours or less**.
- One merged span **starts strictly before the first day** (00:00 Madrid) and ends after that instant.

So:

| Case | Counts? |
| --- | --- |
| Joined on the first day of the competition | No |
| Membership expired during the competition | Yes |
| Gap of 48 h or less around the first day | Yes |
| Gap of more than 48 h around the first day | No |

The data layer also leaves out people marked "no participa" and people without a WCA ID.

## Competition SOR and points

- **SOR.** For each event of the season's list that was held, the person's position in the last round they reached. If
  they did not compete in an event, first-round participants + 1. Events not in the list are ignored.
- **Not competed.** Someone with no result in any counted event does not score and is not listed.
- **Order.** SOR, then the season SOR AMS (start or mid-season join), then WCA ID (only for a stable listing). Equal SOR
  and equal SOR AMS is a **full tie**, flagged `FullTie`.
- **Positions.**
  - Equal SOR **share the shown position**: `1 + people with a lower SOR`, overall and per division.
  - They are flagged `Tied`, with the SOR AMS that broke the tie.
- **Points** follow the tie-broken order inside the division: `max(X − (order − 1), 0) × multiplier`.
  - X is the season maximum, or the Familiares maximum.
  - The multiplier is 1, 2 or 3 for Bronce, Plata or Oro.
  - **Full tie** (board decision 2026-12-31): everyone in it gets the points of the highest place they share, and the
    places they fill below it give points to nobody. Example with X = 6 in Oro: two people tied 2nd get 15 each, the 12 of
    3rd place are skipped, the next person gets the 9 of 4th place.

## Standings and the close

- **Table.**
  - Points are competition points plus manual adjustments.
  - Every participant of the track is listed, 0 points included.
  - Equal points share the rank (`RANK()`) and are flagged. The table order breaks the tie by season SOR AMS.
- **Promotions.**
  - The first 3 of every division but the first go up.
  - Ties at the boundary are broken by the **close SOR AMS** (reglamento 4).
  - During the season the same rule, with the season SOR AMS, shows the promotion zone.
- **Relegations.**
  - At least 3 from every division but the last.
  - More when needed to keep every division at N or less.
  - They are worked out top-down on the final table before applying any, so nobody drops two divisions and nobody
    promoted is relegated:

    `r(d) = max(3, size(d) − up(d) + up(d+1) + down(d−1) − N)`, capped at the people not promoted.
  - On equal points the **worse season SOR AMS goes down first** (reglamento 2).
- **New divisions** (reglamento 4; board decision 2026-12-31).
  - When the last division would end the close with more than **N + X** people, the people who would be relegated from it if
    it were not the last start a new division: its own members not promoted, in relegation order (fewest points, then worse
    season SOR AMS), until N are left.
  - Whoever scored more stays, even with a worse SOR AMS. People just relegated into the last division are protected.
  - If the new division also passes N + X it is split the same way, by points, into as many divisions as needed.
  - It is decided at the close with that season's N and X, and shows during the season as the relegation zone of the last
    division.
- **Familiares** has no movement.
- `ResultingDivisions` gives the division each person plays next season (`NextDivision`).

## Divisions at the start of a season

- **Validation.**
  - N >= 2.
  - X between half of N (rounded up) and N − 1. The reglamento says "menor que el máximo … nunca menor que la mitad".
  - The Familiares maximum must be above 0.
  - Familiares is held only with 3 or more participants.
- **First season, or a board rebalance.**
  - Order by SOR AMS and fill divisions of N.
  - A last group smaller than X joins the previous division. The last division has no maximum but needs X people.
- **Following seasons.**
  - Everyone keeps the resulting division of the last season they played.
  - Divisions nobody returned to are closed up.
  - Newcomers go to the first division whose worst SOR AMS is worse than theirs; otherwise to the last division.
  - No new divisions are made here: the close already split an overfull last division by points. Newcomers may enlarge the
    last division, which has no maximum during the season.
- **Mid-season join.**
  - Someone who played a past season goes back to their resulting division, capped at the current last division. This is
    the reglamento's "Pepe" example.
  - A newcomer is placed with the same SOR AMS rule as above.

## Data

Schema `league` (D-082). SOR AMS and max-rankings snapshots are never updated; results and standings are derived and
rewritten by every recalculation, in one transaction. There are no foreign keys to other schemas: accounts,
competitions and results snapshots are referenced by id only.

| Table | Content |
| --- | --- |
| `seasons` | code (URL), name, dates, N, X, Familiares maximum, `events` and `family_events` (`text[]`), status `draft` → `running` → `closing` → `closed`, `rebalanced`, `family_held`, proposal/start/close instants |
| `season_competitions` | competition WCA id, name and dates (copied), category 1-3, `rescore_pending` (the category changed after processing: points to recompute), `results_snapshot_id` used, `processed_at` |
| `removed_competitions` | competitions the board took out of a season: the nightly job does not add them again (adding one by hand deletes the row) |
| `wca_reminders` | "Vincula tu cuenta de la WCA" sent: account, competition (null = from the panel), when, who (panel) |
| `competition_reminders` | per Madrid competition: when the reminders went out and when its new WCA IDs were matched |
| `wca_matches` | "¿Eres tú?": account, new WCA ID, its public WCA name, competition, status (`pending`, `dismissed`), dismissed by and when; unique per account and WCA ID |
| `participants` | account id, WCA ID, public WCA name, track (`standard`, `family`), division, season SOR AMS, `start` or `mid_season_join` |
| `sor_ams_snapshots` | value and the WCA ranks used, per account, track and kind (`start`, `mid_season_join`, `close`) |
| `max_rankings_snapshots` | worst member rank per event, per track and kind |
| `competition_results` | SOR, overall and division position, tie-broken order, tie flag and the SOR AMS that broke it, points, `full_tie` |
| `standings` | points, rank, tie, season SOR AMS, movement (`up`, `down`, `stay`) and next division |
| `manual_adjustments` | points (±), reason (3-500 characters), who and when |
| `opt_outs` | members who asked not to take part (kept until removed) |
| `person_ranks` | cache of the WCA name and world ranks per WCA ID, refreshed after 6 hours (`not_found` when the WCA answers 404); also `records` (jsonb: best single and average with world and national ranks per event) and `competition_count` for the Familiares profile (a row without `competition_count` is refetched for it) |
| `family_requests` | Familiares requests: account, kind (`join`, `leave`), status (`pending`, `approved`, `rejected`, `cancelled`), comment (≤ 500), who sent it (the member or a guardian), effective season (approved; FK to `seasons`, restrict), reason (rejected, ≤ 500), who resolved it and when. One pending request per account (partial unique index `ux_family_requests_pending`) |

The results themselves live in `competitions.results_snapshots`. They are fetched once when published, and again only
when the board asks for a refresh, which stores a new snapshot.

## Services

| Service | What it does |
| --- | --- |
| `PersonRanksProvider` | WCA name and ranks with the 6-hour cache. Missing entries are fetched one by one (the WCA client keeps 1 request per second). If the WCA fails, the whole call fails. |
| `SeasonSetupService` | Create and update a draft season (validation of code, dates, N and X, events). Add or recategorize a competition, which must start inside the season and not be cancelled. Start proposal and confirm. |
| `SeasonScoringService` | Process a competition, recalculate the standings, manual adjustments, close proposal and confirm. |
| `LeagueJobService` | Background jobs of the panel (see below) |
| `OptOutService` | "No participa" list; removes the person from draft and running seasons |
| `FamilyRequestService` | Familiares requests: member state, create and withdraw, board inbox and card (WCA profile, level in Familiares), approve and reject, the e-mail. `RequestedTracksAsync` gives the track decided by approved requests for a season |
| `LeagueNightlyService` | The nightly job (see "Nightly job") |
| `WcaReminderService` | Members without a WCA ID: reminders, "¿Eres tú?" matches, the panel list (see "Members without a WCA ID") |
| `ILeagueApi` | Public entry for Hangfire: `RunJobAsync` (league jobs), `RunNightlyAsync` (`league-nightly`), `ProcessCompetitionAsync` |

**Start proposal.** Only for a draft season. It can be recomputed; each run replaces the previous one.
- **Participants.** Accounts with a WCA ID (Identity) that are not opted out, that are members at the season start (or
  now, if the start has passed) with the 48-hour gap rule (Membership periods), and that the WCA knows.
- **Snapshots.**
  - One max-rankings snapshot per track over all participants.
  - A start SOR AMS per participant for their track.
- **Divisions.**
  - The resulting division of the last closed season each person played (`Divisions.Continue`).
  - With "rebalance", by SOR AMS (`Divisions.BySorAms`).
  - Familiares: per person, the last approved request effective on or before this season (by the effective season's
    start, then resolution time; `join` = Familiares, `leave` = Liga), else the track of the last season played. It is
    held with 3 or more. The Liga division comes from the last closed **standard** season played, so someone back from
    Familiares returns to it.
- **Fallback.** When no member has a result of a kind in an event, the fallback is 0. Any value is added to every member
  alike, so it cannot change an order (D-082).

**Confirm start.** Only one season can be `running` or `closing` at a time.

**Process a competition.**
1. Takes the stored results snapshot, or the first fetch.
2. Keeps the participants who were members at the first day (Madrid 00:00), using membership periods ending after first
   day − 49 h.
3. Scores each track with the engine (Familiares only when held).
4. Replaces the competition's rows and rewrites the standings.

**Close.**
- **Proposal.**
  - Fresh ranks (cache of 6 hours), close max rankings and the close SOR AMS of the standard participants.
  - Standings whose promotion ties are broken by the close SOR AMS. The season goes to `closing`.
  - It can be recomputed.
- **Confirm.** The season goes to `closed`, and its `next_division` values feed the next season's start proposal.

## Background jobs

The start proposal, processing a competition, the close proposal and "rescore" call the WCA (1 request per second, ranks of
every participant), so they run in the background:

- Table `league.jobs` (`LeagueJob`): kind (`start_proposal`, `process_competition`, `close_proposal`, `rescore`, `nightly`), season,
  competition, flag (rebalance or refresh), status (`queued`, `running`, `succeeded`, `failed`), error code, summary
  (jsonb, the service's result), who asked, times.
- `LeagueJobService.EnqueueAsync` refuses a second job for the same season while one is queued or running
  (`league_job_running`, 409). A job older than 2 hours no longer blocks (stale).
- `ILeagueJobScheduler.Enqueue(jobId)` hands it over. The module registers an in-process fallback (`Task.Run` in a new
  scope, used in tests); the host replaces it with Hangfire's single-worker `heavy` queue when Hangfire is on
  (`HangfireLeagueJobScheduler`, calling `ILeagueApi.RunJobAsync`).
- `RunAsync` marks it running, calls the service and stores the outcome. Service errors keep their code; a WCA failure is
  `wca_unavailable`; anything else is `job_failed` (logged).
- **Rescore** reprocesses every processed competition from its stored snapshot (no WCA call for the results), or just
  rewrites the standings when there are none. It runs after "no participa" so everyone else's positions close the gap.
  It also runs after a Familiares request approved for the running season.

## Nightly job

Hangfire recurring job `league-nightly` (`ILeagueApi.RunNightlyAsync`, `LeagueJobs.NightlyCron` = 01:45 Madrid, default
queue), after `sync-competitions` (01:15) and `wca-id-check` (01:30). Functional spec "Liga, en detalle" (D-086).

1. `LeagueNightlyService.AddMadridCompetitionsAsync` (no WCA call): stored Madrid competitions (`ICompetitionsApi.ListAsync`,
   `madridOnly`) whose **start date** is inside each `draft` or `running` season (the end date is ignored), not cancelled,
   not already in it and not in `removed_competitions`, are added with category 1 (Bronce). `SetCompetitionAsync` (the
   board) clears a removal; `RemoveCompetitionAsync` records it.
2. A `nightly` league job is queued for the running season (`LeagueJobService.EnqueueAsync`, so it never overlaps a board
   action: when one is in progress the night is skipped and logged). `LeagueNightlyService.RunAsync`:
   - **Leaves**: participants whose account has no WCA ID now, or a different one, are deleted with their results and
     standing rows (manual adjustments stay and count again if they come back).
   - **Joins**: accounts with a WCA ID (`IIdentityApi.GetWcaIdsAsync`), not opted out, not participants, whose WCA ID is not
     used by another participant, members **now** with the 48-hour gap rule, known to the WCA (6-hour rank cache; a WCA
     failure skips the joins until the next night, `joinsSkipped`). Track: `FamilyRequestService.RequestedTracksAsync` for
     the season start, else the last season played (`SeasonSetupService.PreviousAsync`), else standard. SOR AMS over the
     season's **start** max-rankings snapshot of that track, stored as a `mid_season_join` snapshot. Division 1 in
     Familiares; else `Divisions.PlaceMidSeason` with the last closed standard season's resulting division. `JoinedAs =
     mid_season_join`. One transaction for all joins.
   - `family_held` recomputed (3 or more), and when anyone joined or left a **rescore** (every processed competition from its
     snapshot): a newcomer scores every competition whose first day found them a member (eligibility), so "al vincular la
     WCA a mitad de temporada se recalculan las competiciones desde su fecha de alta".
   - **Due competitions**: not processed and ended before today (Madrid), or `rescore_pending`. Each is processed (results
     fetched once; a re-processing uses the stored snapshot); `results_not_published` or a WCA failure leaves it for the next night.
   - E-mail `league/joined` (category `league`, deduplicated per season and account) to each newcomer with own access and
     their guardians: season, track and division.
   - Summary (job row): `joined`, `left`, `wcaIdChanged`, `rescored`, `processed`, `notPublished`, `failed`,
     `joinsSkipped`.

**Category change.** `SetCompetitionAsync` on a processed competition with a different category sets `rescore_pending`
and returns true; the endpoint then queues a `process_competition` job (from the stored snapshot). If another action of
the season is running, the job is not queued and the nightly job picks it up. Processing clears the flag.

## Members without a WCA ID

Functional spec "Socios que aún no tienen WCA ID" (PR 5b, D-087). `WcaReminderService.RunNightlyAsync` runs inside
`ILeagueApi.RunNightlyAsync` after the Madrid competitions are added and before the `nightly` job is queued (a failure is
logged and does not stop the night):

1. Pending matches of accounts that have a WCA ID now are deleted.
2. Madrid competitions (stored, not cancelled) that ended at least `ReminderDelayDays` (3) days ago and at most
   `MatchWindowDays` + 7 ago, newest first, without a finished `competition_reminders` row.
3. **Reminder** (once per competition): if it ended within `ReminderWindowDays` (10), `league/link-wca-reminder` to every
   member now (48-hour gap rule) with no WCA ID and no WCA account linked (`IIdentityApi.GetAccountsWithoutWcaIdAsync`),
   skipping who got one in the last day (`Cooldown`, so only the newest competition is named). Recorded in `wca_reminders`.
   Older competitions (first deployment) are only marked.
4. **Matches** (once its results are published, within `MatchWindowDays`, 30): WCA IDs of the results snapshot that start
   with the competition's year and are not linked to any account (at most 200), names from `PersonRanksProvider` (cache,
   1 request per second); `NameMatching.Matches` (pure, unit tested) against the same members; each new (account, WCA ID)
   pair is stored and mailed `league/is-it-you`. Unpublished results or a WCA failure: tried again the next night.

E-mails go to the member with own access and every guardian (`LeagueMail`), category `league`, deduplicated per account and
competition (or day) and per match.

## Familiares requests

Functional spec "División Familiares" (PR 4b, D-085). Track of a person:

1. The last approved request (`FamilyRequestService.RequestedTracksAsync` for a season start; `InFamilyAsync` for "now",
   which also counts an approval for a season not started yet).
2. Else the running season's participant row, else the last closed season played (standings).

**Create** (`POST /api/me/league/family-request`, the account being acted on; the real account is `requested_by`):
`kind` must match the state (`join` only when not in Familiares, else 409 `family_request_invalid`); refused when
there is a pending one (`family_request_pending`), without a WCA ID (`no_wca_id`), without a current membership period
(`not_a_member`) or opted out (`opted_out`); comment ≤ 500 (400 `family_comment_too_long`). Withdraw:
`DELETE` (status `cancelled`).

**Approve** from a `running` or `draft` season (else 409 `family_season_invalid`), refused while the running season has
an action in progress (`league_job_running`). In one transaction:

- Running season and the person is a participant on the other track: SOR AMS of the new track from their ranks
  (`PersonRanksProvider`, 6-hour cache; WCA failure → 503 `wca_unavailable`, nothing changed) over the season's **start**
  max-rankings snapshot of that track, stored as a `mid_season_join` snapshot; track, division (Familiares 1; Liga:
  `Divisions.PlaceMidSeason` with the last closed standard season's resulting division) and SOR AMS updated; their
  results and standing rows deleted; `family_held` recomputed (3 or more). Then a `rescore` job is queued (if another
  action started in between: 409 `family_rescore_pending`, the approval stays). Manual adjustments are kept.
- Running season but not a participant: only recorded (they enter on that track when they join).
- Draft season: recorded; a computed start proposal is voided (`proposed_at` = null) so it is recomputed.

**Reject** with a reason of 3-500 characters (`family_reason_invalid`). Both send `league/family-request-resolved`
(category `league`, deduplicated per request) to the member when they have their own access and to every guardian.

**Card** (`GET /family-requests/{id}`): request, membership now, place in the running season, the seasons it can be
approved from (with the member's Liga points there), and the WCA profile (`PersonRanksProvider.GetProfileAsync`: records,
competition count, first year = the WCA ID's first four digits, events with Familiares first) with the **level in
Familiares**: SOR AMS over the family events and the family start max rankings of the running season (else the first
draft season with a proposal), and the place among that season's Familiares participants by SOR AMS. A WCA failure
leaves `profile` null with `profileError: wca_unavailable`.

## Panel API

Under `/api/admin/league`, board only (`board` policy), `Cache-Control: private, no-store`, CSRF on mutations, every
mutation audited (`league.*`). Errors are problem details with a Spanish `title` and a `code`.

| Method and path | What |
| --- | --- |
| `GET /seasons`, `POST /seasons` | List; create a draft season |
| `GET /seasons/{id}`, `PUT /seasons/{id}` | Detail (settings, competitions with processing summary, division sizes, last job); update while draft |
| `GET /seasons/{id}/candidates` | Madrid competitions inside the season dates (marks the ones already added) |
| `PUT /seasons/{id}/competitions/{competitionId}` | Add or recategorize (`bronze`, `silver`, `gold`); recategorizing a processed competition queues its re-processing (`rescorePending` in the detail until done) |
| `DELETE /seasons/{id}/competitions/{competitionId}` | Remove (remembered in `removed_competitions`); rewrites the standings if the season is running |
| `POST /seasons/{id}/competitions/{competitionId}/process` | `{refresh}` → job (202 with the job) |
| `GET /seasons/{id}/competitions/{competitionId}/results` | Scored rows by track and division |
| `POST /seasons/{id}/start-proposal` | `{rebalance}` → job |
| `POST /seasons/{id}/start` | Confirm the start (recent sign-in) |
| `POST /seasons/{id}/rescore`, `POST /seasons/{id}/close-proposal` | → job |
| `POST /seasons/{id}/close` | Confirm the close (recent sign-in) |
| `GET /seasons/{id}/participants` | Participants with their standing (points, rank, movement, next division) |
| `GET /seasons/{id}/adjustments`, `POST /seasons/{id}/adjustments` | Manual adjustments `{accountId, points, reason}` |
| `GET /jobs/{jobId}` | Job status (the panel polls the season detail every second while its last job runs) |
| `GET /opt-outs`, `POST /opt-outs`, `DELETE /opt-outs/{accountId}` | "No participa" by WCA ID; adding one removes the person from draft and running seasons and queues a rescore (all positions and points recomputed); refused with 409 `league_job_running` while the running season has an action in progress |
| `GET /family-requests` | Familiares inbox: pending (oldest first) and the last 100 resolved, with names, who sent it, and the Familiares size of the running season |
| `GET /family-requests/{id}` | Request card with the WCA profile (see "Familiares requests") |
| `POST /family-requests/{id}/approve` | `{seasonId}` → `{accountId, kind, rescoreSeasonId, proposalReset}` |
| `POST /family-requests/{id}/reject` | `{reason}` → 204 |
| `GET /wca-pending` | Members without a WCA ID: `withoutWcaAccount`, `waitingWcaId` (name, username, last reminder) and pending `matches` |
| `POST /wca-pending/remind` | `{accountIds}` (null = all without a WCA account) → `{sent, skipped}`; audited `league.wca_reminders_sent` (counts) |
| `DELETE /wca-pending/matches/{matchId}` | Dismiss a pending match (404 otherwise); audited `league.wca_match_dismissed` |

Code: `Admin/LeagueAdminEndpoints.cs`, `Admin/LeagueAdminQueries.cs` (read models), `Admin/LeagueAdminModels.cs`,
`Application/LeagueJobService.cs`, `Application/OptOutService.cs`, `Application/FamilyRequestService.cs`. Panel: `panel/src/api/league.ts`,
`panel/src/lib/league.ts` (labels, tested), `panel/src/pages/league/`. Screens: [functional page](../functional/league.md).

## Public API

Anonymous, `Cache-Control: public, max-age=300`. Draft seasons are never shown. "Current season" = the running (or
closing) one, else the last closed one. Names are the public WCA names; nothing else personal is exposed.

| Method and path | What |
| --- | --- |
| `GET /api/league/seasons` | Seasons with code, dates, status, whether Familiares is held, and which one is current |
| `GET /api/league/standings?season=&track=` | Standings of a season (none = current) and track (`standard`, default, or `family`): divisions with rank, name, WCA ID, points, tie flag (with the SOR AMS that orders it), movement (`up`/`down`, the zone while running); the season's competitions; `updatedAt` = last competition processed (or the start). 404 unknown season, 400 unknown track |
| `GET /api/league/seasons/{code}/competitions/{competitionId}?track=` | One competition: per division position, name, WCA ID, SOR, points, tie and full-tie flags |
| `GET /api/me/league` | Signed in (the account being acted on): status (`participating`, `no_season`, `no_wca_id`, `opted_out`, `not_participating`), division, size, rank, points, movement and the competitions scored. `family`: in Familiares or not, why a request cannot be sent (`blocked`), the pending request and the last resolved one. Never cached |
| `POST /api/me/league/family-request`, `DELETE /api/me/league/family-request` | Ask to join or leave Familiares `{kind, comment}`; withdraw the pending request. CSRF; audited `league.family_request_created` / `_cancelled` |

Code: `Public/LeaguePublicEndpoints.cs`, `Public/LeaguePublicQueries.cs`, `Public/LeaguePublicModels.cs`. Web pages:
[web frontend](web-frontend.md); screens: [functional page](../functional/league.md#public-pages).

**Standings CSV** (panel): `POST /api/admin/league/seasons/{id}/export` → `liga-{code}.csv` (UTF-8 with BOM, `;`, both
tracks: División, Puesto, Nombre, WCA ID, Puntos, Empate, Movimiento; spreadsheet formulas neutralised). Only public data,
so no recent sign-in; audited `league.standings_exported`.

## Erasure

League data is **kept** when an account is erased, in every season (running, closing and closed): it is public WCA data
(name, WCA ID, results) and removing it would leave odd gaps in the history (board decision 2026-12-31, D-084,
data-protection question 16). The rows keep the account id, which then points to the anonymised account row; the names
shown are the stored WCA names. An erased person is no longer a member, so they do not enter later seasons.

Only the scoring data stays (board decision 2026-12-31, data-protection question 17): the **Familiares requests** of the
account (with the member's comment and the board's reason), its **WCA reminders** and **"¿Eres tú?" matches** are deleted. `AccountErasureService` (Membership) writes
`AccountErased` (Membership contracts) to its outbox inside the erasure transaction; `LeagueErasureHandler` deletes the
rows (idempotent: running the erasure again publishes it again). The "no participa" mark stays, so the person stays out
of the public standings. Requests that this account sent or resolved for someone else stay (they belong to that person).

## Tests

`tests/Ams.League.Tests` has one or more tests per rule. `tests/Ams.Api.IntegrationTests/League` runs a whole season against
PostgreSQL and the fake WCA (start proposal, competition with a late member, snapshot reuse and refresh, adjustment,
close, next season and rebalance) and the validations. `The_board_runs_a_season_through_the_panel_api` drives the same through HTTP: validation titles, jobs (including a failed one before the results are published), adjustment, "no participa" with its rescore, close, and 403 for a content editor. They also check the public standings (cache header, WCA names, 400 and 404), the competition results and "Mi cuenta", `The_standings_export_lists_both_tracks_as_csv` checks the CSV export, and `Familiares_requests_go_from_mi_cuenta_to_the_board_and_back` covers a request from "Mi cuenta", the inbox and card (WCA profile, level), approval for the running season (track change, rescore, e-mail), a rejected leave request with its reason, a withdrawn request, an approval for a draft season applied by its start proposal, a non-member refused, and the erasure of a requester deleting their requests and keeping their scores. `The_nightly_job_adds_madrid_competitions_follows_the_accounts_and_scores_finished_competitions` covers the added competitions (Bronce, by start date: one starting the day before the season is left out, a removed one is not added again), a mid-season join that scores an earlier competition, a recent member who does not, a participant who lost the WCA ID, the e-mails, a category changed after processing recomputed by the next night, and the recurring entry point queuing the job. The panel API test checks that a category change recomputes the points at once. `Members_without_a_wca_id_are_reminded_after_a_madrid_competition_and_told_about_name_matches` covers the reminder (not to a member waiting for the ID), the match of a new WCA ID (not of an older one), nothing repeated the next night, the panel list, the cooldown, dismissing and the match forgotten once the member links an ID; `NameMatchingTests` the name rule. They include both reglamento examples:

- Overall position against division position.
- Pepe returning to his resulting division.

Back to [technical index](README.md).

# Liga AMS: engine

The Liga AMS and Liga Familiares (phase 2) are computed by a **pure engine** in `src/Modules/Ams.League/Domain`: no
database, HTTP, files, clock or randomness. It receives snapshots (ranks, results, membership periods, standings) and
returns results; with the same inputs it always returns the same output, so any recalculation is repeatable.
`EnginePurityTests` fails the build if the engine starts depending on I/O, a clock or `Random`.

The rules come from the **Reglamento Liga AMS** ([PDF](../../web/public/docs/reglamento-liga-ams.pdf)). Where the
older notes and the reglamento differ, the reglamento wins.

Status: engine done (PR 1). Data, WCA import, panel, public pages and the nightly job come in the next PRs.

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
- **Order.** SOR, then the season SOR AMS (start or mid-season join), then WCA ID. Equal SOR and equal SOR AMS is flagged
  `NeedsReview`.
- **Positions.**
  - Equal SOR **share the shown position**: `1 + people with a lower SOR`, overall and per division.
  - They are flagged `Tied`, with the SOR AMS that broke the tie.
- **Points** follow the tie-broken order inside the division: `max(X − (order − 1), 0) × multiplier`.
  - X is the season maximum, or the Familiares maximum.
  - The multiplier is 1, 2 or 3 for Bronce, Plata or Oro.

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

## Tests

`tests/Ams.League.Tests` has one or more tests per rule. They include both reglamento examples:

- Overall position against division position.
- Pepe returning to his resulting division.

Back to [technical index](README.md).

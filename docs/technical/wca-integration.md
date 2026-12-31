# WCA integration (`Ams.Wca`)

Library `src/Integrations/Ams.Wca`: a typed client for the public WCA API, the OAuth client of "Entrar con la WCA", plus test doubles. It has no database, no jobs and no endpoints; the Competitions module consumes the API client (see "Competitions sync" below) and the Identity module the OAuth client and `GetUserWcaIdAsync` ([wca-account](wca-account.md)).

## Public surface

| Type | Purpose |
| --- | --- |
| `IWcaClient` | `GetUpcomingCompetitionsAsync(countryIso2, start, ct)` (cancelled skipped), same with `includeCancelled`, `GetCompetitionAsync(id, ct)` (null on 404) and `GetUserWcaIdAsync(userId, ct)` (`GET users/{id}`, reads only `wca_id`; null on 404 or when never competed; the payload's e-mail is never read). League (phase 2): `GetCompetitionResultsAsync(id, ct)` (`GET competitions/{id}/results`; event, round type, `pos`, WCA ID only; empty while unpublished or on 404) and `GetPersonRanksAsync(wcaId, ct)` (`GET persons/{wcaId}`; public name and the world rank of the single and average per event; null on 404) |
| `WcaResult`, `WcaPersonRanks`, `WcaEventRanks`, `WcaRoundTypes` | League records; `WcaRoundTypes.Order` is the WCA round type rank (qualification `h`/`0` < first `d`/`1` < `b` < second `2`/`e` < `g` < semi `3` < final `c`/`f`) |
| `WcaCompetition` | record: `Id, Name, City, CountryIso2, StartDate, EndDate, AnnouncedAt, CancelledAt, Url, Venue, Raw` (+ `IsCancelled`) |
| `MadridDetector` | `IsMadrid(city)` / `IsMadrid(competition)` |
| `AddWcaClient(services, configuration)` | registers options, client, resilience, rate limiter, detector |
| `Ams.Wca.Testing.FakeWcaClient` | in-memory double (`Add(...)`, `UserWcaIds`, `Results`, `PersonRanks`, `FailWith`, `CallCount`) |
| `IWcaOAuthClient`, `WcaOAuthOptions`, `WcaPerson`, `WcaPkce`, `WcaIds` | OAuth sign-in with the WCA, see below |
| `AddWcaOAuth(services, configuration)` | registers the OAuth options and client (the simulator fake when `Wca:OAuth:Simulator=true`) |
| `Ams.Wca.Testing.FakeWcaOAuthClient` | test/simulator double: `IssueCode(person, challenge, redirectUri)` plays the consent screen; codes are single use and checked against the PKCE verifier |

`Raw` is the response object as a `JsonElement`, **without `delegates` and `organizers`** (they carry personal data such as emails and are not needed). Everything else is kept so new columns can be derived later.

## Endpoints used

- `GET {BaseUrl}competitions?country_iso2=ES&start=YYYY-MM-DD&page=N`
- `GET {BaseUrl}competitions/{id}`
- `GET {BaseUrl}competitions/{id}/results` (League)
- `GET {BaseUrl}persons/{wcaId}` (League, SOR AMS ranks; cached 6 hours in `league.person_ranks`)

Only public data; no authentication.

## Pagination

Pages are requested from `page=1` until an **empty array** is returned (25 per page, `total` and `per-page` headers exist but are not relied on). Order is never assumed; duplicates across pages are collapsed by id. `Wca:MaxPages` (default 100) is a safety valve. Entries with a non-null `cancelled_at` are skipped unless `includeCancelled` is true.

## Resilience and rate limit

Handler chain (outer to inner): standard resilience pipeline, then the rate limiter, then the network.

- Total timeout 30 s per logical call, 10 s per attempt.
- Retries (2): on network errors, 408, 429 and 5xx. Delay 2 s, then 5 s. A `Retry-After` header (seconds or HTTP date) replaces the delay, capped at 10 s.
- Circuit breaker: Polly defaults of the standard handler (sampling window = 2 x attempt timeout).
- One shared limiter (token bucket, 1 token per second, queued) as a singleton, so all callers in the process together send at most 1 request/second, retries included.

## Configuration

| Key | Env var | Default |
| --- | --- | --- |
| `Wca:BaseUrl` | `Wca__BaseUrl` | `https://www.worldcubeassociation.org/api/v0/` |
| `Wca:UserAgent` | `Wca__UserAgent` | `AMS-Web (contacto@speedcubingmadrid.org)` |
| `Wca:MadridKeywords` | `Wca__MadridKeywords__0`, `__1`, ... | `["Madrid"]` |
| `Wca:MinRequestInterval` | `Wca__MinRequestInterval` | `00:00:01` |
| `Wca:TotalTimeout` / `AttemptTimeout` | `Wca__TotalTimeout` / `Wca__AttemptTimeout` | `00:00:30` / `00:00:10` |
| `Wca:RetryDelays` | `Wca__RetryDelays__0`, `__1` | `00:00:02`, `00:00:05` |
| `Wca:MaxRetryAfter` | `Wca__MaxRetryAfter` | `00:00:10` |
| `Wca:MaxPages` | `Wca__MaxPages` | `100` |

Array defaults are applied in code when the key is absent or empty, because the .NET configuration binder appends to non-empty default arrays instead of replacing them. `BaseUrl` is validated at startup. The last five keys exist mainly so tests can run with millisecond delays.

## OAuth: sign in with the WCA

`WcaOAuthClient` (named HttpClient `Ams.Wca.OAuth`, same User-Agent, 15 s timeout, **no retries**: an authorization code is single use):

- `BuildAuthorizeUrl(redirectUri, state, codeChallenge)` → `AuthorizeUrl?response_type=code&client_id&redirect_uri&scope=public&state&code_challenge&code_challenge_method=S256`.
- `GetPersonAsync(code, redirectUri, codeVerifier)` → `POST TokenUrl` (form: `grant_type=authorization_code`, `code`, `redirect_uri`, `client_id`, `client_secret`, `code_verifier`), then `GET MeUrl` with the Bearer token → `WcaPerson(UserId, WcaId?, Name, CountryIso2?)`. Any failure throws `WcaOAuthException` without the secret, code or token in the message. The token is not kept.
- Scope `public` only: no e-mail, no birth date from the WCA. PKCE is sent although the WCA's Doorkeeper does not enforce it; the `state` bound to a protected cookie is the CSRF protection.

| Key | Env var | Default |
| --- | --- | --- |
| `Wca:OAuth:ClientId` | `Wca__OAuth__ClientId` | empty = "Entrar con la WCA" disabled (start 404, buttons hidden) |
| `Wca:OAuth:ClientSecret` | `Wca__OAuth__ClientSecret` | empty (secret: `/opt/ams/.env` only) |
| `Wca:OAuth:AuthorizeUrl` / `TokenUrl` / `MeUrl` | `Wca__OAuth__AuthorizeUrl`, ... | `https://www.worldcubeassociation.org/oauth/authorize`, `.../oauth/token`, `.../api/v0/me` |
| `Wca:OAuth:Simulator` | `Wca__OAuth__Simulator` | `false`; `true` only in local dev (refused when `App:Mode=Production`) |

The WCA OAuth application must list the redirect URI `<App:PublicBaseUrl>/api/auth/wca/callback` (https outside localhost).

## Madrid detection (Q-010, whole Comunidad de Madrid confirmed by the board 2026-12-14)

Real data (recorded 2026-11-15, Spanish competitions):

- `city` is `"<City>, <Province>"` for most competitions (`Écija, Sevilla`, `El Vellón, Madrid`, `Barakaldo, Bizkaia`) but only `"<City>"` for some (`Madrid`, `Lugo`, `Cañamares`). The province part is not guaranteed.
- A town in the Community of Madrid is written with `, Madrid` (`El Vellón, Madrid`), so a keyword match treats the whole region as Madrid. This matches the old plugin's behaviour ("city contains Madrid") and the association's scope; if the board wants only the municipality, change the keyword list.
- Names with accents and apostrophes occur (`Écija`, `L'Eliana`).

`MadridDetector` therefore normalises (case, diacritics, punctuation to spaces) and matches **whole words**, so `Madridejos, Toledo` (a real town) does not match. Keywords are configurable (`Wca:MadridKeywords`), e.g. add `Alcalá de Henares` if a venue ever reports only that city.

`venue` can contain Markdown (`[Ajedrez con Cabeza](https://ajedrezconcabeza.com/)`); consumers must not render it as HTML.

## Fixtures and tests

`tests/Ams.Wca.Tests/Fixtures/` holds trimmed real responses (delegates/organizers removed): `competitions-es-page1.json` (9 competitions) and `competition-MadridChessOpen2026.json`. Tests use a stub `HttpMessageHandler` with millisecond delays: pagination, duplicates, cancelled, retry on 503, give-up, 404, `Retry-After`, rate spacing, configuration, Madrid detection, fixtures. No test calls the network.

## Competitions sync (module `Ams.Competitions`, M1.6)

The module keeps a local mirror of upcoming Spanish competitions so the public site never calls the WCA at request time.

```mermaid
flowchart LR
  Job["Hangfire sync-competitions<br/>01:15 Europe/Madrid, queue heavy"] --> Sync[CompetitionSyncService]
  Sync -->|"IWcaClient: ES, start >= today, cancelled included"| WCA[(WCA API)]
  Sync -->|upsert| T[(competitions.competitions)]
  Sync -->|new competition| O[(competitions.outbox_messages)]
  T --> Q["GET /api/competitions/upcoming"]
  Q --> Web["Astro /eventos"]
```

- **Job**: recurring job `sync-competitions`, cron `15 1 * * *` evaluated in `Europe/Madrid`, queue `heavy`. Id and cron are constants in `Contracts/CompetitionsJobs`; the host registers the job in `HangfireSetup.RegisterRecurringJobs` and it calls `ICompetitionsApi.SyncAsync`. Not registered when `Hangfire:Enabled=false` (tests).
- **Algorithm**: fetch everything first (all pages, cancelled included, `start` = today in Madrid); if the WCA is down the call throws and nothing is written (Hangfire retries). Then, per competition id: update the existing row in place (never delete and recreate) or insert a new one. `is_madrid` is recomputed on every run with `MadridDetector`, so a keyword change applies at the next sync. `cancelled_at` is copied from the WCA; the row is kept but hidden from listings (un-cancelling restores it).
- **`CompetitionAnnounced`** (`Contracts`): raised when a row is created and the competition is not cancelled; written to `competitions.outbox_messages` in the same transaction as the row, so it is emitted exactly once per competition (delivery to handlers is at-least-once, D-017). Payload: `WcaId, Name, City, StartDate, EndDate, IsMadrid, Url`. No handler yet (the notification mail is a later task).
- **Ongoing competitions**: the WCA query uses `start >= today`, so a competition that already started is no longer fetched; its row stays and keeps showing until `end_date` passes (listings filter `end_date >= today`). Rows that vanish from the WCA response are not touched (known limitation: a competition removed outright instead of cancelled stays until it ends).
- **Personal data**: `raw` comes from `WcaCompetition.Raw`, already stripped of delegates and organizers (emails).
- **Concurrency**: the `heavy` queue has one worker; two overlapping runs would collide on the primary key, the second would fail and retry.

### Endpoint

`GET /api/competitions/upcoming?scope=madrid|spain` (anonymous, DB only). `scope` defaults to `madrid`; anything else answers 400 (validation problem details). Returns competitions that are not cancelled and have `end_date >= today (Madrid)`, ordered by start date, end date, name.

```json
{
  "scope": "madrid",
  "lastSyncedAt": "2026-11-17T00:15:03+00:00",
  "competitions": [
    { "id": "MadridOpen2027", "name": "Madrid Open 2027", "city": "Madrid",
      "startDate": "2027-03-14", "endDate": "2027-03-15",
      "url": "https://www.worldcubeassociation.org/competitions/MadridOpen2027", "isMadrid": true }
  ]
}
```

`lastSyncedAt` is the latest `last_synced_at` in the table (null while it is empty). `url` falls back to the WCA competition page when the WCA gave none.

**Caching**: the response is cached in process memory per scope for **5 minutes** (`UpcomingCompetitionsCache`, singleton) and every successful sync clears it. A small memory cache is used instead of ASP.NET output caching because the latter needs `UseOutputCache()` in the host pipeline (owned by the host). The web adds its own 10-minute page micro-cache on top (see [web-frontend](web-frontend.md)), so a page can be about 15 minutes behind the database.

### Registration notes

`AddCompetitionsModule` calls `AddWcaClient` (the host does not). It registers `MadridDetector` itself first because that class has two public constructors and the DI container cannot choose between them (the `TryAddSingleton<MadridDetector>` inside `AddWcaClient` would fail at startup).

### Tests

`tests/Ams.Api.IntegrationTests/CompetitionsTests.cs` (Testcontainers PostgreSQL, `FakeWcaClient` swapped into the host): idempotent upsert, in-place update, Madrid flag, cancelled handling, announced event once, WCA failure leaves data untouched, endpoint scope filtering/ordering/past exclusion, invalid scope, cache behaviour.

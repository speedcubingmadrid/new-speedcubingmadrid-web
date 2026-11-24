# Coverage

Run everything with `scripts/coverage.sh [dotnet|web|panel|all]` (Git Bash on Windows, any shell on Linux). Output goes to the git-ignored `coverage/` folders.

- **.NET**: `coverlet.collector` (pinned in `Directory.Packages.props`) configured by `coverage.runsettings` (product assemblies `Ams.*` only, test assemblies excluded, auto-properties skipped). `dotnet test Ams.slnx --settings coverage.runsettings --collect "XPlat Code Coverage" --results-directory coverage/dotnet` writes one Cobertura file per test project; `scripts/coverage-summary.mjs dotnet <dir>` merges them by source line and prints the lines covered per assembly and per `Domain` / `Application` folder. The integration suite needs Docker (Testcontainers); the whole run takes about 2.7 minutes.
- **web/ and panel/**: `npm run coverage` (vitest 5.1.0 with `@vitest/coverage-v8` 5.1.0, configured in `web/vitest.config.ts` and `panel/vite.config.ts`), summarised by `scripts/coverage-summary.mjs vitest <coverage-summary.json>`.

Target: 70 % of lines in domain and application code (spec M6.1).

## Result (2026-11-21, 947 .NET tests, all green)

| Scope | Lines |
| --- | --- |
| All product assemblies | 93.8 % (12 159 / 12 961) |
| `Ams.Identity` / `Membership` / `Audit` / `Competitions` / `Content` | 98.5 / 97.1 / 93.6 / 97.7 / 96.9 % |
| `Ams.Messaging` / `Pdf` / `Api` | 92.5 / 95.0 / 77.3 % |
| `Ams.Stripe` / `Ams.Wca` | 75.2 / 75.9 % |
| `Ams.SharedKernel` | 62.9 % (measured before the converter tests added in M6; infrastructure helpers) |
| Domain folders | Identity 95.4, Membership 97.7, Competitions 97.3, SharedKernel 78.6 % |
| Application folders | Competitions 100, Membership 100, Messaging 73.5 % |
| `web/` (vitest) | 37.8 % overall: `src/lib` 81.7 %, `src/lib/client` 92.8 %, `blocks` 100 %; Astro and React components 0 % |
| `panel/` (vitest) | 32.3 % overall: `src/lib` 89.1 %, `src/api` 52.8 %; pages and components 0 % |

The front-end numbers are low because the unit tests cover logic (libraries, clients, schemas) and the UI is exercised by the Playwright E2E specs, which are not part of the coverage figure.

Back to [technical index](README.md).

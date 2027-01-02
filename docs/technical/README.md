# Technical documentation

How the system is built and operated. Files are added as the work lands.

| Document | Content | Status | Added in |
| --- | --- | --- | --- |
| [architecture.md](architecture.md) | Modules, module rules, events and outbox | done | M0 |
| [data-model.md](data-model.md) | Schemas, migrations, conventions | done (grows) | M0 |
| [configuration.md](configuration.md) | Every config key / env var | done (grows) | M0 |
| [auditing-and-logging.md](auditing-and-logging.md) | Audit log, sensitive-access log, Serilog masking, error alerts | done | M0 |
| [local-development.md](local-development.md) | Run the stack locally | done | M0 |
| [infrastructure.md](infrastructure.md) | Topology, files, INFRA-REVIEW list (defaults, pending review) | done (defaults) | M0 |
| [environments.md](environments.md) | Staging mode and cutover checklist | done (defaults) | M0 |
| [operations.md](operations.md) | Backup, restore, alerts, server files and deploys | done (defaults) | M0 |
| [acceptance.md](acceptance.md) | MVP acceptance matrix: every criterion mapped to automated test, E2E spec, manual step or blocker | done (M6) | M6 |
| [coverage.md](coverage.md) | How to run coverage (.NET, web, panel) and the latest numbers | done (M6) | M6 |
| [e2e-tests.md](e2e-tests.md) | Playwright E2E suite (`e2e/`): prerequisites, how to run, rate-limit pacing, coverage per spec, mapping to the MVP checklist, known gaps | done (M6.1) | M6 |
| [ci-cd.md](ci-cd.md) | CI jobs, accepted Trivy findings, Terraform plan/apply workflow (D-064), deploy workflow (D-066) | done | M0 |
| [aws-setup.md](aws-setup.md) | One-off AWS account setup: region, budget, admin user, bootstrap script (state bucket, OIDC provider, GitHub roles), GitHub environment variables, deploy SSH key, creating the server | bootstrap done; server pending | M0 |
| [github-settings.md](github-settings.md) | Repository settings no workflow can apply: visibility, rulesets, required checks, code security, environments, variables | steps written, user to apply | M0 |
| [membership.md](membership.md) | `membership` schema: profile data, guardian data, consents, age rules, `/api/me/profile`, `/guardian-data`, `/consents` | partial (periods, states, reminders rules M3.3; checkout and webhooks M3.4+) | M2 |
| [contact.md](contact.md) | Contact form endpoint: validation, ALTCHA, rate limit, mail with Reply-To, nothing stored | done | M1 |
| [identity.md](identity.md) | Validation, usernames, data model, passwords/HIBP, cookie sessions, CSRF, auth endpoints, tokens, rate limits, ALTCHA | partial (profile/consents M2.7, mail M2.10) | M2 |
| [admin-auth.md](admin-auth.md) | Admin cookie scheme, policies, dev login, CSRF, Hangfire access, admin people API | dev login only (Google OIDC = M2.9) | M4 |
| [wca-account.md](wca-account.md) | Sign in / sign up / link with the WCA: OAuth flow, state cookie, password removal, notice, nightly WCA ID check, simulator | done | P1 |
| [guardianships.md](guardianships.md) | Parents and guardians managing child accounts: acting as a ward (server-side session state), invitations, own access, rules, endpoints, board actions | PR 1 done (PR 2: join wizard, mails to all guardians, 18th birthday) | P1 |
| [wca-integration.md](wca-integration.md) | WCA API client, resilience, Madrid detection, competitions sync job, table and endpoint | done | M1 |
| [web-frontend.md](web-frontend.md) | Astro structure, scripts, env vars, micro-cache + purge, layout | done (grows) | M1 |
| [content-blocks.md](content-blocks.md) | Block catalogue and the JSON Schema contract for the phase-3 editor | done | M1 |
| [analytics.md](analytics.md) | Cookieless analytics: Caddy masked log, weekly GoAccess timer, weekly summary mail job, config | done (defaults, server untested) | M1 |
| [messaging.md](messaging.md) | E-mail queue (`IEmailService`), `email_log`, Hangfire retries, MJML/Scriban templates, how to add one | done (Gmail transport and bounce reader pending, U-05) | M2 |
| _admin-auth.md_ | Google admin login | planned | M2 |
| [stripe.md](stripe.md) | `Ams.Stripe`: gateway, fake, pinned API version, webhook verification, dashboard steps | partial (code done, no account yet) | M3 |
| [membership-billing.md](membership-billing.md) | Stripe webhook pipeline, handlers, period and payment application, `membership-expire` job, dev simulator | done (M3.5) | M3 |
| [payments-fiscal-data.md](payments-fiscal-data.md) | `membership.payments` columns: Stripe source of each, rounding, refunds, manual payments, advisor questions | done (M3.11) | M3 |
| [google-groups-and-drive.md](google-groups-and-drive.md) | Members' Google Group sync, "Guardar en Drive" for exports, the Google Admin setup they need | done (phase 1) | P1 |
| [league.md](league.md) | Liga AMS: pure engine (SOR AMS, eligibility, scoring, standings, promotions and relegations, divisions), `league` schema, WCA results and ranks, season services | engine + data done (panel and web pending) | P2 |
| [galleries.md](galleries.md) | Galleries: Drive sync (`sync-galleries`), SkiaSharp processing, `content` tables, members' and panel API, storage volume, deviations (D-090) | server and panel done; web pages next PR | P3 |
| [membership-admin.md](membership-admin.md) | Member admin API (list, file, reveal, manual membership, termination, export) and `GET /api/members/public` | done (M4, Membership side) | M4 |
| [member-documents.md](member-documents.md) | Members-only documents: endpoints, storage (`MemberDocuments:Path`), manifest, magic-byte checks, path safety, audit | done | menu round |
| [admin-panel.md](admin-panel.md) | Admin SPA (`panel/`): stack, serving through Caddy, screens, client | partial (scaffold, M4.1) | M4 |
| [security.md](security.md) | Headers and CSP (hash decision), API hardening, board security alerts, checklist status table, user-side steps | done (M5 application/CI/alerts) | M5 |
| [data-protection.md](data-protection.md) | Data inventory per table, encryption, retention jobs, "Mis datos" export (JSON/PDF), deletion request and erasure, no-sensitive-data-in-logs test, legal open questions | done (M5 data protection) | M5 |
| [incident-response.md](incident-response.md) | 5-step incident plan, GDPR notification, WordPress follow-ups | done (plan; drills and names are user-side) | M5 |

When a document is created, replace the italic name with a link and set the status.

Back to [docs index](../README.md).

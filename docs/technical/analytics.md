# Cookieless analytics

The public site is measured without cookies, scripts or third parties: Caddy writes an access log with masked IP addresses, a weekly host job turns it into a GoAccess report, and the API mails a short summary to the board. Nothing runs in the visitor's browser, so no consent banner is needed for it (see [data-protection.md](data-protection.md)).

```mermaid
flowchart LR
    visitor --> caddy["Caddy (access.log, IP masked)"]
    caddy --> vol[("volume caddy_logs")]
    timer["systemd timer, Mon 07:00"] --> script["analytics-report.sh"]
    vol --> ga["GoAccess container (pinned)"]
    script --> ga
    ga --> files["STATUS_DIR/analytics: report.html + summary.json"]
    files -->|read-only mount| api["API job analytics-report, Mon 09:00"]
    api -->|IEmailService, system/analytics-report| board["Board address"]
```

## 1. Caddy access log (`deploy/Caddyfile`)

Already in place since M0 and slimmed for analytics. `log` writes JSON to `/var/log/caddy/access.log` (volume `caddy_logs`, rolled daily and at 10 MB, uncompressed, rolled files kept 90 days) through `format filter`:

| Field | Treatment |
| --- | --- |
| `request>remote_ip`, `request>client_ip` | `ip_mask`: IPv4 /24, IPv6 /48 (installed Caddy: v2.11.9) |
| `request>headers>Cookie`, `Authorization` | deleted |
| `request>uri` query | `token` parameter deleted (e-mail confirmation / reset / close-sessions links) |
| `resp_headers`, `request>tls` | deleted (the CSP alone was ~2 KB per line) |

What stays: time, method, host, path, status, size, duration, `User-Agent`, `Referer`. After editing the Caddyfile (bind-mounted) run `docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml exec caddy caddy reload --config /etc/caddy/Caddyfile`.

## 2. Weekly report (`deploy/scripts/analytics-report.sh`)

`deploy/systemd/ams-analytics.timer` (Mondays 07:00 Europe/Madrid) starts `ams-analytics.service`, which runs the script. The script runs a **pinned** GoAccess container (`allinurl/goaccess:1.9.4` by digest `sha256:9f8273d6…`, override with `GOACCESS_IMAGE`) with the log volume mounted read-only:

```
goaccess <access*.log written in the last 7 days> --log-format=CADDY --no-query-string --ignore-crawlers -o report.html -o summary.json
```

Outputs go to `$STATUS_DIR/analytics/` (`STATUS_DIR` default `/opt/ams/status`), written to a temp folder and renamed, world-readable (the API container runs as another uid). Environment: `STATUS_DIR`, `LOG_VOLUME` (default `ams_caddy_logs`), `GOACCESS_IMAGE`. The logs are kept 90 days (B10), so the script passes GoAccess only the files written in the last 7 days (`find -mtime -7`: the live file plus the daily rolls of the past week); with no such file it fails instead of reporting nothing.

Install on the server (as `ubuntu`, emergency SSH; **done on staging 2026-12-10**):

```bash
sudo cp /opt/ams/deploy/systemd/ams-analytics.* /etc/systemd/system/
sudo systemctl daemon-reload && sudo systemctl enable --now ams-analytics.timer
sudo systemctl start ams-analytics.service && sudo journalctl -u ams-analytics.service -n 20 --no-pager   # first run by hand
```

First run on staging: report in 3 s (`report.html` 742 KB, `summary.json` 19 KB, mode 644); a sample access log line had `remote_ip`/`client_ip` with the last octet zeroed. The staging report includes the load test of 2026-12-10 (about 106,000 requests from one masked IP) until the logs roll over. The mail job is off by default (`Analytics__Enabled=false`); the Gmail transport it needs exists since C5, so it can be switched on per environment.

## 3. Mail job (`AnalyticsReportJob`, host)

`src/Ams.Api/Hosting/AnalyticsReportJob.cs`: recurring job `analytics-report` (cron `0 9 * * 1`, Europe/Madrid, `default` queue), registered in `HangfireSetup`. It lives in the API host, not in a module.

1. Does nothing unless `Analytics:Enabled=true` (default **false**); logs a warning and stops when `Analytics:BoardEmail`/`Analytics:ReportDir` are empty, `summary.json` is missing, older than `Analytics:MaxAgeDays` (8) or not a GoAccess JSON.
2. Extracts unique visitors, valid requests, the period, the five most viewed **pages** (paths under `/api`, `/admin`, `/health`, `/webhooks`, `/openapi`, `/_` are ignored; methods are added up) and the five top referring sites.
3. Queues `system/analytics-report` through `IEmailService` with the deduplication key `analytics-report:<generation time of the report>`, so the same report is never mailed twice (a rerun before the next timer is a no-op).

`TemplatedEmail` has no attachments, so the mail carries the key numbers and says the full HTML report is on the server (or links it when `Analytics:ReportUrl` is set). Publishing `report.html` behind authentication is an open item (INFRA-REVIEW IR-08). The mail is in [functional/emails.md](../functional/emails.md).

## Configuration

| Key | Default | Meaning |
| --- | --- | --- |
| `Analytics:Enabled` | `false` (dev compose: `true`) | Master switch of the job. |
| `Analytics:ReportDir` | empty (compose: `/data/status/analytics`) | Directory with `summary.json`; mounted read-only. |
| `Analytics:BoardEmail` | empty | Recipient (the web notifications address). Dev compose: `contacto@example.org`. |
| `Analytics:ReportUrl` | empty | Optional link to the HTML report. |
| `Analytics:MaxAgeDays` | `8` | Older summaries are not mailed. |

The compose files mount the host status directory read-only at `/data/status` (`STATUS_DIR`, default `/opt/ams/status`; dev: `<repo>/.local/status`, git-ignored). The same directory carries the backup heartbeat, see [operations.md](operations.md#backup).

## Local run

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up -d --build api
mkdir -p .local/status
STATUS_DIR="$PWD/.local/status" LOG_VOLUME=ams_caddy_logs deploy/scripts/analytics-report.sh   # needs bash and docker
# open .local/status/analytics/report.html in a browser
```

The job runs on its Monday schedule; to see the mail now, make Hangfire think the recurring job is overdue (the dashboard is read-only; the scheduler picks it up within seconds):

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml exec -T db psql -U ams -d ams \
  -c "update hangfire.hash set value = '1794000000000' where key = 'recurring-job:analytics-report' and field in ('CreatedAt', 'NextExecution')" \
  -c "update hangfire.set set score = 0 where key = 'recurring-jobs' and value = 'analytics-report'"
```

then read the mail in Mailpit (http://localhost:8025). Tests: `tests/Ams.Api.IntegrationTests/Admin/HostFilesTests.cs` (summary parser, job rules and deduplication); the template renders in `EmailRendererTests.Every_template_renders_with_its_sample_model`.

## Privacy notes

IPs are masked before they reach the disk, there are no identifiers, cookies or query strings, and the report shows aggregates only. Logs rotate (5 files). The weekly mail carries paths and referring hostnames, never addresses. Mention the measurement in the privacy policy (legal text, user side).

## INFRA-REVIEW

IR-08: GoAccess image digest pin, timer hour, who can read `report.html` (and whether to serve it behind the admin login), log retention versus reporting window, `STATUS_DIR` ownership on the server.

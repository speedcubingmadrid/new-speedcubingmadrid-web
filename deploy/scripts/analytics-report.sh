#!/usr/bin/env bash
# Weekly cookieless analytics: a pinned GoAccess container reads the Caddy access logs (IP already masked by Caddy) and
# writes report.html + summary.json to $STATUS_DIR/analytics. The API job `analytics-report` mails the summary.
# Installed and run on staging 2026-12-10 (report in 3 s). INFRA-REVIEW (IR-13): timer hour, publishing the report.
#
# Environment (from /opt/ams/.env or the systemd unit):
#   STATUS_DIR        host directory shared (read-only) with the API container (default /opt/ams/status)
#   LOG_VOLUME        docker volume holding the Caddy logs (default ams_caddy_logs: compose project "ams" + volume "caddy_logs")
#   GOACCESS_IMAGE    pinned GoAccess image (default 1.9.4 by digest: a moved tag cannot change what runs)
set -euo pipefail

STATUS_DIR="${STATUS_DIR:-/opt/ams/status}"
LOG_VOLUME="${LOG_VOLUME:-ams_caddy_logs}"
GOACCESS_IMAGE="${GOACCESS_IMAGE:-allinurl/goaccess:1.9.4@sha256:9f8273d6b46fcbb7cb9334a7e8d20a6167ec570080f62731e7b2cb45803b8a2f}"
OUT_DIR="$STATUS_DIR/analytics"

mkdir -p "$OUT_DIR"
# The API container runs as another uid: the files must be world-readable (nothing personal in them: masked IPs, no queries).
chmod 755 "$STATUS_DIR" "$OUT_DIR"

tmp="$(mktemp -d "$OUT_DIR/.tmp.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT
chmod 755 "$tmp"

echo "[analytics] running GoAccess over the Caddy logs"
# The container runs as root (the Caddy log files are root-only) and makes the outputs world-readable itself.
# access*.log = the live file plus the rotated ones (daily, uncompressed, kept 90 days, see deploy/Caddyfile). Only the
# files written in the last 7 days are read, so the weekly report covers the week and not the whole 90-day retention.
# --no-query-string: URLs without query (tokens never reach a report). --ignore-crawlers: bots out of the numbers.
docker run --rm \
  -v "$LOG_VOLUME:/logs:ro" \
  -v "$tmp:/out" \
  --entrypoint sh \
  "$GOACCESS_IMAGE" \
  -c 'set -- $(find /logs -name "access*.log" -mtime -7); [ "$#" -gt 0 ] || { echo "[analytics] no log written in the last 7 days" >&2; exit 1; }; goaccess "$@" --log-format=CADDY --no-query-string --ignore-crawlers --no-progress -o /out/report.html -o /out/summary.json && chmod 644 /out/report.html /out/summary.json'

# Rename last, summary after the report: the API job reads summary.json, so the report is already in place by then.
mv -f "$tmp/report.html" "$OUT_DIR/report.html"
mv -f "$tmp/summary.json" "$OUT_DIR/summary.json"
echo "[analytics] done: $OUT_DIR/report.html"

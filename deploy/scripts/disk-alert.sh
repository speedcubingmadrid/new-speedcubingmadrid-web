#!/usr/bin/env bash
# Disk usage alert stub: exits non-zero (and logs) when the root filesystem is above the threshold.
# INFRA-REVIEW (IR-05): UNTESTED stub. No notification channel is wired yet (Q-005):
# options are mail via the API (notificaciones-web@ group) or a Lightsail alarm.
set -euo pipefail

THRESHOLD="${DISK_ALERT_THRESHOLD:-75}"
usage="$(df --output=pcent / | tail -n1 | tr -dc '0-9')"

if [ "$usage" -ge "$THRESHOLD" ]; then
  echo "ALERT: root filesystem at ${usage}% (threshold ${THRESHOLD}%)" >&2
  # TODO: send a notification (not implemented).
  exit 1
fi
echo "disk ok: ${usage}%"

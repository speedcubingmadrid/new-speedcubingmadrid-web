#!/usr/bin/env bash
# Nightly backup (D7): database dump + server files, encrypted with age, uploaded to the bucket, pruned after 30 days,
# heartbeat for the Sistema page. Run by deploy/systemd/ams-backup.{service,timer} as the `deploy` user.
# INFRA-REVIEW (IR-05): retention, single bucket in the same account (no off-site copy yet).
#
# Two files per run, both encrypted to AGE_RECIPIENT (the private key is kept offline by two board members):
#   db-<stamp>.dump.age     pg_dump -Fc of the database
#   files-<stamp>.tar.age   keys/              Data Protection key ring (volume ams_keys, without it encrypted
#                                              columns cannot be read)
#                           member-documents/  members-only documents (volume ams_member_docs)
#                           env                /opt/ams/.env (database password and the other server secrets)
# The volumes are read through the running api container (`docker compose cp`), so the script does not depend on the
# Docker volume names.
#
# Environment (systemd unit: /opt/ams/.env for POSTGRES_*, /opt/ams/backup.env for the rest):
#   AGE_RECIPIENT                                   age public key (age1...)
#   BUCKET_NAME                                     Lightsail bucket name
#   AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY       bucket access key (Terraform output bucket_access_key_id/secret)
#   AWS_DEFAULT_REGION                              bucket region (eu-south-2)
#   AMS_ROOT        default /opt/ams (holds .env, release.env, deploy/docker-compose.yml)
#   BACKUP_DIR      local copies (default $AMS_ROOT/backups)
#   STATUS_DIR      host dir mounted read-only into the api; the heartbeat goes here (default $AMS_ROOT/status)
set -euo pipefail

: "${AGE_RECIPIENT:?AGE_RECIPIENT is required}"
: "${BUCKET_NAME:?BUCKET_NAME is required}"
ROOT="${AMS_ROOT:-/opt/ams}"
BACKUP_DIR="${BACKUP_DIR:-$ROOT/backups}"
STATUS_DIR="${STATUS_DIR:-$ROOT/status}"
RETENTION_DAYS="${RETENTION_DAYS:-30}"
POSTGRES_USER="${POSTGRES_USER:-ams}"
POSTGRES_DB="${POSTGRES_DB:-ams}"

# Same project name and env files as server-deploy.sh, or compose would look for another project's containers.
compose() {
  docker compose --project-name ams --env-file "$ROOT/.env" --env-file "$ROOT/release.env" \
    -f "$ROOT/deploy/docker-compose.yml" "$@"
}

stamp="$(date -u +%Y%m%dT%H%M%SZ)"
db_file="$BACKUP_DIR/db-$stamp.dump.age"
files_file="$BACKUP_DIR/files-$stamp.tar.age"

umask 077
mkdir -p "$BACKUP_DIR"
work="$(mktemp -d "$BACKUP_DIR/.work-XXXXXX")"
trap 'rm -rf "$work"' EXIT

echo "[backup] dumping database"
compose exec -T db pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc | age -r "$AGE_RECIPIENT" -o "$db_file"

echo "[backup] archiving key ring, member documents and .env"
compose cp api:/keys "$work/keys"
compose cp api:/data/member-documents "$work/member-documents"
cp "$ROOT/.env" "$work/env"
tar -C "$work" -cf - keys member-documents env | age -r "$AGE_RECIPIENT" -o "$files_file"

echo "[backup] uploading"
aws s3 cp --only-show-errors "$db_file" "s3://$BUCKET_NAME/backups/$(basename "$db_file")"
aws s3 cp --only-show-errors "$files_file" "s3://$BUCKET_NAME/backups/$(basename "$files_file")"

echo "[backup] pruning local files older than $RETENTION_DAYS days"
find "$BACKUP_DIR" -maxdepth 1 -type f -name '*.age' -mtime +"$RETENTION_DAYS" -delete

echo "[backup] pruning remote objects older than $RETENTION_DAYS days"
cutoff="$(date -u -d "-$RETENTION_DAYS days" +%Y%m%d)"
aws s3 ls "s3://$BUCKET_NAME/backups/" | awk '{print $4}' | while read -r name; do
  [ -n "$name" ] || continue
  day="$(echo "$name" | sed -E 's/^[a-z]+-([0-9]{8})T.*/\1/')"
  if [[ "$day" =~ ^[0-9]{8}$ ]] && [ "$day" -lt "$cutoff" ]; then
    aws s3 rm --only-show-errors "s3://$BUCKET_NAME/backups/$name"
  fi
done

# Heartbeat: the API reads it (Backup__HeartbeatFile=/data/status/backup-last-success, mounted read-only) for the Sistema page.
# Written atomically and world-readable (umask is 077 above, the API container runs as another uid); contains only a timestamp.
mkdir -p "$STATUS_DIR"
chmod 755 "$STATUS_DIR"
date -u +%FT%TZ > "$STATUS_DIR/.backup-last-success.tmp"
chmod 644 "$STATUS_DIR/.backup-last-success.tmp"
mv -f "$STATUS_DIR/.backup-last-success.tmp" "$STATUS_DIR/backup-last-success"
echo "[backup] done"

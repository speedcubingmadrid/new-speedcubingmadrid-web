# Operations

> **Status: the scripts below are defaults and have NOT been tested on real infrastructure** (INFRA-REVIEW IR-05). The local restore drill (M6.5) is recorded at the end of this file; the server drill is pending.

## Backup

`deploy/scripts/backup-db.sh`, run nightly at 04:00 (Europe/Madrid) by `deploy/systemd/ams-backup.timer` / `.service` as the `deploy` user. Two files per run, both encrypted with `age` to the public recipient `AGE_RECIPIENT` (the private key is kept offline by two board members):

| File | Content |
| --- | --- |
| `db-<stamp>.dump.age` | `pg_dump -Fc` of the database |
| `files-<stamp>.tar.age` | `keys/`: the Data Protection key ring (volume `ams_keys`; **without it the encrypted columns cannot be read**), `member-documents/` (volume `ams_member_docs`), `env`: a copy of `/opt/ams/.env` (database password and the other server secrets) |

1. The database is dumped with `docker compose exec db`; the volumes are read through the running api container (`docker compose cp`), so the script does not depend on Docker volume names. Compose runs with the same project name (`ams`) and env files as the deploy.
2. Both files are uploaded to the bucket under `backups/` and kept locally in `/opt/ams/backups/`.
3. Local and remote files older than 30 days are pruned.
4. A heartbeat file is written atomically (world-readable, only a UTC timestamp) to `$STATUS_DIR/backup-last-success` (default `/opt/ams/status`). `docker-compose.yml` mounts that host directory **read-only** into the API at `/data/status` and sets `Backup__HeartbeatFile=/data/status/backup-last-success`, so the Sistema screen shows the last success.

Settings go in **`/opt/ams/backup.env`** (owner `deploy`, mode 600), created by hand on the server. The unit reads it after `/opt/ams/.env` (which provides `POSTGRES_USER`/`POSTGRES_DB`). They are not in `.env` because compose passes the whole `.env` to the api and web containers, which must not get the bucket key.

| Variable | Value |
| --- | --- |
| `AGE_RECIPIENT` | age public key `age1...` (generate the pair offline with `age-keygen`; the private key never goes to the server except for a restore) |
| `BUCKET_NAME` | `ams-web-storage-<account id>` (Terraform output `bucket_name`) |
| `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` | bucket access key (sensitive Terraform outputs `bucket_access_key_id`, `bucket_secret_access_key`) |
| `AWS_DEFAULT_REGION` | `eu-south-2` |

Optional: `AMS_ROOT` (default `/opt/ams`), `BACKUP_DIR`, `STATUS_DIR`, `RETENTION_DAYS` (30).

### Install on the server

As `ubuntu` (emergency SSH, see below):

```bash
sudo -u deploy install -m 600 /dev/null /opt/ams/backup.env && sudo -u deploy nano /opt/ams/backup.env   # settings above
sudo cp /opt/ams/deploy/systemd/ams-backup.* /etc/systemd/system/
sudo systemctl daemon-reload && sudo systemctl enable --now ams-backup.timer
sudo systemctl start ams-backup.service && sudo journalctl -u ams-backup.service -n 20 --no-pager   # first run by hand
```

Check the file before starting the service: `sudo ls -l /opt/ams/backup.env` must show `-rw------- deploy deploy` (on the first install nano left the text in `backup.env~` and the unit failed with "Failed to load environment files"; fixed with `sudo -u deploy install -m 600 /opt/ams/backup.env~ /opt/ams/backup.env`).

Tested on 2026-12-10 in a Docker-in-Docker host with stub `age` and `aws` commands, then **installed on staging the same day**: first run in 6 s (`db-*.dump.age` 102 KB, `files-*.tar.age` 10 KB, both uploaded), heartbeat written, timer active (next run 04:00). A decryption and restore from the bucket is still part of the server drill below.

### Heartbeat locally

The dev compose mounts `<repo>/.local/status` (git-ignored) instead. Write a sample heartbeat and read it through the API (needs a signed-in board admin, e.g. the dev login):

```bash
mkdir -p .local/status && date -u +%FT%TZ > .local/status/backup-last-success
# sign in at https://localhost/api/dev/admin-login (role board), then:
curl -k -b <cookie-jar> https://localhost/api/admin/system   # "backupLastSuccess": "...", "backupConfigured": true
```

Or open the "Sistema" page of the panel. The parsing (`AdminSystemEndpoints.ReadHeartbeat`) is covered by `HostFilesTests`.

## Weekly analytics report

`deploy/scripts/analytics-report.sh` + `deploy/systemd/ams-analytics.{service,timer}` (Mondays 07:00 Madrid) build the GoAccess report from the Caddy access log into `$STATUS_DIR/analytics`; the API job `analytics-report` (Mondays 09:00) mails the summary when `Analytics__Enabled=true`. Install like the backup timer (`sudo cp deploy/systemd/ams-analytics.* /etc/systemd/system/`, `systemctl enable --now ams-analytics.timer`). Untested on the server (INFRA-REVIEW IR-08). Everything about it: [analytics.md](analytics.md).

## Restore

```bash
deploy/scripts/restore-db.sh <db-backup.dump.age> <age-identity-file>
```

Asks for confirmation (type the database name), stops the API, runs `pg_restore --clean --if-exists`, starts the API.

Server files (`files-*.tar.age`), needed when the server or the volumes were rebuilt:

```bash
mkdir -m 700 /tmp/ams-restore
age -d -i <age-identity-file> files-<stamp>.tar.age | tar -C /tmp/ams-restore -xf -
# .env: compare with /opt/ams/.env and put back at least POSTGRES_PASSWORD when the database volume is restored too
C="docker compose -p ams --env-file /opt/ams/.env --env-file /opt/ams/release.env -f /opt/ams/deploy/docker-compose.yml"
$C cp /tmp/ams-restore/keys/. api:/keys
$C cp /tmp/ams-restore/member-documents/. api:/data/member-documents
$C exec -T -u 0 api chown -R app:app /keys /data/member-documents
$C restart api
rm -rf /tmp/ams-restore   # and delete the identity file from the server
```

## Capacity check (staging, 2026-12-10)

Load from the developer machine with `autocannon@9.0.0 -c 20` (GET only, no forms, no login), about 106,000 requests in 100 s against the 2 GB Lightsail instance; memory sampled on the server every 5-7 s with `docker stats` and `free -m`.

| Route | Requests/s | p50 | p99 | Max | Errors |
| --- | --- | --- | --- | --- | --- |
| `/` (40 s) | 1,047 | 16 ms | 50 ms | 161 ms | 0 |
| `/speedcubing` (20 s) | 965 | 16 ms | 79 ms | 366 ms | 0 |
| `/blog` (20 s) | 1,002 | 16 ms | 52 ms | 133 ms | 0 |
| `/api/system/info` (20 s) | 1,227 | 14 ms | 36 ms | 116 ms | 0 |

Memory: host `used` 816 MB idle → **860 MB peak (45 % of 1,905 MB)**, available never below 1,045 MB, swap 11 MB unchanged. Containers at peak: web 75 / 350 MiB, caddy 23 / 100 MiB, api 144 / 600 MiB, db 53 / 600 MiB. CPU is the first limit: web about one full core (Node is single-threaded; the micro-cache serves the HTML), Caddy about 80 %. The samples stopped at 21:16:04 when the browser console reconnected (a background loop dies with the session; use `nohup` next time), so the `/api/system/info` phase and the nightly backup were not sampled.

Backup run (2026-12-12, forced with `sudo systemctl start ams-backup.service`, `/proc/meminfo` sampled every 2 s): 6.4 s end to end (dump, archive, upload, prune), **memory peak 45.2 %** (`MemTotal - MemAvailable`), swap 36 MB. Small database for now; repeat when real member data is in.

## Alerts

- `deploy/scripts/disk-alert.sh`: exits non-zero when `/` is above 75 % (stub, no notification channel yet).
- CPU / status-check alarms: see `infra/terraform/alarms.tf` (provider support unverified, Q-005).
- Memory above 80 %: planned `MemoryWatchdog` in the API.
- Lightsail automatic snapshots: daily at 04:00 UTC, last 7 kept (Terraform `add_on` in `infra/terraform/instance.tf`).

## Server files and deploys

| Path | Content |
| --- | --- |
| `/opt/ams/deploy/` | `docker-compose.yml`, `Caddyfile`, `scripts/`, `systemd/`, copied from the repository on every deploy |
| `/opt/ams/.env` | Runtime settings and secrets (mode 600, owner `deploy`). Created by the first deploy with random secrets; **edit it on the server** to add Stripe test keys, Google and mail settings, then redeploy or `docker compose ... up -d`. Not in any backup yet (D7): keep a copy of the database password in the association password manager |
| `/opt/ams/backup.env` | Backup settings and bucket access key (mode 600, owner `deploy`), read only by `ams-backup.service` ([backup](#backup)) |
| `/opt/ams/release.env`, `release.prev.env` | Running and previous image tag |
| `/opt/ams/status/` | Host status files read by the API (backup heartbeat, analytics) |
| volume `ams_keys` → `/keys/google-service-account.json` | Google service account key, installed with `sudo /opt/ams/deploy/scripts/install-google-key.sh <file>` ([admin-auth](admin-auth.md#enabling-it-on-a-server)); in the nightly backup with the key ring |

Compose on the server: `cd /opt/ams && docker compose -p ams --env-file .env --env-file release.env -f deploy/docker-compose.yml ps` (as `deploy`, or with `sudo` from `ubuntu`).

Rollback: **Actions → deploy → Run workflow** with `image_tag` = the SHA to go back to (only the last two releases are kept on the server; older ones are pulled again from ghcr.io). A failed deploy already rolls back by itself ([ci-cd](ci-cd.md#deploy)).

## Emergency SSH access

Port 22 is closed in the Lightsail firewall (D-062). For an administrator shell (user `ubuntu`, sudo) from the AWS console:

1. Lightsail → instance `ams-web` → **Networking** → IPv4 Firewall → **Add rule**: Application **SSH**, tick **Restrict to IP address** and **Allow Lightsail browser SSH**, no IP addresses → Create. Port 22 then accepts only Lightsail browser-SSH connections, which need an AWS console session.
2. **Connect using SSH**.
3. When done, **delete the SSH rule**. The next `terraform.yml` apply would remove it anyway (Terraform owns the public ports), but do not leave it open.

First checks on a new server: `cat /var/lib/ams/bootstrap.done` (launch script finished), `sudo tail -30 /var/log/cloud-init-output.log`, `id deploy`, `docker --version`, `sudo ufw status`, `systemctl is-active fail2ban`.

## Restore drill (local, M6.5)

Done on 2026-11-21 on the developer machine against the running local stack, to prove the procedure and the key-ring dependency. **Not** the server drill: `age` was not installed on this machine, so the encryption layer, the bucket download and `restore-db.sh` itself (which is tied to the compose `db` service) were not exercised. The same `pg_restore` flags as the script were used.

| Step | What was run | Time |
| --- | --- | --- |
| 1. Dump (read-only) | `docker exec ams-db-1 pg_dump -U ams -d ams -Fc > db.dump` (the command in `backup-db.sh` minus `age`); 144 KB, 14 members, 16 accounts | 0.3 s |
| 2. Key ring | `docker cp ams-api-1:/keys/dataprotection/. <scratch>/keys/` (the `ams_keys` volume; one key file) | under 1 s |
| 3. Throwaway server | `docker run --rm --name ams-drill-pg -e POSTGRES_USER=ams -e POSTGRES_PASSWORD=<throwaway> -e POSTGRES_DB=ams -p 127.0.0.1:55432:5432 postgres:17` | about 6 s to be really ready |
| 4. Restore | `docker exec -i ams-drill-pg pg_restore -U ams -d ams --clean --if-exists --no-owner < db.dump` | 0.9 s |
| 5. Check data | row counts in the restored DB equal the source (`membership.members` 14, `identity.accounts` 16) | instant |
| 6. Decrypt | small throwaway console program (not in the repo): `DataProtectionProvider.Create(<keys copy>, SetApplicationName("Ams"))` and the real purposes `Ams.Membership.members.{nif,phone,guardian_*}`, `Ams.Membership.payments.payer_nif`, `Ams.Identity.credentials.totp_secret` | 1 s |

Result: all 22 encrypted values found in the restored copy decrypted (0 failures; a NIF has the expected shape). Negative control: the same cipher text with an empty key ring is refused (`CryptographicException`), so the key ring is the only thing that matters and the dump alone is useless. The CI-level guard of the same property is `EncryptedConvertersTests.A_restored_key_ring_decrypts_old_data_and_a_fresh_one_does_not`. The throwaway container, the dump and the key copy were deleted afterwards.

Lessons:

- `pg_isready` returns true while the image's init server is still up; the first `pg_restore` right after it failed with "server closed the connection". Wait for the second "ready to accept connections" line in the logs (or retry). This only affects a freshly created empty container, not the production restore into the existing `db` service.
- `restore-db.sh` restores into the live `db` service and stops the API first. For drills on the server use a second database or a throwaway container as above, never the live one.
- Application name is part of the key: the ring only decrypts when the app name is `Ams` (set in `HostComposition`). A different name fails.

## Restore drill (staging backup, 2026-12-10)

First drill with a real backup: the files of the first nightly run (`db-20261210T172810Z.dump.age`, `files-20261210T172810Z.tar.age`) downloaded from the bucket through CloudShell, decrypted on the developer machine with the offline age identity, everything inside throwaway containers and a throwaway Docker volume (deleted afterwards).

| Step | What was run | Result | Time |
| --- | --- | --- | --- |
| 1. Download | `aws s3 cp --recursive s3://<bucket>/backups/` in CloudShell, then CloudShell "Download file" | 2 files, 102 KB + 10 KB | about 1 min by hand |
| 2. Decrypt | `age -d -i <identity>` for both files (alpine container), `tar -x` of the files archive | `db.dump`, `keys/dataprotection/key-*.xml` (1 key, created on the first deploy, expires 2027-03-10), `member-documents/` (empty), `env` (17 settings, `POSTGRES_PASSWORD` present) | under 1 s |
| 3. Restore | throwaway `postgres:17`, `pg_restore --clean --if-exists --no-owner` (same flags as `restore-db.sh`) | all schemas and 9 migrations; 0 accounts, 0 members (staging has no user data yet), 1 audit row | 1.5 s |
| 4. Key ring | throwaway console program with `DataProtectionProvider.Create(<restored keys>, SetApplicationName("Ams"))` | the restored ring loads and protects/unprotects | 1 s |

Result: **the backup chain works end to end** (encryption, bucket, decryption, restore, key ring readable). Not yet proven on this data: decrypting real encrypted columns, because staging has none. Repeat step 4 against real cipher text once staging has an account with encrypted fields (the local drill of 2026-11-21 already proved that a restored ring decrypts old values and an empty one refuses them).

**Second run, 2026-12-11** (`*-20261211T030010Z`, the first copy made by the 04:00 timer on its own, now with one real account): decrypt under 1 s, restore 1.0 s, 1 account, 6 audit rows, 1 queued-mail row. Step 4 on real cipher text: **4 encrypted values, 4 decrypted, 0 failures** (`accounts.birth_date`; `email_log` recipients, subject and model); all 4 refused with an empty key ring. Columns with no data on staging yet (2FA secret, NIF, phone, guardian, payer NIF, deletion reason) use the same converter but were not exercised. The Google service account key was installed after this copy, so check it is in the next one.

Still to do on the real server (needs Q-004 / U-02 / U-05):

- ~~Run `backup-db.sh` for real~~ done 2026-12-10 (installed on staging). Still to check: retention after 30 days, heartbeat visible in Sistema.
- ~~Download, decrypt and restore the latest backup~~ done 2026-12-10 (see above). Real encrypted columns decrypted 2026-12-11.
- Confirm an off-host copy exists (bucket lives in the same Lightsail account; decide on a second copy, INFRA-REVIEW IR-05).
- Re-run the drill every quarter and after any change to the key ring location or the app name.

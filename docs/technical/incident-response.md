# Incident response

What the board does when something goes wrong with the website or its data. Reference: the spec's "Plan ante incidentes" and GDPR articles 33 and 34. This is an operational plan, not legal advice; the board should validate it with a data protection advisor (U-11).

## Roles

| Role | Who | Does |
| --- | --- | --- |
| Incident lead | A board member (named in advance, with a deputy) | Decides, coordinates, keeps the timeline |
| Technical contact | The maintainer with server access | Contains, rotates, restores |
| Privacy contact | Board member in charge of data protection | Assesses personal data impact, notifies |

Keep the names and phone numbers outside the system that may be down (the board's shared notes).

## The five steps

```mermaid
flowchart LR
  A[1 Detect and contain] --> B[2 Rotate keys]
  B --> C[3 Review the audit log]
  C --> D{Personal data affected?}
  D -- yes --> E[4 Notify AEPD within 72 h<br/>and people if high risk]
  D -- no --> F[5 Restore and document]
  E --> F
```

### 1. Detect and contain

Signals: a security alert mail ([board alerts](security.md#board-security-alerts)), a report to `security.txt` / `SECURITY.md`, a member's complaint, an unexpected admin sign-in or role change, a spike of failed sign-ins.

- Write down the time you learned about it (the 72 hours of step 4 start here, when the association becomes aware).
- Close all sessions: the "cerrar todas" link in the alert mails works per account; for everybody, rotate the cookie key ring (step 2) or restart the API after deleting the sessions table content (technical contact).
- Block the affected access: remove the person from the Google group (admin roles are re-checked hourly) or disable the account; block an IP at Caddy/the firewall.
- Put the site in maintenance if needed (the technical contact stops the `web` and `api` containers; Caddy then answers 502, there is no public data exposure).
- Do not delete anything: logs, audit rows and the database are evidence.

### 2. Rotate every key

| Secret | Where |
| --- | --- |
| Stripe secret key and webhook secret | Stripe dashboard, then server `.env` |
| WCA OAuth client secret | WCA developer settings, then `.env` |
| Google OAuth client secret / service account | Google Cloud console, then `.env` |
| Database password | `.env` and the `db` service; restart `api` |
| Data Protection key ring | `ams_keys` volume. **Rotating does not re-encrypt existing fields**: add a new key (default behaviour), never delete the old keys while data encrypted with them exists |
| Bucket access key, SSH keys, GitHub secrets | AWS console, `authorized_keys`, repository settings |

Secrets live only in GitHub Secrets and the server `.env` (mode 600). Record the rotation date in the incident notes.

### 3. Review the audit log

`audit.audit_log` is append-only. Find out which data of whom was seen or changed:

- `sensitive.view` rows (who revealed what, with the reason) and `members.exported` rows (columns, row counts, who);
- `identity.person.roles_changed` and `admin.login` rows for unexpected admin access;
- access logs of Caddy (masked IPs) and the API logs filtered by `CorrelationId`.

List the affected data subjects and the data categories (minors? NIF? contact data?).

### 4. Notify

If personal data was affected, decide with the privacy contact (and the advisor):

- **AEPD** ([sedeagpd.gob.es](https://sedeagpd.gob.es/)): within 72 hours of becoming aware, unless the breach is unlikely to put people at risk (art. 33). If you cannot give all the details yet, notify in phases.
- **The people affected**, without undue delay, when the risk is high (art. 34); for minors, notify the guardians. Say what happened, what data, what you did and what they should do.
- Keep a record of every breach, even those not notified (art. 33.5).

### 5. Restore and document

- Restore from a clean backup if integrity is in doubt (see [operations](operations.md)); redeploy images from a known commit.
- Close the vulnerability (patch, config), add a regression test, and tell the reporter if there was one.
- Write the post-mortem: timeline, root cause, data affected, decisions, follow-ups. Update this plan and [security.md](security.md) with what you learned.

## WordPress incident follow-ups (user-side)

The old WordPress site had an unauthorised access through its login. These are not done by the code and stay open until the board confirms them (all four confirmed done by the user on 2026-12-13: passwords changed; the logs stay on the old server, which is switched off and has no outside access):

- [x] Review whether members' data was accessed in that incident and whether it was notified to the AEPD (decide with the advisor; if the 72 hours have long passed, document why).
- [x] Rotate the **Stripe** keys and the **WCA** keys that WordPress used (and the Google ones if shared).
- [x] Change the password of every WordPress administrator account and of any other service where the same password was used; then retire WordPress (no password is migrated to the new site).
- [x] Keep a copy of the WordPress logs and database dump as evidence before decommissioning.

## Drills

Once a year (and before the cutover), run a table-top exercise on one scenario (stolen admin laptop, leaked Stripe key, mass failed logins) and a restore drill ([operations](operations.md)). Record the date and the fixes.

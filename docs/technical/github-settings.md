# GitHub repository settings

Settings that no workflow can apply. Decided 2026-11-30 (D-062): the repository becomes **public** (on the free plan a private repository cannot use rulesets, environments, secret scanning or code scanning), merges into `main` and `develop` need a pull request with green checks but no second reviewer while there is one maintainer (Q-008), and deploys open SSH only for the runner (Q-004, see [ci-cd](ci-cd.md#deploy)).

Order matters: make the repository public first, because several options below only appear afterwards.

## 1. Visibility (Settings → General → Danger Zone)

Before switching, the history of every branch was scanned on 2026-11-30: gitleaks found only test fixtures (fake passwords in tests and E2E helpers), and a search for e-mail addresses, phone numbers and DNI-like strings found only example data. Commit author e-mails become public with the history (accepted by the user).

- **Change visibility → Public.**
- General → Features: keep **Issues** on (security reports go through private reporting, see below); Wiki and Projects off unless needed.
- General → Pull Requests: allow **merge commits**; **Automatically delete head branches** on.

## 2. Actions (Settings → Actions → General)

- Workflow permissions: **Read repository contents and packages permissions** (workflows ask for more per job).
- **Allow GitHub Actions to create and approve pull requests**: off.
- Fork pull request workflows: **Require approval for all external contributors**.

Repository variables (Settings → Secrets and variables → Actions → Variables):

| Variable | Value | Used by |
| --- | --- | --- |
| `FAIL_ON_UNPINNED` | `1` | `security.yml` `workflow-hygiene`: an action not pinned to a commit SHA fails the run |
| `ZAP_ALLOWED_HOSTS` | `new.speedcubingmadrid.org` | `zap-baseline.yml`: the only host the ZAP scan may target |

## 3. Rulesets for `main` and `develop` (Settings → Rules → Rulesets → New branch ruleset)

One ruleset, name `protected-branches`, enforcement **Active**, targets: `main` and `develop` (Add target → Include by pattern).

- **Restrict deletions**, **Block force pushes**.
- **Require a pull request before merging**: required approvals **0** (raise to 1 when a second maintainer exists, Q-008); dismiss stale approvals on; require conversation resolution on.
- **Require status checks to pass**, "Require branches to be up to date" on, checks:

| Workflow | Check names |
| --- | --- |
| CI | `dotnet`, `web`, `panel`, `terraform` |
| Security | `nuget-vulnerabilities`, `npm-audit (web)`, `npm-audit (panel)`, `trivy-fs`, `trivy-images (api)`, `trivy-images (web)`, `trivy-images (caddy)`, `workflow-hygiene` |
| CodeQL | `analyze (csharp, none)`, `analyze (javascript-typescript, none)` |
| E2E | `e2e` |

  A check appears in the picker only after it has run once in this repository; open a small PR after the switch to public if CodeQL is missing.
- Signed commits: not required for now (D-062).
- Bypass list: **Repository admin**, mode "For pull requests only" (escape hatch while there is one maintainer; every use shows in the PR).

## 4. Code security (Settings → Code security)

- **Private vulnerability reporting**: enable (`SECURITY.md` points to it).
- **Dependency graph**, **Dependabot alerts**, **Dependabot security updates**: enable. Version updates come from `.github/dependabot.yml`.
- **Secret scanning** and **Push protection**: enable.
- **Code scanning**: leave "default setup" **off**; `codeql.yml` is the configuration. Its job is skipped while the repository is private and runs by itself once it is public.

## 5. Environments (Settings → Environments)

Create both now; their secrets are added when the server exists (D3–D6).

| Environment | Deployment branches | Protection | Secrets / variables (later) |
| --- | --- | --- | --- |
| `staging` | `main` only (Selected branches) | none (deploys on every merge to `main`) | Variables `AWS_ROLE_ARN`, `AWS_REGION=eu-south-2` ([aws-setup](aws-setup.md)), `LIGHTSAIL_INSTANCE=ams-web`, `STAGING_HOST=new.speedcubingmadrid.org`; secrets `SSH_DEPLOY_KEY` (private key of the `deploy` user, whole file), `SSH_KNOWN_HOSTS` (one line `new.speedcubingmadrid.org ssh-ed25519 AAAA...` from `/etc/ssh/ssh_host_ed25519_key.pub` on the server; update it whenever the instance is rebuilt) |
| `infra` | `main` only | **Required reviewers**: the maintainer; prevent self-review off (one maintainer) | Variables `AWS_ROLE_ARN` (Terraform role), `AWS_REGION`, `TF_STATE_BUCKET` ([aws-setup](aws-setup.md)), `DEPLOY_SSH_PUBLIC_KEY` (public half of the deploy key, see [aws-setup](aws-setup.md#4-deploy-ssh-key-user)) |

The AWS role trusts GitHub's OIDC provider for this repository and environment only, so no AWS keys are stored in GitHub ([infrastructure](infrastructure.md)).

## Status

| Step | State |
| --- | --- |
| Actions pinned to commit SHAs | done 2026-11-30 |
| 1–5 above | user, pending |

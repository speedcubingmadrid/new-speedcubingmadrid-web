# AWS account setup (D3)

One-off steps to prepare the AWS account before Terraform creates the staging server (D4). Decided 2026-12-01 (D-063). Region: **Europe (Spain) `eu-south-2`**, an opt-in region where Lightsail is available since June 2026.

No AWS access keys are created for GitHub: workflows get short-lived credentials through GitHub's OIDC provider, and each role trusts only one GitHub environment of this repository.

## 1. Account (user, in the AWS console)

1. Create the account with an association address (not a personal one); Basic support plan.
2. **Root user**: enable MFA (passkey or authenticator app). Use the root user only for billing and account settings.
3. **Budget**: Billing and Cost Management → Budgets → monthly cost budget (25 USD), e-mail alerts at 80 % and 100 % (actual) and 100 % (forecast) to the board address.
4. **Region**: account menu → Account → AWS Regions → Europe (Spain) → Enable. Wait until it shows "Enabled".
5. **Daily admin user**: IAM → Users → Create user (console access, `AdministratorAccess`), then enable MFA for it. Sign in with this user from now on.

## 2. Bootstrap (user, in AWS CloudShell)

Signed in as the admin user, open CloudShell (`>_` icon in the top bar) and run the script from `develop`:

```bash
curl -fsSL https://raw.githubusercontent.com/speedcubingmadrid/new-speedcubingmadrid-web/develop/infra/bootstrap/aws-bootstrap.sh -o aws-bootstrap.sh
less aws-bootstrap.sh   # read it before running it
bash aws-bootstrap.sh
```

[`aws-bootstrap.sh`](../../infra/bootstrap/aws-bootstrap.sh) can be run again safely. It creates:

| Resource | Name | Notes |
| --- | --- | --- |
| S3 bucket for the Terraform state | `ams-web-tfstate-<account-id>` | eu-south-2, versioned, SSE-S3, public access blocked, TLS-only policy; locking with S3 lock files (`use_lockfile`) |
| OIDC identity provider | `token.actions.githubusercontent.com` | audience `sts.amazonaws.com` |
| Role `ams-github-terraform` | trusted by `repo:speedcubingmadrid@44679302/new-speedcubingmadrid-web@1456958532:environment:infra` (see note below) | `lightsail:*` limited to eu-south-2; read/write of `ams-web/*` in the state bucket |
| Role `ams-github-deploy` | trusted by `...:environment:staging` | only `OpenInstancePublicPorts`, `CloseInstancePublicPorts`, `GetInstance`, `GetInstancePortStates` in eu-south-2 (SSH for the runner IP, D-062) |

**OIDC subject format.** GitHub sends the subject with the owner and repository ids (`owner@<id>/repo@<id>`), not the plain `owner/repo` that most guides show; with the plain form AWS answers `Not authorized to perform sts:AssumeRoleWithWebIdentity`. The ids are public (`https://api.github.com/repos/<owner>/<repo>`: `owner.id`, `id`), never change and are never reused, so a re-created repository with the same name cannot assume the roles. To see what GitHub actually sent, look up the rejected call in CloudTrail (it takes up to 15 minutes to appear):

```bash
aws cloudtrail lookup-events --region eu-south-2 --lookup-attributes AttributeKey=EventName,AttributeValue=AssumeRoleWithWebIdentity --max-results 5 --query 'Events[].CloudTrailEvent' --output text | jq -c '{time: .eventTime, error: .errorCode, sub: .userIdentity.userName}'
```

Lightsail permissions use `Resource: "*"` limited by region because the instance does not exist yet (IR-15: narrow them after D4).

## 3. GitHub variables (user)

The script prints the values. Settings → Environments → environment → **Environment variables** (not secrets: none of them is secret, but the bucket name and role ARNs carry the account id, so they stay out of the code):

| Environment | Variable | Value |
| --- | --- | --- |
| `infra` | `AWS_ROLE_ARN` | `arn:aws:iam::<account-id>:role/ams-github-terraform` |
| `infra` | `AWS_REGION` | `eu-south-2` |
| `infra` | `TF_STATE_BUCKET` | `ams-web-tfstate-<account-id>` |
| `staging` | `AWS_ROLE_ARN` | `arn:aws:iam::<account-id>:role/ams-github-deploy` |
| `staging` | `AWS_REGION` | `eu-south-2` |

Terraform's backend is a partial configuration (`infra/terraform/backend.tf`): the bucket name arrives with `terraform init -backend-config="bucket=$TF_STATE_BUCKET"`.

## 4. Deploy SSH key (user)

One ed25519 key pair for the `deploy` user. It is written into the server by the launch script when the instance is created, so it must exist before the first apply. On the maintainer's machine (PowerShell), without a passphrase (the deploy workflow uses it unattended):

```powershell
ssh-keygen -t ed25519 -C "deploy@ams-web" -f "$HOME\.ssh\ams-deploy" -N '""'
Get-Content "$HOME\.ssh\ams-deploy.pub"
```

| Half | Where |
| --- | --- |
| Public (`ams-deploy.pub`, one line starting with `ssh-ed25519`) | Environment `infra`, **variable** `DEPLOY_SSH_PUBLIC_KEY` |
| Private (`ams-deploy`) | Environment `staging`, **secret** `SSH_DEPLOY_KEY`, when the deploy workflow arrives (D6). Never in the repository, never in a chat |

## 5. Create the server (user approves)

Merge to `main`, then **Actions → terraform → Run workflow** on `main`, apply box unticked: approve the `infra` environment, read the plan in the run summary. Run it again with **apply** ticked, approve twice (plan, apply). The apply summary shows the static IP for the DNS record (D5). Details: [ci-cd](ci-cd.md#terraform-terraformyml).

## Status

| Step | State |
| --- | --- |
| Bootstrap script, partial backend | done 2026-12-01 |
| 1–3 above | done by the user 2026-12-04 |
| Terraform workflow (D4) | server `ams-web` created 2026-12-09, rebuilt with the shell launch script and checked on the server 2026-12-10 |
| 4–5 above | done 2026-12-10 |

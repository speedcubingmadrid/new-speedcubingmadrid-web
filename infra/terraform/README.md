# Terraform (AWS Lightsail)

**Status: applied 2026-12-09 (server `ams-web`).** Applied only by the manual workflow [`terraform.yml`](../../.github/workflows/terraform.yml) from the protected environment `infra` ([ci-cd](../../docs/technical/ci-cd.md#terraform-terraformyml)). Review items: IR-03 (Terraform), IR-04 (launch script), IR-10 (snapshots).

## What it creates

Lightsail instance (Ubuntu 24.04, 2 GB bundle) with a shell launch script (`launch-script.sh.tftpl`; Lightsail does not support cloud-config, see [infrastructure](../../docs/technical/infrastructure.md#terraform)) and daily automatic snapshots, static IP, public ports 80/443 only, a storage bucket (`ams-web-storage-<account-id>`) with an access key (sensitive outputs). Alarms are not declared (see `alarms.tf`).

## Bootstrap (once)

The state bucket, the GitHub OIDC provider and the two GitHub roles are not managed by Terraform. They are created by [`infra/bootstrap/aws-bootstrap.sh`](../bootstrap/aws-bootstrap.sh), run once in AWS CloudShell (steps in [aws-setup](../../docs/technical/aws-setup.md)). The bucket name contains the account id, so it is not committed: `backend.tf` is a partial configuration and init takes the name from the `infra` environment variable `TF_STATE_BUCKET`:

```bash
terraform init -backend-config="bucket=$TF_STATE_BUCKET"
```

## Versions

Terraform 1.17.2 in CI (`ci.yml`, `terraform.yml`). The AWS provider is pinned exactly in `versions.tf` and its checksums are committed in `.terraform.lock.hcl`; CI runs `init -lockfile=readonly`, so a version change needs a new lock file in the same commit:

```bash
docker run --rm -v "$PWD:/tf" -w /tf hashicorp/terraform:1.17.2 \
  providers lock -platform=linux_amd64 -platform=windows_amd64 -platform=darwin_arm64
```

## Rules

- `terraform apply` only from the workflow, after reviewing its plan. Never apply from a laptop.
- The workflow and the deploy share the concurrency group `lightsail` (Terraform owns the public ports; an apply would close the deploy's temporary SSH rule).
- `terraform.tfvars` is git-ignored; copy `terraform.tfvars.example` for local experiments.
- The Lightsail instance ignores `user_data` changes (avoids accidental recreation): launch script edits only affect a new server. Rebuild on purpose with `terraform.yml` → `replace_instance`.
- Local checks without a backend: `terraform init -backend=false`, `terraform validate`, `terraform fmt -check`.

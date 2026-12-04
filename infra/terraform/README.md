# Terraform (AWS Lightsail)

**Status: defaults only. Nothing here has been applied to real infrastructure.** Terraform is not installed on the dev machine; CI runs `fmt -check` and `validate`. Review items: IR-03 (Terraform) and IR-04 (cloud-init).

## What it creates

Lightsail instance (Ubuntu 24.04, 2 GB bundle) with cloud-init, static IP, public ports 80/443 only, a storage bucket with an access key (sensitive outputs). Alarms are not declared (see `alarms.tf`).

## Bootstrap (once)

The state bucket, the GitHub OIDC provider and the two GitHub roles are not managed by Terraform. They are created by [`infra/bootstrap/aws-bootstrap.sh`](../bootstrap/aws-bootstrap.sh), run once in AWS CloudShell (steps in [aws-setup](../../docs/technical/aws-setup.md)). The bucket name contains the account id, so it is not committed: `backend.tf` is a partial configuration and init takes the name from the `infra` environment variable `TF_STATE_BUCKET`:

```bash
terraform init -backend-config="bucket=$TF_STATE_BUCKET"
```

## Rules

- `terraform plan` runs in CI or locally; `terraform apply` only from the protected GitHub environment `infra` (or by an admin after review). Never apply without review.
- `terraform.tfvars` is git-ignored; copy `terraform.tfvars.example`.
- The Lightsail instance ignores `user_data` changes (avoids accidental recreation).
- Local checks without a backend: `terraform init -backend=false`, `terraform validate`, `terraform fmt -check`.

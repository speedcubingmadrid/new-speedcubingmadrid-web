# Terraform (AWS Lightsail)

**Status: defaults only. Nothing here has been applied to real infrastructure.** Terraform is not installed on the dev machine; CI runs `fmt -check` and `validate`. Review items: IR-03 (Terraform) and IR-04 (cloud-init).

## What it creates

Lightsail instance (Ubuntu 24.04, 2 GB bundle) with cloud-init, static IP, public ports 80/443 only, a storage bucket with an access key (sensitive outputs). Alarms are not declared (see `alarms.tf`).

## Bootstrap of the state bucket (once, by hand)

The state bucket is not managed by Terraform:

```bash
aws s3api create-bucket --bucket <name> --region eu-south-2 \
  --create-bucket-configuration LocationConstraint=eu-south-2
aws s3api put-bucket-versioning --bucket <name> --versioning-configuration Status=Enabled
aws s3api put-public-access-block --bucket <name> \
  --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
```

Then put the name in `backend.tf` (placeholder `REPLACE-ams-terraform-state`).

## Rules

- `terraform plan` runs in CI or locally; `terraform apply` only from the protected GitHub environment `infra` (or by an admin after review). Never apply without review.
- `terraform.tfvars` is git-ignored; copy `terraform.tfvars.example`.
- The Lightsail instance ignores `user_data` changes (avoids accidental recreation).
- Local checks without a backend: `terraform init -backend=false`, `terraform validate`, `terraform fmt -check`.

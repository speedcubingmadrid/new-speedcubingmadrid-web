# INFRA-REVIEW (IR-03): CI uses Terraform 1.17.2 (ci.yml, terraform.yml). The provider is pinned exactly and its
# checksums are in .terraform.lock.hcl; bump both together (`terraform providers lock`, see README).
terraform {
  required_version = ">= 1.10.0" # use_lockfile for the S3 backend needs >= 1.10

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "6.73.0"
    }
  }
}

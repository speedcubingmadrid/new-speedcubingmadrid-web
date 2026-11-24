# DEFAULTS, never applied. INFRA-REVIEW (IR-03): provider/Terraform version constraints.
terraform {
  required_version = ">= 1.10.0" # use_lockfile for the S3 backend needs >= 1.10

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
  }
}

# INFRA-REVIEW (IR-03): replace the placeholder bucket name after bootstrapping the state
# bucket by hand (see README.md). `terraform validate` in CI uses `-backend=false`.
terraform {
  backend "s3" {
    bucket       = "REPLACE-ams-terraform-state" # placeholder
    key          = "ams-web/terraform.tfstate"
    region       = "eu-south-2"
    use_lockfile = true # S3-native locking, no DynamoDB
    encrypt      = true
  }
}

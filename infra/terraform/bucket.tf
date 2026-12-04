# INFRA-REVIEW (IR-03): bucket layout (media/, docs/, galleries/, backups/), versioning,
# access model. The access key ends up in Terraform state: keep the state bucket private.
data "aws_caller_identity" "current" {}

locals {
  # Bucket names are global across AWS: the account id makes the default unique without committing it.
  bucket_name = coalesce(var.bucket_name, "ams-web-storage-${data.aws_caller_identity.current.account_id}")
}

resource "aws_lightsail_bucket" "storage" {
  name      = local.bucket_name
  bundle_id = var.bucket_bundle_id
}

resource "aws_lightsail_bucket_access_key" "app" {
  bucket_name = aws_lightsail_bucket.storage.name
}

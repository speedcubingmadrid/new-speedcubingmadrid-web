# INFRA-REVIEW (IR-03): bucket layout (media/, docs/, galleries/, backups/), versioning,
# access model. The access key ends up in Terraform state: keep the state bucket private.
resource "aws_lightsail_bucket" "storage" {
  name      = var.bucket_name
  bundle_id = var.bucket_bundle_id
}

resource "aws_lightsail_bucket_access_key" "app" {
  bucket_name = aws_lightsail_bucket.storage.name
}

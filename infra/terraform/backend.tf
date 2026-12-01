# Partial backend configuration: the bucket name (it contains the AWS account id) is not committed to this public
# repository. It is passed at init time from the `infra` environment variable TF_STATE_BUCKET:
#   terraform init -backend-config="bucket=$TF_STATE_BUCKET"
# The bucket is created once by infra/bootstrap/aws-bootstrap.sh (D-063). `terraform validate` in CI uses
# `-backend=false`.
terraform {
  backend "s3" {
    key          = "ams-web/terraform.tfstate"
    region       = "eu-south-2"
    use_lockfile = true # S3-native locking, no DynamoDB
    encrypt      = true
  }
}

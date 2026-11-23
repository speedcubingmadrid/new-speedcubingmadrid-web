# INFRA-REVIEW (IR-03): eu-south-2 (Spain) is an opt-in region; verify it is enabled (U-02)
# and that Lightsail is available there.
provider "aws" {
  region = var.region

  default_tags {
    tags = {
      project = "ams-web"
      managed = "terraform"
    }
  }
}

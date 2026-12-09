# INFRA-REVIEW (IR-03/IR-04): applied only from .github/workflows/terraform.yml (D-064).
#
# No aws_lightsail_key_pair: Lightsail documents only ssh-rsa for imported keys, and the deploy key is ed25519. The
# deploy key reaches the `deploy` user through the launch script. The `ubuntu` user (passwordless sudo) keeps the region's
# Lightsail default key pair, usable only by an AWS administrator (console browser SSH or its downloadable key), so the
# CI deploy key is never a sudo login.
resource "aws_lightsail_instance" "web" {
  name              = var.instance_name
  availability_zone = var.availability_zone
  blueprint_id      = var.blueprint_id
  bundle_id         = var.bundle_id

  # Shell launch script, not cloud-config: Lightsail prepends its own shell script (see launch-script.sh.tftpl).
  user_data = templatefile("${path.module}/launch-script.sh.tftpl", {
    deploy_ssh_public_key = var.deploy_ssh_public_key
    timezone              = var.timezone
  })

  # INFRA-REVIEW (IR-10): daily automatic snapshot (Lightsail keeps the last 7). Time is UTC (04:00 = 05:00/06:00
  # Madrid), after the nightly encrypted backup. Billed as snapshot storage (incremental).
  add_on {
    type          = "AutoSnapshot"
    snapshot_time = "04:00"
    status        = "Enabled"
  }

  lifecycle {
    # A changed launch script must not silently recreate the server (data lives on it). To rebuild on purpose, run
    # terraform.yml with `replace_instance` ticked.
    ignore_changes = [user_data]
  }
}

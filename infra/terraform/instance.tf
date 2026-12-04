# INFRA-REVIEW (IR-03/IR-04): applied only from .github/workflows/terraform.yml (D-064).
resource "aws_lightsail_key_pair" "deploy" {
  name       = "${var.instance_name}-key"
  public_key = var.deploy_ssh_public_key
}

resource "aws_lightsail_instance" "web" {
  name              = var.instance_name
  availability_zone = var.availability_zone
  blueprint_id      = var.blueprint_id
  bundle_id         = var.bundle_id
  key_pair_name     = aws_lightsail_key_pair.deploy.name

  user_data = templatefile("${path.module}/cloud-init.yaml.tftpl", {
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
    # A changed cloud-init must not silently recreate the server (data lives on it).
    ignore_changes = [user_data]
  }
}

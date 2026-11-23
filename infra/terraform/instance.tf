# INFRA-REVIEW (IR-03/IR-04): never applied.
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

  lifecycle {
    # A changed cloud-init must not silently recreate the server (data lives on it).
    ignore_changes = [user_data]
  }
}

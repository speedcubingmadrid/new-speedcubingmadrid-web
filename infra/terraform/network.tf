# INFRA-REVIEW (IR-03): public ports are 80 and 443 only. SSH (22) stays closed; the deploy workflow opens it for
# the runner IP only and always closes it (D-062). A Terraform run while a deploy holds 22 open would close it:
# terraform.yml and deploy.yml must not run at the same time.
resource "aws_lightsail_static_ip" "web" {
  name = "${var.instance_name}-ip"
}

resource "aws_lightsail_static_ip_attachment" "web" {
  static_ip_name = aws_lightsail_static_ip.web.name
  instance_name  = aws_lightsail_instance.web.name

  lifecycle {
    # The instance name does not change when the instance is replaced, but deleting the old instance detaches the IP:
    # re-attach in the same apply (found 2026-12-09, the first replace needed a second run).
    replace_triggered_by = [aws_lightsail_instance.web]
  }
}

resource "aws_lightsail_instance_public_ports" "web" {
  instance_name = aws_lightsail_instance.web.name

  # Sources are explicit: left unset, AWS fills them in and Terraform plans a replacement of this resource on every run.
  port_info {
    protocol          = "tcp"
    from_port         = 80
    to_port           = 80
    cidrs             = ["0.0.0.0/0"]
    ipv6_cidrs        = ["::/0"]
    cidr_list_aliases = []
  }

  port_info {
    protocol          = "tcp"
    from_port         = 443
    to_port           = 443
    cidrs             = ["0.0.0.0/0"]
    ipv6_cidrs        = ["::/0"]
    cidr_list_aliases = []
  }

  lifecycle {
    # A new instance starts with Lightsail's default rules (22 open): always rewrite them after a replacement.
    replace_triggered_by = [aws_lightsail_instance.web]
  }
}

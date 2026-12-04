# INFRA-REVIEW (IR-03): public ports are 80 and 443 only. SSH (22) stays closed; the deploy workflow opens it for
# the runner IP only and always closes it (D-062). A Terraform run while a deploy holds 22 open would close it:
# terraform.yml and deploy.yml must not run at the same time.
resource "aws_lightsail_static_ip" "web" {
  name = "${var.instance_name}-ip"
}

resource "aws_lightsail_static_ip_attachment" "web" {
  static_ip_name = aws_lightsail_static_ip.web.name
  instance_name  = aws_lightsail_instance.web.name
}

resource "aws_lightsail_instance_public_ports" "web" {
  instance_name = aws_lightsail_instance.web.name

  port_info {
    protocol  = "tcp"
    from_port = 80
    to_port   = 80
  }

  port_info {
    protocol  = "tcp"
    from_port = 443
    to_port   = 443
  }
}

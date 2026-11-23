# INFRA-REVIEW (IR-03): public ports are 80 and 443 only. SSH (22) stays closed (Q-004);
# the deploy workflow will open it temporarily once Q-004 is decided.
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

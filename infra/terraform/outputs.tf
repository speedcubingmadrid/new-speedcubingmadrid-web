output "static_ip" {
  description = "Public IP for the DNS A record (new.speedcubingmadrid.org)."
  value       = aws_lightsail_static_ip.web.ip_address
}

output "instance_name" {
  value = aws_lightsail_instance.web.name
}

output "bucket_name" {
  value = aws_lightsail_bucket.storage.name
}

output "bucket_access_key_id" {
  value     = aws_lightsail_bucket_access_key.app.access_key_id
  sensitive = true
}

output "bucket_secret_access_key" {
  value     = aws_lightsail_bucket_access_key.app.secret_access_key
  sensitive = true
}

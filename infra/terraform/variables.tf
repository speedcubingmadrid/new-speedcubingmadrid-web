# INFRA-REVIEW (IR-03): all defaults below are the spec values, unverified against AWS.

variable "region" {
  type        = string
  description = "AWS region for Lightsail."
  default     = "eu-south-2"
}

variable "availability_zone" {
  type        = string
  description = "Lightsail availability zone."
  default     = "eu-south-2a"
}

variable "instance_name" {
  type    = string
  default = "ams-web"
}

variable "blueprint_id" {
  type        = string
  description = "Lightsail blueprint (OS image)."
  default     = "ubuntu_24_04"
}

# INFRA-REVIEW (IR-03): verify the bundle id for 2 GB RAM / 2 vCPU / 60 GB in eu-south-2
# (`aws lightsail get-bundles --region eu-south-2`). The value below is a best guess.
variable "bundle_id" {
  type        = string
  description = "Lightsail bundle (2 GB RAM, 2 vCPU, 60 GB SSD)."
  default     = "small_3_0"
}

variable "deploy_ssh_public_key" {
  type        = string
  description = "SSH public key for the deploy user (written by the launch script). CI: infra variable DEPLOY_SSH_PUBLIC_KEY."

  validation {
    condition     = can(regex("^ssh-ed25519 [A-Za-z0-9+/=]+( .*)?$", var.deploy_ssh_public_key))
    error_message = "deploy_ssh_public_key must be an ssh-ed25519 public key (one line)."
  }
}

variable "bucket_name" {
  type        = string
  description = "Lightsail bucket for media, docs, galleries and backups. Null = ams-web-storage-<account-id>."
  default     = null
}

# INFRA-REVIEW (IR-03): verify the bucket bundle id.
variable "bucket_bundle_id" {
  type        = string
  description = "Lightsail bucket bundle (storage/transfer size)."
  default     = "small_1_0"
}

variable "timezone" {
  type    = string
  default = "Europe/Madrid"
}

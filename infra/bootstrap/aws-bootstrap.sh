#!/usr/bin/env bash
# One-off AWS bootstrap (D3, D-063). Run once in AWS CloudShell, signed in as an administrator of the AMS account.
# Safe to re-run: every step checks before creating and re-applies the policies.
#
# Creates:
#   1. S3 bucket for the Terraform state (versioned, encrypted, private, TLS only) in eu-south-2.
#   2. GitHub Actions OIDC identity provider (no AWS keys are ever stored in GitHub).
#   3. Role ams-github-terraform: only for the GitHub environment `infra` (plan/apply, Lightsail + the state bucket).
#   4. Role ams-github-deploy:    only for the GitHub environment `staging` (open/close SSH for the runner IP).
#
# Prints the values to copy into GitHub (Settings -> Environments -> Variables). Nothing here is secret.
# INFRA-REVIEW (IR-15): Lightsail resource-level scoping (Resource "*" limited to eu-south-2 until the instance exists).
set -euo pipefail

REGION="eu-south-2"
REPO="speedcubingmadrid/new-speedcubingmadrid-web"
# GitHub sends the OIDC subject with the owner and repository ids (`owner@id/repo@id`), seen in CloudTrail on
# 2026-12-04. The ids never change and are never reused, so a deleted and re-created repository with the same name
# cannot assume these roles. Public values: https://api.github.com/repos/speedcubingmadrid/new-speedcubingmadrid-web
REPO_SUB="speedcubingmadrid@44679302/new-speedcubingmadrid-web@1456958532"
OIDC_HOST="token.actions.githubusercontent.com"

ACCOUNT=$(aws sts get-caller-identity --query Account --output text)
BUCKET="ams-web-tfstate-${ACCOUNT}"
OIDC_ARN="arn:aws:iam::${ACCOUNT}:oidc-provider/${OIDC_HOST}"
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

echo "Account ${ACCOUNT}, region ${REGION}"

# Refuse to continue if the Spain region is not enabled (it is opt-in).
status=$(aws account get-region-opt-status --region-name "$REGION" --query RegionOptStatus --output text)
case "$status" in
  ENABLED | ENABLED_BY_DEFAULT) ;;
  *) echo "Region ${REGION} is '${status}': enable it first (Account -> AWS Regions)." >&2; exit 1 ;;
esac

# 1. Terraform state bucket ---------------------------------------------------------------------------------------
if aws s3api head-bucket --bucket "$BUCKET" 2>/dev/null; then
  echo "State bucket ${BUCKET} already exists"
else
  aws s3api create-bucket --bucket "$BUCKET" --region "$REGION" \
    --create-bucket-configuration "LocationConstraint=${REGION}" >/dev/null
  echo "Created state bucket ${BUCKET}"
fi
aws s3api put-bucket-versioning --bucket "$BUCKET" --region "$REGION" \
  --versioning-configuration Status=Enabled
aws s3api put-public-access-block --bucket "$BUCKET" --region "$REGION" \
  --public-access-block-configuration BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
aws s3api put-bucket-encryption --bucket "$BUCKET" --region "$REGION" \
  --server-side-encryption-configuration '{"Rules":[{"ApplyServerSideEncryptionByDefault":{"SSEAlgorithm":"AES256"},"BucketKeyEnabled":true}]}'
cat >"$TMP/bucket-policy.json" <<EOF
{
  "Version": "2012-10-17",
  "Statement": [{
    "Sid": "DenyInsecureTransport",
    "Effect": "Deny",
    "Principal": "*",
    "Action": "s3:*",
    "Resource": ["arn:aws:s3:::${BUCKET}", "arn:aws:s3:::${BUCKET}/*"],
    "Condition": { "Bool": { "aws:SecureTransport": "false" } }
  }]
}
EOF
aws s3api put-bucket-policy --bucket "$BUCKET" --region "$REGION" --policy "file://$TMP/bucket-policy.json"

# 2. GitHub OIDC provider -----------------------------------------------------------------------------------------
if aws iam get-open-id-connect-provider --open-id-connect-provider-arn "$OIDC_ARN" >/dev/null 2>&1; then
  echo "OIDC provider already exists"
else
  aws iam create-open-id-connect-provider --url "https://${OIDC_HOST}" --client-id-list sts.amazonaws.com >/dev/null
  echo "Created OIDC provider"
fi

# Trust policy: only this repository, only the given GitHub environment.
trust() {
  cat <<EOF
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Principal": { "Federated": "${OIDC_ARN}" },
    "Action": "sts:AssumeRoleWithWebIdentity",
    "Condition": {
      "StringEquals": {
        "${OIDC_HOST}:aud": "sts.amazonaws.com",
        "${OIDC_HOST}:sub": "repo:${REPO_SUB}:environment:$1"
      }
    }
  }]
}
EOF
}

# Creates the role or refreshes its trust policy, then (re)writes its single inline policy.
role() {
  local name=$1 environment=$2 policy_file=$3
  trust "$environment" >"$TMP/trust-${name}.json"
  if aws iam get-role --role-name "$name" >/dev/null 2>&1; then
    aws iam update-assume-role-policy --role-name "$name" --policy-document "file://$TMP/trust-${name}.json"
  else
    aws iam create-role --role-name "$name" --max-session-duration 3600 \
      --description "GitHub Actions (${REPO}, environment ${environment})" \
      --assume-role-policy-document "file://$TMP/trust-${name}.json" >/dev/null
    echo "Created role ${name}"
  fi
  aws iam put-role-policy --role-name "$name" --policy-name "${name}-policy" --policy-document "file://${policy_file}"
}

# 3. Terraform role (environment infra) ---------------------------------------------------------------------------
cat >"$TMP/terraform-policy.json" <<EOF
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "LightsailInSpainOnly",
      "Effect": "Allow",
      "Action": "lightsail:*",
      "Resource": "*",
      "Condition": { "StringEquals": { "aws:RequestedRegion": "${REGION}" } }
    },
    {
      "Sid": "StateBucketList",
      "Effect": "Allow",
      "Action": "s3:ListBucket",
      "Resource": "arn:aws:s3:::${BUCKET}"
    },
    {
      "Sid": "StateObjectsAndLock",
      "Effect": "Allow",
      "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"],
      "Resource": "arn:aws:s3:::${BUCKET}/ams-web/*"
    }
  ]
}
EOF
role ams-github-terraform infra "$TMP/terraform-policy.json"

# 4. Deploy role (environment staging): only open/close ports and read the instance --------------------------------
cat >"$TMP/deploy-policy.json" <<EOF
{
  "Version": "2012-10-17",
  "Statement": [{
    "Sid": "OpenSshForTheRunnerOnly",
    "Effect": "Allow",
    "Action": [
      "lightsail:OpenInstancePublicPorts",
      "lightsail:CloseInstancePublicPorts",
      "lightsail:GetInstance",
      "lightsail:GetInstancePortStates"
    ],
    "Resource": "*",
    "Condition": { "StringEquals": { "aws:RequestedRegion": "${REGION}" } }
  }]
}
EOF
role ams-github-deploy staging "$TMP/deploy-policy.json"

cat <<EOF

Done. Copy these values into GitHub (Settings -> Environments -> <environment> -> Environment variables):

  Environment "infra":
    AWS_ROLE_ARN    = arn:aws:iam::${ACCOUNT}:role/ams-github-terraform
    AWS_REGION      = ${REGION}
    TF_STATE_BUCKET = ${BUCKET}

  Environment "staging":
    AWS_ROLE_ARN    = arn:aws:iam::${ACCOUNT}:role/ams-github-deploy
    AWS_REGION      = ${REGION}
EOF

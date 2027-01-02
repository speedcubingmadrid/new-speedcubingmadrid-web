# syntax=docker/dockerfile:1
# Caddy with the admin panel (React SPA) baked in at /srv/admin. Build context = repository root:
#   docker build -f deploy/docker/caddy.Dockerfile -t ams-caddy .
# The Caddyfile is still mounted from deploy/Caddyfile by docker-compose.yml.
# INFRA-REVIEW (IR-01): base image pinning (digest). INFRA-REVIEW (IR-07): publish this image from CI like api/web.

FROM node:24 AS panel
WORKDIR /panel
COPY panel/package.json panel/package-lock.json ./
RUN npm ci
COPY panel/ ./
RUN npm run build

# Caddy v2.11.9 rebuilt with a patched Go toolchain and dependencies: the upstream caddy:2 binary (go1.27.3, x/net
# v0.60.0, klauspost/compress < 1.20.2) carries the CVEs that .trivyignore.yaml accepted until 2027-01-15. Drop this
# stage (and the COPY below) once an upstream caddy:2 is built with Go >= 1.27.5, x/net >= 0.64.0 and
# compress >= 1.20.2 (`docker run --rm caddy:2 caddy build-info`).
FROM golang:1.27.5-alpine AS caddy
RUN go install github.com/caddyserver/xcaddy/cmd/xcaddy@v0.4.7
ENV CGO_ENABLED=0 XCADDY_GO_BUILD_FLAGS="-trimpath -ldflags=-w"
RUN xcaddy build v2.11.9 --output /usr/bin/caddy \
      --replace golang.org/x/net=golang.org/x/net@v0.64.0 \
      --replace github.com/klauspost/compress=github.com/klauspost/compress@v1.20.2

FROM caddy:2 AS final
LABEL org.opencontainers.image.source="https://github.com/speedcubingmadrid/new-speedcubingmadrid-web" \
      org.opencontainers.image.title="ams-caddy" \
      org.opencontainers.image.licenses="Apache-2.0"
# Pick up Alpine security fixes published after the upstream caddy:2 image was built (Trivy gate in security.yml).
RUN apk upgrade --no-cache
COPY --from=caddy /usr/bin/caddy /usr/bin/caddy
# Same capability as the official image (binds 80/443 without root once IR-14 drops root).
RUN setcap cap_net_bind_service=+ep /usr/bin/caddy
COPY --from=panel /panel/dist /srv/admin

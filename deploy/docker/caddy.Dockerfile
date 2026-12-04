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

FROM caddy:2 AS final
LABEL org.opencontainers.image.source="https://github.com/speedcubingmadrid/new-speedcubingmadrid-web" \
      org.opencontainers.image.title="ams-caddy" \
      org.opencontainers.image.licenses="Apache-2.0"
# Pick up Alpine security fixes published after the upstream caddy:2 image was built (Trivy gate in security.yml).
RUN apk upgrade --no-cache
COPY --from=panel /panel/dist /srv/admin

# syntax=docker/dockerfile:1
# Build context = repository root:
#   docker build -f deploy/docker/web.Dockerfile -t ams-web .
# INFRA-REVIEW (IR-01): base image pinning (digest), image size.

FROM node:25 AS build
WORKDIR /app
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM node:25 AS prod-deps
WORKDIR /app
COPY web/package.json web/package-lock.json ./
RUN npm ci --omit=dev

FROM node:25-slim AS final
LABEL org.opencontainers.image.source="https://github.com/speedcubingmadrid/new-speedcubingmadrid-web" \
      org.opencontainers.image.title="ams-web" \
      org.opencontainers.image.licenses="Apache-2.0"
WORKDIR /app
ENV NODE_ENV=production HOST=0.0.0.0 PORT=4321
# Apply Debian security updates published after the base image was built (the image scan fails on fixed High CVEs),
# and drop what the runtime never uses: npm/npx/corepack and yarn (smaller attack surface; npm's own dependencies
# were High findings).
RUN apt-get update \
 && apt-get upgrade -y --no-install-recommends \
 && rm -rf /var/lib/apt/lists/* \
 && rm -rf /usr/local/lib/node_modules/npm /usr/local/lib/node_modules/corepack \
      /usr/local/bin/npm /usr/local/bin/npx /usr/local/bin/corepack \
      /opt/yarn-v* /usr/local/bin/yarn /usr/local/bin/yarnpkg
COPY --from=prod-deps /app/node_modules ./node_modules
COPY --from=build /app/dist ./dist
COPY --from=build /app/package.json ./package.json
# Page content (JSON blocks, Markdown) is read at runtime from ./content until phase 3 moves it to the DB.
COPY content/ ./content/
EXPOSE 4321
# Non-root user `node` is provided by the official image.
USER node
# Healthcheck is defined in docker-compose.yml (uses node itself).
CMD ["node", "dist/server/entry.mjs"]

# syntax=docker/dockerfile:1
# Build context = repository root:
#   docker build -f deploy/docker/web.Dockerfile -t ams-web .
# INFRA-REVIEW (IR-01): base image pinning (digest), image size.

FROM node:24 AS build
WORKDIR /app
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM node:24 AS prod-deps
WORKDIR /app
COPY web/package.json web/package-lock.json ./
RUN npm ci --omit=dev

FROM node:24-slim AS final
LABEL org.opencontainers.image.source="https://github.com/speedcubingmadrid/new-speedcubingmadrid-web" \
      org.opencontainers.image.title="ams-web" \
      org.opencontainers.image.licenses="Apache-2.0"
WORKDIR /app
ENV NODE_ENV=production HOST=0.0.0.0 PORT=4321
# The runtime only needs `node`: drop the bundled npm/npx/corepack (smaller attack surface; their own dependencies
# were the only High findings in the image scan).
RUN rm -rf /usr/local/lib/node_modules/npm /usr/local/lib/node_modules/corepack \
      /usr/local/bin/npm /usr/local/bin/npx /usr/local/bin/corepack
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

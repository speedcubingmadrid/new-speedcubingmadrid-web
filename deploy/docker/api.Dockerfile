# syntax=docker/dockerfile:1
# Build context = repository root:
#   docker build -f deploy/docker/api.Dockerfile -t ams-api .
# INFRA-REVIEW (IR-01): base image pinning (digest), image size, runtime flags.

# The admin panel (panel/) is NOT part of this image: it is built into the Caddy image
# (deploy/docker/caddy.Dockerfile) and served by Caddy under /admin.

# ---- Build / publish ------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY src/ src/
# linux-x64 only (the Lightsail server and the CI runners): without a runtime identifier every native library of every
# platform (SkiaSharp, QuestPDF, ...) is copied, about 550 MB more. Framework-dependent: the aspnet image has the runtime.
RUN dotnet restore src/Ams.Api/Ams.Api.csproj -r linux-x64
RUN dotnet publish src/Ams.Api/Ams.Api.csproj -c Release -r linux-x64 --self-contained false -o /out --no-restore /p:UseAppHost=false

# ---- Runtime --------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
LABEL org.opencontainers.image.source="https://github.com/speedcubingmadrid/new-speedcubingmadrid-web" \
      org.opencontainers.image.title="ams-api" \
      org.opencontainers.image.licenses="Apache-2.0"
# Pick up Ubuntu security fixes published after the upstream aspnet image was built (Trivy gate in security.yml).
RUN apt-get update \
 && apt-get upgrade -y --no-install-recommends \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0
EXPOSE 8080
# The Data Protection key ring lives on the `ams_keys` volume mounted at /keys. Create the directory owned by `app`
# so a new named volume inherits that ownership (otherwise it is root-owned and the non-root API cannot write keys,
# which breaks field encryption and antiforgery). If /keys is ever a bind mount, the host directory must be owned
# by the `app` UID (1654). INFRA-REVIEW (IR-08).
RUN mkdir -p /keys/dataprotection /data/member-documents /data/galleries && chown -R app:app /keys /data
# Non-root user `app` is provided by the official image.
USER app
# No HEALTHCHECK here: the runtime image has no curl/wget. The healthcheck is
# defined in docker-compose.yml using bash's /dev/tcp (available in the image).
ENTRYPOINT ["dotnet", "Ams.Api.dll"]

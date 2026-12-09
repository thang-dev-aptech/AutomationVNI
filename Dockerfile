# syntax=docker/dockerfile:1
# Single-image deploy: builds the React SPA + the .NET API that serves it.
# Build context = repo root.  Target host: any Docker host with a volume (see docker-compose.yml).

# ---------------------------------------------------------------------------
# 1) Build the React SPA (Vite) → outputs to /app/src/Backend.Api/wwwroot/dist
# ---------------------------------------------------------------------------
FROM node:22-bookworm-slim AS frontend
WORKDIR /app/ClientApp
COPY ClientApp/package.json ClientApp/package-lock.json ./
RUN npm ci
COPY ClientApp/ ./
# Same-origin in production → axios uses relative /api (VITE_API_BASE_URL empty).
ENV VITE_API_BASE_URL=""
ARG VITE_CRM_URL=""
ENV VITE_CRM_URL=$VITE_CRM_URL
RUN npm run build

# ---------------------------------------------------------------------------
# 2) Restore + publish the .NET API (which also serves the built SPA)
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Backend.Core/Backend.Core.csproj src/Backend.Core/
COPY src/Backend.Application/Backend.Application.csproj src/Backend.Application/
COPY src/Backend.Infrastructure/Backend.Infrastructure.csproj src/Backend.Infrastructure/
COPY src/Backend.Api/Backend.Api.csproj src/Backend.Api/
RUN dotnet restore src/Backend.Api/Backend.Api.csproj
COPY src/ src/
# Bring the compiled SPA into wwwroot/dist before publish so it ships in the image.
COPY --from=frontend /app/src/Backend.Api/wwwroot/dist src/Backend.Api/wwwroot/dist
RUN dotnet publish src/Backend.Api/Backend.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

# ---------------------------------------------------------------------------
# 3) Runtime
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# DejaVu fonts → ImageSharp text overlay works headless (see ImageOverlayService FontCandidates).
# curl → the compose healthcheck; pg_dump/pg_restore → PostgreSQL 19 backups.
RUN apt-get update \
    && apt-get install -y --no-install-recommends fonts-dejavu-core curl ca-certificates \
    && install -d /usr/share/postgresql-common/pgdg \
    && curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc \
        -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc \
    && . /etc/os-release \
    && printf 'deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt %s-pgdg main\n' "${VERSION_CODENAME}" \
        > /etc/apt/sources.list.d/pgdg.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends postgresql-client-19 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish ./
ENV ASPNETCORE_ENVIRONMENT=Production
# Kestrel binds to $PORT so the port can be overridden from .env without rebuilding.
ENV PORT=8080
EXPOSE 8080
ENTRYPOINT ["sh", "-c", "exec dotnet Backend.Api.dll --urls http://0.0.0.0:${PORT:-8080}"]

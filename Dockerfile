# syntax=docker/dockerfile:1
# =============================================================================
# GTS Portal — the single PlatformApplication image (P6M deployment standard).
#
# ONE image serves the SPA and the API: the built frontend is merged into the
# API image at /app/wwwroot and Portal.Api serves it (merged-serve mode —
# Program activates it when wwwroot exists; local `dotnet run` + the Vite dev
# server stays the dev workflow).
#
# NOTHING environment-specific is baked at build time: the SPA fetches its
# OIDC authority/client id from the public /api/v1/config endpoint at
# runtime, and per-environment values (Keycloak realm URLs, Weather user
# agent, ...) arrive via the platform's config — see README "Container".
#
# Local single-arch build (CI builds linux/amd64 + linux/arm64 with buildx —
# the platform may schedule the pod on either architecture):
#   docker build --secret id=npmrc,src="$env:USERPROFILE\.npmrc" `
#     -t gts-portal:latest .
# =============================================================================

# --- Stage 1: the SPA build -------------------------------------------------
# node:24 matches the repo's CI Node version. The build needs NO VITE_* env:
# `vite build` (production mode) succeeds without OIDC values because the
# built app resolves them at runtime.
FROM node:24-alpine AS spa
WORKDIR /build

# The Ashley Artifactory npm feed is the ONLY registry package-lock.json
# resolves against (supply-chain policy — never regenerate the lockfile
# against public npmjs.org). The feed needs an identity token, supplied as a
# BuildKit SECRET MOUNT — never an ARG/ENV (a build arg is expanded into the
# RUN command line, printed in build logs, and visible in `docker history`;
# the secret mount is none of those and leaves no layer):
#   docker build --secret id=npmrc,src=<path-to-npmrc> -t gts-portal:latest .
# Locally that is your user-level ~/.npmrc; CI must wire the same secret
# (buildx --secret) with an ephemeral, revocable identity token.

# Lockfile first so `npm ci` is a cached layer that only reruns when
# dependencies change.
COPY frontend/package.json frontend/package-lock.json ./
RUN --mount=type=secret,id=npmrc,target=/root/.npmrc npm ci

COPY frontend/ ./
RUN npm run build

# --- Stage 2: the API publish -----------------------------------------------
# The SDK image tag follows the repo's supported band; global.json pins the
# exact SDK locally (8.0.428, rollForward: latestFeature) and stays satisfied
# by the image's newest 8.0 SDK.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS api
WORKDIR /src

# global.json + CPM files first, then the project files: the restore layer
# only reruns when dependency metadata changes.
COPY global.json ./
COPY backend/Directory.Build.props backend/
COPY backend/Directory.Packages.props backend/
COPY backend/src/Portal.Api/Portal.Api.csproj backend/src/Portal.Api/
COPY backend/src/Portal.Core/Portal.Core.csproj backend/src/Portal.Core/
COPY backend/src/Portal.Modules.Weather/Portal.Modules.Weather.csproj backend/src/Portal.Modules.Weather/
RUN dotnet restore backend/src/Portal.Api/Portal.Api.csproj

COPY backend/ backend/
# Publishes Portal.Api + its project references (Core, Weather) self-contained
# in the framework sense — the runtime stage provides ASP.NET Core itself.
RUN dotnet publish backend/src/Portal.Api -c Release -o /app

# --- Stage 3: the runtime image ----------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app

COPY --from=api /app ./
# The SPA lands exactly where Program's merged-serve guard looks:
# {ContentRoot}/wwwroot. Static files are READ here — no writes anywhere
# outside /tmp, so readOnlyRootFilesystem: true is safe.
COPY --from=spa /build/dist ./wwwroot

# The platform's contract ports: 8080 application, 8081 health. The app binds
# BOTH on 0.0.0.0 (a server bound to 127.0.0.1 is unreachable from the pod
# network); /health/readiness is served only on 8081 (Program maps it with
# RequireHost("*:8081")). EXPOSE is documentation; the manifest's
# deployment.ports is what the platform uses.
ENV ASPNETCORE_URLS=http://+:8080;http://+:8081
EXPOSE 8080 8081

# Non-root: the image ships the dedicated unprivileged 'app' user (uid 1654,
# also exported as APP_UID). The numeric form avoids a name lookup at run
# time; it is the same account.
USER $APP_UID

ENTRYPOINT ["dotnet"]
CMD ["Portal.Api.dll"]

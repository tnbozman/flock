# syntax=docker/dockerfile:1
FROM node:22-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json web/.npmrc ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

# Trivy scans container images for the vet check (Advisories:Trivy). Pinned by digest: 0.69.4 to
# 0.69.6 were a supply-chain compromise (GHSA-69fq-xp46-6x23), so a tag alone is never trusted here.
FROM aquasec/trivy:0.76.2@sha256:8f6bb947dbc528902e11f2f5be52f7b519f6a39d5d148f41166f2040499768fb AS trivy

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig Flock.slnx ./
COPY src/ src/
RUN dotnet restore src/Flock.Host/Flock.Host.csproj
ARG VERSION=0.0.0-dev
RUN dotnet publish src/Flock.Host/Flock.Host.csproj -c Release -o /out --no-restore \
    -p:Version=${VERSION} -p:TreatWarningsAsErrors=true

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /out .
COPY --from=web /web/dist ./wwwroot
COPY --from=trivy /usr/local/bin/trivy /usr/local/bin/trivy
# Trivy's vulnerability database lives in /tmp and is fetched again when a replica starts: flock keeps
# no state on disk. For many replicas, run a Trivy server and set Advisories:Trivy:Server instead.
ENV ASPNETCORE_HTTP_PORTS=8080 \
    TRIVY_CACHE_DIR=/tmp/trivy
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Flock.Host.dll"]

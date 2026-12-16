# syntax=docker/dockerfile:1
# Production image for the CloudTask API, plus a one-shot database migrator (ADR-014).
#   docker build -t cloudtask-api .                     -> the API (default, last stage)
#   docker build --target migrator -t cloudtask-migrator .

ARG DOTNET_VERSION=10.0

# ---- build: restore and publish (SDK, never shipped) -------------------------------------
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG TARGETARCH
WORKDIR /src

# Restore first, from project files only, so the layer is reused until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props dotnet-tools.json ./
COPY src/CloudTask.Domain/CloudTask.Domain.csproj src/CloudTask.Domain/
COPY src/CloudTask.Application/CloudTask.Application.csproj src/CloudTask.Application/
COPY src/CloudTask.Infrastructure/CloudTask.Infrastructure.csproj src/CloudTask.Infrastructure/
COPY src/CloudTask.Api/CloudTask.Api.csproj src/CloudTask.Api/
RUN dotnet restore src/CloudTask.Api/CloudTask.Api.csproj \
 && dotnet tool restore

COPY .editorconfig ./
COPY src/ src/
# Framework-dependent and portable: the same output runs on any architecture of the runtime image.
RUN dotnet publish src/CloudTask.Api/CloudTask.Api.csproj -c Release --no-restore \
      -o /app/api /p:UseAppHost=false

# EF Core migration bundle: a self-contained executable that applies pending migrations and exits.
RUN case "$TARGETARCH" in amd64) rid=linux-musl-x64 ;; arm64) rid=linux-musl-arm64 ;; *) echo "unsupported arch $TARGETARCH" >&2; exit 1 ;; esac \
 && dotnet tool run dotnet-ef migrations bundle \
      --project src/CloudTask.Infrastructure --startup-project src/CloudTask.Infrastructure \
      --configuration Release --self-contained --target-runtime "$rid" --output /app/migrator/efbundle

# ---- migrator: applies migrations, then exits (run before a new API version) ---------------
FROM mcr.microsoft.com/dotnet/runtime-deps:${DOTNET_VERSION}-alpine AS migrator
WORKDIR /app
COPY --from=build /app/migrator/efbundle .
USER $APP_UID
# Reads the ConnectionStrings__CloudTask environment variable (DesignTimeDbContextFactory).
ENTRYPOINT ["./efbundle"]

# ---- api: runtime only, non-root -------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION}-alpine AS api
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
COPY --from=build /app/api .
# APP_UID (1654) is the unprivileged "app" user that the .NET images define.
USER $APP_UID
EXPOSE 8080
# busybox wget ships with Alpine; liveness has no dependency checks (HealthCheckEndpoints).
HEALTHCHECK --interval=15s --timeout=3s --start-period=10s --retries=3 \
  CMD wget -q -O /dev/null http://127.0.0.1:8080/health/live || exit 1
ENTRYPOINT ["dotnet", "CloudTask.Api.dll"]

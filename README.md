# CloudTask

[![CI](https://github.com/xuchen02/cloudtask-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/xuchen02/cloudtask-dotnet/actions/workflows/ci.yml)

Multi-tenant SaaS task management API built with .NET 10, ASP.NET Core, EF Core and PostgreSQL.

> **Status:** early development (milestone M1 — project setup). Not production ready.

## Overview

CloudTask lets organizations manage projects and tasks from a single shared deployment while
keeping every organization's data strictly isolated. It is a portfolio project that focuses on
clean architecture, secure multi-tenancy, automated testing and cloud deployment.

## Planned features

- User registration and JWT authentication
- Organizations with role-based access (Owner, Admin, Member, Viewer)
- Projects and tasks with status, priority, assignment and due dates
- Activity history for every change
- Pagination, filtering and sorting
- Validation and RFC 9457 Problem Details errors
- Health checks and structured logging
- Docker, GitHub Actions and Azure deployment

## Documentation

| Document | Content |
|----------|---------|
| [Requirements](docs/REQUIREMENTS.md) | Functional/non-functional requirements, user stories |
| [Architecture](docs/ARCHITECTURE.md) | Layers, multi-tenancy, authentication, deployment |
| [Database](docs/DATABASE.md) | ER diagram, indexes, decisions |
| [API](docs/API.md) | Endpoints and conventions |
| [Decisions](docs/DECISIONS.md) | Architecture Decision Records |
| [Backlog](docs/BACKLOG.md) | Milestones and issues |

## Prerequisites

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) (pinned in `global.json`)
- Docker Desktop (local PostgreSQL; integration tests from milestone M2)

## Local database (PostgreSQL in Docker)

```bash
cp .env.example .env        # then set a strong POSTGRES_PASSWORD in .env
docker compose up -d --wait # starts PostgreSQL 18 and waits until it is healthy
docker compose ps           # status
docker compose down         # stop (data is kept in the postgres-data volume)
docker compose down -v      # stop AND delete all local data
```

- Listens on `127.0.0.1:5433` (only reachable from this machine; 5433 avoids clashing with a locally installed PostgreSQL on 5432). Change it with `POSTGRES_PORT`.
- `.env` holds local credentials and is git-ignored; only `.env.example` is committed.

### Connection string and migrations

The API reads the `ConnectionStrings:CloudTask` setting. Locally, keep it in
[user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets) (stored outside the repository):

```bash
dotnet user-secrets set "ConnectionStrings:CloudTask" \
  "Host=127.0.0.1;Port=5433;Database=cloudtask;Username=cloudtask;Password=<your .env password>" \
  --project src/CloudTask.Api
```

Apply the schema with the repository-local EF Core tool (`dotnet tool restore` installs it):

```bash
dotnet tool restore
export ConnectionStrings__CloudTask="Host=127.0.0.1;Port=5433;Database=cloudtask;Username=cloudtask;Password=<...>"
dotnet ef database update --project src/CloudTask.Infrastructure --startup-project src/CloudTask.Infrastructure
```

Migrations are never applied automatically at API startup; see [ADR-010](docs/DECISIONS.md).

## Getting started

```bash
dotnet restore
dotnet build
dotnet test --solution CloudTask.slnx
```

## Testing

| Project | What it covers | Needs |
|---------|----------------|-------|
| `CloudTask.UnitTests` | Domain rules at their boundaries, request validators, role policy, task lifecycle, configuration and persistence guards, architecture dependency rule | nothing |
| `CloudTask.IntegrationTests` | Every endpoint group over HTTP, authorization and cross-tenant attacks, security limits, health checks, error handling, EF Core persistence and database constraints | **Docker** (running) |

Integration tests start a throw-away `postgres:18-alpine` container with
[Testcontainers](https://dotnet.testcontainers.org/), apply all migrations from scratch and reset
the data before each test. They never touch your local `docker compose` database.
Tests that share the container run sequentially (xUnit collection `Database`).

### Code coverage

CI collects coverage with [coverlet.MTP](https://github.com/coverlet-coverage/coverlet) in both
test projects and publishes a summary on each run's page plus an HTML report artifact
(`coverage-report`). Only `CloudTask.*` assemblies count, and generated migrations are excluded.
**The build fails below 95% line or 90% branch coverage.** To produce the same report locally
(integration tests need Docker):

```bash
dotnet tool restore
dotnet test --solution CloudTask.slnx --results-directory TestResults --coverlet --coverlet-output-format cobertura --coverlet-include "[CloudTask.*]*" --coverlet-exclude-by-file "**/Migrations/*.cs"
dotnet tool run reportgenerator -reports:"TestResults/**/*.cobertura*.xml" -targetdir:CoverageReport -reporttypes:HtmlInline
```

Coverage is a map of what no test runs, not a goal. Each gap is either tested or explained
(docs/ARCHITECTURE.md, "Code coverage").

## Running the API

The API needs a JWT signing key (a secret, never in `appsettings.json`). Generate a random
256-bit key once and store it in user-secrets:

```powershell
$bytes = New-Object byte[] 32   # works in Windows PowerShell 5.1 and PowerShell 7
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String($bytes)) --project src/CloudTask.Api
```

Without it, the API refuses to start and says so. In containers and Azure, use the
`Jwt__SigningKey` environment variable (from Key Vault in production).

```bash
dotnet run --project src/CloudTask.Api
```

| Endpoint | Auth | Purpose |
|----------|------|---------|
| `GET /health/live` | none | Liveness: the process is up (no dependency checks) |
| `GET /health/ready` | none | Readiness: all dependencies tagged `ready` are reachable |
| `POST /api/v1/auth/register` | none | Create an account |
| `POST /api/v1/auth/login` | none | Email + password → access token (15 min) + refresh token (7 days) |
| `POST /api/v1/auth/refresh` | none | Exchange a refresh token for a new pair (rotation) |
| `POST /api/v1/auth/logout` | Bearer | End the session of a refresh token |
| `GET /api/v1/users/me` | Bearer | Current user |

Every other route requires a valid access token (secure by default). See [docs/API.md](docs/API.md).
Errors are returned as [RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457) with a `traceId` for log correlation.
Logs are human-readable in Development and structured JSON in other environments.

Containerizing the API itself and API documentation will be added as the corresponding milestones are completed.

## Running with Docker (the whole stack)

The production image runs the API without the .NET SDK, as a non-root user (ADR-014).
Docker Compose starts PostgreSQL, applies the migrations with a one-shot `migrate` service,
then starts the API:

```bash
cp .env.example .env    # set POSTGRES_PASSWORD and JWT_SIGNING_KEY (a random base64 key, see above)
docker compose --profile app up -d --build
curl http://localhost:8080/health/ready
docker compose --profile app down
```

- Without `--profile app`, `docker compose up -d` still starts only PostgreSQL (for `dotnet run` and the tests).
- The API listens on `127.0.0.1:8080` (change it with `API_PORT`), over plain HTTP. That is fine on your own machine; in Azure, TLS ends at the ingress.
- The containers run with a read-only filesystem, no Linux capabilities and `no-new-privileges`.
- `bash scripts/container-smoke-test.sh` builds the images and checks the running stack, like the `Container smoke test` CI job. It uses its own Compose project and throw-away secrets, so it doesn't touch your `.env` or your local database.

## Releases and container images

Pushing a version tag publishes both images to GitHub Container Registry (`.github/workflows/release.yml`, ADR-015):

```bash
git tag -a v1.0.0 -m "CloudTask 1.0.0" && git push origin v1.0.0
```

1. The full CI runs again for the tagged commit, which must already be on `main`.
2. `ghcr.io/xuchen02/cloudtask-api` and `ghcr.io/xuchen02/cloudtask-migrator` are built for `linux/amd64` and `linux/arm64` and pushed with the tags `1.0.0`, `1.0`, `latest` and `sha-<commit>`. A pre-release such as `v1.0.0-rc.1` gets only its exact version, never `latest`.
3. Each image gets a signed build provenance attestation, which you can check with
   `gh attestation verify oci://ghcr.io/xuchen02/cloudtask-api:1.0.0 --owner xuchen02`.

Pull requests that change the images run the same workflow as a dry run, which builds both architectures and pushes nothing.

Deploying to Azure is a separate workflow (`deploy.yml`, ADR-018): by hand with a version, or after a stable release once enabled. Setup is described in [infrastructure/README.md](infrastructure/README.md).

## License

[MIT](LICENSE)

# CloudTask

[![CI](https://github.com/xuchen02/cloudtask-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/xuchen02/cloudtask-dotnet/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/xuchen02/cloudtask-dotnet)](https://github.com/xuchen02/cloudtask-dotnet/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A multi-tenant SaaS task management API: organizations, members with roles, projects, tasks and a
full activity history. One shared deployment and database serve every organization, and no
organization can ever read or change another one's data.

Built with .NET 10, ASP.NET Core minimal APIs, EF Core 10 and PostgreSQL 18, packaged as a
non-root container, and designed to run on Azure Container Apps.

> **Status:** version 1.0.0, the first release. Its container images are on GitHub Container
> Registry ([Releases](https://github.com/xuchen02/cloudtask-dotnet/releases)). **Nothing is deployed
> yet:** the Azure infrastructure and the deployment workflow are written and tested in CI, but have
> never run against a real subscription (issue #65).

## Highlights

- **Tenant isolation in four layers:** role policies before any handler runs, an automatic EF Core
  query filter on every tenant-owned table, a write guard that refuses cross-tenant changes, and
  composite foreign keys in PostgreSQL. A test suite attacks every organization endpoint from
  another organization and checks that the answer is a 404, identical to an id that doesn't exist,
  and that no row changed.
- **Authentication done carefully:** PBKDF2-SHA512 password hashing (210,000 iterations), 15-minute
  JWT access tokens, refresh tokens stored only as hashes, rotated on every use, with reuse
  detection that revokes the whole session.
- **Correct under concurrency:** optimistic locking with `ETag` / `If-Match` on tasks, and unique
  constraints that still answer 409 when two requests race.
- **Abuse limits:** per-IP rate limit on `/auth` that can't be bypassed with a spoofed
  `X-Forwarded-For`, a 64 KB body limit, strict security headers, and errors as RFC 9457 Problem
  Details that never leak stack traces.
- **433 tests**, with the integration tests running against a real PostgreSQL (Testcontainers),
  not an in-memory fake. CI fails below 95% line or 90% branch coverage, and every pull request was also checked with deliberate
  bugs (mutations) to prove the tests notice them.
- **Supply chain:** multi-architecture images published to GHCR only from version tags on `main`,
  with signed build provenance that the deployment verifies before using an image.
- **Interactive API reference:** an OpenAPI 3.1 document generated from the endpoints, and a
  reference page at `/docs` where you can sign in and try every endpoint. Tests compare the
  document with the running endpoints, and the page runs only its own scripts under a nonce-based
  Content Security Policy.
- **Cloud without stored secrets:** GitHub Actions signs in to Azure with OIDC, and the containers
  read their secrets from Key Vault with a managed identity.

What went wrong along the way, and what it taught me, is in **[LEARNING.md](LEARNING.md)**.

## Architecture

```mermaid
flowchart LR
    Client[HTTP client] --> Api
    subgraph CloudTask
        Api[CloudTask.Api<br/>endpoints, auth, middleware] --> Application
        Api --> Infrastructure
        Infrastructure[CloudTask.Infrastructure<br/>EF Core, PostgreSQL, JWT, hashing] --> Application
        Application[CloudTask.Application<br/>use cases, validation, ports] --> Domain
        Infrastructure --> Domain
        Domain[CloudTask.Domain<br/>entities and business rules]
    end
    Infrastructure --> DB[(PostgreSQL)]
```

Clean Architecture in four projects, with dependencies pointing inward. Architecture tests fail the
build if, for example, the domain references EF Core. Business rules (the task lifecycle, the role
hierarchy, same-organization assignment) live in the domain entities, which record their own
activity history. Details: [ARCHITECTURE.md](docs/ARCHITECTURE.md),
[DATABASE.md](docs/DATABASE.md) and the 19 decision records in [DECISIONS.md](docs/DECISIONS.md).

### From pull request to Azure

```mermaid
flowchart LR
    PR[Pull request] --> CI[CI<br/>format · build · tests · coverage gate<br/>container smoke test · Bicep lint]
    CI -->|squash merge| Main[main]
    Main -->|version tag| Rel[release.yml<br/>CI again, then build amd64 + arm64]
    Rel --> GHCR[GHCR<br/>api + migrator images<br/>with signed provenance]
    GHCR --> Dep[deploy.yml<br/>OIDC sign-in · verify provenance]
    Dep --> Mig[Migrator job] --> Api[Container App]
    Api --> Check[readiness and<br/>rate-limit checks]
```

The deployment half (`deploy.yml` onwards) has not run yet; see the status note above.

## Try it

You need Docker. The whole stack (PostgreSQL, a one-shot migration container and the API) starts
with Docker Compose:

```bash
cp .env.example .env   # set POSTGRES_PASSWORD and JWT_SIGNING_KEY (see "Running the API" for the key)
docker compose --profile app up -d --build --wait
```

A short session against that stack. The responses are real output from a run on 2026-12-18. Ids
are shortened and some fields are left out (`…`); the full shapes are in [docs/API.md](docs/API.md).

```bash
API=http://localhost:8080/api/v1

# Register and sign in (passwords: 12–128 characters, no composition rules)
curl -s -X POST $API/auth/register -H 'Content-Type: application/json' \
  -d '{"email":"ana@example.com","password":"correct horse battery","displayName":"Ana"}'
TOKEN=$(curl -s -X POST $API/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"ana@example.com","password":"correct horse battery"}' | jq -r .accessToken)
AUTH=(-H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json')

# An organization (the creator becomes its Owner), a project and a task
# (keep the returned ids in ORG, PROJECT and TASK)
curl -s -X POST $API/organizations "${AUTH[@]}" -d '{"name":"Acme","slug":"acme"}'
```
```json
{"id":"01a28877-c06d-…","name":"Acme","slug":"acme","createdAt":"2026-12-18T09:24:39.14…+00:00","myRole":"Owner"}
```
```bash
curl -s -X POST $API/organizations/$ORG/projects "${AUTH[@]}" -d '{"name":"Website"}'
curl -s -i -X POST $API/organizations/$ORG/projects/$PROJECT/tasks "${AUTH[@]}" \
  -d '{"title":"Write API docs","priority":"High","dueDate":"2027-01-15"}'
```
```
HTTP/1.1 201 Created
ETag: "762"
{"id":"01a28877-c657-…","title":"Write API docs","status":"Todo","priority":"High","dueDate":"2027-01-15",…,"version":"762"}
```

Changing a task requires the version you read, so two people can't overwrite each other:

```bash
curl -s -X PATCH $API/organizations/$ORG/tasks/$TASK "${AUTH[@]}" -d '{"status":"InProgress"}'
# → 428 Precondition Required: If-Match is missing
curl -s -X PATCH $API/organizations/$ORG/tasks/$TASK "${AUTH[@]}" -H 'If-Match: "762"' -d '{"status":"InProgress"}'
# → 200, "status":"InProgress","version":"763"
curl -s -X PATCH $API/organizations/$ORG/tasks/$TASK "${AUTH[@]}" -H 'If-Match: "762"' -d '{"status":"Done"}'
```
```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.10","title":"The request conflicts with the current state.","status":409,
 "detail":"The task was changed by someone else. Reload it (current version 763) and try again.","traceId":"00-0d74f67f…"}
```

Every change is in the task's history, newest first:

```bash
curl -s $API/organizations/$ORG/tasks/$TASK/activity "${AUTH[@]}"
```
```json
{"items":[
  {"action":"StatusChanged","actor":{"displayName":"Ana",…},"changes":[{"field":"Status","oldValue":"Todo","newValue":"InProgress"}],…},
  {"action":"Created","actor":{"displayName":"Ana",…},"changes":[{"field":"Title","oldValue":null,"newValue":"Write API docs"}],…}],
 "page":1,"pageSize":20,"totalCount":2,"totalPages":1}
```

A signed-in user from outside Acme asking for the same task gets a plain 404. The
cross-tenant test suite checks that this answer is identical to the one for an organization that
doesn't exist, so nobody can probe which ids are real:

```
HTTP/1.1 404 Not Found
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404,"traceId":"00-f8636751…"}
```

The API reference is at **http://localhost:8080/docs**: log in with `POST /api/v1/auth/login`,
paste the access token under *Authentication*, and send requests from the page. The raw document is
at `/openapi/v1.json`, ready for client generators or Postman.

Stop it with `docker compose --profile app down` (add `-v` to delete the data too).

## API overview

Base path `/api/v1`, JSON, camelCase, enums as strings. Everything except registration, login,
refresh, the health checks and the API reference needs `Authorization: Bearer <token>`. The
interactive reference is served at `/docs` and the OpenAPI document at `/openapi/v1.json`
([ADR-019](docs/DECISIONS.md)); the full contract, with every rule and status code, is in
**[docs/API.md](docs/API.md)**.

| Area | Endpoints |
|------|-----------|
| Auth | `POST /auth/register`, `/auth/login`, `/auth/refresh`, `/auth/logout`; `GET /users/me` |
| Organizations | create, list mine, get, rename, delete |
| Members | list, add by email, change role, remove (Owner > Admin > Member > Viewer) |
| Projects | create, list, get, update, archive |
| Tasks | create, get, partial update with `If-Match`, assign, delete; list with filters (`status`, `priority`, `assigneeId=me`, due dates, `search`), multi-key `sort` and paging |
| Activity | organization feed, per-project and per-task history (deleted tasks keep theirs) |
| Health | `GET /health/live`, `GET /health/ready` (checks PostgreSQL) |
| Documentation | `GET /docs` (interactive reference), `GET /openapi/v1.json` (OpenAPI 3.1) |

Organization routes look like `/organizations/{orgId}/tasks`. A caller who isn't a member gets
**404**, exactly like an organization that doesn't exist; a member whose role is too low gets
**403**.

## Development

### Prerequisites

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) (pinned in `global.json`)
- Docker (local PostgreSQL and the integration tests)

### Build and test

```bash
dotnet restore
dotnet build
dotnet test --solution CloudTask.slnx
```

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
(the "Coverage" row of the test table in [ARCHITECTURE.md](docs/ARCHITECTURE.md)).

### Local database (PostgreSQL in Docker)

```bash
cp .env.example .env        # then set a strong POSTGRES_PASSWORD in .env
docker compose up -d --wait # starts only PostgreSQL 18 and waits until it is healthy
docker compose down         # stop (data is kept in the postgres-data volume)
docker compose down -v      # stop AND delete all local data
```

- Listens on `127.0.0.1:5433` (only reachable from this machine; 5433 avoids clashing with a locally installed PostgreSQL on 5432). Change it with `POSTGRES_PORT`.
- `.env` holds local credentials and is git-ignored; only `.env.example` is committed.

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

### Running the API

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

Logs are human-readable in Development and structured JSON in other environments.

### Running with Docker

The production image runs the API without the .NET SDK, as a non-root user (ADR-014).
Docker Compose starts PostgreSQL, applies the migrations with a one-shot `migrate` service,
then starts the API (see [Try it](#try-it)).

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

## Deploying to Azure

[infrastructure/README.md](infrastructure/README.md) describes the Bicep templates, a cost estimate
(about €17/month always on, about €4/month with the database stopped), the one-time setup and the
deployment workflow (`deploy.yml`, ADR-018). It runs by hand for a given version, or after a stable
release once enabled. Migrations run first, and a failed migration leaves the running API
untouched.

## Repository layout

```
src/
  CloudTask.Domain/          entities, business rules, no framework code
  CloudTask.Application/     use cases, request validation, ports
  CloudTask.Infrastructure/  EF Core, migrations, JWT, password hashing
  CloudTask.Api/             endpoints, authorization, middleware, composition root
tests/
  CloudTask.UnitTests/
  CloudTask.IntegrationTests/
infrastructure/              Azure Bicep templates and cost estimate
scripts/                     container smoke test, Azure deployment script and its tests
docs/                        requirements, architecture, database, API, decisions, backlog
.github/workflows/           ci.yml, release.yml, deploy.yml
Dockerfile                   API image and one-shot migrator image
docker-compose.yml           PostgreSQL; with --profile app also migrations and the API
```

## Documentation

| Document | Content |
|----------|---------|
| [LEARNING.md](LEARNING.md) | Bugs caught, tests that lied, trade-offs, interview questions |
| [Requirements](docs/REQUIREMENTS.md) | Functional and non-functional requirements, user stories |
| [Architecture](docs/ARCHITECTURE.md) | Layers, multi-tenancy, authentication, cross-cutting concerns, deployment |
| [Database](docs/DATABASE.md) | ER diagram, indexes, constraints |
| [API](docs/API.md) | Every endpoint, request and status code |
| [Decisions](docs/DECISIONS.md) | 19 Architecture Decision Records |
| [Infrastructure](infrastructure/README.md) | Azure resources, costs, deployment |
| [Backlog](docs/BACKLOG.md) | Milestones and issues the project was planned with |
| [Changelog](CHANGELOG.md) | What changed, release by release |

## Known limitations

- Not deployed yet, and some deployment details are only confirmed by a first real deployment (see [LEARNING.md](LEARNING.md#5-what-is-not-done-and-what-i-would-do-next)).
- Rate-limit counters are kept in memory, so they are exact only with a single replica (which is how the Azure design runs it).
- Registration reveals whether an email already has an account (409), mitigated by the rate limit.

## License

[MIT](LICENSE)

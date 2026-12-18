# Changelog

All notable changes to this project are documented in this file.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project
uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.0.0] - 2026-12-18

First release: the complete v1 API, its container images on GitHub Container Registry and the
Azure deployment design. Not deployed to Azure yet.

### Added
- Repository setup: license, contributing guide, security policy, issue and pull request templates.
- Requirements, architecture, database, API and decision documentation.
- Clean Architecture solution skeleton (Domain, Application, Infrastructure, Api).
- GitHub Actions CI: restore, format check, Release build and tests on every pull request and push to `main`.
- Unit and integration test projects (xUnit v3 on Microsoft.Testing.Platform) with architecture dependency-rule tests and API startup tests.
- Health check endpoints `/health/live` and `/health/ready`, JSON console logging outside Development, and RFC 9457 Problem Details for unhandled errors and empty error responses.
- `docker-compose.yml` with a local PostgreSQL 18 (localhost-only port 5433, named volume, health check) and `.env.example`; CI validates the compose file.
- Domain model: User, Organization, Membership with role hierarchy (RolePolicy), Project, TaskItem with status state machine, and self-recorded ActivityEntry history; 93 unit tests.
- EF Core 10 + PostgreSQL persistence: AppDbContext, entity configurations, initial migration with composite tenant foreign keys, citext, jsonb and xmin concurrency; activity entries saved in the same transaction; `/health/ready` checks PostgreSQL; ADR-010.
- Integration tests against a real PostgreSQL 18 with Testcontainers: migrations applied from scratch, data reset per test, persistence round-trip, optimistic concurrency, database-level tenant constraints and a model/migration drift check.
- Tenant isolation: scoped tenant context resolved from membership, automatic named EF Core query filter on every tenant-owned entity, fail-closed SaveChanges guard against cross-tenant writes, and two-organization isolation tests; ADR-011.
- `POST /api/v1/auth/register`: FluentValidation input rules (400 per field), PBKDF2-SHA512 password hashing with 210,000 iterations, case-insensitive unique email (409 Problem Details, also under races); business errors mapped to Problem Details; ADR-012.
- Login, JWT access tokens (HS256, 15 min, validated issuer/audience/lifetime/algorithm), refresh tokens stored as SHA-256 hashes with rotation, reuse detection and concurrency protection, logout and `GET /api/v1/users/me`; authorization is required by default; JWT options validated at startup.
- Organizations and members (`/api/v1/organizations`): create (caller becomes Owner), list mine, get, rename, delete; list, add by email, change role and remove members. A tenant-resolution endpoint filter answers 404 to non-members; role rules answer 403.
- Projects (`/api/v1/organizations/{orgId}/projects`): create (Member+), list with `includeArchived` and paging, get, update (Member+; 409 when archived) and idempotent archive (Admin+), each change recorded in the activity log. Reusable `PagedResponse<T>` with a 100-item page limit.
- Tasks: create in a project (Member+), list by project with paging, get, partial `PATCH` (fields and status, following the lifecycle; `null` clears optional fields) and delete (Admin+, history kept with a `Deleted` activity entry). Tasks of archived projects are read-only (409). `PatchField<T>` distinguishes "absent" from "null" in PATCH bodies.
- Task assignment: `PUT .../tasks/{taskId}/assignee` with `{ userId }` or `{ userId: null }`; only members of the same organization (400 otherwise, identical for unknown users), recorded as Assigned/Unassigned activity.
- Activity history: organization feed (`entityType` filter) and per-project / per-task history, paged newest first with actor names; deleted tasks keep a readable history. New index `(organization_id, occurred_at desc)` for the feed.
- Task list filters and sorting: `status` / `priority` (repeatable), `assigneeId` (id, `me`, `none`), `dueFrom` / `dueTo`, case-insensitive `search` in title and description, and a whitelisted multi-key `sort` with the id as final tie-breaker.
- Optimistic concurrency for tasks: `version` in every task response and `ETag` on single-task responses; `PATCH` requires `If-Match` (428 if missing, 400 if malformed, 409 if stale), and a concurrent write between read and save is also a 409.
- Request validation hardening: unknown JSON properties are rejected (400), every endpoint request type is validated through `.Validate<T>()` and a test enforces it across all endpoints; contract tests for malformed bodies, 415, 401 and `traceId` in Problem Details.
- Role-based authorization policies per organization (`RequireViewer`…`RequireOwner`), evaluated by the authorization middleware before body binding and validation: an insufficient role is 403 even for an invalid body; non-members still get 404. A test pins the role of every organization endpoint.
- Abuse limits and hardening: per-IP rate limit on `/auth` (429 Problem Details with `Retry-After`, configurable), 64 KB request body limit (413), security headers on every response (`nosniff`, frame denial, restrictive CSP, `no-referrer`, `no-store`), HSTS outside Development, no `Server` header.
- Cross-tenant access suite: every organization endpoint is attacked from another organization (outsider and id smuggling) and must answer 404 exactly like an unknown id, with a row-version snapshot proving no data changed; new endpoints are covered automatically.
- Unit tests for business rules at their boundaries: shared text rules (trimming, blank, exact maximum), task and project no-ops and cleared fields, membership and role edge cases, and every request validator (paging, filters, sort whitelist, PATCH fields, roles).
- Code coverage in CI (coverlet.MTP, ReportGenerator): job summary, HTML report artifact and a 95% line / 90% branch minimum; tests for the gaps the report found (fail-closed role policy without a usable route organization, defense-in-depth role checks, token lifetime limits, blocked synchronous SaveChanges).
- Production container image (multi-stage, Alpine ASP.NET runtime, non-root, liveness HEALTHCHECK) and a one-shot EF Core migrator image; `docker compose --profile app` runs PostgreSQL, migrations and the API with a read-only filesystem and no capabilities; a CI job smoke tests the running stack.
- Release workflow: a version tag on `main` reruns CI, then publishes the API and migrator images to GHCR for amd64 and arm64 with signed build provenance; pre-releases never get `latest`; pull requests that change the images get a dry-run build.
- Azure infrastructure in Bicep (not deployed): Container Apps on the Consumption profile with a migrator job, PostgreSQL Flexible Server B1ms, Key Vault with managed identity, a GitHub OIDC deploy identity, a capped Log Analytics workspace and an optional budget; compiled and linted in CI; cost estimate of about €17/month always on.
- Client IP and scheme from `X-Forwarded-For` / `X-Forwarded-Proto` only when the connection comes from a configured proxy network (`ForwardedHeaders:KnownNetworks`), one hop only; nothing is trusted when unconfigured.
- Deployment workflow (not yet run against Azure): GitHub OIDC sign-in, image provenance check, migrator job before the API, readiness and spoofed-header checks; manual by version or after a stable release when `AZURE_DEPLOY_ENABLED` is set; the script is tested in CI against stubs.
- OpenAPI 3.1 document at `/openapi/v1.json` (`Microsoft.AspNetCore.OpenApi`) and an interactive API reference at `/docs` (Scalar, scripts served locally, nonce-based Content Security Policy, AI assistant and telemetry off). Transformers declare every route variable, describe partial-update fields as optional values, use camelCase query names and add the error responses each endpoint can return; tests compare the document with the running endpoints; ADR-019.
- Documentation for v1: a rewritten README (status, highlights, architecture and delivery diagrams, a walkthrough with real output) and LEARNING.md (bugs the tests caught, tests that passed for the wrong reason, trade-offs, next steps). Stale "draft" labels and an OpenAPI claim that the code never implemented were removed from the docs.

### Security

- Pinned the transitive `Microsoft.Bcl.Cryptography` to 10.0.16 (CVE-2026-128145) with Central Package transitive pinning.

[Unreleased]: https://github.com/xuchen02/cloudtask-dotnet/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/xuchen02/cloudtask-dotnet/releases/tag/v1.0.0

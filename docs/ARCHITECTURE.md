# CloudTask — Architecture

## Style: Clean Architecture, four projects

```mermaid
flowchart LR
    Client[HTTP client] --> Api
    subgraph CloudTask
        Api[CloudTask.Api<br/>endpoints, auth, middleware] --> Application
        Api --> Infrastructure
        Infrastructure[CloudTask.Infrastructure<br/>EF Core, PostgreSQL, JWT, hashing] --> Application
        Application[CloudTask.Application<br/>use cases, DTOs, validation, interfaces] --> Domain
        Infrastructure --> Domain
        Domain[CloudTask.Domain<br/>entities, rules, enums]
    end
    Infrastructure --> DB[(PostgreSQL)]
```

Dependencies point inward. `Domain` references nothing; `Application` references only
`Domain`; `Infrastructure` implements interfaces defined in `Application`; `Api` is the
composition root that wires everything with dependency injection.

| Project | Responsibility | Examples |
|---------|----------------|----------|
| `CloudTask.Domain` | Business entities and invariants, no framework code | `TaskItem.ChangeStatus()`, `Membership`, `Role`, `TaskStatus` |
| `CloudTask.Application` | Use cases orchestrating the domain; DTOs; validators; ports | `TaskService`, `CreateTaskRequest`, `ITenantContext`, `IAppDbContext`, `IClock` |
| `CloudTask.Infrastructure` | Persistence and external concerns | `AppDbContext`, EF configurations, migrations, `JwtTokenService`, `PasswordHasher` |
| `CloudTask.Api` | HTTP: minimal API endpoint groups, authentication, authorization policies, Problem Details, health checks, OpenAPI document | `TaskEndpoints`, `TenantResolutionFilter` |

Tests:

| Project | Covers |
|---------|--------|
| `CloudTask.UnitTests` | Domain rules and request validators (fast, no DB): every rule at its exact boundary (lengths, dates, page sizes), the no-ops that must not write history, the full status and role matrices (#25) |
| Coverage | coverlet.MTP + ReportGenerator in CI (ADR-013); build fails below 95% line / 90% branch. Not covered on purpose: standard exception constructors required by CA1032, the design-time DbContext factory used only by `dotnet ef`, and defensive throws behind validation (an unknown sort field in `ListTasksHandler`). |
| `CloudTask.IntegrationTests` | Full HTTP pipeline via `WebApplicationFactory` + real PostgreSQL via Testcontainers |

### Repository layout

```
cloudtask-dotnet/
├── src/
│   ├── CloudTask.Domain/
│   ├── CloudTask.Application/
│   ├── CloudTask.Infrastructure/
│   └── CloudTask.Api/
├── tests/
│   ├── CloudTask.UnitTests/
│   └── CloudTask.IntegrationTests/
├── infrastructure/          # Bicep templates for Azure
├── docs/
├── .github/workflows/
├── CloudTask.slnx
├── Directory.Build.props    # shared settings: net10.0, nullable, warnings-as-errors
├── Directory.Packages.props # central package version management
├── .editorconfig
├── Dockerfile               # API image + one-shot migrator image (ADR-014)
├── docker-compose.yml       # PostgreSQL; with --profile app also migrations + API
└── scripts/container-smoke-test.sh
```

## Request flow (example: update task status)

```mermaid
sequenceDiagram
    participant C as Client
    participant A as Api
    participant T as Tenant filter
    participant S as TaskService
    participant D as AppDbContext
    C->>A: PATCH /api/v1/organizations/{orgId}/tasks/{taskId} (JWT)
    A->>A: Authenticate JWT → userId
    A->>T: Authorization policy RequireMember: load membership(userId, orgId)
    T-->>A: none → 404 / role < Member → 403 / else set ITenantContext
    A->>S: UpdateTask(taskId, request)
    S->>D: Find task (global filter: OrganizationId = tenant)
    S->>S: task.ChangeStatus() + ActivityEntry
    S->>D: SaveChanges (xmin concurrency check)
    D-->>S: ok / DbUpdateConcurrencyException → 409
    S-->>A: TaskDto
    A-->>C: 200 OK
```

## Multi-tenancy design

**Model:** shared database, shared schema, `OrganizationId` column on every tenant-owned table.

**Tenant resolution:** the organization is explicit in the route
(`/organizations/{orgId}/...`). A user can belong to several organizations, so putting
the tenant in the JWT would force a new token per org switch. An endpoint filter loads the
caller's `Membership` for `orgId` (`ITenantResolver`); if none exists → **404**. Otherwise it populates a scoped
`ITenantContext { OrganizationId, UserId, Role }`. A request works in exactly one organization:
setting a different one later throws.

**Defense in depth:**
1. Authorization — membership + role policy checked before any handler runs.
2. Data access — a named EF Core query filter (`AppDbContext.TenantFilter`) `e => e.OrganizationId == tenant.OrganizationId` is applied automatically to every `ITenantOwned` entity, so a forgotten `Where` cannot leak data. It also narrows `ExecuteUpdate`/`ExecuteDelete`.
3. Writes — `SaveChangesAsync` throws `TenantIsolationException` for any added, modified or deleted tenant-owned entity whose current or original `OrganizationId` is not the current tenant. New entities get their organization from the domain (`Project.Create(organizationId, …)`, `TaskItem.Create(project, …)`); the context checks it instead of overwriting it, because silently "fixing" a wrong organization would hide a bug (ADR-011).
4. Fail closed — with no resolved tenant, filters match no rows and tenant writes are refused. Users and organizations are not tenant-owned and stay visible (sign-in and tenant resolution need them).
5. Cross-entity checks — assignee must be a member of the same org; project must belong to the same org (domain + composite foreign keys, ADR-010).
6. Tests — at the data layer, integration tests seed two organizations and attempt cross-tenant reads, writes, moves, deletes and bulk operations against real PostgreSQL. At the HTTP layer, `CrossTenantAccessTests` (#24) is driven by the real endpoint list. Globex's Owner attacks Acme through **every** organization endpoint in three ways:
   - as an outsider in Acme's routes
   - by smuggling Acme ids through Globex's own routes
   - through foreign ids in filters and bodies

   Each attempt must be 404 and indistinguishable from an id that does not exist, so the API is no existence oracle. A row-version (`xmin`) snapshot of all Acme rows must be unchanged afterwards. A new endpoint fails the suite until it is attacked there too.

**Deliberate bypass:** only `IgnoreQueryFilters([TenantFilters.Name])`, always narrowed to the caller's own memberships: `TenantResolver` (find the membership for the requested organization before the tenant is known) and `ListMyOrganizationsHandler` (list the organizations the caller belongs to). Every new use must be justified in review.

**HTTP wiring (#22):** every `/organizations/{orgId}` endpoint carries an organization role policy (`.RequireOrganizationRole(Role.X)`; the group requires Viewer). The authorization middleware evaluates it before any filter, body binding or validation: `OrganizationRoleHandler` calls `ITenantResolver` (which also sets `ITenantContext`) and compares roles. A non-member gets 404, identical to an unknown organization, via `OrganizationAuthorizationResultHandler`; an insufficient role gets 403, even for an invalid body. Handlers keep `EnsureRoleAtLeast` as defense in depth, plus `RolePolicy` for member-management rules a minimum role cannot express. A test pins every endpoint's minimum role to the table in API.md. Because membership is checked on every request, removing a member takes effect immediately, even if their access token is still valid.

**Partial updates:** PATCH bodies use `PatchField<T>` (Application/Common), a small struct with a System.Text.Json converter. A field left out of the JSON stays `IsSet = false`, while an explicit `null` is `IsSet = true` with a null value. A plain nullable property cannot tell "keep the due date" from "clear the due date".

## Authentication and authorization

- Passwords: ASP.NET Core Identity `PasswordHasher<User>` (PBKDF2, salted, versioned). We do not take the full Identity UI/stores — only the hasher — to keep the model small and understandable.
- Access token: JWT, 15 min, signed HS256 with a key from configuration (user-secrets locally, Key Vault / env var in Azure). Claims: `sub`, `email`, `jti`.
- Refresh token: random 256-bit value (base64url), **stored as SHA-256 hash**, 7-day lifetime, rotated on every use; reuse of a revoked token revokes the whole family (RFC 9700 §4.14.2). Concurrent refreshes of one token: `xmin` concurrency token, only one wins. Logout revokes the family.
- Validation: issuer, audience, lifetime (30 s clock skew) and **only HS256** accepted (rejects `alg: none`). Claims are not remapped (`sub` stays `sub`).
- Authorization fallback policy: every endpoint requires an authenticated user unless marked `AllowAnonymous` (register, login, refresh, health). Anonymous calls to unknown routes therefore get 401, not 404.
- `JwtOptions` are validated at startup (`ValidateOnStart`): a missing or short key stops the API.
- Authorization: per-organization role from `Membership`, expressed as named policies (`RequireViewer`, `RequireMember`, `RequireAdmin`, `RequireOwner`).
- Rate limiting on `/auth/*` with the built-in ASP.NET Core rate limiter (#23): fixed window per client IP, 429 + `Retry-After`. It runs before authentication, so rejected floods cost no token validation or database work. **Known limits:**
  - Counters are in memory, so each instance limits on its own. With N replicas the effective limit is up to N times higher. A shared store such as Redis is not worth it at this scale; FinCloud, the fourth project, uses one.
  - `X-Forwarded-For` is only believed from configured proxy networks, and only the hop the proxy appended (ADR-017). Without configuration it is ignored, because a client could otherwise send a new value per request and never be limited. On Azure the API runs as at most one replica (ADR-016), so the counters stay exact there.
  - Per-IP limits slow guessing from one address, not a distributed attack. Per-account throttling and lockout are out of scope for v1.
- Hardening headers on every response (set in `OnStarting`, so errors get them too), HSTS outside Development, no `Server` header, 64 KB request body limit (Kestrel → 413). Details in API.md.

## Cross-cutting concerns

| Concern | Approach |
|---------|----------|
| Validation | FluentValidation (Apache-2.0) validators in Application, run per endpoint by `.Validate<T>()` (after tenant and role checks) → 400 Problem Details; unknown JSON properties rejected; coverage enforced by a test over all endpoints |
| Errors | `IExceptionHandler` + `AddProblemDetails()`; domain exceptions mapped to 400/404/409; no stack traces in responses |
| Logging | Built-in `ILogger` with JSON console formatter, scopes for `TraceId`, `UserId`, `OrganizationId`. No passwords/tokens in logs |
| Health | `/health/live` (process up) and `/health/ready` (PostgreSQL reachable) |
| API docs | OpenAPI 3.1 document generated at runtime (`/openapi/v1.json`) and a Scalar reference page (`/docs`) served by the API, checked against the running endpoints by tests (ADR-019). API.md holds the detailed rules |
| Time | `TimeProvider` injected, so tests control time |
| Config | Options pattern with validation on start (`ValidateOnStart`) |

## Deployment view (designed and tested in CI, not yet deployed)

```mermaid
flowchart LR
    Dev[GitHub repo] -->|push / PR| GA[GitHub Actions<br/>build · format · test]
    GA -->|on v* tag, after full CI| GHCR[GitHub Container Registry<br/>api + migrator images, amd64/arm64]
    GA -->|deploy.yml, OIDC| MIG
    GHCR --> MIG[Migrator job<br/>EF Core bundle]
    MIG --> PG
    GHCR --> ACA[Azure Container Apps<br/>CloudTask.Api]
    ACA --> PG[(Azure Database for<br/>PostgreSQL Flexible Server)]
    ACA --> KV[Azure Key Vault<br/>JWT key, connection string]
```

Infrastructure is defined in Bicep under `infrastructure/` (ADR-016; resources, cost estimate and commands in infrastructure/README.md). Nothing in Azure is created
without explicit approval of the cost estimate (infrastructure/README.md). The first deployment is tracked in issue #65.

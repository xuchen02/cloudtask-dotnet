# CloudTask — Architecture Decision Records

Status: **Proposed** until approved, then **Accepted**.

## ADR-001 Clean Architecture with four projects
- **Context:** Portfolio project that must show separation of concerns without enterprise overhead.
- **Decision:** Domain / Application / Infrastructure / Api projects. No CQRS split, no MediatR.
- **Alternatives:** Vertical slice architecture (less layering, good for larger teams); single project with folders (simplest, but boundaries not enforced by the compiler).
- **Consequences:** Project references enforce the dependency rule. Slightly more ceremony for small features.

## ADR-002 Plain application services instead of MediatR; manual mapping instead of AutoMapper
- **Context:** Both libraries moved to commercial licensing in 2025, and they add indirection that hides control flow.
- **Decision:** `TaskService`, `ProjectService`... injected directly into endpoints; DTO mapping with small explicit methods.
- **Consequences:** Easier to read and debug; cross-cutting behavior lives in endpoint filters instead of pipeline behaviors.

## ADR-003 Shared-schema multi-tenancy with route-based tenant resolution
- **Context:** Many small organizations, one deployment, limited budget.
- **Decision:** One database, `organization_id` column, EF Core global query filters, tenant taken from the `/organizations/{orgId}` route and verified against memberships.
- **Alternatives:** Database-per-tenant (strongest isolation, expensive and complex to migrate); schema-per-tenant (middle ground, migration complexity); PostgreSQL Row-Level Security (excellent additional layer — candidate future improvement).
- **Consequences:** Cheap and simple; isolation depends on application code, therefore tested exhaustively.

## ADR-004 Own JWT issuance with Identity's password hasher
- **Context:** Need secure authentication that is understandable and runs locally without external services.
- **Decision:** `PasswordHasher<T>` for hashing, own JWT access tokens + rotating hashed refresh tokens.
- **Hashing details:** Identity v3 format, PBKDF2-HMAC-SHA512, random 128-bit salt, **210,000 iterations** (OWASP Password Storage Cheat Sheet; the library default is 100,000). Parameters live inside each hash, so they can be raised later and old hashes are upgraded at the next successful login (`SuccessRehashNeeded`). Passwords: 12–128 characters, no composition rules (NIST SP 800-63B); the upper bound stops oversized inputs from being hashed.
- **Alternatives:** Full ASP.NET Core Identity (more features, more hidden behavior); Microsoft Entra External ID (production-grade, but external dependency and harder to demo locally).
- **Token details:** see ARCHITECTURE.md > Authentication. HS256 is enough because the API both issues and validates tokens; RS256 or Entra ID would be needed once other services validate them.
- **Consequences:** We own token security, so it is documented and tested carefully. Entra ID is a documented future improvement.

## ADR-005 Minimal APIs with endpoint groups
- **Decision:** Minimal APIs organized with `MapGroup` per feature, typed results, endpoint filters.
- **Alternatives:** MVC controllers (familiar, more attribute-driven).
- **Consequences:** Less boilerplate, explicit routing; both are widely used in industry.

## ADR-006 Real PostgreSQL in integration tests (Testcontainers)
- **Decision:** Integration tests start PostgreSQL in Docker with Testcontainers.
- **Alternatives:** EF Core InMemory provider (does not enforce constraints, filters or SQL behavior — gives false confidence); SQLite (different SQL dialect).
- **Consequences:** Docker required for integration tests locally and in CI (available on GitHub-hosted Ubuntu runners).

## ADR-007 Azure Container Apps + PostgreSQL Flexible Server for deployment
- **Decision:** Container image in GitHub Container Registry, run on Azure Container Apps, data in Azure Database for PostgreSQL Flexible Server (Burstable tier), secrets in Key Vault, infrastructure in Bicep.
- **Alternatives:** Azure App Service (simpler, always-on cost); AKS (far too heavy for this scope).
- **Consequences:** Scale-to-zero keeps compute cost low; PostgreSQL is the main cost. Exact pricing reviewed and approved before anything is created.

## ADR-008 xUnit v3 on Microsoft.Testing.Platform, built-in assertions
- **Context:** .NET 10 introduces the new `dotnet test` experience on Microsoft.Testing.Platform (MTP); xUnit v3 runs natively on it. FluentAssertions moved to a commercial license in v8.
- **Decision:** xUnit v3 with MTP enabled in `global.json`; xUnit's built-in `Assert`. Test-only analyzer settings in `tests/.editorconfig` (underscores allowed in test names).
- **Alternatives:** VSTest runner (legacy path, not supported by xUnit v3's MTP integration on the .NET 10 SDK); Shouldly (MIT) if richer assertions become necessary.
- **Consequences:** Tests run as executables; `dotnet test --solution CloudTask.slnx` is the command locally and in CI.

## ADR-009 Rich domain model with self-recorded activity
- **Context:** Business rules (status lifecycle, role hierarchy, same-tenant assignment) must hold no matter which endpoint changes the data, and every change must appear in the activity log (FR-10).
- **Decision:** Entities expose behavior methods (`ChangeStatus`, `AssignTo`, `Archive`...) with private setters and guard clauses; violations throw `DomainException`. `Project` and `TaskItem` inherit `TrackedTenantEntity`, which collects `ActivityEntry` objects as changes happen; infrastructure will save them in the same transaction (a simplified domain-events pattern). Time is passed in (`DateTimeOffset now`) so rules are deterministic in tests.
- **Design details:** `TaskItem.Create` takes the `Project`, so the task inherits the project's organization; `AssignTo` takes a `Membership`, so cross-tenant assignment is rejected by the domain itself. `TaskItem`/`TaskItemStatus` avoid clashing with `System.Threading.Tasks`.
- **Alternatives:** Anemic entities + rules in services (simpler at first, rules get duplicated); full domain events with a dispatcher such as MediatR (more infrastructure than this project needs).
- **Consequences:** Rules are unit-tested without a database. Infrastructure must persist `PendingActivity` and clear it after saving.

## ADR-010 EF Core persistence: database constraints back up the domain, explicit migrations
- **Context:** Tenant isolation and consistency must not depend only on application code, and schema changes must be reviewable and safe with several API instances.
- **Decision:**
  - Fluent configuration per entity (`IEntityTypeConfiguration<T>`), snake_case naming, `citext` emails, enums as `smallint`, activity changes as `jsonb`.
  - **Composite foreign keys enforce tenancy in PostgreSQL:** `tasks(project_id, organization_id) → projects(id, organization_id)` and `tasks(organization_id, assignee_id) → memberships(organization_id, user_id)`.
  - Optimistic concurrency on tasks through the `xmin` system column (shadow property, no extra column).
  - `AppDbContext.SaveChangesAsync` writes pending activity entries in the same transaction; synchronous `SaveChanges` is blocked.
  - Migrations are generated with a repository-local `dotnet ef` tool and a design-time factory. They are applied explicitly (`dotnet ef database update` locally; a migration bundle in the deployment pipeline), **never at API startup**.
  - Generated migration code is excluded from analyzers via `Migrations/.editorconfig`.
- **Alternatives:** `Database.Migrate()` at startup (simple, but races between instances and gives the runtime account DDL rights); data annotations on entities (would put persistence concerns in the domain).
- **Consequences:** Even a bug in a future endpoint cannot create a cross-tenant task or assignment. Removing a member requires unassigning their tasks first, which is enforced by the database.

## ADR-011 Tenant isolation in the data layer: automatic query filters and a fail-closed write guard
- **Context:** Every endpoint added in later milestones will read and write tenant data. Relying on each handler to remember `Where(x => x.OrganizationId == ...)` would make a single forgotten clause a data leak between customers.
- **Decision:**
  - A scoped `ITenantContext` (Application) is filled once per request by `ITenantResolver` from the caller's membership in the route's organization; unknown or foreign organizations resolve to "not found".
  - `AppDbContext` applies a **named** query filter (`"Tenant"`) to every entity implementing `ITenantOwned`, discovered by reflection so a new entity cannot be forgotten. The filter reads the tenant per query (parameterized, the model is still cached once).
  - `SaveChangesAsync` **rejects** (rather than stamps) writes to other organizations, checking both current and original `OrganizationId`, so moving a row between tenants is impossible too.
  - Unresolved tenant ⇒ no tenant rows are visible and tenant writes throw (fail closed).
- **Alternatives:** PostgreSQL Row-Level Security (strongest, but needs a per-connection session variable, complicates pooling and migrations; can be added later as another layer); a separate database or schema per tenant (operationally heavy for a portfolio SaaS); stamping `OrganizationId` automatically (hides bugs where the wrong organization was passed).
- **Consequences:** Handlers stay simple and cannot leak by omission. Cross-tenant reads require an explicit, reviewable `IgnoreQueryFilters([AppDbContext.TenantFilter])`. Raw SQL bypasses the filter, so it must always include the organization (composite foreign keys still protect integrity).

## ADR-012 Use cases query through IAppDbContext; business errors map to Problem Details
- **Context:** Endpoints need a consistent way to run use cases, validate input and turn business failures into the right HTTP status.
- **Decision:**
  - Application depends on the provider-agnostic `Microsoft.EntityFrameworkCore` package and an `IAppDbContext` port (implemented by `AppDbContext`). No repository layer on top of EF Core, which already is a unit of work and repository. Npgsql and ASP.NET Core stay forbidden in Application (architecture tests).
  - One handler class per use case (`RegisterUserHandler`), request DTOs as records, FluentValidation validators next to them, run by a generic `ValidationFilter<T>` endpoint filter → 400 `ValidationProblemDetails` with camelCase field names.
  - Expected failures are exceptions with a meaning: `DomainException` → 400, `ConflictException` → 409, mapped by one `IExceptionHandler`; everything else → generic 500. `AppDbContext` translates PostgreSQL unique violations (23505) into `ConflictException`, so a race between two requests still answers 409.
  - Time comes from `TimeProvider`.
- **Alternatives:** Repositories per aggregate (more code, hides useful EF features); MediatR (an extra dependency, commercial license since v13, for little gain here); a `Result<T>` type instead of exceptions (more explicit, but more ceremony in every handler).
- **Consequences:** Handlers stay short and testable. Validation runs before any database work.

## ADR-013 Code coverage with coverlet.MTP and ReportGenerator, gated in CI

- **Context:** #26 asks for a coverage report in CI. The tests run on Microsoft.Testing.Platform (xUnit v3), so the collector has to support it.
- **Decision:**
  - **coverlet.MTP** (MIT) collects Cobertura coverage in both test projects. Only `CloudTask.*` assemblies count, and generated migrations are excluded.
  - **ReportGenerator** (Apache-2.0), pinned as a repo-local tool, merges the results into a job summary and an HTML artifact.
  - A CI step fails the build below **95% line / 90% branch** coverage. The first full measurement was 97.1% / 91.8%, so the minimum sits just under it and catches real regressions, not noise. The value is checked from ReportGenerator's `Summary.json`, because version 5.6.3 doesn't accept a threshold on its command line (verified: the flag is reported as unknown).
- **Alternatives:**
  - `Microsoft.Testing.Extensions.CodeCoverage`: first-party, but distributed under a proprietary license file rather than an open-source license.
  - Codecov or Coveralls: nice pull-request comments, but they're external services needing a token and sending code metadata to a third party.
  - A higher minimum such as 100%: it would push towards tests written for the number instead of for behavior.
- **Consequences:**
  - Raising the minimum is a deliberate change in `ci.yml`.
  - Every remaining gap is either tested or explained in docs/ARCHITECTURE.md.
  - Coverage only shows what no test runs. It says nothing about whether the assertions are good; mutation checks in each PR do that.

## ADR-014 Production container: Alpine runtime, non-root, migrations as a separate one-shot image

- **Context:** #27 asks for a production image and a Compose stack with the API and PostgreSQL. ADR-010 already says migrations never run at API startup.
- **Decision:**
  - **Multi-stage Dockerfile.** The SDK image only builds. The API runs on `mcr.microsoft.com/dotnet/aspnet:10.0-alpine`, framework-dependent, as the unprivileged `app` user (`$APP_UID`, 1654) that the .NET images define. A `HEALTHCHECK` probes `/health/live` with Alpine's built-in `wget`.
  - **A separate `migrator` target** packages an EF Core migration bundle (a self-contained executable) on `runtime-deps:10.0-alpine`. Compose runs it once, and the API waits for it to exit successfully (`service_completed_successfully`). The deployment pipeline (M7) will run the same image as a job before rolling out a new API version.
  - **Compose profiles:** the API and the migrator belong to the `app` profile, so the existing `docker compose up -d` workflow for development still starts only PostgreSQL.
  - **Hardening in Compose:** read-only root filesystem (tmpfs `/tmp`), `cap_drop: ALL`, `no-new-privileges`, ports bound to localhost.
  - **Secrets** come from `.env` (git-ignored) as environment variables, never from the image. `.dockerignore` keeps `.env`, `secrets.json`, tests, docs and build output out of the build context.
  - **CI** builds both images and runs `scripts/container-smoke-test.sh` against the real stack. It checks health, migrations, a register/login round trip, the non-root user, the read-only filesystem and the security headers.
- **Alternatives:**
  - Chiseled Ubuntu images (`-noble-chiseled`): smaller attack surface and no shell, but no shell also means no simple `HEALTHCHECK` and harder debugging. A reasonable later step.
  - Applying migrations at API startup (`Database.Migrate()`): simplest, but replicas race each other and the API needs DDL rights (rejected in ADR-010).
  - A self-contained or ReadyToRun API: faster startup, larger image, not needed here.
- **Consequences:**
  - Migrations run with the same connection string as the API for now; a separate database user with DDL rights belongs to the Azure setup (M7).
  - The migrator image must be rebuilt with every schema change; it is built from the same commit as the API.

## ADR-015 Publish images to GHCR only from version tags on main, with provenance

- **Context:** #28 asks for publishing the container image on release tags. The deployment (M7) will pull images from a registry, and an unfinished version must never look like a stable release.
- **Decision:**
  - **Trigger:** a `vX.Y.Z` tag (optionally `-suffix`) starts `release.yml`. It reruns the whole CI through `workflow_call` and refuses a tag whose commit isn't on `main`, so only reviewed and tested code is published.
  - **Registry:** GitHub Container Registry, next to the code. The workflow logs in with its own short-lived `GITHUB_TOKEN` and `packages: write` in the publishing job only, so there is no stored registry secret.
  - **Both images** (`cloudtask-api`, `cloudtask-migrator`) for `linux/amd64` and `linux/arm64`. Only the build stage runs commands and it runs on the build machine's architecture (`--platform=$BUILDPLATFORM`), so no CPU emulation is needed.
  - **Tags:** `X.Y.Z`, `X.Y` and `latest` for a stable version; only `X.Y.Z-suffix` for a pre-release; `sha-<commit>` always. Deployments will pin an exact version or digest, never `latest`.
  - **Provenance:** `actions/attest-build-provenance` signs which workflow and commit produced each image digest (Sigstore, verifiable with `gh attestation verify`).
  - **Dry run:** pull requests that touch the Dockerfile, packages or this workflow build both architectures and push nothing.
- **Alternatives:**
  - Docker Hub: a separate account and a long-lived access token stored as a secret.
  - Azure Container Registry: costs money and only makes sense once the Azure environment exists (M7).
  - Publishing on every push to `main`: more images than anyone needs, and no clear "release".
- **Consequences:**
  - Tag-only behavior (version tags, the on-`main` check, push and attestation) can only run with a real tag. **Confirmed by v1.0.0 (2026-12-18):** both images were published for amd64 and arm64 with the tags `1.0.0`, `1.0`, `latest` and `sha-<commit>`, and their attestations verify.
  - Package visibility: both packages were created **public** and linked to the repository, and they can be pulled anonymously (checked after the v1.0.0 publish).

## ADR-016 Azure hosting: Container Apps (Consumption) + PostgreSQL Flexible Server, kept cheap

- **Context:** #29 asks for Azure infrastructure in Bicep. This is a portfolio project, so the monthly cost has to be small and predictable, and it must be approved before anything is created.
- **Decision** (`infrastructure/main.bicep`, costs in `infrastructure/README.md`):
  - **Container Apps, Consumption profile only:**
    - The API scales between 0 and 1 replica; the migrator runs as a manual job.
    - No Dedicated profile, private endpoint or planned maintenance window. Microsoft's billing docs say those add an hourly management charge (€0.0912/hour, about €67/month, at today's retail price).
  - **PostgreSQL Flexible Server, Burstable B1ms with 32 GB:** about €17/month always on, and about €4/month while stopped.
  - **Secrets:**
    - Key Vault in RBAC mode holds the connection string and the JWT key.
    - The containers reference them through a user-assigned managed identity, so no secret value sits in the Container Apps configuration or in the repository.
  - **Deployments:**
    - A separate identity, federated with GitHub OIDC for one repository and one GitHub environment, with Contributor on this resource group only.
    - A tighter custom role is possible later.
  - **Network:**
    - PostgreSQL has public access limited to Azure services, plus TLS with full certificate verification and a long random password.
    - This is weaker than a private network: any Azure-hosted client can reach the port, though not authenticate.
    - The private option (a VNet-injected environment and private PostgreSQL access) is the planned upgrade. It isn't the default because Microsoft's billing page says a custom VNet "might" add charges without saying which. I won't commit to a cost I can't state.
  - **One API replica:** the in-memory `/auth` rate limiter stays exact. Scaling out later needs a shared store such as Redis.
  - **Cost guards:** a Log Analytics daily cap (0.1 GB) and an optional budget with e-mail alerts.
- **Alternatives:**
  - Azure App Service: always-on plan, no scale to zero, and the Basic tier costs more than this whole setup.
  - AKS: far more to run than one API needs.
  - Azure SQL serverless: would need a different database provider and new migrations.
  - A PostgreSQL container inside Container Apps: no managed backups or patching, and data on an Azure Files volume.
- **Consequences:**
  - The first request after an idle period is slower (cold start).
  - The API trusts `X-Forwarded-For` only from the ingress's private networks (ADR-017). Otherwise all clients would share one rate-limit bucket.
  - Bicep is compiled and linted in CI, with linter warnings failing the job. A real `what-if` needs an Azure sign-in and runs at deployment time.

## ADR-017 Trust X-Forwarded-* only from configured proxy networks, one hop

- **Context:** behind the Container Apps ingress, the API sees the ingress's address as the client. The per-IP `/auth` limit would then put every user in one bucket. Believing `X-Forwarded-For` from anyone would be worse: a client could send a new value per request and never be limited (#23, #29).
- **Decision:**
  - `ForwardedHeaders:KnownNetworks` (CIDR list) names the networks a trusted proxy connects from. Only from those does the API take the client IP and scheme from `X-Forwarded-For` and `X-Forwarded-Proto`.
  - `ForwardLimit = 1`: only the entry the proxy appended is used, never earlier entries written by the client.
  - **With nothing configured, the middleware isn't added at all.** ASP.NET Core's forwarded headers middleware with empty `KnownProxies` and `KnownIPNetworks` lists trusts every source. A test caught this during development: the first version cleared the lists and was open to spoofing.
  - An invalid network stops the API at startup with the offending value in the message.
  - On Azure (ADR-016) the private ranges are trusted, because the container is only reachable through the ingress.
  - The middleware runs first, so the rate limiter and HSTS see the real client and scheme.
- **Alternatives:**
  - The `ASPNETCORE_FORWARDEDHEADERS_ENABLED` switch: it trusts every source, which is fine only on a fully isolated network and impossible to test as a rule of this app.
  - Reading the header in the rate limiter: it duplicates the middleware and gets the hop counting wrong easily.
- **Consequences:**
  - Locally and in tests, behavior is unchanged: headers are ignored.
  - The assumption that the ingress appends the real client address is checked once after the first deployment (infrastructure/README.md).

## ADR-018 Deployment: GitHub OIDC, migrations first, checks after, scripted and tested

- **Context:** #30 asks for a deployment workflow with no stored Azure credentials and a migration step. Nothing can run against Azure yet: no subscription exists until the owner approves the costs (ADR-016).
- **Decision:**
  - **OIDC sign-in:**
    - `azure/login` exchanges GitHub's short-lived OIDC token for an Azure token as `cloudtask-deploy-id`.
    - That identity trusts only jobs of this repository in the GitHub environment `production`, which can require manual approval.
    - GitHub stores identifiers only (client, tenant, subscription, resource group), never a password or key.
  - **Provenance check:** before anything changes, `gh attestation verify` checks that both images were built by this repository's `release.yml` (ADR-015).
  - **Order of steps** (`scripts/deploy-azure.sh`):
    1. Point the migrator job at the new image, start it and wait. If it fails, is stopped or hangs past 10 minutes, the deployment stops and the API is untouched.
    2. Update the API image.
    3. Wait for `/health/ready` (allowing for a cold start).
    4. Send more `/auth` requests than the limit, each with a different spoofed `X-Forwarded-For`. One must get 429, which proves on the real ingress what ADR-017 assumes.
  - **Tested without Azure:** the logic lives in a script, and `scripts/test-deploy-azure.sh` runs it in CI against stubbed `az` and `curl`. It covers seven scenarios: order of steps, failed and hanging migrations, never ready, a spoof that escapes, skipping that check, and an invalid version.
  - **Triggers:**
    - By hand with a version, which is also the rollback path.
    - Automatically after a stable release tag, once the repository variable `AZURE_DEPLOY_ENABLED` is `true`. Pre-releases never deploy automatically.
- **Alternatives:**
  - A service principal with a client secret stored in GitHub: a long-lived credential to rotate and to leak.
  - Deploying the Bicep template on every release: slower and riskier for an image change. The template is applied by hand when the infrastructure changes.
  - Running migrations from the runner: impossible once the database is private, and it would need database credentials in GitHub.
- **Consequences:**
  - Migrations are forward-only, so a rollback deploys an older API against a newer schema. Migrations must therefore stay additive (expand first, remove columns in a later release).
  - Some things can only be checked against a real subscription:
    - the `az containerapp` command options
    - the ingress behavior

    The first deployment will show them; until then they are review-only.
  - The provenance check was confirmed by the v1.0.0 release: the exact `gh attestation verify --repo … --signer-workflow …/release.yml` command in `deploy.yml` passes for both published images, and fails when another workflow is named as the signer.

## ADR-019 OpenAPI document and an API reference page, served by the API

- **Context:** the API was documented only by hand in API.md. Reviewers and client developers expect a machine-readable contract and a page where they can try the endpoints.
- **Decision:**
  - **`Microsoft.AspNetCore.OpenApi`** (first-party, MIT) generates an OpenAPI 3.1 document from the endpoints at runtime, at `/openapi/v1.json`.
  - **Scalar** (`Scalar.AspNetCore`, MIT) renders it at `/docs`. Its scripts are served from the package by the API itself, with no CDN. Its AI assistant, telemetry, developer toolbar and the button that opens the document on scalar.com are switched off.
  - **Transformers make the document match the running API:**
    - every route variable is declared, including `{orgId}`, which only the authorization policy reads
    - `PatchField<T>` is described as an optional `T`, nullable only where `null` clears the field
    - query parameters use their camelCase names
    - error responses follow from the endpoint's own metadata: 400 if it validates a request, 401 if it needs a token, 404 under an organization, 403 only when the minimum role is above Viewer, 429 on the rate-limited `/auth` routes; endpoint-specific codes such as 409 and 428 are declared on the endpoint
  - **Content Security Policy:** the page gets its own policy. Scripts run only from this server and with a nonce generated for each response, and `connect-src 'self'` keeps "try it" requests on this API. Every other response keeps `default-src 'none'`.
  - **On in every environment,** including Azure, because the API is public and the document contains no data. `ApiDocumentation:Enabled=false` turns both off.
- **Alternatives:**
  - Swashbuckle: the long-standing choice, but ASP.NET Core now ships its own generator, and the project would add a dependency for the same result.
  - Swagger UI or Redoc from a CDN: a third-party script in the page and a CSP that must allow another origin.
  - Generating the document at build time: a file to keep in sync. The tests already compare the runtime document with the running endpoints.
- **Consequences:**
  - `ApiDocumentationTests` checks the document against the real endpoint list, so a new endpoint is documented, or the build fails.
  - Styles on the reference page may be inline, because the page's framework injects them at runtime. Styles cannot run code.
  - The prose in API.md remains the detailed contract (rules, limits, every status code); the generated document is the reference for shapes and routes.

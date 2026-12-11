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
- **Alternatives:** Full ASP.NET Core Identity (more features, more hidden behavior); Microsoft Entra External ID (production-grade, but external dependency and harder to demo locally).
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

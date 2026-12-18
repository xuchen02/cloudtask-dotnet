# CloudTask — Milestones and Issue Backlog

The plan the project started from. Each item became a GitHub issue in its milestone; the issues and pull requests on GitHub are the record of what was actually done.
Labels: `type:feature`, `type:chore`, `type:test`, `type:docs`, `type:ci`, `area:auth`,
`area:tenancy`, `area:tasks`, `area:infra`.

## M1 — Project setup (first milestone)

**Goal:** an empty-but-professional repository: solution builds, one health endpoint responds,
CI is green on every PR, documentation skeleton exists.
**Definition of done:** `dotnet build` and `dotnet test` pass locally and in GitHub Actions;
`GET /health/live` returns 200; README explains how to run it.

| # | Issue | Branch | Labels |
|---|-------|--------|--------|
| 1 | Initialize repository: README, LICENSE (MIT), .gitignore, .editorconfig, CONTRIBUTING, SECURITY, CHANGELOG | `docs/repository-setup` | type:docs |
| 2 | Add issue templates (bug, feature) and pull request template | `docs/github-templates` | type:docs |
| 3 | Create solution: Domain, Application, Infrastructure, Api projects with dependency rule; Directory.Build.props; central package management | `feature/solution-skeleton` | type:chore |
| 4 | Add UnitTests and IntegrationTests projects (xUnit) with one smoke test each | `test/test-projects` | type:test |
| 5 | Add health checks `/health/live` and `/health/ready`, JSON logging, Problem Details | `feature/health-and-observability` | type:feature |
| 6 | GitHub Actions: restore, build, format check, unit + integration tests on PRs and `main` | `ci/github-actions` | type:ci |
| 7 | Add docker-compose for local PostgreSQL | `feature/local-postgres` | area:infra |

## M2 — Database and architecture
8. Domain model: User, Organization, Membership, Project, TaskItem, ActivityEntry
9. AppDbContext, EF configurations, snake_case naming, initial migration
10. Tenant context, global query filters, SaveChanges tenant stamping
11. Integration test fixture with Testcontainers PostgreSQL

## M3 — Core functionality
12. Organizations CRUD + membership management
13. Projects CRUD + archive
14. Tasks CRUD, status transitions, priorities
15. Task assignment (same-org validation)
16. Activity history recording + endpoints
17. Pagination, filtering, sorting for task lists
18. Validation with FluentValidation + Problem Details mapping
19. Optimistic concurrency (xmin / If-Match → 409)

## M4 — Authentication and security
20. Registration + password hashing
21. Login, JWT issuance, refresh-token rotation, logout
22. Role-based authorization policies per organization
23. Rate limiting on auth endpoints; security headers
24. Cross-tenant access integration test suite

## M5 — Automated testing
25. Domain/application unit test coverage for business rules
26. API integration tests for each endpoint group; coverage report in CI

## M6 — Docker and CI/CD
27. Multi-stage Dockerfile (non-root user), docker-compose for API + PostgreSQL
28. CI builds and publishes image to GHCR on tags

## M7 — Cloud deployment (requires cost approval)
29. Bicep: Container Apps environment, PostgreSQL Flexible Server, Key Vault, managed identity
30. Deployment workflow with OIDC (no stored Azure credentials), migrations step

## M8 — Documentation and release
31. Complete README (diagrams, screenshots, API docs), LEARNING.md
32. Release v1.0.0

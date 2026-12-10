# CloudTask — Requirements (Draft)

## Problem

Small teams need a shared place to plan projects and track tasks. A SaaS product serves many
organizations from one deployment, so the core engineering problem is **keeping each
organization's data strictly isolated** while sharing infrastructure.

## Scope

In scope: REST API (no frontend), users, organizations, memberships with roles, projects,
tasks, assignment, status/priority, activity history, pagination/filtering.
Out of scope (v1): email invitations, password reset by email, file attachments, comments,
real-time notifications, billing, UI.

## Actors and roles

A user can belong to several organizations, with one role per organization:

| Role | Can do |
|------|--------|
| Owner | Everything, including deleting the organization and changing Admin roles. Exactly one per org. |
| Admin | Manage members (except Owner), manage all projects and tasks. |
| Member | Create projects, create/edit/assign tasks in the organization. Cannot manage members. |
| Viewer | Read-only. |

## Functional requirements

| ID | Requirement |
|----|-------------|
| FR-1 | A visitor can register with email + password. Emails are unique (case-insensitive). |
| FR-2 | A user can log in and receive a short-lived JWT access token and a refresh token. |
| FR-3 | A user can create an organization and becomes its Owner. |
| FR-4 | Owner/Admin can add an existing user to the organization by email, change roles, remove members. |
| FR-5 | Members can create, rename, archive projects within their organization. |
| FR-6 | Members can create tasks in a project with title, description, priority, due date. |
| FR-7 | Task lifecycle: `Todo ⇄ InProgress ⇄ InReview → Done`, `Done → InProgress` (reopen); `Todo/InProgress/InReview → Cancelled`. `Cancelled` is terminal and cancelled tasks cannot be modified. |
| FR-8 | A task can be assigned to a member of the same organization only. |
| FR-9 | Task lists support pagination, filtering (status, priority, assignee, due date range, text search) and sorting. |
| FR-10 | Every change to a task or project is recorded in an activity log (who, what, when, old → new value). |
| FR-11 | Users only ever see data from organizations they belong to. Accessing another org's resource returns **404** (not 403) so resource existence is not leaked. |

## Non-functional requirements

| ID | Requirement |
|----|-------------|
| NFR-1 Security | Passwords hashed (PBKDF2 via ASP.NET Core Identity `PasswordHasher`). Secrets never in source. HTTPS only. Rate-limited auth endpoints. |
| NFR-2 Isolation | Tenant isolation enforced in two layers (authorization + EF Core query filters) and covered by integration tests. |
| NFR-3 Validation | All request bodies validated; errors returned as RFC 9457 Problem Details. |
| NFR-4 Observability | Structured JSON logs with correlation/trace IDs; `/health/live` and `/health/ready` endpoints. |
| NFR-5 Concurrency | Concurrent task edits detected with optimistic concurrency (PostgreSQL `xmin`) → 409 Conflict. |
| NFR-6 Performance | p95 < 200 ms for list endpoints at 10k tasks per org (indexed queries, page size ≤ 100). |
| NFR-7 Testability | Domain/application unit tests; API integration tests against real PostgreSQL. CI runs both. |
| NFR-8 Portability | Runs with one `docker compose up`; deployable to Azure. |

## User stories (selection) with acceptance criteria

**US-1 Register** — As a visitor I want to create an account so that I can use CloudTask.
- Given a valid unused email and a password ≥ 12 chars, then 201 and the user exists with a hashed password.
- Given an email already registered (any casing), then 409.
- Given an invalid email or weak password, then 400 with field-level errors.

**US-2 Create organization** — As a user I want to create an organization so my team can work in it.
- Creator becomes Owner; organization slug is unique; 201 with `Location` header.

**US-3 Tenant isolation** — As an organization owner I want my data invisible to other organizations.
- A user of org A requesting `/organizations/{B}/...` gets 404.
- A user of org A requesting a task id that belongs to org B through org A's route gets 404.
- Assigning a task to a user who is not a member of the org returns 400.

**US-4 Manage tasks** — As a member I want to create and update tasks so I can track work.
- Viewer attempting to create a task gets 403.
- Changing status writes an activity entry with old and new status.
- Two concurrent updates with the same version: the second gets 409.

**US-5 Find tasks** — As a member I want to filter and page tasks.
- `?status=InProgress&assigneeId=me&page=2&pageSize=20` returns the correct slice plus `totalCount`.
- `pageSize > 100` returns 400.

# CloudTask — API Design

Base path `/api/v1`. JSON, camelCase, enums as strings. All endpoints except `auth/register`,
`auth/login`, `auth/refresh` and health checks require `Authorization: Bearer <jwt>`.
Errors use RFC 9457 Problem Details (`application/problem+json`).

The same API is described in OpenAPI 3.1 at `/openapi/v1.json`, with an interactive reference at
`/docs` (both anonymous, ADR-019). This document stays the detailed contract: rules, limits and
every status code.

`{orgId}` routes return **404** when the caller is not a member of the organization.

## Auth

| Method | Route | Description | Success |
|--------|-------|-------------|---------|
| POST | `/auth/register` | Create account | 201 |
| POST | `/auth/login` | Email + password → access + refresh token | 200 |
| POST | `/auth/refresh` | Rotate refresh token, new access token | 200 |
| POST | `/auth/logout` | Revoke refresh token | 204 |
| GET | `/users/me` | Current user profile | 200 |

### `POST /auth/register` (implemented)

```json
{ "email": "ana@example.com", "password": "correct horse battery", "displayName": "Ana" }
```

- Email: trimmed, stored lower-case, unique case-insensitively. Password: 12–128 characters, no composition rules (NIST SP 800-63B). Display name: 1–100 characters.
- **201** + `Location: /api/v1/users/me`, body `{ id, email, displayName, createdAt }` (never the password or its hash).
- **400** `ValidationProblemDetails` with `errors` per field (`email`, `password`, `displayName`).
- **409** when the email is already registered. This reveals that an account exists; accepted for v1 and mitigated by rate limiting (#23).

### `POST /auth/login` (implemented)

`{ "email": "...", "password": "..." }` → **200**

```json
{
  "accessToken": "eyJ...", "accessTokenExpiresAt": "2026-12-11T12:15:00+00:00",
  "refreshToken": "base64url, 43 chars", "refreshTokenExpiresAt": "2026-12-18T12:00:00+00:00",
  "tokenType": "Bearer"
}
```

**401** with the same message for an unknown email and a wrong password (and similar response time),
so the endpoint cannot be used to discover accounts.

### `POST /auth/refresh` (implemented)

`{ "refreshToken": "..." }` → **200** with a new pair (same shape as login). The used refresh token
is revoked. Presenting an already-used token → **401** and the whole session is revoked
(the user must log in again). Unknown or expired → **401**.

### `POST /auth/logout` (implemented, Bearer)

`{ "refreshToken": "..." }` → **204**. Revokes that session if it belongs to the caller; otherwise
does nothing and still answers 204.

### `GET /users/me` (implemented, Bearer)

→ **200** `{ id, email, displayName, createdAt }`.

## Authorization (#22)

Every route under `/organizations/{orgId}` requires a membership in that organization with at least the role in the "Min. role" column. The check runs before the request body is read:

- not a member, or unknown organization → **404**, with an identical body in both cases
- member with a lower role → **403**, even when the body is invalid or not JSON
- removing a member takes effect on their next request; their access token stays valid but grants nothing there

Roles are per organization: owning one organization gives no rights in another.

## Organizations and members

| Method | Route | Min. role | Success |
|--------|-------|-----------|---------|
| POST | `/organizations` | authenticated | 201 |
| GET | `/organizations` | authenticated (lists only mine) | 200 |
| GET | `/organizations/{orgId}` | Viewer | 200 |
| PATCH | `/organizations/{orgId}` | Admin | 200 |
| DELETE | `/organizations/{orgId}` | Owner | 204 |
| GET | `/organizations/{orgId}/members` | Viewer | 200 |
| POST | `/organizations/{orgId}/members` | Admin — `{ email, role }`, user must exist | 201 |
| PATCH | `/organizations/{orgId}/members/{userId}` | Admin (Owner for Admin changes) | 200 |
| DELETE | `/organizations/{orgId}/members/{userId}` | Admin | 204 |

**Implemented (#12).** Every `/organizations/{orgId}/...` route first resolves the tenant from the
caller's membership: non-members and unknown ids get the same **404**. Inside the organization, a
role below the one in the table gets **403**. Role rules (`RolePolicy`): nobody can change or remove
the Owner or promote to Owner; the Owner manages everyone else; an Admin manages Members and Viewers
only (cannot add, change or remove Admins).

- `POST /organizations` `{ name, slug }` → **201** `{ id, name, slug, createdAt, myRole: "Owner" }`; slug: 3–50 lower-case letters, digits, single hyphens, unique (**409**), immutable afterwards.
- `GET /organizations` → organizations the caller belongs to, each with `myRole`.
- `PATCH /organizations/{orgId}` `{ name }` → renames.
- `DELETE /organizations/{orgId}` → **204**; deletes all its projects, tasks, memberships and activity.
- `GET .../members` → `[{ userId, email, displayName, role, joinedAt }]`.
- `POST .../members` `{ email, role }` → **201**; **404** if no user has that email, **409** if already a member, **400** for `Owner`.
- `PATCH .../members/{userId}` `{ role }` → **200**.
- `DELETE .../members/{userId}` → **204**; **409** while the member still has assigned tasks. The removed user's existing access token stops opening the organization immediately (membership is checked per request).

## Projects

| Method | Route | Min. role | Success |
|--------|-------|-----------|---------|
| GET | `/organizations/{orgId}/projects?includeArchived=false&page=&pageSize=` | Viewer | 200 |
| POST | `/organizations/{orgId}/projects` | Member | 201 |
| GET | `/organizations/{orgId}/projects/{projectId}` | Viewer | 200 |
| PATCH | `/organizations/{orgId}/projects/{projectId}` | Member | 200 |
| POST | `/organizations/{orgId}/projects/{projectId}/archive` | Admin | 204 |

**Implemented (#13).**

- Body for create and `PATCH`: `{ name, description? }`; `PATCH` replaces both (`description: null` clears it). Name 1–100, description ≤ 2000.
- Response: `{ id, name, description, isArchived, createdBy, createdAt }`.
- List: `includeArchived` (default `false`), `page` (≥ 1, default 1), `pageSize` (1–100, default 20), ordered by name then id. Paged responses: `{ items, page, pageSize, totalCount, totalPages }`.
- Archive is idempotent (**204** again). Archived projects are read-only: `PATCH` → **409**. Projects are never deleted.
- Every create, update and archive writes an activity entry (who, when, old → new values) in the same transaction.
- A project of another organization is **404**, even when requested through an organization the caller does belong to.

## Tasks

| Method | Route | Min. role | Success |
|--------|-------|-----------|---------|
| GET | `/organizations/{orgId}/tasks` | Viewer | 200 |
| POST | `/organizations/{orgId}/projects/{projectId}/tasks` | Member | 201 |
| GET | `/organizations/{orgId}/tasks/{taskId}` | Viewer | 200 |
| PATCH | `/organizations/{orgId}/tasks/{taskId}` | Member | 200 |
| PUT | `/organizations/{orgId}/tasks/{taskId}/assignee` | Member — `{ userId \| null }` | 200 |
| DELETE | `/organizations/{orgId}/tasks/{taskId}` | Admin | 204 |
| GET | `/organizations/{orgId}/tasks/{taskId}/activity` | Viewer | 200 |

Task list query parameters:
`projectId`, `status` (repeatable), `priority` (repeatable), `assigneeId` (`me` allowed),
`dueFrom`, `dueTo`, `search`, `sort` (`dueDate`, `-priority`, `createdAt`...),
`page` (default 1), `pageSize` (default 20, max 100).

Paged response:

```json
{
  "items": [ { "id": "…", "title": "Write API docs", "status": "InProgress", "priority": "High",
               "assigneeId": "…", "dueDate": "2027-01-15", "version": "123456" } ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 57
}
```

Concurrency: `version` is returned with each task and must be sent back on `PATCH`
(as `If-Match` header); a stale version returns **409 Conflict**.

**Implemented (#19).**

- Every task response carries `version`, a string holding PostgreSQL's `xmin` for the row. Single-task responses (create, get, `PATCH`, assign) also send it as the `ETag` header (`"123456"`). The version changes whenever the task changes.
- `PATCH .../tasks/{taskId}` requires `If-Match`, either the `ETag` value or the bare version:
  - missing → **428 Precondition Required**
  - malformed, `*` or a weak tag → **400**
  - not the current version → **409**, with the task unchanged; reload and retry
  - The check applies even when the body would change nothing.
- **Two layers:**
  - The version in `If-Match` is compared with the one just read.
  - The `UPDATE` itself runs as `WHERE xmin = <version read>`. If another request writes the row between our read and our write, the update matches no row, and the client gets the same **409** instead of overwriting.
  - Assignment and delete do not take `If-Match`, but a concurrent write during them is also a **409**, never a 500.
- 409 (not 412 Precondition Failed) is kept for a stale version, as this contract specified from the start (REQUIREMENTS NFR-5); 428 covers the missing header.

**Implemented (#14).**

- `POST .../projects/{projectId}/tasks` `{ title, description?, priority?, dueDate? }` → **201**. Starts as `Todo`; priority defaults to `Medium`. Title 1–200, description ≤ 4000, `dueDate` as `yyyy-MM-dd`.
- Response: `{ id, projectId, title, description, status, priority, assigneeId, dueDate, createdAt, updatedAt, version }`.
- `PATCH .../tasks/{taskId}` is a **partial update**:
  - Only the fields present in the body change. `description: null` and `dueDate: null` clear those fields; a field left out keeps its value.
  - `status` follows the lifecycle in REQUIREMENTS FR-7. An invalid move returns **400**, and the error detail lists the allowed targets.
  - `Cancelled` is terminal: any later change returns **400**.
  - Details are applied before the status, so "edit and cancel" works in one request.
- `DELETE` (Admin) → **204**. The task's activity history is kept and ends with a `Deleted` entry.
- Tasks of an archived project are read-only: create, `PATCH` and `DELETE` return **409**; reading still works.
- `GET .../tasks` (#17) returns the paged response shape. Filters are combined with AND:
  - `projectId`
  - `status` and `priority`: repeatable (`status=Todo&status=InProgress` matches either)
  - `assigneeId`: a user id, `me` (the caller) or `none` (unassigned)
  - `dueFrom` / `dueTo`: inclusive dates; tasks without a due date never match a date filter
  - `search`: ≤ 100 characters, case-insensitive substring of title or description. `%` and `_` match literally.
- `sort` is a comma-separated list of `createdAt`, `updatedAt`, `dueDate`, `priority`, `status`, `title`, each optionally prefixed with `-` for descending (default `-createdAt`).
  - `priority` and `status` sort in their natural order (`Low` → `Critical`, `Todo` → `Cancelled`), not alphabetically.
  - Tasks without a due date sort last in both directions.
  - The id is always the final key, so ties are ordered by creation and paging is stable.
- Unknown values, unknown or repeated sort fields, `dueTo` before `dueFrom` or an invalid page → **400**.
- Another organization's task or project is **404**, including through an organization the caller does belong to.
- `PUT .../tasks/{taskId}/assignee` `{ "userId": "…" }` assigns and `{ "userId": null }` unassigns (Member+) → **200** with the task. The field is required (**400** if missing).
  - The assignee must be a member of the organization (FR-8). Otherwise **400**, with the same message for an unknown user id, so the endpoint does not reveal who exists in other organizations. Viewers can be assignees but cannot assign.
  - Re-assigning the same user, or unassigning an unassigned task, changes nothing and writes no activity. Cancelled tasks → **400**; archived projects → **409**.

## Activity

| Method | Route | Min. role | Success |
|--------|-------|-----------|---------|
| GET | `/organizations/{orgId}/activity?entityType=&page=&pageSize=` | Viewer | 200 |
| GET | `/organizations/{orgId}/projects/{projectId}/activity?page=&pageSize=` | Viewer | 200 |
| GET | `/organizations/{orgId}/tasks/{taskId}/activity?page=&pageSize=` | Viewer | 200 |

**Implemented (#16).**

- Paged response (newest first) of `{ id, entityType, entityId, action, actor: { userId, displayName }, changes: [{ field, oldValue, newValue }], occurredAt }`.
- `entityType` is `Project` or `Task` (anything else → **400**). `action` is one of `Created`, `Updated`, `StatusChanged`, `Assigned`, `Unassigned`, `Archived` or `Deleted`.
- A project's or task's history is read from the log itself, so a **deleted task's history stays readable**. An id with no history in this organization, or of the other kind (a project id on the task route), returns **404**.
- Actors who have since left the organization still appear by name.
- Entries written in the same request share `occurredAt`. Their relative order is stable across pages but not guaranteed to be the order they were written in.

## Health (no auth, outside `/api/v1`)

`GET /health/live` · `GET /health/ready`

## Request rules (#18)

- Bodies are JSON (`application/json`). Another content type → **415** for authenticated callers.
  - An anonymous non-JSON request gets **401** instead. ASP.NET answers a content-type mismatch through an internal endpoint, and the fail-closed authorization fallback protects that endpoint too. This is an accepted trade-off, so no endpoint can ever be anonymous by omission.
- **Unknown properties are rejected (400).** A typo such as `"titel"` in a `PATCH` would otherwise change nothing and still answer 200, and extra fields such as `"isAdmin"` are refused, not silently dropped.
- Truncated JSON, wrong types, a missing body and unparsable query values → **400**.
- Every error body is Problem Details (`application/problem+json`, RFC 9457) with a `traceId` that matches the server logs. Messages never include exception or parser internals.
- Validation failures → **400** with `errors` keyed by camelCase field name:

  ```json
  { "title": "One or more validation errors occurred.", "status": 400,
    "errors": { "email": ["'Email' is not a valid email address."] }, "traceId": "00-…" }
  ```

- Every request object an endpoint accepts has a FluentValidation validator, run by `.Validate<T>()` after tenant resolution and role checks. A test walks all mapped endpoints and fails if one is missing.

## Abuse limits and response headers (#23)

- **Rate limit on `/auth/*`** (register, login, refresh, logout): 10 requests per client IP per 60-second window, shared by the four endpoints. Configurable via `RateLimiting:Auth:PermitLimit` / `WindowSeconds`; invalid values stop the API at startup. Over the limit:
  - **429** Problem Details with a `traceId`
  - `Retry-After` header, in seconds
  - other endpoints are not affected
- **Request bodies are limited to 64 KB → 413** Problem Details. The largest valid body, a task with a 4000-character description, is far smaller.
- Every response carries these headers, error responses included:

  | Header | Value | Why |
  |--------|-------|-----|
  | `X-Content-Type-Options` | `nosniff` | browsers must not guess a type other than the declared JSON |
  | `X-Frame-Options` / CSP `frame-ancestors` | `DENY` / `'none'` | the API cannot be framed (clickjacking) |
  | `Content-Security-Policy` | `default-src 'none'` | a response rendered by mistake can load nothing |
  | `Referrer-Policy` | `no-referrer` | URLs with ids do not leak to other sites |
  | `Cache-Control` | `no-store` | tokens and tenant data are never cached by browsers or proxies |
  | `Strict-Transport-Security` | `max-age=31536000` | HTTPS only, outside Development, sent on HTTPS responses only |

- There is no `Server` header, so the API doesn't advertise its server software.

## Status codes used

200, 201 (+ `Location`), 204, 400 validation or malformed header, 401 unauthenticated, 403 insufficient role
inside own org, 404 not found / other tenant, 409 conflict (duplicate email, slug, stale version),
413 body over 64 KB, 415 not JSON, 428 missing `If-Match`, 429 rate limited (`/auth`), 500 unexpected (no internal details).

# CloudTask — API Design (Draft)

Base path `/api/v1`. JSON, camelCase, enums as strings. All endpoints except `auth/register`,
`auth/login`, `auth/refresh` and health checks require `Authorization: Bearer <jwt>`.
Errors use RFC 9457 Problem Details (`application/problem+json`).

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

## Projects

| Method | Route | Min. role | Success |
|--------|-------|-----------|---------|
| GET | `/organizations/{orgId}/projects?includeArchived=false&page=&pageSize=` | Viewer | 200 |
| POST | `/organizations/{orgId}/projects` | Member | 201 |
| GET | `/organizations/{orgId}/projects/{projectId}` | Viewer | 200 |
| PATCH | `/organizations/{orgId}/projects/{projectId}` | Member | 200 |
| POST | `/organizations/{orgId}/projects/{projectId}/archive` | Admin | 204 |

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

## Activity

| Method | Route | Min. role | Success |
|--------|-------|-----------|---------|
| GET | `/organizations/{orgId}/activity?entityType=&page=&pageSize=` | Viewer | 200 |

## Health (no auth, outside `/api/v1`)

`GET /health/live` · `GET /health/ready`

## Status codes used

200, 201 (+ `Location`), 204, 400 validation, 401 unauthenticated, 403 insufficient role
inside own org, 404 not found / other tenant, 409 conflict (duplicate email, slug, stale version),
429 rate limited, 500 unexpected (no internal details).

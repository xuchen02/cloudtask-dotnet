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
- Docker Desktop (for PostgreSQL and integration tests — from milestone M2)

## Getting started

```bash
dotnet restore
dotnet build
dotnet test --solution CloudTask.slnx
```

## Running the API

```bash
dotnet run --project src/CloudTask.Api
```

| Endpoint | Purpose |
|----------|---------|
| `GET /health/live` | Liveness: the process is up (no dependency checks) |
| `GET /health/ready` | Readiness: all dependencies tagged `ready` are reachable |

Errors are returned as [RFC 9457 Problem Details](https://www.rfc-editor.org/rfc/rfc9457) with a `traceId` for log correlation.
Logs are human-readable in Development and structured JSON in other environments.

Docker usage and API documentation will be added as the corresponding milestones are completed.

## License

[MIT](LICENSE)

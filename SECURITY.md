# Security Policy

## Supported versions

CloudTask is in early development. Only the latest commit on `main` receives fixes.

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Use GitHub's
[private vulnerability reporting](../../security/advisories/new) for this repository instead.
Include steps to reproduce and the potential impact. You can expect an initial response
within 7 days.

## Security practices in this project

- Passwords are hashed with PBKDF2 (ASP.NET Core Identity `PasswordHasher`); never stored in plaintext.
- Secrets are never committed; local development uses `dotnet user-secrets`, cloud uses Azure Key Vault.
- Tenant isolation is enforced by authorization checks and EF Core query filters, and covered by integration tests.
- All database access goes through EF Core parameterized queries.
- Dependencies are monitored with Dependabot.

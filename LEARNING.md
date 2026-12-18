# What I learned building CloudTask

This is the honest record of the project: the bugs that tests caught before they shipped, the tests
that passed for the wrong reason, the tool behavior that surprised me, and the trade-offs I would
defend in a code review or an interview. Each item links to the decision record (ADR) or code
where the full reasoning lives.

**How the project was built.** It was developed with an AI pair programmer (Claude Code) under my
direction. I set the requirements and the rules, reviewed every pull request, and approved every
decision with a cost or a security impact. The commits carry a `Co-Authored-By` trailer for that
reason. The rule throughout was that no result is claimed unless a test, a CI run or an official
document shows it, which is why the items below say what was verified and what was not.

## 1. Bugs the tests caught before they shipped

### Empty "trusted proxy" lists trust everyone

- **What happened.** To make the API ignore `X-Forwarded-For` unless a proxy is configured, the
  first version cleared ASP.NET Core's `KnownProxies` and `KnownIPNetworks` lists. In ASP.NET Core,
  empty lists mean **trust every source**. Any client could have sent a new fake IP per request and
  never hit the `/auth` rate limit.
- **How it was found.** The test `WithNoTrustedNetworks_EvenAPrivateAddress_IsNotTrusted` failed.
- **Fix.** The middleware is not added at all when no network is configured.
- **Lesson.** For a security default, write the test for the "nothing configured" case. That is
  the configuration most installations will have. See [ADR-017](docs/DECISIONS.md).

### A Viewer could see validation errors of an endpoint they may not use

- **What happened.** Roles were checked inside the endpoint, after the body had been validated. A
  Viewer sending an invalid project got **400** with field-level errors, which tells them about an
  endpoint they have no right to use.
- **Fix.** Roles became ASP.NET Core authorization policies, which run before body binding and
  validation. The same request is now **403**, and a test pins the minimum role of every
  organization endpoint.
- **Lesson.** Pipeline order is part of the security design: authorize, then validate, then run
  the use case.

### A method the analyzer preferred turned task search into a 500

- **What happened.** To satisfy a code analyzer, `ToLower()` in the task search became
  `ToLowerInvariant()`. Npgsql cannot translate that method to SQL, so the search failed at
  runtime.
- **How it was found.** The new integration tests, which run against real PostgreSQL, failed
  before anything was pushed.
- **Fix.** Back to `ToLower()`, which runs inside PostgreSQL. The analyzer warning is suppressed
  on those lines only, with the reason written next to it.
- **Lesson.** An analyzer rule is right for .NET code and can be wrong for code that is translated
  to SQL. This is exactly why the integration tests use a real database instead of EF Core's
  in-memory provider ([ADR-006](docs/DECISIONS.md)).

### An infrastructure parameter file that could never compile

- **What happened.** The Bicep parameter file read secrets with `readEnvironmentVariable('X', '')`.
  An empty default is shorter than the parameter's minimum length, and Bicep rejects it (BCP333).
- **How it was found.** The first run of the new "Validate infrastructure" CI job.
- **Fix.** No default at all: a missing secret now stops the deployment with a clear message, and
  CI passes placeholder values.

## 2. Tests that passed for the wrong reason

Coverage shows which lines run, not whether a test would notice a bug. So every pull request was
also checked by hand with **mutations**: introduce a small, deliberate bug, run the tests, and
confirm that at least one fails. Every mutation was reverted afterwards. These ones survived at
first and taught me the most:

| Mutation | Why the tests still passed | What changed |
|----------|----------------------------|--------------|
| Remove the `Server` response header removal | The in-memory test server never sends a `Server` header, so the test could not fail | The check moved to tests that run real Kestrel |
| Remove the id tie-breaker from task sorting | PostgreSQL happened to return tied rows in a "lucky" order. A test written to force the case also passed with the bug | That test was deleted, because a test that depends on luck gives false confidence. A deterministic unit test now catches it |
| Believe two `X-Forwarded-For` hops instead of one | No test had two trusted hops in a row | A test for that exact case |
| A failed database migration not treated as a failure in the deploy script | The script waited until its timeout and then stopped. The test only checked "fails and doesn't touch the API", which was still true | The test now also requires the failure to be reported immediately |
| Coverage below the minimum | Not a mutation of the code but of the gate: ReportGenerator 5.6.3 does not know the threshold option. It reported the option as unknown and **exited with 0** | The minimum is now read from ReportGenerator's `Summary.json` and enforced by a separate step ([ADR-013](docs/DECISIONS.md)) |

**Lesson.** A gate is only proven once you have seen it fail. The Bicep linter job and the container smoke test were broken on purpose on throw-away branches and failed in CI; the coverage condition was checked with minimums just above the measured values, where it blocks the build.

## 3. Tool behavior that surprised me

- **Docker Compose interpolates variables for every service, even those in an inactive profile.**
  Making `JWT_SIGNING_KEY` required broke the plain `docker compose up` that starts only
  PostgreSQL. The fix is `${JWT_SIGNING_KEY:-}` in Compose, with the API itself refusing to start
  without a key.
- **`workflow_dispatch` only works for workflows that already exist on the default branch.** A new
  workflow cannot be triggered by hand from its pull request. The release workflow got a
  `pull_request` trigger that runs it as a dry run instead.
- **Line endings.** Files are checked out with CRLF on Windows, and a multi-line text replacement
  silently matched nothing. A documentation change was nearly merged without its content. Since
  then, every automated edit is followed by a check that it was really applied.
- **Azure pricing has a trap.** Container Apps on the Consumption profile is free for small
  traffic, but a Dedicated profile, a private endpoint or a planned maintenance window adds a
  management charge of about €67/month by itself. The design avoids all three
  ([ADR-016](docs/DECISIONS.md)).
- **Licenses change.** MediatR, AutoMapper and FluentAssertions all moved to commercial licenses.
  The project uses plain services, manual mapping and xUnit's own assertions
  ([ADR-002](docs/DECISIONS.md), [ADR-008](docs/DECISIONS.md)). Every dependency added later was
  checked for an open-source license first.

## 4. Trade-offs I would defend

| Decision | Why | What it costs |
|----------|-----|---------------|
| **404, not 403, for organizations you don't belong to** | A different answer for "exists but not yours" would let anyone discover which organization ids exist | Members with too low a role still get 403, so the rule needs care in every new endpoint. A test suite attacks every organization endpoint from another organization automatically |
| **Shared database with automatic tenant filters** | Cheap and simple for many small tenants. Four layers protect isolation: authorization, an automatic EF Core query filter, a write guard that refuses (instead of "fixing") cross-tenant writes, and composite foreign keys in PostgreSQL | Isolation depends on application code, so it is tested exhaustively. PostgreSQL Row-Level Security is the next layer to add ([ADR-011](docs/DECISIONS.md)) |
| **Own JWT issuance with rotating refresh tokens** | Easy to run locally and to explain. Refresh tokens are stored as hashes, rotated on every use, and reusing an old one revokes the whole session family | The project owns token security. Microsoft Entra ID is the production-grade alternative ([ADR-004](docs/DECISIONS.md)) |
| **Migrations never run at API startup** | With several replicas, each one would race to migrate, and the API would need permission to change the schema | A separate migrator image and job, run before each deployment ([ADR-010](docs/DECISIONS.md), [ADR-014](docs/DECISIONS.md)) |
| **Optimistic concurrency with `If-Match`** | Two people editing the same task can't silently overwrite each other: a stale version is a 409 | Clients must send the version they read. PostgreSQL's `xmin` column avoids an extra version column |
| **`PatchField<T>` for partial updates** | A plain nullable property cannot tell "leave the due date alone" from "clear the due date" | A small custom JSON converter |
| **Rate limit counters in memory** | No extra infrastructure; exact with the single replica on Azure | Each replica would count on its own. A shared store such as Redis is the fix when scaling out, and the fourth portfolio project (FinCloud) uses one |

## 5. What is not done, and what I would do next

- **Not deployed yet.** The Azure infrastructure and the deployment workflow are written, compiled,
  linted and tested against stubs, but have never run against a real subscription. These are only
  confirmed by the first deployment: the exact `az containerapp` options, the
  `gh attestation verify` signer format, verified TLS to PostgreSQL from the Alpine image, and the
  ingress appending the real client address.
- **No OpenAPI document.** The API is documented by hand in [docs/API.md](docs/API.md). A generated
  OpenAPI document with an interactive UI is the next improvement.
- **Security next steps:** PostgreSQL Row-Level Security, per-account login throttling, a private
  network between the API and the database, and a database user without schema rights for the API.

## 6. Questions this project prepared me for

- **How do you stop one customer from seeing another customer's data in a shared database?**
  Several independent layers (section 4), and a test suite that attacks every endpoint from a
  second tenant and checks that no row changed.
- **Why is a stolen refresh token less dangerous here?** Each refresh token works once. If an old
  one is used again, both the thief and the user are signed out, because the whole token family is
  revoked.
- **How do you know your tests are good?** Coverage finds code no test runs; mutations find tests
  that run code without checking it (section 2).
- **How do you deploy without storing cloud credentials in CI?** GitHub's OIDC token is exchanged
  for a short-lived Azure token. The Azure identity trusts only this repository's `production`
  environment ([ADR-018](docs/DECISIONS.md)).
- **What happens if a migration fails during a deployment?** The deployment stops before the API
  is touched, so users keep the previous version. Because migrations only move forward, they must
  stay additive: add the new column first and remove the old one in a later release.
- **What is user enumeration and how do you avoid it?** Discovering which accounts exist by
  comparing different answers. Login gives the same response for an unknown email and a wrong
  password, and a test compares the two.

# Contributing

CloudTask is an individual portfolio project. This guide documents the workflow it follows,
which mirrors a professional team process.

## Workflow

1. Every change starts from a GitHub issue assigned to a milestone.
2. Create a branch from `main`: `feature/…`, `fix/…`, `refactor/…`, `test/…`, `docs/…` or `ci/…`.
3. Commit using [Conventional Commits](https://www.conventionalcommits.org/), e.g. `feat(tasks): add assignment endpoint`.
4. Open a pull request using the template; link the issue with `Closes #<n>`.
5. CI must pass. The PR is self-reviewed before squash-merging into `main`.

## Local checks before pushing

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test --solution CloudTask.slnx
```

## Code standards

- Nullable reference types enabled; warnings are treated as errors.
- Respect the dependency rule: Domain ← Application ← Infrastructure / Api.
- New behavior comes with tests; bug fixes come with a test reproducing the bug.
- Never commit secrets. Use `dotnet user-secrets` locally.

using 'main.bicep'

// Image versions come from a release tag (ADR-015). Secrets are read from environment variables
// of the shell that runs the deployment, so they are never written to a file in the repository.
// Without POSTGRES_ADMIN_PASSWORD or JWT_SIGNING_KEY the build stops with an error.
param apiImage = 'ghcr.io/xuchen02/cloudtask-api:${readEnvironmentVariable('CLOUDTASK_VERSION', '0.0.0')}'
param migratorImage = 'ghcr.io/xuchen02/cloudtask-migrator:${readEnvironmentVariable('CLOUDTASK_VERSION', '0.0.0')}'
param postgresAdminPassword = readEnvironmentVariable('POSTGRES_ADMIN_PASSWORD')
param jwtSigningKey = readEnvironmentVariable('JWT_SIGNING_KEY')
param budgetContactEmails = empty(readEnvironmentVariable('BUDGET_EMAIL', '')) ? [] : [readEnvironmentVariable('BUDGET_EMAIL', '')]

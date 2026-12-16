// CloudTask on Azure (#29, ADR-016): everything the API needs in one resource group.
//
//   Container Apps (Consumption only) ─ api (scale to zero) + migrator job
//   PostgreSQL Flexible Server (Burstable B1ms)
//   Key Vault (RBAC) ─ connection string and JWT signing key, read by a managed identity
//   Log Analytics ─ container logs, with a daily ingestion cap
//   Deployment identity ─ GitHub Actions signs in with OIDC, no stored credentials (#30)
//   Budget ─ e-mail alerts before costs grow
//
// Nothing here is deployed by CI. See infrastructure/README.md for the cost estimate and the
// commands, which are run by hand after approval.

targetScope = 'resourceGroup'

@description('Azure region for every resource.')
param location string = resourceGroup().location

@description('Short prefix for resource names.')
@minLength(3)
@maxLength(12)
param namePrefix string = 'cloudtask'

@description('Container image of the API, pinned to a version (never "latest").')
param apiImage string

@description('Container image of the migrator, same version as the API.')
param migratorImage string

@description('PostgreSQL administrator login (not a secret, but never "postgres" or "admin").')
param postgresAdminLogin string = 'cloudtask_admin'

@description('PostgreSQL administrator password: random, at least 16 characters.')
@secure()
@minLength(16)
param postgresAdminPassword string

@description('JWT signing key: base64 of at least 32 random bytes.')
@secure()
@minLength(44)
param jwtSigningKey string

@description('PostgreSQL major version.')
@allowed(['16', '17', '18'])
param postgresVersion string = '17'

@description('GitHub repository allowed to deploy, as owner/name.')
param githubRepository string = 'xuchen02/cloudtask-dotnet'

@description('GitHub environment whose jobs may sign in to Azure.')
param githubEnvironment string = 'production'

@description('Monthly budget in the billing currency. Alerts only; Azure does not stop spending.')
param monthlyBudget int = 20

@description('E-mail addresses for budget alerts. Empty: no budget is created.')
param budgetContactEmails array = []

@description('First day of the budget period (yyyy-MM-01). Defaults to the current month.')
param budgetStartDate string = '${utcNow('yyyy-MM')}-01'

var suffix = uniqueString(resourceGroup().id)
var tags = {
  application: 'cloudtask'
  managedBy: 'bicep'
}
var databaseName = 'cloudtask'

// Built-in role definitions.
var keyVaultSecretsUserRole = '4633458b-17de-408a-b874-0445c86b69e6'
var contributorRole = 'b24988ac-6180-42a0-ab88-20f7382dd24c'

// ---- Monitoring ---------------------------------------------------------------------------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-logs-${suffix}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    // Caps ingestion at about 3 GB a month, inside the 5 GB monthly free allowance.
    workspaceCapping: { dailyQuotaGb: json('0.1') }
  }
}

// ---- Identities ---------------------------------------------------------------------------

// Used by the running containers to read secrets from Key Vault.
resource appIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-app-id'
  location: location
  tags: tags
}

// Used by GitHub Actions to deploy. No password or certificate: Azure trusts GitHub's OIDC
// tokens, but only for jobs of this repository that run in the given GitHub environment.
resource deployIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-deploy-id'
  location: location
  tags: tags
}

resource githubFederation 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = {
  parent: deployIdentity
  name: 'github-${githubEnvironment}'
  properties: {
    issuer: 'https://token.actions.githubusercontent.com'
    subject: 'repo:${githubRepository}:environment:${githubEnvironment}'
    audiences: ['api://AzureADTokenExchange']
  }
}

// Scoped to this resource group only. It lets the workflow update the app and run the job.
resource deployContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, deployIdentity.id, contributorRole)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', contributorRole)
    principalId: deployIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---- PostgreSQL ---------------------------------------------------------------------------

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: '${namePrefix}-pg-${suffix}'
  location: location
  tags: tags
  sku: {
    name: 'Standard_B1ms'
    tier: 'Burstable'
  }
  properties: {
    version: postgresVersion
    administratorLogin: postgresAdminLogin
    administratorLoginPassword: postgresAdminPassword
    storage: {
      storageSizeGB: 32
      autoGrow: 'Disabled'
    }
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: { mode: 'Disabled' }
    network: { publicNetworkAccess: 'Enabled' }
    authConfig: {
      passwordAuth: 'Enabled'
      activeDirectoryAuth: 'Disabled'
    }
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: postgres
  name: databaseName
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
}

// 0.0.0.0 is Azure's convention for "connections from Azure services". It is broader than this
// app (ADR-016 explains why and the private-network upgrade path); TLS with certificate
// verification and a long random password are required on every connection.
resource allowAzureServices 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: postgres
  name: 'AllowAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

// ---- Key Vault ----------------------------------------------------------------------------

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'ct-kv-${suffix}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    publicNetworkAccess: 'Enabled'
  }
}

resource connectionStringSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'connection-string'
  properties: {
    value: 'Host=${postgres.properties.fullyQualifiedDomainName};Port=5432;Database=${databaseName};Username=${postgresAdminLogin};Password=${postgresAdminPassword};SSL Mode=VerifyFull'
  }
}

resource jwtSigningKeySecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'jwt-signing-key'
  properties: {
    value: jwtSigningKey
  }
}

resource appReadsSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, appIdentity.id, keyVaultSecretsUserRole)
  scope: vault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRole)
    principalId: appIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---- Container Apps -----------------------------------------------------------------------

// Consumption only: no Dedicated profile, private endpoint or planned maintenance window,
// the features that add an hourly management charge.
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${namePrefix}-env'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    workloadProfiles: [
      {
        name: 'Consumption'
        workloadProfileType: 'Consumption'
      }
    ]
  }
}

// Secrets are references: the values stay in Key Vault and are read with the app identity.
var secretReferences = [
  {
    name: 'connection-string'
    keyVaultUrl: connectionStringSecret.properties.secretUri
    identity: appIdentity.id
  }
  {
    name: 'jwt-signing-key'
    keyVaultUrl: jwtSigningKeySecret.properties.secretUri
    identity: appIdentity.id
  }
]

var appEnvironment = [
  { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
  { name: 'ConnectionStrings__CloudTask', secretRef: 'connection-string' }
  { name: 'Jwt__SigningKey', secretRef: 'jwt-signing-key' }
]

// The container has no public address: every request reaches it through the environment's
// ingress, from a private address. Trusting the private ranges is therefore trusting the ingress,
// and the API only unwraps the one hop the ingress appended (TrustedProxies, ForwardLimit = 1).
// To check after the first deployment: a spoofed X-Forwarded-For must not escape the /auth limit.
var trustedProxyNetworks = ['10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16', '100.64.0.0/10']
var apiEnvironment = concat(appEnvironment, map(range(0, length(trustedProxyNetworks)), i => {
  name: 'ForwardedHeaders__KnownNetworks__${i}'
  value: trustedProxyNetworks[i]
}))

resource api 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-api'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${appIdentity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        // Plain HTTP is redirected to HTTPS; TLS ends at the ingress.
        allowInsecure: false
      }
      secrets: secretReferences
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: apiEnvironment
          probes: [
            {
              type: 'Liveness'
              httpGet: { path: '/health/live', port: 8080 }
              periodSeconds: 15
            }
            {
              type: 'Readiness'
              httpGet: { path: '/health/ready', port: 8080 }
              periodSeconds: 10
            }
          ]
        }
      ]
      scale: {
        // Scale to zero when idle: no compute charge without traffic (first request is slower).
        minReplicas: 0
        // One replica keeps the in-memory /auth rate limit exact (docs/ARCHITECTURE.md).
        maxReplicas: 1
      }
    }
  }
  dependsOn: [appReadsSecrets]
}

// Started by the deployment workflow before a new API revision; runs migrations and exits.
resource migrator 'Microsoft.App/jobs@2024-03-01' = {
  name: '${namePrefix}-migrate'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${appIdentity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 600
      replicaRetryLimit: 0
      manualTriggerConfig: {
        parallelism: 1
        replicaCompletionCount: 1
      }
      secrets: secretReferences
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: migratorImage
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [appEnvironment[1]]
        }
      ]
    }
  }
  dependsOn: [appReadsSecrets, database, allowAzureServices]
}

// ---- Budget -------------------------------------------------------------------------------

resource budget 'Microsoft.Consumption/budgets@2023-05-01' = if (!empty(budgetContactEmails)) {
  name: '${namePrefix}-monthly'
  properties: {
    category: 'Cost'
    amount: monthlyBudget
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStartDate }
    notifications: {
      actual50: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactEmails: budgetContactEmails
      }
      forecast100: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: budgetContactEmails
      }
    }
  }
}

// ---- Outputs (no secrets) -----------------------------------------------------------------

output apiUrl string = 'https://${api.properties.configuration.ingress.fqdn}'
output apiName string = api.name
output migratorJobName string = migrator.name
output deployClientId string = deployIdentity.properties.clientId
output postgresServer string = postgres.properties.fullyQualifiedDomainName
output keyVaultName string = vault.name

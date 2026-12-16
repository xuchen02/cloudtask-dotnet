# Azure infrastructure

Bicep templates for running CloudTask on Azure (#29, [ADR-016](../docs/DECISIONS.md)).
**Nothing here is deployed automatically.** CI only compiles and lints the templates
(`Validate infrastructure` job). A deployment is run by hand, after the cost estimate below
has been approved.

## What gets created

One resource group, everything in one region:

| Resource | Configuration | Why |
|----------|---------------|-----|
| Container Apps environment | Consumption profile only | No Dedicated profile, private endpoint or planned maintenance, the features that add an hourly management charge |
| Container App `cloudtask-api` | 0.25 vCPU, 0.5 GiB, **0–1 replicas**, HTTPS ingress, liveness and readiness probes | Scales to zero when idle. One replica keeps the in-memory `/auth` rate limit exact |
| Container Apps job `cloudtask-migrate` | Manual trigger, 10 min timeout | Applies EF Core migrations before a new API version (ADR-010, ADR-014) |
| PostgreSQL Flexible Server | Burstable **B1ms**, 32 GB, 7-day backups, no HA | Smallest server tier |
| Key Vault | RBAC, soft delete | Connection string and JWT signing key. The containers read them with a managed identity |
| Managed identity `cloudtask-app-id` | Key Vault Secrets User on the vault | No secret in the container configuration |
| Managed identity `cloudtask-deploy-id` | Contributor **on this resource group only**, federated with GitHub OIDC | GitHub Actions signs in without a stored credential (#30) |
| Log Analytics workspace | 30-day retention, **0.1 GB/day cap** | Container logs, kept inside the free allowance |
| Budget (optional) | Alerts at 50% actual and 100% forecast | Early warning. Azure budgets alert; they don't stop spending |

Images come from GHCR (ADR-015), pinned to a release version.

## Cost estimate

These are retail prices from the public [Azure Retail Prices API](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices), queried on **2026-12-16** for **West Europe**, in EUR, excluding VAT. A month is counted as 730 hours.

| Item | Price | Per month |
|------|-------|-----------|
| PostgreSQL B1ms compute | €0.0181/hour | **€13.21** |
| PostgreSQL storage, 32 GB | €0.1248/GB | **€3.99** |
| PostgreSQL backups (7 days) | backup storage up to the provisioned size is included (Microsoft pricing page) | €0 |
| Container Apps, API and job | free grant per subscription: 180,000 vCPU-s, 360,000 GiB-s, 2 M requests ([billing docs](https://learn.microsoft.com/azure/container-apps/billing)). At 0.25 vCPU / 0.5 GiB that is about 200 active hours. No charge while scaled to zero | €0 for demo traffic |
| Container Apps requests beyond 2 M | €0.5105 per million | €0 |
| Key Vault operations | €0.0273 per 10,000 | < €0.01 |
| Log Analytics | first 5 GB/month free, then €2.7255/GB. The cap keeps it at about 3 GB | €0 |
| **Total, always on** | | **≈ €17.20 / month** |

**Ways to pay less:**
- **Stop PostgreSQL when you aren't demoing.** That leaves only storage, about €4/month plus €0.0181 for each hour it runs:

  ```bash
  az postgres flexible-server stop --resource-group <rg> --name <server>
  ```

  Azure starts a stopped server again automatically after 7 days.
- **Delete the resource group after the demo.** That brings the cost to €0. Note that Key Vault soft delete keeps the vault's name reserved for 7 days.
- **An Azure free account** includes 750 B1ms hours and 32 GB of PostgreSQL storage a month for 12 months. Check your subscription before relying on this.

**Not verified until a real deployment:** whether the Container Apps paid rates are ever reached. The Retail Prices API only returned the free tier, so watch the cost analysis after the first week. The budget alert is the safety net.

## Deploying (manual, after approval)

Prerequisites: an Azure subscription and the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli). Azure Cloud Shell works too and needs no installation. You also need a published release, for example `v1.0.0` (ADR-015).

```bash
az login
az group create --name rg-cloudtask --location westeurope

export CLOUDTASK_VERSION=1.0.0
export POSTGRES_ADMIN_PASSWORD="$(openssl rand -base64 24)"
export JWT_SIGNING_KEY="$(openssl rand -base64 32)"
export BUDGET_EMAIL="you@example.com"     # optional

az deployment group what-if --resource-group rg-cloudtask --parameters infrastructure/main.bicepparam
az deployment group create  --resource-group rg-cloudtask --parameters infrastructure/main.bicepparam

az containerapp job start --resource-group rg-cloudtask --name cloudtask-migrate
```

- `what-if` shows every change before anything is created.
- The secrets exist only in the shell and in Key Vault. Neither file stores them, and the outputs contain none.

Remove everything:

```bash
az group delete --name rg-cloudtask
```

## Security notes

- **PostgreSQL** accepts connections from Azure services (`0.0.0.0` firewall rule), not from the internet in general. Every connection needs TLS with certificate verification (`SSL Mode=VerifyFull`) and a long random password. A private network (VNet-injected environment and private PostgreSQL access) is the stronger option; ADR-016 explains why it isn't the default yet.
- **The deploy identity** can only be used by jobs of `xuchen02/cloudtask-dotnet` that run in the GitHub environment `production`. That environment can require a manual approval.
- **Client IPs behind the ingress:** the API believes `X-Forwarded-For` and `X-Forwarded-Proto` only from the private ranges the ingress connects from (`ForwardedHeaders__KnownNetworks__*`). It unwraps a single hop, so an address the client wrote itself is ignored (`TrustedProxies`, ADR-017).
- **To check after the first deployment:** send more than 10 logins with a different fake `X-Forwarded-For` each time. They must still get 429. If they don't, the ingress doesn't append the client address as assumed, so stop and investigate.

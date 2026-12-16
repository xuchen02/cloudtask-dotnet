#!/usr/bin/env bash
# Deploys one released version of CloudTask to Azure Container Apps (#30, ADR-018).
# Run by .github/workflows/deploy.yml after `az login` (OIDC); usable by hand after `az login`.
#
#   1. migrator job -> new image, run it, wait     (a failed migration stops here: API untouched)
#   2. API app      -> new image (new revision)
#   3. checks       -> /health/ready is 200, and a spoofed X-Forwarded-For cannot escape the
#                      /auth rate limit (ADR-017; the ingress must append the real client IP)
#
# Required: VERSION (e.g. 1.2.0), RESOURCE_GROUP.
# Optional: IMAGE_OWNER, API_APP, MIGRATOR_JOB, MIGRATION_TIMEOUT_SECONDS, READY_TIMEOUT_SECONDS,
#           POLL_SECONDS, SKIP_SPOOF_CHECK=true.
set -euo pipefail

: "${VERSION:?VERSION is required, e.g. 1.2.0}"
: "${RESOURCE_GROUP:?RESOURCE_GROUP is required}"
IMAGE_OWNER="${IMAGE_OWNER:-xuchen02}"
API_APP="${API_APP:-cloudtask-api}"
MIGRATOR_JOB="${MIGRATOR_JOB:-cloudtask-migrate}"
MIGRATION_TIMEOUT_SECONDS="${MIGRATION_TIMEOUT_SECONDS:-600}"
READY_TIMEOUT_SECONDS="${READY_TIMEOUT_SECONDS:-180}"
POLL_SECONDS="${POLL_SECONDS:-10}"
AUTH_PERMIT_LIMIT=10

if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
  echo "::error::VERSION '$VERSION' is not a release version such as 1.2.0 or 1.2.0-rc.1." >&2
  exit 1
fi

api_image="ghcr.io/${IMAGE_OWNER}/cloudtask-api:${VERSION}"
migrator_image="ghcr.io/${IMAGE_OWNER}/cloudtask-migrator:${VERSION}"

step() { echo "==> $*"; }

# ---- 1. Migrations ----------------------------------------------------------------------------
step "Migrator job ${MIGRATOR_JOB} -> ${migrator_image}"
az containerapp job update --resource-group "$RESOURCE_GROUP" --name "$MIGRATOR_JOB" \
  --image "$migrator_image" --output none

execution=$(az containerapp job start --resource-group "$RESOURCE_GROUP" --name "$MIGRATOR_JOB" \
  --query name --output tsv)
[ -n "$execution" ] || { echo "::error::The migrator job did not start." >&2; exit 1; }
step "Migration execution ${execution} started"

waited=0
while :; do
  status=$(az containerapp job execution show --resource-group "$RESOURCE_GROUP" --name "$MIGRATOR_JOB" \
    --job-execution-name "$execution" --query properties.status --output tsv)
  case "$status" in
    Succeeded) step "Migrations applied"; break ;;
    Failed|Stopped|Degraded)
      echo "::error::Migration execution ${execution} ended as ${status}. The API was not changed." >&2
      echo "Logs: az containerapp job logs show --resource-group ${RESOURCE_GROUP} --name ${MIGRATOR_JOB} --execution ${execution} --container migrate" >&2
      exit 1 ;;
  esac
  if [ "$waited" -ge "$MIGRATION_TIMEOUT_SECONDS" ]; then
    echo "::error::Migration still '${status}' after ${MIGRATION_TIMEOUT_SECONDS}s. The API was not changed." >&2
    exit 1
  fi
  sleep "$POLL_SECONDS"; waited=$((waited + POLL_SECONDS))
done

# ---- 2. API -----------------------------------------------------------------------------------
step "API ${API_APP} -> ${api_image}"
az containerapp update --resource-group "$RESOURCE_GROUP" --name "$API_APP" \
  --image "$api_image" --output none

fqdn=$(az containerapp show --resource-group "$RESOURCE_GROUP" --name "$API_APP" \
  --query properties.configuration.ingress.fqdn --output tsv)
base="https://${fqdn}"

# ---- 3. Checks --------------------------------------------------------------------------------
# The app scales to zero, so the first request may wait for a cold start.
step "Waiting for ${base}/health/ready"
waited=0
until [ "$(curl -s -o /dev/null -w '%{http_code}' --max-time 30 "${base}/health/ready")" = 200 ]; do
  if [ "$waited" -ge "$READY_TIMEOUT_SECONDS" ]; then
    echo "::error::${base}/health/ready did not return 200 within ${READY_TIMEOUT_SECONDS}s." >&2
    exit 1
  fi
  sleep "$POLL_SECONDS"; waited=$((waited + POLL_SECONDS))
done
step "Ready"

if [ "${SKIP_SPOOF_CHECK:-false}" != true ]; then
  # More logins than the limit, each claiming a different client. If the API believed the
  # client-written header, none of them would be limited.
  step "Checking that a spoofed X-Forwarded-For cannot escape the /auth limit"
  limited=false
  for i in $(seq 1 $((AUTH_PERMIT_LIMIT + 2))); do
    code=$(curl -s -o /dev/null -w '%{http_code}' --max-time 30 -X POST -H 'Content-Type: application/json' \
      -H "X-Forwarded-For: 192.0.2.${i}" -d '{}' "${base}/api/v1/auth/login")
    if [ "$code" = 429 ]; then limited=true; break; fi
  done
  if [ "$limited" != true ]; then
    echo "::error::A spoofed X-Forwarded-For escaped the /auth rate limit. Check the ingress and ForwardedHeaders settings (ADR-017)." >&2
    exit 1
  fi
  step "Spoofed requests were limited"
fi

echo "Deployed ${VERSION}: ${base}"
if [ -n "${GITHUB_OUTPUT:-}" ]; then echo "url=${base}" >> "$GITHUB_OUTPUT"; fi

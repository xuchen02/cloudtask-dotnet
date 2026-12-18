#!/usr/bin/env bash
# Smoke test for the production containers (#27): builds the images, starts the whole stack with
# Docker Compose and checks it from the outside, like a client would. Used by CI; also runs
# locally (bash, Docker). It starts its own project ("cloudtask-smoke") with throw-away secrets
# and a free port, so it never touches your `.env` or your local `cloudtask` database.
set -euo pipefail

export COMPOSE_PROJECT_NAME=cloudtask-smoke
export POSTGRES_PASSWORD="smoke-$(openssl rand -hex 16)"
export JWT_SIGNING_KEY="$(openssl rand -base64 32)"
export POSTGRES_PORT=55433
export API_PORT=58080
base="http://127.0.0.1:${API_PORT}"
compose=(docker compose --env-file /dev/null --profile app)

cleanup() {
  status=$?
  if [ "$status" -ne 0 ]; then
    echo "::group::Container logs"
    "${compose[@]}" logs --no-color || true
    echo "::endgroup::"
  fi
  "${compose[@]}" down --volumes --remove-orphans >/dev/null 2>&1 || true
  exit "$status"
}
trap cleanup EXIT

fail() { echo "FAIL: $*" >&2; exit 1; }
pass() { echo "ok   $*"; }

"${compose[@]}" up --detach --build

# Wait for the image's own HEALTHCHECK (liveness) to report healthy.
api=$("${compose[@]}" ps --quiet api)
for _ in $(seq 1 60); do
  health=$(docker inspect --format '{{.State.Health.Status}}' "$api")
  [ "$health" = healthy ] && break
  sleep 2
done
[ "$health" = healthy ] || fail "API container is '$health', expected healthy"
pass "API container is healthy (Dockerfile HEALTHCHECK)"

migrate=$("${compose[@]}" ps --all --quiet migrate)
[ "$(docker inspect --format '{{.State.ExitCode}}' "$migrate")" = 0 ] || fail "migrator did not exit with 0"
pass "migrator applied the migrations and exited with 0"

code=$(curl -s -o /dev/null -w '%{http_code}' "$base/health/ready")
[ "$code" = 200 ] || fail "/health/ready returned $code"
pass "/health/ready is 200 (PostgreSQL reachable)"

# A real round trip through the database: register, log in, read the current user.
email="smoke-$(openssl rand -hex 4)@example.com"
password="$(openssl rand -hex 12)"
code=$(curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
  -d "{\"email\":\"$email\",\"password\":\"$password\",\"displayName\":\"Smoke Test\"}" "$base/api/v1/auth/register")
[ "$code" = 201 ] || fail "register returned $code"
token=$(curl -s -H 'Content-Type: application/json' -d "{\"email\":\"$email\",\"password\":\"$password\"}" \
  "$base/api/v1/auth/login" | sed -n 's/.*"accessToken":"\([^"]*\)".*/\1/p')
[ -n "$token" ] || fail "login returned no access token"
code=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $token" "$base/api/v1/users/me")
[ "$code" = 200 ] || fail "/api/v1/users/me returned $code"
pass "register (201), login and /users/me (200) work against PostgreSQL"

uid=$("${compose[@]}" exec -T api id -u)
[ "$uid" != 0 ] || fail "the API runs as root"
pass "the API runs as non-root user $uid"

if "${compose[@]}" exec -T api sh -c 'echo x > "$HOME/tamper"' 2>/dev/null; then
  fail "the container filesystem is writable (even the app user's home)"
fi
pass "the container filesystem is read-only"

headers=$(curl -s -D - -o /dev/null "$base/health/live")
if grep -qi '^server:' <<<"$headers"; then fail "a Server header is sent"; fi
grep -qi '^x-content-type-options: nosniff' <<<"$headers" || fail "security headers are missing"
pass "security headers present, no Server header"

# The API reference works from the read-only container: the document and the page's own scripts.
code=$(curl -s -o /dev/null -w '%{http_code}' "$base/openapi/v1.json")
[ "$code" = 200 ] || fail "/openapi/v1.json returned $code"
code=$(curl -s -o /dev/null -w '%{http_code}' "$base/docs/scalar.js")
[ "$code" = 200 ] || fail "/docs/scalar.js returned $code"
pass "OpenAPI document and API reference page are served"

docker image ls --format "{{.Repository}}:{{.Tag}}  {{.Size}}" | grep "^cloudtask-.*:local" | sed "s/^/size /"
echo "Container smoke test passed."

#!/usr/bin/env bash
# Tests scripts/deploy-azure.sh without Azure: `az` and `curl` are replaced by stubs that record
# every call and answer from a script per scenario. Runs in CI (Validate infrastructure).
set -uo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
mkdir -p "$work/bin"

# az stub: records the call; job execution status comes from STUB_JOB_STATUSES, one per poll.
cat > "$work/bin/az" <<'EOF'
#!/usr/bin/env bash
echo "az $*" >> "$STUB_CALLS"
case "$*" in
  "containerapp job start"*) echo "exec-1" ;;
  "containerapp job execution show"*)
    n=$(( $(cat "$STUB_STATE/polls" 2>/dev/null || echo 0) + 1 )); echo "$n" > "$STUB_STATE/polls"
    IFS=, read -ra statuses <<< "$STUB_JOB_STATUSES"
    idx=$(( n <= ${#statuses[@]} ? n - 1 : ${#statuses[@]} - 1 ))
    echo "${statuses[$idx]}" ;;
  "containerapp show"*) echo "cloudtask-api.example.test" ;;
esac
EOF

# curl stub: prints the status code the scenario wants (the script always uses -w %{http_code}).
cat > "$work/bin/curl" <<'EOF'
#!/usr/bin/env bash
url="${*: -1}"
echo "curl $url" >> "$STUB_CALLS"
key=ready; [[ "$url" == */auth/login ]] && key=login
n=$(( $(cat "$STUB_STATE/$key" 2>/dev/null || echo 0) + 1 )); echo "$n" > "$STUB_STATE/$key"
if [ "$key" = ready ]; then
  [ "$n" -ge "$STUB_READY_AFTER" ] && echo 200 || echo 503
else
  [ "$STUB_LIMIT_AFTER" -gt 0 ] && [ "$n" -gt "$STUB_LIMIT_AFTER" ] && echo 429 || echo 400
fi
EOF
chmod +x "$work/bin/az" "$work/bin/curl"

failures=0
# run <name> <expected exit: 0|fail> <VAR=value...>; then assertions read $calls and $status.
run() {
  local name="$1" expect="$2"; shift 2
  rm -rf "$work/state"; mkdir -p "$work/state"; calls="$work/calls"; : > "$calls"
  # 30 s cap: a broken wait loop must fail the test, not hang it.
  timeout 30 env PATH="$work/bin:$PATH" STUB_CALLS="$calls" STUB_STATE="$work/state" \
    VERSION=1.2.0 RESOURCE_GROUP=rg-test POLL_SECONDS=0 \
    STUB_JOB_STATUSES=Running,Succeeded STUB_READY_AFTER=2 STUB_LIMIT_AFTER=10 \
    "$@" bash "$here/deploy-azure.sh" > "$work/out" 2>&1
  status=$?
  if { [ "$expect" = 0 ] && [ "$status" -ne 0 ]; } || { [ "$expect" = fail ] && [ "$status" -eq 0 ]; }; then
    echo "FAIL $name: exit $status, expected $expect"; sed 's/^/     | /' "$work/out"; failures=$((failures + 1)); return 1
  fi
  current="$name"
}
check() { if ! eval "$1"; then echo "FAIL $current: $2"; sed 's/^/     | /' "$calls"; failures=$((failures + 1)); return; fi; }
line_of() { grep -n -m1 -- "$1" "$calls" | cut -d: -f1; }
api_updated() { grep -q '^az containerapp update ' "$calls"; }

run "happy path" 0 && {
  check '[ "$(line_of "job update")" -lt "$(line_of "job start")" ]' "the job image must be set before it starts"
  check '[ "$(line_of "job start")" -lt "$(line_of "^az containerapp update ")" ]' "migrations must run before the API is updated"
  check 'grep -q "job update.*--image ghcr.io/xuchen02/cloudtask-migrator:1.2.0" "$calls"' "migrator image must be pinned to the version"
  check 'grep -q "^az containerapp update.*--image ghcr.io/xuchen02/cloudtask-api:1.2.0" "$calls"' "API image must be pinned to the version"
  check 'grep -q "curl https://cloudtask-api.example.test/health/ready" "$calls"' "readiness must be checked over HTTPS"
  check '[ "$(grep -c "/auth/login" "$calls")" -eq 11 ]' "the spoof check stops at the first 429"
  echo "ok   happy path: job image, migration, API image, ready, spoof check, in that order"
}

run "migration fails" fail STUB_JOB_STATUSES=Running,Failed && {
  check '! api_updated' "the API must not change when migrations fail"
  check 'grep -q "ended as Failed" "$work/out"' "the failure must be reported at once, not end in a timeout"
  echo "ok   a failed migration stops the deployment before the API changes"
}

run "migration times out" fail STUB_JOB_STATUSES=Running MIGRATION_TIMEOUT_SECONDS=0 && {
  check '! api_updated' "the API must not change when migrations hang"
  check 'grep -q "still .Running. after 0s" "$work/out"' "the timeout must be reported"
  echo "ok   a hanging migration times out before the API changes"
}

run "never ready" fail STUB_READY_AFTER=999 READY_TIMEOUT_SECONDS=0 && echo "ok   an API that never becomes ready fails the deployment"

run "spoof escapes" fail STUB_LIMIT_AFTER=0 && echo "ok   a spoofed X-Forwarded-For that escapes the limit fails the deployment"

run "spoof check skipped" 0 STUB_LIMIT_AFTER=0 SKIP_SPOOF_CHECK=true && echo "ok   SKIP_SPOOF_CHECK=true skips only that check"

run "not a version" fail VERSION=latest && {
  check '[ ! -s "$calls" ]' "nothing may be called for an invalid version"
  echo "ok   'latest' is refused before anything is called"
}

if [ "$failures" -gt 0 ]; then echo "$failures failure(s)"; exit 1; fi
echo "All deployment script tests passed."

#!/usr/bin/env bash
# End-to-end proof against REAL running processes (requires curl + jq).
set -euo pipefail
command -v jq >/dev/null || { echo "jq is required"; exit 2; }
API=http://127.0.0.1:5000; KEY="X-Api-Key: dev-key-ops"
APPS=(5101 5102 5103 5104); USER_ID=${1:-4242}
fail() { echo "FAIL: $*"; exit 1; }

echo "1) Warm 1,000 profiles through the 2-silo cluster"
curl -fs -X POST -H "$KEY" "$API/api/cache/warmup?count=1000" | jq -c .
echo "   cached per silo:"; curl -fs -H "$KEY" "$API/api/cache/nodes" | jq -c '.[] | {node, cached, capacity, misses, hits}'

echo "2) Every app reads user $USER_ID (first call fills each app's local copy)"
for p in "${APPS[@]}"; do curl -fs "http://127.0.0.1:$p/users/$USER_ID" | jq -c '{app, source, version: .profile.version, roles: .profile.roles}'; done
V0=$(curl -fs "http://127.0.0.1:5101/users/$USER_ID" | jq .profile.version)
ROLES0=$(curl -fs "http://127.0.0.1:5101/users/$USER_ID" | jq -c .profile.roles)
if [ "$ROLES0" = '["AUDITOR"]' ]; then NEW='["TELLER"]'; else NEW='["AUDITOR"]'; fi

echo "3) app-1 changes roles -> $NEW"
curl -fs -X PUT -H 'Content-Type: application/json' "http://127.0.0.1:5101/users/$USER_ID/roles" \
  -d "{\"roles\":$NEW,\"expectedVersion\":$V0,\"reason\":\"e2e\"}" | jq -c '{app, version: .profile.version, roles: .profile.roles}'

sleep 1   # outbox -> broadcast channel -> relay grain -> API -> SSE -> consumers (normally milliseconds)

echo "4) Every other app must now see the new version immediately"
for p in 5102 5103 5104; do
  R=$(curl -fs "http://127.0.0.1:$p/users/$USER_ID")
  echo "$R" | jq -c '{app, source, version: .profile.version, roles: .profile.roles}'
  [ "$(echo "$R" | jq .profile.version)" = "$((V0 + 1))" ] || fail "app on :$p still has an old version"
  [ "$(echo "$R" | jq -c .profile.roles)" = "$NEW" ] || fail "app on :$p has old roles"
done

echo "5) Change feed seen by app-3:"; curl -fs http://127.0.0.1:5103/events | jq -c '.recent[0:2][] | {at: .receivedAt, kind: .event.kind, user: .event.userId, version: .event.version, by: .event.changedBy}'
echo "6) Stale write is rejected (optimistic concurrency):"
curl -s -o /dev/null -w "   HTTP %{http_code} (expected 409)\n" -X PUT -H 'Content-Type: application/json' \
  "http://127.0.0.1:5102/users/$USER_ID/roles" -d "{\"roles\":[\"AUDITOR\"],\"expectedVersion\":$V0}"
echo "PASS: update on app-1 propagated to app-2, app-3 and app-4"

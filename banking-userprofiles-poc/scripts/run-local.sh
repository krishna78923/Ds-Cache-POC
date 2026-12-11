#!/usr/bin/env bash
# Starts: seeder (once) -> silo1, silo2 -> API :5000 -> consumers :5101-:5104. Logs in ./logs, pids in ./logs/pids.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"; cd "$ROOT"
mkdir -p data logs; : > logs/pids

echo "==> Building (Release)"
dotnet build -c Release --nologo -v q

export ConnectionStrings__UserProfiles="Data Source=$ROOT/data/userprofiles.db;Default Timeout=15"
if [ ! -f data/userprofiles.db ]; then
  echo "==> Seeding 100,000 users (once)"
  dotnet run -c Release --no-build --project src/Banking.UserProfiles.Seeder -- --users 100000 --json data/users.json
fi

# start <name> <project> VAR=value...   (runs from the build output so appsettings.json is found; exec => pid is the dotnet process)
start() {
  local name="$1" proj="$2"; shift 2
  ( cd "$ROOT/src/$proj/bin/Release/net10.0" && exec env "$@" dotnet "$proj.dll" ) > "$ROOT/logs/$name.log" 2>&1 &
  echo $! >> "$ROOT/logs/pids"
}
wait_for() { # url, seconds
  for _ in $(seq 1 "$2"); do curl -fs "$1" >/dev/null 2>&1 && return 0; sleep 1; done
  echo "!! timeout waiting for $1 (see logs/)"; return 1
}

echo "==> Silos"
start silo1 Banking.UserProfiles.SiloHost Silo__Name=silo1 Orleans__SiloPort=11111 Orleans__GatewayPort=30000 Admin__Url=http://127.0.0.1:8081
wait_for http://127.0.0.1:8081/health/live 40
start silo2 Banking.UserProfiles.SiloHost Silo__Name=silo2 Orleans__SiloPort=11112 Orleans__GatewayPort=30001 Admin__Url=http://127.0.0.1:8082
wait_for http://127.0.0.1:8082/health/live 40

echo "==> API"
start api Banking.UserProfiles.Api Urls=http://127.0.0.1:5000
wait_for http://127.0.0.1:5000/health/ready 60

echo "==> Consumer applications"
for i in 1 2 3 4; do
  start "app$i" Banking.UserProfiles.Consumer Urls="http://127.0.0.1:510$i" App__Name="app-$i" UserProfiles__ApiKey="dev-key-app-$i"
done
for i in 1 2 3 4; do wait_for "http://127.0.0.1:510$i/health" 30; done

cat <<MSG

All up.  API :5000   silos admin :8081 :8082   consumers :5101 :5102 :5103 :5104
Try:     ./scripts/e2e.sh        (proves an update on app-1 reaches app-2/3/4)
Stop:    ./scripts/stop-local.sh
MSG

# Banking User-Profile Cache — Orleans POC (.NET 10 / Orleans 10)

One central **User Profile API**, **two Orleans silos** that cache user profiles (roles + permissions), and
**four independent consumer applications** (ports 5101–5104). An update made through one application is
visible in all the others within milliseconds. SQLite holds 100,000 sample users and is the source of truth.

```
 app-1 :5101   app-2 :5102   app-3 :5103   app-4 :5104      <- consumer apps (Client SDK: ETag + local TTL cache + SSE listener)
      \            |             |            /
       '------- HTTP + SSE change feed -------'
                        |
              User Profile API :5000                          <- Orleans *client*, API-key auth, fail-closed
                        |  gateways
          .-------------+-------------.
     silo1 (admin :8081)         silo2 (admin :8082)          <- UserProfileGrain per user = cached entry (LRU/TTL)
      grains + OutboxDispatcher   grains + OutboxDispatcher      Broadcast channel "profile-events"
          '-------------+-------------'
                        |
              SQLite (users, roles, permissions, audit_log, outbox)
```

## Run it

Local (needs .NET 10 SDK, curl, jq):
```bash
./scripts/run-local.sh     # build, seed 100k users (+ data/users.json), start 2 silos, API, 4 consumers
./scripts/e2e.sh           # warm 1,000 profiles, update on app-1, assert app-2/3/4 see it, assert 409 on stale write
./scripts/stop-local.sh
dotnet test                # LRU, store (versioning/audit/outbox), role-change fan-out, outbox claiming
```
Docker: `docker compose up --build` (same ports; silo admin on 8081/8082).

Manual taste (API key `dev-key-ops`):
```bash
curl -H 'X-Api-Key: dev-key-ops' 'localhost:5000/api/users?page=1&pageSize=5'
curl -X POST -H 'X-Api-Key: dev-key-ops' 'localhost:5000/api/cache/warmup?count=1000'
curl -H 'X-Api-Key: dev-key-ops' 'localhost:5000/api/cache/nodes?ids=20'      # cached users per silo + counters
curl 'localhost:5102/users/42'                                                 # via a consumer app
curl -X PUT -H 'Content-Type: application/json' localhost:5101/users/42/roles -d '{"roles":["AUDITOR"],"reason":"demo"}'
```

## How each requirement is met

| Requirement | Where |
|---|---|
| 100k users/roles/permissions in SQLite or JSON | `Persistence.Sqlite/SqliteSeeder.cs` (14 roles, 40 permissions); `--json` exports `data/users.json` |
| GET all / GET by id / PUT roles+permissions / cached users per node | `Api/Program.cs`: `/api/users`, `/api/users/{id}`, `PUT .../roles|permissions|access`, `/api/cache/nodes` |
| First read from DB, then cache; ≥1k users on 2 nodes | `UserProfileGrain` (per-user grain); `POST /api/cache/warmup?count=1000`; `/api/cache/nodes` shows the split |
| Eviction / TTL | idle (Orleans activation collection, 15 min) · absolute TTL (5 min) · **real LRU cap** per silo (`LruTracker`, default 1000) · version re-validation (30 s) · broadcast eviction |
| Orleans Broadcast Channel | `Messaging/BroadcastProfileEventPublisher`, `[ImplicitChannelSubscription]` on `UserProfileGrain` + `ProfileEventRelayGrain` |
| 4 apps, update in one reaches the others | `Client` SDK + `Consumer`; API fans events out over SSE (`/api/events`); proven by `scripts/e2e.sh` |
| Loosely coupled modular monolith | `Contracts` (ports/DTOs) ← `Persistence.Sqlite`, `Messaging`, `Grains` ← hosts. Domain logic never touches Orleans types except the grain contracts; swap the DB by replacing one `AddSqliteUserProfileStore` call |

## Design decisions (the parts that matter for a bank)

1. **Database is the source of truth.** A write is committed (data + version bump + audit row + outbox row in ONE
   transaction, `BEGIN IMMEDIATE`) before anything is cached or announced.
2. **Cache invalidation never depends on one best-effort message.** Broadcast channels are non-persistent, so:
   transactional **outbox** → `OutboxDispatcher` (runs on every silo, atomic claim, at-least-once) → broadcast;
   plus grains **re-validate the version** every 30 s and hard-expire at 5 min; consumers keep a 30 s local TTL and
   clear their cache on every change-feed reconnect. Worst-case staleness is bounded even if every event is lost.
3. **Strong reads when it matters.** `GET /api/users/{id}/authorize?permission=X` verifies the version against the
   DB by default (`fresh=false` opts into the cache). Any infrastructure error → HTTP 503, never a guessed "allowed".
4. **Role changes invalidate every holder.** `PUT /api/roles/{name}/permissions` bumps all holders' versions in the
   same transaction and emits a `RoleChanged` event; grains holding that role evict.
5. **Optimistic concurrency.** `expectedVersion` on writes → `409` with the current profile. Single writer per user
   via the grain turn, plus the DB version guard. No-op updates don't bump versions or emit events.
6. **Orleans' collector is not an LRU.** The size cap is enforced explicitly (`LruTracker` + `ProfileCacheRegistry`).
7. **Broadcast reaches grains, not clients**, so `ProfileEventRelayGrain` forwards to API observers → SSE.
8. **Audit trail** (`audit_log`: actor = consuming application, before/after, reason) written in the same transaction.

## Review notes on the earlier chat
- It first proposed 4 APIs, then corrected to *1 API + 2 silos + 4 consumers*; no ZIP was ever produced. This is that.
- Its sample grain loaded from the DB in `OnActivateAsync` and threw on unknown ids (breaks activation); here loading is
  lazy, negatives are not cached, and failures propagate instead of serving stale data.
- Its invalidation method was never wired to anything; here events flow through the outbox and broadcast channel.
- It listed LRU as a feature without an implementation; Orleans has none, so it is built here.

## Honest status — read before trusting it
- **I could not compile or run this in my sandbox** (no .NET SDK, NuGet not reachable). Expect to fix a few compile
  errors on first `dotnet build`. Highest-risk spots: Orleans broadcast-channel API names (`AddBroadcastChannel`,
  `FireAndForgetDelivery`, `ImplicitChannelSubscription`, `GetBroadcastChannelProvider`), `UseDevelopmentClustering`,
  `ObserverManager`, `EndpointOptions`. They follow the current Microsoft Learn docs/Orleans 10.4.2.
- `scripts/e2e.sh` is the acceptance test; run it before anything else. If events don't arrive, check
  `logs/api.log` for relay subscription warnings first.
- Versions are pinned in `Directory.Build.props` (Orleans 10.4.2). Add NuGet lock files before production.

## Before production (not done here)
- **Database:** SQLite is POC-only (shared-file across containers works only on one host). Implement
  `IUserProfileStore`/`IOutboxStore` for SQL Server/PostgreSQL (outbox claim = `UPDATE ... OUTPUT/RETURNING` or
  `FOR UPDATE SKIP LOCKED`) and replace `AddSqliteUserProfileStore`.
- **Clustering:** `UseDevelopmentClustering` has a designated primary. Use ADO.NET/Azure/Redis/Consul/Kubernetes
  membership, ≥3 silos, readiness/liveness probes (`/health/*` exist), and rolling-upgrade policy.
- **Security:** replace API keys with OIDC/mTLS + per-client authorization (who may call PUT), TLS everywhere,
  secrets from a vault, network-restrict silo ports and `/stats`.
- **Scale limits to know:** every broadcast event is delivered to *every active profile grain* on every silo
  (cost ∝ cached grains × write rate; fine at thousands, revisit at very high write rates), one relay grain
  serves all API instances, and SSE buffers drop oldest on overflow (TTL/reconnect cover it).
- **Observability:** add OpenTelemetry metrics/traces (counters already exist in `ProfileCacheRegistry`), Orleans
  Dashboard, alerts on outbox lag (`outbox WHERE dispatched_utc IS NULL`) and 503 rate.
- **Testing:** add a Testcontainers/Orleans `TestCluster` integration test and a load test (k6/NBomber) comparing
  direct DB vs. Orleans; chaos-test killing a silo mid-update.

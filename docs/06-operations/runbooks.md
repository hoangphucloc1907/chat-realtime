---
title: "Runbooks"
status: approved
related:
  - ./observability-and-slos.md
  - ./incident-response.md
  - ../02-architecture/failure-modes.md
---

# Runbooks

## Purpose & audience

| | |
|---|---|
| **What this document covers** | All runbooks. Each alert points to a runbook, each runbook points to the failure mode it handles. |
| **Who reads it** | The on-call person (in this project, the only engineer) when an alert arrives. |
| **When to update** | After every incident (the postmortem has an "update runbooks" item); when adding an alert. Write a new runbook only when its alert exists. |

## Runbook template

Each runbook has: **Symptoms** · **Impact** · **Diagnosis** (specific commands/queries) · **Resolution** (step by step, safest first) · **Verification** · **After the incident**. Commands are written for the demo profile (Docker Compose). **First, in every new shell at the repo root**, run `export COMPOSE_ENV_FILES=deploy/demo.env COMPOSE_PROFILES=demo` (PowerShell: `$env:COMPOSE_ENV_FILES = "deploy/demo.env"; $env:COMPOSE_PROFILES = "demo"`); without it, the short commands act on the `local` environment. In the reference topology, replace `docker compose` with the equivalent operation on each VM.

## Index

| Runbook | Alert | Failure mode |
|---|---|---|
| [RB-01 High delivery latency](#rb-01-high-delivery-latency) | `DeliveryLatencyBurn` | FM-02, FM-03, FM-04 |
| [RB-02 Send errors](#rb-02-send-errors) | `SendAvailabilityBurn` | FM-06, FM-12 |
| [RB-03 Reconnect storm](#rb-03-reconnect-storm) | `ReconnectStorm` | FM-01 |
| [RB-04 Gateway saturation](#rb-04-gateway-saturation-slow-clients-connection-limits) | `GatewaySaturation` | FM-03, FM-05 |
| [RB-05 Outbox backlog](#rb-05-outbox-backlog-consumer-errors) | `OutboxBacklog` | FM-11, FM-16, FM-17 |
| [RB-06 Redis/Valkey unavailable](#rb-06-redisvalkey-unavailable) | `RedisUnavailable` | FM-04, FM-13 |
| [RB-07 PostgreSQL unavailable and restore](#rb-07-postgresql-unavailable-and-restore-from-backup) | `PostgresUnavailable`, `BackupStale` | FM-12 |
| [RB-08 Receipts lag](#rb-08-receipts-and-read-sync-lag) | `ReceiptsLag` | RV-016 |
| [RB-09 Push failures](#rb-09-web-push-failures-or-notification-storms) | `PushFailures` | FM-07 |
| [RB-10 Host resources](#rb-10-host-resources-disk-memory) | `HostResources` | FM-21 |
| [RB-11 Secret rotation](#rb-11-secret-rotation) | (periodic, or when a leak is suspected) | ADR-0021 |
| [RB-12 Security incident](#rb-12-security-incident) | `RefreshTokenReuse`, `AuthzDeniedSpike` | FM-19, TH-01, TH-03 |
| [RB-13 Starting and stopping the demo environment](#rb-13-starting-and-stopping-the-demo-environment) | — | ADR-0023 |
| [RB-14 Migration lock wait](#rb-14-migration-waiting-for-a-lock-or-locking-a-table) | `MigrationLockWait` | FM-10 |

## RB-01: High delivery latency

Handles the `DeliveryLatencyBurn` alert (SLO-03). Audience: the on-call person.

### Symptoms

p95 `chat_delivery_latency_seconds` > 300 ms; users see messages arriving late.

### Impact

Poor realtime experience; no messages lost (correctness is ensured by `seq`).

### Diagnosis

1. "Sending and delivery" dashboard: is latency rising at the **ACK** (before the commit) or **after the commit** (fan-out, streams)?
2. Slow ACK → is `chat_seq_lock_wait_seconds` high? Query hot conversations: `SELECT id, last_seq FROM messaging.conversations ORDER BY updated_at DESC LIMIT 10;` and the top-N lock waits on the dashboard (FM-02). Slow DB → `pg_stat_activity`, `pg_stat_statements`.
3. Slow after the commit → `chat_gateway_stream_lag_seconds` per gateway; Valkey command latency (`valkey-cli --latency`); `chat_ws_send_queue_depth` (FM-03).
4. Gateway CPU/GC (`dotnet-counters` in the container).

### Resolution

| Cause | Action |
|---|---|
| Hot conversation | Lower `settings.rate_limits` for that conversation (admin API or audited SQL) |
| Gateway overloaded | Add a gateway instance (`docker compose up --scale gateway=3`); see RB-04 |
| Valkey slow | Check memory and AOF rewrite; see RB-06 |
| DB slow | Find slow queries; temporarily turn off resource-intensive flags (`search.messages`) |

### Verification

p95 back to < 300 ms for 15 minutes; burn rate falling.

### After the incident

Postmortem if it lasted > 30 minutes; update FM-02/FM-03 if there are new findings.

### Recommendations & future extensions

Add a latency metric by group size tier to identify hot conversations quickly.

## RB-02: Send errors

Handles `SendAvailabilityBurn` (SLO-01). Audience: the on-call person.

### Symptoms

The 5xx rate of `POST …/messages` rises; messages on clients stay in the "sending" state for a long time (clients retry automatically, so nothing is lost yet).

### Impact

Messages cannot be sent; SEV2 (SEV1 if > 50% fail for more than 10 minutes).

### Diagnosis

1. Error logs by `trace_id` in Grafana/Loki: `{service_name="api"} |= "Error" | json | route="/v1/conversations/{conversation_id}/messages"`.
2. Classify: DB errors (connections, timeouts, locks) → RB-07; `before_persist` hook timeouts (`503`) → which dependency is slow (Valkey for blocks/cache?) → RB-06; errors after a deploy → step 3.
3. Was there a deploy in the last 30 minutes? `docker compose ps`, version label.

### Resolution

1. Errors after a deploy → roll back: switch the Traefik label to the old `api` colour (within 10 minutes) or `scripts/demo up --version <previous>`.
2. DB connection pool exhausted → check for hung transactions `SELECT pid, state, xact_start, query FROM pg_stat_activity WHERE state <> 'idle' ORDER BY xact_start;`, cancel hung transactions (`pg_cancel_backend`).
3. Slow dependency → the circuit breaker will open; turn off non-essential flags.

### Verification

Error rate < 0.1% for 15 minutes; the reconciliation tool (if testing) shows no lost messages.

### After the incident

A postmortem is mandatory for SEV1/SEV2.

### Recommendations & future extensions

Automatic rollback when 5xx > 2% after a deploy.

## RB-03: Reconnect storm

Handles `ReconnectStorm` (FM-01). Audience: the on-call person.

### Symptoms

New connections/second spike; `POST /v1/realtime/tickets` and `/v1/sync/inbox` rise sharply, with `429` responses; API/DB CPU rises.

### Impact

Slow re-sign-in, slow sync; risk of cascading failures.

### Diagnosis

1. Root cause: did a gateway just die (RB-04)? A deploy without draining? Valkey just restarted (`resync_required` rising, RB-06)? Edge/Tunnel flapping?
2. `chat_ws_close_total` by code: `1006` (dropped) suggests network/edge; `1012` suggests a deploy; `4008` suggests slow consumers.

### Resolution

1. Do **not** restart any more components (it would create a new storm).
2. Let jitter do its work: it usually stabilises within 60 s (`QS-005`).
3. If the API stays overloaded for > 3 minutes: temporarily lower the tickets/second limit in Traefik (`rateLimit` middleware) to spread the load. The inbox is not cached (ADR-0026): when its query is what loads PostgreSQL, continue with RB-07; the limit per user is `RateLimits__SyncPerUser__Permits`.
4. If caused by a deploy without draining: check `Gateway__DrainSeconds`, fix the deploy script.

### Verification

New connections/second back to baseline; `chat_ws_connections` back to its pre-incident number.

### After the incident

Record the actual stabilisation time to compare with `QS-005`.

### Recommendations & future extensions

Add a client-side reconnection latency distribution metric (RUM).

## RB-04: Gateway saturation, slow clients, connection limits

Handles `GatewaySaturation` (FM-03, FM-05). Audience: the on-call person.

### Symptoms

Connections > 90% of `Gateway__MaxConnections`; many slow consumers (`chat_ws_slow_consumer_total`, `chat_ws_close_total` with code `4008`; the clients themselves often see `1006`); `EMFILE` errors; gateway memory rising.

### Diagnosis

1. `chat_ws_connections` per instance: large imbalance between gateways? (after a deploy, connections pile up on one instance).
2. `ulimit -n` in the container: `docker compose exec gateway sh -c 'ulimit -n'` (must be ≥ 65536).
3. `chat_ws_slow_consumer_total` rising: a specific client or widespread (network)? The metric has no user as a label; the gateway logs one line per connection: "Connection … of user … was closed, because it read too slowly". `chat_ws_send_queue_depth` shows whether many clients are close to the limit.

### Resolution

1. Add an instance: `docker compose up -d --scale gateway=3` (Traefik picks it up automatically).
2. Imbalance: deliberately drain an overloaded instance (`docker compose kill -s SIGTERM <container>`) to spread connections (with jitter).
3. Low `nofile`: fix `ulimits` in Compose, redeploy the gateway with the draining procedure.
4. A deliberately slow/abusive client: suspend the account per RB-12 if it is an attack.

### Verification

Connections < 80% of the limit; slow consumers back to baseline.

### After the incident

Update `capacity-and-cost.md` if the actual limit differs from the assumption.

### Recommendations & future extensions

The `ready` health check returns 503 by itself above 90% so that Traefik sends new connections to other instances (already designed; check that it works).

## RB-05: Outbox backlog, consumer errors

Handles `OutboxBacklog` and `ConsumerBacklog` (FM-11, FM-16, FM-17). Audience: the on-call person.

### Symptoms

`chat_outbox_oldest_age_seconds` > 60 s; push, image processing and search are slow; sending messages still works.

### Diagnosis

1. Is the relay running? Worker log `outbox relay acquired lock`; `SELECT pid FROM pg_locks WHERE locktype = 'advisory';`
2. Does Valkey accept writes? (RB-06)
3. Backlog size: `SELECT count(*), min(occurred_at) FROM platform.outbox_events WHERE published_at IS NULL;`
4. If the outbox drains normally but consumers are slow: `XINFO GROUPS events:messaging` (lag, pending); `chat_dlq_size`.

### Resolution

1. Relay dead → restart the worker (`docker compose restart worker`); the standby instance will take the lock.
2. Valkey failing → RB-06; the relay drains by itself when Valkey returns.
3. Consumer failing repeatedly (poison event) → the event goes to the DLQ after 10 attempts; fix the code; replay: `chatcore-cli events replay --dlq <consumer>`.
4. Very large backlog → temporarily increase the relay batch size (`Outbox__BatchSize`).

### Verification

Oldest event age < 5 s; lag of every consumer group back to 0 in ≤ 15 minutes (`QS-018`).

### After the incident

Check that pushes older than 5 minutes were dropped as intended (BR-020); no events lost (compare `outbox_events` with the `processed_events` of important consumers).

### Recommendations & future extensions

The `events` CLI is an M2 story (`events-catalog.md`).

## RB-06: Redis/Valkey unavailable

Handles `RedisUnavailable` (FM-04, FM-13, FM-23). Audience: the on-call person.

### Symptoms

Valkey health check failing; WebSockets cannot be opened (tickets cannot be created/read); typing and presence stop; the rate limiter runs in fallback mode: fail open with an in-memory limit per instance (`OQ-019`).

### Impact

Realtime is lost; **sending and reading messages over REST still works** (`NFR-015`); clients switch to polling every 15 s.

### Diagnosis

1. `docker compose ps valkey`; `docker compose logs --tail 200 valkey` (OOM? corrupted AOF? disk full → RB-10).
2. `valkey-cli -a <pw> INFO memory` and `INFO persistence`.

### Resolution

1. Container stopped → `docker compose up -d valkey`. Corrupted AOF → run `valkey-check-aof --fix` on a copy of the AOF file first, then start.
2. Out of memory (`used_memory` at `maxmemory`; writes answer `OOM command not allowed`) → messages are still stored and events wait in the outbox, but nothing arrives live and nobody can connect. **Sessions that end meanwhile** (sign-out, password change) stay usable over REST until there is room again, or until their access token expires (15 minutes at most), because the list of ended sessions cannot be written but still answers. An open WebSocket of such a session also stays open until there is room again, without that limit of 15 minutes: the event that closes it waits in the outbox, and the gateways cannot check their sessions. STORY-0110 will change both. Trying it in STORY-0316 showed that publishing, consumers and new messages go on by themselves once there is room.
   - Make room at once: `CONFIG SET maxmemory 1gb`, if the host has the memory. It lasts until Valkey restarts.
   - Find the cause: `XLEN events:messaging`, and `XINFO GROUPS events:messaging` for a group with a high `lag` or `pending`. Such a group holds events back for up to 7 days (ADR-0032). If its consumer is broken or off, repair it or switch it on. If it will never be used again: `XGROUP DESTROY events:messaging <group>`; events that all the others have confirmed then go within seconds, as soon as they are older than 24 hours.
   - Otherwise check for long gateway streams (`XLEN rt:gw:*`) and delete those of dead gateways (`DEL rt:gw:<old id>`).
   - When it lasted for more than about 30 s, restart the gateways afterwards: messages that were sent meanwhile are not delivered live later, and clients that are connected find them only with the next message or the next sync (until STORY-0412).
3. Valkey data lost (empty start, or Valkey killed abruptly so that the part of the AOF not yet flushed to disk is lost):
   - Registry, presence and caches rebuild themselves; gateway streams are lost → gateways send `resync_required`, clients catch up by `seq`. **Unpublished** outbox entries are still in PostgreSQL and the relay keeps publishing them.
   - Events that were **published but not yet read by consumers** are gone from `events:*` (FM-23). Record when Valkey died (container log or `uptime_in_seconds`), then **replay the outbox** from that time minus 5 minutes until now (times in UTC): `docker compose --env-file deploy/demo.env --profile demo run --rm worker replay-outbox 2026-12-25T10:00:00Z 2026-12-25T10:20:00Z`. It sets `published_at = NULL` for the events published in that interval, and the relay publishes them again. After a crash of the **host** that runs Valkey and the worker, this is not needed: the relay publishes the last 10 s before the crash again when it starts (ADR-0027; `chat_outbox_replayed_total` rises). A **lost volume** always needs the command, and so does a crash of only the machine of Valkey, because the relay then keeps its lock. Consumers are idempotent by `event.id`, so already processed events are skipped.
   - `replay-outbox` refuses more than **24 hours** at once (ADR-0032), because all of it goes back to Valkey. For a longer time replay it in parts. As the end of the last part use the time at which you began, or the events of the earlier parts are published once more. Before each further part wait until `chat_consumer_lag` of every group is back to 0 (after Valkey was full it can be too high for a while, and `XINFO GROUPS` then shows an empty `lag`; 0 is always right), **and** check `INFO memory`: what is replayed stays on the stream for another 24 hours, also when it is confirmed. A full day at the launch level takes about 145 MB (calculated), so after about two parts there is no more room below the 70% of the alert. Then wait until the earlier parts are 24 hours old.
   - Unprocessed `mark_read`/`ack_delivered` commands in `cmd:receipts` are lost: accepted, the pointers advance again on the next send.

### Verification

Clients reconnect (`chat_ws_connections` recovers in ≤ 60 s, `QS-007`); `resync_required` rises and then returns to 0; the outbox is drained; if the outbox was replayed: `chat_consumer_lag` of every group returns to 0 and there are no new events in the DLQ.

### After the incident

Check the reconciliation tool if testing (0 messages lost).

### Recommendations & future extensions

Reference topology: managed Valkey with a replica and automatic failover.

## RB-07: PostgreSQL unavailable and restore from backup

Handles `PostgresUnavailable` and `BackupStale`; the PITR restore procedure with WAL-G (FM-12, QS-008b). Audience: the on-call person.

### Symptoms

The api/worker `ready` health check fails; all REST operations return 5xx/503; clients keep messages in the queue.

### Impact

SEV1: no sending, no signing in. Acknowledged messages are not lost if the volume is intact.

### Diagnosis

1. `docker compose ps postgres`; `docker compose logs --tail 300 postgres` (disk full? data corruption? OOM?).
2. Is the volume intact? Disk full → RB-10.

### Resolution A: container stopped, volume intact

1. `docker compose up -d postgres`; PostgreSQL recovers from the WAL by itself.
2. Check `SELECT now() - pg_postmaster_start_time();` and the log line "database system is ready".

### Resolution B: volume lost or data corrupted (PITR restore)

1. Stop writes: `docker compose stop api worker gateway`.
2. Choose the restore point (default: the latest possible).
3. Restore the base backup + WAL: `docker compose run --rm postgres-restore wal-g backup-fetch /var/lib/postgresql/data LATEST`, create `recovery.signal` with `restore_command = 'wal-g wal-fetch %f %p'` and `recovery_target_time` if needed.
4. Start `postgres`, wait for recovery to finish, `SELECT pg_is_in_recovery();` = `false`.
5. **Replay data deletions** ([privacy-requests.md §5](../05-security-privacy/privacy-requests.md#5-restore-from-backup)).
6. Identify messages lost within the RPO interval: compare `max(created_at)` of `messages` with the time of the incident; record it in the postmortem.
7. **Increment `data_epoch`** (`UPDATE platform.system_settings SET data_epoch = data_epoch + 1;`): messages within the RPO interval are lost but may still be in clients' IndexedDB, and their `seq` values will be reallocated to new messages. Clients that see the new epoch in `hello_ok` or `/v1/sync/inbox` clear their local store and resync; messages in the send queue are resent with the same `client_msg_id`.
8. Reset Valkey (`FLUSHALL`); start `api`, `worker`, `gateway`.

### Verification

Smoke test (sign in, send through two gateways); `BackupStale` cleared; create a new base backup immediately (`wal-g backup-push`).

### After the incident

A postmortem is mandatory; record the actual RTO/RPO against `NFR-013` (≤ 30 minutes, ≤ 1 minute).

### Recommendations & future extensions

Rehearse Resolution B monthly on a copy (QS-008b).

## RB-08: Receipts and read sync lag

Handles `ReceiptsLag` (`RV-016`, QS-019). Audience: the on-call person.

### Symptoms

"Read" status updates slowly; unread counts differ between devices for > 2 s; `chat_receipts_apply_lag_seconds` > 10 s.

### Impact

SEV4: no data loss (clients resend pointers at the next read), only delay.

### Diagnosis

1. `XLEN cmd:receipts`: a worker deletes what it has applied, so it is close to 0. `XINFO GROUPS cmd:receipts`: pending, lag; is the worker running the consumer group `receipts` (flag `messaging.receipts`)? "Receipts could not be applied" in its log names the reason.
2. Duration of `UPDATE conversation_members` in `pg_stat_statements`; locking against message-sending transactions (hot group)?

### Resolution

1. Worker dead → `docker compose restart worker`.
2. Batches too small/large → adjust `Receipts__BatchSize`, `__BatchWindowMs`.
3. Lock contention with a hot group → RB-01 (lower the conversation rate limit).

### Verification

Lag < 2 s; QS-019 met in the smoke test.

### After the incident

If it recurs: consider write-behind pointers in Valkey (ADR-0010, option C).

## RB-09: Web Push failures or notification storms

Handles `PushFailures` and signs of a notification storm (FM-07). Audience: the on-call person.

### Symptoms

High push error rate (not counting 404/410, which are expired subscriptions); or `KPI-08` (pushes/person/day) rising abnormally.

### Diagnosis

1. `chat_push_sent_total` by `result`: `429` from the push service (too fast)? `401/403` (wrong VAPID key)? timeouts (network)?
2. Is the circuit breaker of a push service open? `chat_push_circuit_open`, and the log "The push service … fails most of the time".
3. Notification storm: which group generates many pushes? `SELECT conversation_id, count(*) FROM notification.pending_pushes WHERE last_push_at > now() - interval '1 minute' GROUP BY 1 ORDER BY 2 DESC LIMIT 10`

### Resolution

1. `429` → temporarily widen the coalescing window (`Push__CoalesceSeconds` from 10 to 30, at most 300; restart the worker).
2. `401/403` → check that the secret `vapid_private_key` matches the public key; if the key must be changed: all subscriptions become invalid and clients resubscribe when the app is opened (RB-11).
3. Storm from one group → check that per-conversation coalescing works (`chat_push_coalesced_total` rising?); if not, it is a code bug → temporarily turn off `notifications.push` (for everybody; there is no flag for large groups). Messages of that time give no push later.

### Verification

Error rate < 5%; each person ≤ 1 push/10 s/conversation (QS-020).

### After the incident

Record the coalescing configuration that was changed; review BR-020.

## RB-10: Host resources (disk, memory)

Handles `HostResources` (FM-21). Audience: the on-call person.

### Symptoms

Disk > 80% or memory > 90% on the demo host; containers OOM-killed; PostgreSQL/Valkey cannot write.

### Diagnosis

1. `df -h`; `docker system df`; `du -sh` of the volumes (`postgres`, `valkey`, `objectstore`, `lgtm`).
2. `docker stats --no-stream` to find containers using a lot of memory.

### Resolution

1. Old images: `docker image prune -a --filter "until=168h"` (does not delete images in use).
2. Container logs: check `logging.options.max-size` in Compose.
3. Telemetry: reduce Loki/Tempo retention in `lgtm`.
4. Load test data: delete data generated by old test rounds (`scripts/loadtest cleanup`).
5. WAL piling up because archiving fails: fix WAL-G (RB-07); do **not** delete WAL files by hand.
6. Memory: set `mem_limit` per service; reduce the number of instances when not load testing.

### Verification

Disk < 70%, memory < 80%.

### After the incident

Update `capacity-and-cost.md` if the host is too small for the demo profile.

## RB-11: Secret rotation

The procedure for rotation, periodic or when a leak is suspected (ADR-0021). Audience: the operator.

### When

On the schedule in [environments-and-config.md §4](./environments-and-config.md#4-secrets); immediately when gitleaks finds something, when a leak is suspected, or when a person with access leaves the project.

### JWT signing keys (no interruption)

Nobody is signed out: refresh tokens do not depend on these keys, and every access token is verified with the key it was signed with. The api reads the keys when it starts, so deploy after every step, all instances.

1. `node scripts/jwt-keys.mjs add <file>`: a new key **alongside** the old one, which only verifies. Deploy.
2. `node scripts/jwt-keys.mjs promote <file>`: the new key signs, the old one only verifies. Deploy.
3. After ≥ 6 minutes (the access token lifetime and the clock tolerance) `node scripts/jwt-keys.mjs prune <file>` removes the old key. Deploy.

`<file>` is the content of the secret `jwt_signing_keys`; the script prints only key IDs. Skipping step 1 makes instances that are not restarted yet refuse the new tokens.

### PostgreSQL/Valkey passwords, object storage keys

1. Create a second set of credentials (new user/key) with the same rights.
2. Update the GitHub Environment `demo`; deploy (new secret files).
3. Verify that every role uses the new credentials (connection logs).
4. Delete the old credentials.

### VAPID keys

Changing them invalidates every push subscription. Do this only after a leak: delete both files `vapid_private_key` and `vapid_public_key`, make a new pair (locally `node scripts/dev-secrets.mjs`), deploy api and worker together, delete `notification.push_subscriptions`. Clients notice the other key when the app is opened and subscribe again without asking.

### When a leak is suspected

Rotate immediately; if it is a JWT signing key: replace the whole set with a single new key (delete the file, then `node scripts/jwt-keys.mjs add <file>`) and deploy, so that forged tokens stop working at once; revoke all sessions (`UPDATE identity.sessions SET revoked_at = now(), revoke_reason = 'expired' WHERE revoked_at IS NULL`) and handle it as a security incident (RB-12).

### Verification

Smoke test; no more authentication errors in the logs.

### Recommendations & future extensions

A rotation reminder schedule in GitHub (periodic issue).

## RB-12: Security incident

Handles `RefreshTokenReuse`, `AuthzDeniedSpike` and any suspected data exposure (TH-01, TH-03, FM-19). Audience: the on-call person.

### Symptoms

Refresh token reuse; one user repeatedly denied access (ID probing); external reports through `SECURITY.md`.

### Immediate actions (data safety first)

1. **Contain:** suspend the suspected attacker's account (`POST /v1/admin/users/{id}/lock`); revoke the victim's sessions.
2. **Preserve evidence:** export the audit log and related logs (by `user_id`, `trace_id`, time range) to separate storage before they expire.
3. **Assess the scope:** what data may have been exposed? (query the audit log, authorization denial logs, file access logs).
4. If the vulnerability is in the code: turn off the feature with its flag or shut down the demo environment (`scripts/demo down`) until it is patched.
5. If keys/secrets leaked: RB-11.

### Classification

Personal data exposed → **SEV1** and the breach notification procedure ([data-inventory-and-retention.md §5](../05-security-privacy/data-inventory-and-retention.md#5-personal-data-breach-notification)). No exposure (blocked as intended) → SEV3, monitor.

### Verification

The vulnerability is patched with a regression test; no more attack signals.

### After the incident

Postmortem; update the threat model; publish an advisory if users were affected.

## RB-13: Starting and stopping the demo environment

The standard procedure for starting/stopping the demo profile (ADR-0023), so that every start is identical and SLOs can be measured within the active window. Audience: the operator.

### Start (`scripts/demo up --version vX.Y.Z [--public]`)

1. Check the host: Docker running; disk < 70%; secret files present.
2. `cosign verify` the version's images.
3. `docker compose --env-file deploy/demo.env --profile demo pull` by digest.
4. Start the data services: `postgres`, `valkey`, `objectstore`; wait until healthy.
5. Migration (`app_migrator`).
6. Start `worker`, `api` ×2, `gateway` ×2, `traefik`, `lgtm`, `mailpit`.
7. `--public`: start `cloudflared`; write down the demo URL.
8. Smoke test (sign in with a test account, send a message through two gateways).
9. Write `demo_window_active = 1` (starts the SLO window); enable Alertmanager.

### Stop (`scripts/demo down`)

1. Stop `cloudflared` (no new users accepted).
2. Send `SIGTERM` to the gateways (60 s draining), then `api`, `worker`.
3. Write `demo_window_active = 0`; push a base backup (`wal-g backup-push`) if the last one is > 12 hours old.
4. Stop the data services; **keep the volumes**.

### Verification

The next start sees all the old data; the SLO dashboard does not count the time the environment was off.

### Recommendations & future extensions

A GitHub Actions `workflow_dispatch` that calls the script over SSH when the host is a free VM.

## RB-14: Migration waiting for a lock or locking a table

Handles `MigrationLockWait` (FM-10). Audience: the person running the deploy.

### Symptoms

The deploy's migration step hangs or fails because of `lock_timeout`; sending messages is slow or fails during the migration.

### Diagnosis

```sql
SELECT a.pid, a.query, l.mode, l.granted, now() - a.query_start AS age
FROM pg_locks l JOIN pg_stat_activity a USING (pid)
WHERE l.relation = 'messaging.messages'::regclass
ORDER BY granted, age DESC;
```

### Resolution

1. A migration failing on `lock_timeout` is **correct behaviour**: the deploy stops, the old code keeps running. Do not raise `lock_timeout` to "force" it through.
2. Find the long transaction holding the lock (e.g. a backfill or analytical query); wait, or cancel it if safe.
3. Rerun the migration outside loaded hours (for the demo: when no load test is running).
4. If the migration causes a long lock despite `lock_timeout` (e.g. it was not set): `pg_cancel_backend(<migration pid>)`; fix the migration per the rules in data-model §7; add a rule to the automated checks.

### Verification

No more lock waits; send p95 normal.

## Recommendations & future extensions

- Rehearse each runbook at least once in the demo environment before G3 (`production-readiness-checklist.md`).

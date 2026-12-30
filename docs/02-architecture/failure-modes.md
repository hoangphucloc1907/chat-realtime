---
title: "Failure modes (lightweight FMEA)"
status: approved
related:
  - ./architecture.md
  - ../01-requirements/quality-attributes.md
  - ../04-decisions/ADR-0005-gateway-pubsub.md
  - ../04-decisions/ADR-0014-transactional-outbox.md
  - ../04-decisions/ADR-0018-client-state-sync.md
  - ../04-decisions/ADR-0020-cicd-release-strategy.md
---

# Failure modes (lightweight FMEA)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Lists the ways the system can fail in real operation, with causes, impact, detection, prevention and recovery. It is the input for alerts, runbooks, chaos tests and the PRR (G3). |
| **Who reads it** | Engineers; the SRE role in design review; authors of `runbooks.md` and `performance-and-chaos-plan.md`. |
| **When to update** | After every incident (postmortem), after every chaos test with a surprising result, and when an infrastructure component is added. |

**Rating scale:**
- **S (severity):** 5 = acknowledged messages lost or data exposed; 4 = many users cannot send/receive; 3 = clear degradation (slow, temporary loss of realtime); 2 = slight degradation; 1 = no user notices.
- **L (likelihood within 1 year of operation):** 3 = high; 2 = medium; 1 = low. All are `ASSUMPTION`.
- The **Verified by** column points to the quality scenario or chaos test that will prove the measure works.

## 1. Eleven mandatory failure modes

| ID | Failure mode | Cause | Impact | S | L | Detection | Prevention | Recovery | Verified by |
|---|---|---|---|---|---|---|---|---|---|
| `FM-01` | **Reconnect storm** (thundering herd) | Gateway deploy; gateway crash; load balancer restart; widespread network flicker | Thousands of WebSocket handshakes, ticket requests and catch-ups at once → API and DB overloaded → errors spread and clients reconnect again | 4 | 3 | Metrics for new connections/second, tickets/second, `429`/`5xx` rate at sync endpoints; alert when new connections > 3 times the baseline for 2 minutes | Client: exponential backoff (1 s → 30 s) with full jitter; draining spreads `reconnect` over 60 s (ADR-0020); separate rate limits for tickets and sync (inbox pages are not cached, ADR-0026); sync prioritises the open conversation and handles the rest in the background | The system stabilises by itself thanks to jitter; if not, temporarily lower the new-connection limit at the load balancer (runbook) | QS-005, QS-009 |
| `FM-02` | **Hot conversation** | A very active group of 500 people; a bot spamming a group | Row lock contention when allocating `seq` → ACK latency rises for that conversation; large fan-out | 3 | 2 | Row lock wait metric per conversation (top N), fan-out queue length; alert when p95 lock wait > 50 ms | Short send transactions (hooks outside the transaction, fan-out after commit); per-conversation rate limit of 60 messages/10 s (`BR-025`); fan-out grouped by gateway; typing disabled for groups > 100 people | Lower the conversation's rate limit through `conversation.settings.rate_limits`; long term: batching or an actor (ADR-0007) | QS-010 |
| `FM-03` | **Slow client** fills the send buffer | Weak mobile network, tab throttled by the browser, faulty client | Gateway memory grows without limit → GC pressure → every client on that gateway slows down, or the gateway runs out of memory | 3 | 3 | Send queue depth per connection (histogram), number of `4008` closes, gateway memory | Bounded send queue (1,000 frames or 1 MiB) with a bounded `Channel`; close with `4008` when full, and cut the connection after 5 s if the client still does not read; `typing` and `presence` are left out above 80%; one connection never blocks the gateway stream read loop | The client reconnects and catches up by `seq`; no messages are lost | QS-011 |
| `FM-04` | **Fire-and-forget Pub/Sub**: a disconnected subscriber loses messages | The gateway briefly loses its Redis/Valkey connection; Redis/Valkey failover | With plain Pub/Sub: the recipient does not see the message until the next one or the next reconnection | 3 | 3 | Metrics for gateway reconnections to Redis/Valkey, stream read lag, number of `resync_required` | **Pub/Sub is not used for events that must be delivered**: use per-gateway Redis Streams and continue reading from the last ID (ADR-0005). Pub/Sub is only for typing/presence | Stream trimmed beyond the limit → the gateway sends `resync_required`; the client detects a `seq` gap → catch-up; FanoutRepair replays missed fan-out | QS-007, QS-004 |
| `FM-05` | **Connection limits**: file descriptors, load balancer and proxy idle timeouts | Low default `ulimit`; a 60 s LB idle timeout shorter than the heartbeat interval; corporate proxies cutting long connections | No more connections accepted; connections cut periodically → continuous reconnection | 3 | 2 | Number of connections versus the configured limit; share of connections living < 2 minutes; `EMFILE` errors in logs | `nofile` ≥ 65,536 for gateway containers; LB idle timeout ≥ 120 s; client ping 25 s, server timeout 60 s; configurable connection limit per gateway, with the health check reporting not ready when nearly full | Add a gateway (QS-006); adjust the LB configuration per the runbook | QS-002 |
| `FM-06` | **Retry storm** when a dependency is slow | Slow DB, slow Redis/Valkey, slow push service; clients and servers all retry | Load multiplies and the dependency cannot recover | 4 | 2 | Ratio of retries to original requests; dependency latency; open circuit breakers | Every external call has a timeout; retries are limited in number, with backoff + jitter, and only for transient errors; circuit breakers for push and email services (Polly); clients respect `Retry-After`; sending is idempotent, so retrying is safe | The circuit breaker gives the dependency time to recover; shed load with feature flags (typing and presence first) | QS-007, chaos test with Toxiproxy (DB latency) |
| `FM-07` | **Notification storm** from a large active group | A group of 500 people, many offline, dozens of messages/second | Thousands of pushes/second; users are annoyed and turn notifications off; push services throttle | 3 | 3 | Metrics for pushes/second, pushes per user per hour (`KPI-08`), `429` errors from push services | Group by conversation: at most 1 push/10 s per conversation per person, later notifications replace earlier ones (`Topic`/tag) (`BR-020`); no push when the user is active or has already read; respect mute; bounded push queue with expiry (messages older than 5 minutes are not pushed) | Drain the queue by expiry; reduce grouping frequency through configuration | QS-020 |
| `FM-08` | **Unread counting** causes N+1 or overloads the DB | `COUNT(*)` for each conversation in the list | The conversation list is slow, and the DB is overloaded during a reconnect storm | 3 | 3 (if done wrong) | Slow queries in `pg_stat_statements`; p95 of the inbox endpoint | Unread = `last_seq − last_read_seq`, O(1), fetched in the same query as the list (ADR-0010, `BR-013`); one query for the whole inbox page, and one for the people of all its 1-1 conversations | — (prevented by design) | QS-005 (measures the inbox endpoint) |
| `FM-09` | **Clock skew** between servers | NTP failure; paused VM | Wrong order if time is relied upon; tokens considered expired too early/late; wrong "last seen" | 2 | 2 | NTP offset metric per VM; alert > 500 ms | Ordering relies only on `seq`/`mod_seq` (ADR-0007); `created_at` and `last_activity_at` come from the DB primary's clock; JWT validation has a 30 s tolerance; client clocks are never used for any decision | Fix NTP; displayed data corrects itself once the clock is adjusted | Unit test with a fake clock |
| `FM-10` | **Migration locks a large table** while the system is running | `ALTER TABLE` needing an `ACCESS EXCLUSIVE` lock; index created without `CONCURRENTLY`; single-statement backfill | All writes to `messages` are blocked → mass send failures | 4 | 2 | Lock wait metric; migration running longer than expected; send error alert | Expand → migrate → contract; `CREATE INDEX CONCURRENTLY`; `lock_timeout = 2s` and `statement_timeout` for migrations; add columns without defaults that rewrite the table; backfill in small batches with pauses; migration review checklist; trial run on staging with large data | The migration fails fast thanks to `lock_timeout` and is retried off-peak; the schema is not rolled back (ADR-0020) | QS-021 |
| `FM-11` | **Outbox backlog** when the event bus has an incident | Redis/Valkey failure; dead relay; consumer failing repeatedly | Push, image processing, search, receipts and FanoutRepair are delayed; the outbox table grows | 3 | 2 | Number of unpublished events, age of the oldest event; alert when age > 60 s; consumer lag per group | Sending does not depend on the event bus (it only writes to the DB); the relay has a standby instance (advisory lock); the outbox has an index for `published_at IS NULL`; consumers have a dead-letter queue | The relay drains the backlog in batches when the bus recovers; tool for replaying from the DLQ; if the table grows too large, temporarily increase the batch size | QS-018 |

## 2. Additional failure modes

| ID | Failure mode | Cause | Impact | S | L | Detection | Prevention | Recovery | Verified by |
|---|---|---|---|---|---|---|---|---|---|
| `FM-12` | PostgreSQL primary failure | Hardware fault, provider maintenance | No sending and no sign-in during failover | 4 | 2 | The API's `ready` health check fails; external probe | Managed with a standby (`OQ-003`); the connection pool reconnects automatically; clients keep messages in the queue and retry | Automatic failover; RPO checked with the reconciliation tool | QS-008 |
| `FM-13` | Redis/Valkey lost completely | Provider incident | Realtime, tickets, rate limiting and presence are lost; sending/reading over REST still works | 3 | 1 | Health check, probe | Managed with a replica; the rate limiter "fails open" with an in-memory limit per instance so that not all users are blocked; clients automatically switch to polling REST every 15 s when the WebSocket cannot be opened | When Redis/Valkey returns: the gateway sends `resync_required` and clients catch up | QS-007 |
| `FM-14` | Object storage unavailable | Provider incident | Files cannot be uploaded/downloaded; text messages are normal | 2 | 1 | Presign/HEAD errors; probe | Separate from the text send path | Messages with files wait; the client retries | Chaos test |
| `FM-15` | Duplicate events sent to clients (repeated fan-out) | FanoutRepair runs for a message already fanned out; the relay republishes | No effect if the client deduplicates correctly | 1 | 3 | Metric for events dropped by clients as duplicates | The client deduplicates by `(conversation_id, seq)`; `mod_seq` for changes | — | Sync engine property tests |
| `FM-16` | Poison event makes a consumer fail repeatedly | Unexpected payload, code bug | The consumer is stuck and that group's backlog grows | 2 | 2 | Number of retries, group lag | Limit of 10 attempts, then move to the DLQ; consumers ignore unknown fields | Fix the code, replay from the DLQ | Integration test |
| `FM-17` | Two outbox relays run at once (split brain) | A lost DB connection releases the advisory lock while the old relay is still running | Events published twice, order shifted | 2 | 1 | Metric for the number of active relays | The advisory lock is tied to the DB session: without a connection, the old relay cannot write `published_at`; consumers are idempotent | — | Chaos test killing the relay's DB connection |
| `FM-18` | Old client version does not understand the new protocol | Tab open for many days | Missing features or display errors | 2 | 3 | Distribution of `client_version` in `hello` | Additive changes, capabilities, `fallback`; `min_client_version` forces a reload (ADR-0016) | Request a reload | Contract test |
| `FM-19` | WebSocket ticket or refresh token leaked | Proxy logs, XSS, infected machine | Session takeover | 5 | 1 | Refresh token reuse detected; sign-in from an unfamiliar location | 30 s single-use ticket; `ticket` masked in logs; rotating refresh; strict CSP; access token only in memory (ADR-0013) | Revoke the session chain, notify the user | QS-013 |
| `FM-20` | TLS certificate expires | Automatic renewal fails | The whole service is unreachable | 4 | 1 | External probe alerts 14 days ahead | The managed load balancer renews certificates automatically | Manual renewal per the runbook | Probe |
| `FM-21` | VM disk full | Container logs not rotated, old images | Containers do not start, deploys fail | 3 | 2 | Disk usage metric; alert > 80% | Log driver with a size limit; old images cleaned up in the deploy script | Clean the disk per the runbook | — |
| `FM-22` | Bug in the client sync engine corrupts state | Programming error | Wrong unread count or missing messages on a device | 3 | 2 | Reconciliation tool in load tests; user reports; clients report unfilled gaps | Property tests; a "resync" button in settings clears the conversation's local store | Resync from the server (source of truth) | QS-003, QS-004 |
| `FM-23` | **Valkey loses written data** (added after the architecture review of 2026-12-19) | Valkey dies suddenly before the AOF is written to disk (`appendfsync everysec`: up to about 1 s); lost volume; the demo profile has no replica | Events already marked `published_at` but not yet read by consumers disappear from `events:*`: Media does not attach files (the cleanup job may delete a valid message's file, `RV-008`), search index entries and pushes are missing; unprocessed commands in `cmd:receipts` are lost. Acknowledged messages are not lost (PostgreSQL is the source of truth and clients catch up by `seq`) | 4 | 1 | `RedisUnavailable` alert; Valkey's `uptime_in_seconds` back to 0; consumer group missing when the worker reconnects | Consumers recreate their group automatically; the outbox is kept for 7 days (ADR-0014); the reference topology uses Valkey with a replica and `WAIT` | Replay the outbox from the time of the loss minus a margin (RB-06); after a crash of the shared host the relay replays the last 10 s by itself when it starts (ADR-0027), so this is needed only for a lost volume; consumers are idempotent by `event.id`, so replaying is safe. Lost receipt commands are accepted; the read pointer advances again at the next `mark_read` | CE-06 |
| `FM-24` | **The browser evicts the client's local store** (added after the frontend architecture review of 2026-12-24) | Safari with cross-site tracking prevention on deletes script-created data after 7 days of browser use without user interaction on the site ([MDN](https://developer.mozilla.org/en-US/docs/Web/API/Storage_API/Storage_quotas_and_eviction_criteria)); any browser may evict best-effort storage under disk pressure | Messages still waiting in `pending_messages` are lost before they reach the server (`FR-050`). Acknowledged messages are not lost; the client only has to sync again | 3 | 1 | At startup the local store is empty although the session is still valid; lost pending messages cannot be detected by the server | Call `navigator.storage.persist()` and treat a refusal as normal (WebKit grants it by heuristics such as being opened as a Home Screen web app); warn the user while messages are still unsent; never present a pending message as sent | Full sync from the server (ADR-0009); lost pending messages cannot be recovered and must be retyped | Manual check on Safari when STORY-0305 is implemented |

## 3. Priority matrix

| | L = 1 | L = 2 | L = 3 |
|---|---|---|---|
| **S = 5** | FM-19 | | |
| **S = 4** | FM-20, FM-23 | FM-06, FM-10, FM-12 | **FM-01** |
| **S = 3** | FM-13, FM-24 | FM-02, FM-05, FM-11, FM-21, FM-22 | **FM-03, FM-04, FM-07, FM-08** |
| **S = 2** | FM-14, FM-17 | FM-09, FM-16 | FM-18 |
| **S = 1** | | | FM-15 |

The cells in bold and all with S ≥ 4 must have an alert linked to a runbook and be verified by a chaos or load test before G3.

## Recommendations & future extensions

1. **Prioritise chaos tests for FM-01, FM-03, FM-04** as soon as M2 exists: these three failure modes are specific to realtime systems and directly verify ADR-0005 and ADR-0020.
2. **Quarterly game day** after launch: rerun a random FMEA scenario on staging and update this table.
3. **Phase 2:** add failure modes for agents (agent–agent loops, slow LLM providers, streams cut midway, budget overruns).

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-019` | When Redis/Valkey is lost completely, does the rate limiter "fail open" (with local limits) or "fail closed"? | FM-13: availability versus spam protection | **Closed at G1:** fail open with an in-memory limit per instance | EM/PO |

---
title: "Load test and chaos test plan"
status: approved
related:
  - ../01-requirements/quality-attributes.md
  - ./test-strategy.md
  - ../02-architecture/failure-modes.md
  - ../06-operations/capacity-and-cost.md
---

# Load test and chaos test plan

## Purpose & audience

| | |
|---|---|
| **What this document covers** | For **every** quality scenario `QS-xxx`: the measure, how to measure it, tools, environment, pass criteria and when it is run. Plus chaos experiments for important failure modes. |
| **Who reads it** | Engineers running tests; the person doing the PRR (G3). |
| **When to update** | After each test round (record the results); when adding a QS. |

## 1. Environment and tools

- **Environment:** the demo profile on a measurable host (ADR-0023), with k6 running **inside the local network**, not through the Tunnel. The `QS-002` stretch target (10,000 connections) may use an hourly VPS.
- **Tools:** k6 (HTTP, WebSocket module) with the shared client protocol library to apply the `seq` rules; Toxiproxy between the application and PostgreSQL/Valkey; `docker kill`/`docker compose restart`; the reconciliation tool (test-strategy §4); the "Load test" dashboard.
- **Data:** a generator of users/conversations following the distribution in `quality-attributes.md §1`.
- **Schedule:** M2 for the first time (early detection), M4 officially (G3 evidence), a shortened 5-minute version nightly.

**Running the load tests** (STORY-1202). They need Docker and an environment that nobody else uses; give it a `COMPOSE_PROJECT_NAME` and ports of its own. They do not run on a PR, because they take minutes and measure the machine as well.

| Command | What it measures |
|---|---|
| `node tests/Load/load.mjs start` | Builds and starts the environment: two `api`, two gateways, one worker, metrics every 5 s, 2 GB for Valkey instead of 512 MB, because a series of runs fills that |
| `node tests/Load/load.mjs run --seconds 1800` | `QS-001`, `QS-002` and `QS-019` together: 1,000 connections, 100 messages/second, 100 people with two devices |
| `node tests/Load/load.mjs run --hot --seconds 300` | `QS-010`: the same and a group of 500 people with 20 messages/second |
| `node tests/Load/load.mjs run --slow same --seconds 90`, and with `--all-read` for the comparison | `QS-011` under the load of `QS-001`: 50 further devices that hardly read |
| `node tests/Load/load.mjs run --slow own --seconds 90`, and with `--all-read` | `QS-011` with different content for every slow device |

- **The load** follows `quality-attributes.md` §1. People and conversations are made on the first run and used by the later ones. The devices behave like the web client: they say that the page is visible, ping every 25 s, have the people of their 1-1s on screen, tell once a second what has arrived, and show messages by the same function (`web/src/sync/core/messages.ts`).
- **After each run** the tool reconciles what every device has shown with what the database has, and compares the times of the clients with the histograms of the servers.
- **A run does not count** when the generator was too slow to be believed: it left messages out, did not reach the wanted rate, or 1% of its timers were more than 50 ms late. Then its own delay would be in every time. Exit code 1 says so. A goal that is missed is a result and no error.
- **Reports:** [2027-01-01](./reports/2027-01-01-m2-load.md).

## 2. Scenarios by QS

| QS | Type | How it is measured | Load / stimulus | Pass criteria | Run at |
|---|---|---|---|---|---|
| `QS-001` Latency | Load | `chat_delivery_latency_seconds`, `http.server.request.duration` of sending messages; client-side k6 figures | 1,000 connections (2 gateways), 100 messages/second, 30 minutes, standard conversation distribution | Send-to-receive p95 < 300 ms, p99 < 800 ms; ACK p95 < 150 ms; errors < 0.1%; clean reconciliation | M2, M4, nightly (5 minutes) |
| `QS-002` Concurrent connections | Load | `chat_ws_connections`, gateway CPU/memory | Ramp up to 1,000 connections held for 30 minutes; stretch 10,000 | 1,000: QS-001 met, gateway CPU < 50%; stretch: no connection errors, memory/connection ≤ 64 KiB (`NFR-006`) | M2, M4 |
| `QS-003` Durability during failures | Chaos | Reconciliation tool | (a) `docker kill` one `api` every 30 s under QS-001 load for 10 minutes; (b) Toxiproxy cuts PostgreSQL connections for 10 s | 0 acknowledged messages lost, 0 duplicates, 0 out of order | M2, M4 |
| `QS-004` Gateway crash | Chaos | Reconnection time (k6), reconciliation | `docker kill -s KILL` one gateway under load | ≥ 99% of clients reconnect in ≤ 30 s; clean reconciliation; remaining gateway CPU < 80% | M2, M4 |
| `QS-005` Reconnect storm | Chaos | New connections/second, API 5xx, stabilisation time | Restart Traefik (cuts 1,000 connections at once) | 100% reconnected in ≤ 60 s; 5xx < 1%; no manual intervention | M2, M4 |
| `QS-006` Add a gateway | Operation | Time from the command to accepting connections | `docker compose up --scale gateway=3` under load | ≤ 5 minutes, no other configuration changes; messages delivered correctly through 3 gateways | M2 |
| `QS-007` Redis/Valkey restart | Chaos | Realtime recovery time; ACKs during the failure; reconciliation | `docker compose restart valkey` under load | REST still ACKs; realtime recovers in ≤ 60 s; 0 messages lost | M2, M4 |
| `QS-008b` Restore from backup | DR drill | RTO, RPO, reconciliation | Delete the PostgreSQL volume after 10 minutes of load; restore with WAL-G (RB-07) | RTO ≤ 30 minutes; RPO ≤ 1 minute; reconciliation lists exactly the messages lost within the RPO; clients resync thanks to `data_epoch` | M4 |
| `QS-009` Deploy with draining | Chaos | "Failed" messages on clients, new connections/second | Deploy a new version of every role under load (ci-cd §4) | 0 user-visible failed messages; new connections/second ≤ 3× baseline | M2, M4 |
| `QS-010` Hot conversation | Load | Latency per conversation; `chat_seq_lock_wait_seconds` | A group of 500 people, 20 messages/second into the group for 5 minutes + QS-001 background load | Hot group p95 < 500 ms; other conversations still < 300 ms; no `seq` allocation timeouts; lock wait p95 < 50 ms | M2, M4 |
| `QS-011` Slow clients | Load | Gateway memory, `chat_ws_slow_consumer_total`, latency of normal clients | 50 clients that stop reading their sockets + QS-001 load, and once more with different content for every slow client (`--own-rate`), because QS-001 alone hardly fills a queue. Not with k6, which always reads: [slow-clients.mjs](../../tests/Load/slow-clients.mjs) | Gateway memory grows ≤ 20%; slow clients are closed with `4008` and then sync by themselves; p95 of normal clients unchanged | M2, M4 |
| `QS-012` IDOR | Security | Negative authorization test suite; alert | Call every endpoint/frame with other people's IDs | 0 data exposed; the `AuthzDeniedSpike` alert fires at > 20 times/5 minutes | Every PR; M4 |
| `QS-013` Stolen token | Security | Integration test | Use a rotated refresh token | 100% detected, session revoked, audited | Every PR |
| `QS-014` Session revocation | Integration | Time from `DELETE /v1/me/sessions/{id}` to `401` and close `4003` | Two test devices | ≤ 5 s | Every PR (realtime integration) |
| `QS-015` Add a message type | Code change | `git diff` of the PR adding the sample message type | PR adding a new `system.*` at M1 and a sample `poll` at M4 | 0 lines changed in the send/store/fan-out pipeline; old clients show the fallback; ≤ 2 days | M1, M4 |
| `QS-016` Replace the event bus | Code change | `IEventBus` contract tests with a second adapter | Experimental NATS JetStream adapter (spike) | 0 domain/application changes; contract tests pass | After M4 (optional spike, STORY-1210) |
| `QS-017` Screen reader | Accessibility | axe-core; manual checklist with NVDA/VoiceOver | Journeys UJ-01, UJ-02 | 0 serious/critical errors; checklist passes | M3, M4 |
| `QS-018` Event bus interruption | Chaos | Outbox age, alerts, consumer lag, lost events | Toxiproxy blocks worker → Valkey (relay path only) for 15 minutes under load | Alert in ≤ 5 minutes; sending still meets its target; 0 events lost; drained in ≤ 15 minutes | M2, M4 |
| `QS-019` Multi-device sync | Small load | Time from `mark_read` on A to `read_marker` on B | 100 users, 2 connections each, within QS-001 load | p95 ≤ 2 s | M2, M4 |
| `QS-020` Notification storm | Load | Pushes per person per conversation; push queue delay | A group of 500 people, 400 offline with fake push subscriptions (fake endpoint on the test environment's allowlist), 20 messages/second for 5 minutes | ≤ 1 push/10 s per person for the group; queue delay ≤ 60 s | M3, M4 |
| `QS-021` Large table migration | Load + migration | Lock waits, p95 of sending during the migration | `messages` with 50 million rows (generator, `STORY-1205`); migration adding a column + a `CONCURRENTLY` index under QS-001 load | No lock > 1 s; send-to-receive p95 < 300 ms | M4 |
| `QS-022` Cost | Check | Invoices, quota tables | One month with demos and load tests | 0 USD; quotas < 80% | Monthly |

**`QS-011`, scaled down (STORY-0407, 2026-12-30):** measured on the development machine (AMD Ryzen 7 PRO 7840HS, 32 GB, everything on one machine), so these are no staging numbers. Two gateways, 50 normal clients, 50 clients that pause reading, runs of 60 to 120 s; the comparison has the same 100 clients and all of them read. Memory is that of both gateways together (processes and socket buffers).

| Load | Memory, all read → 50 slow | p95 of the normal clients | Result |
|---|---|---|---|
| All in one group, 50 messages/s of 4 KB, 3 pairs | median 120–121 → 126–132 MiB (+4 to +9%) | 14–19 → 14–19 ms | Within the limits |
| Every slow client in a group of its own, 5 messages/s of 12 KB each, 2 pairs | median 97–99 → 155–170 MiB (+57 to +76%) | 152 → 160 ms | **Memory above the limit** |
| The same bytes at half the rate for 120 s | peak 126 → 180–188 MiB (+43 to +49%) | 143 → 147–193 ms | **Memory above the limit** |

The gateways closed connections as slow 88 to 100 times per run in one group, but only 15 to 22 times with groups of their own, so there not every slow client reached its limit. No client missed a message in the end. Frames for several clients of a gateway are in its memory once, so queues with the same content cost little; 50 queues with different content can take 50 MiB, and the buffers before them come on top, which is much for gateways that use 50 MiB each. The queues stay bounded, but the highest possible use was not measured.

**Decision (EM/PO, 2026-12-30):** the limits stay at 1,000 frames and 1 MiB, and the 20% of `QS-011` stay as they are. `QS-011` counts as not met until STORY-1202 has measured it with 1,000 connections under both loads of the table in this section: `QS-001`, and different content for every slow client.

**Measured on 2027-01-01 with 1,000 connections** ([report](./reports/2027-01-01-m2-load.md)): met under the load of `QS-001` (+1 to 4%, where no queue fills), **missed with different content** (+34 to +37% in four of six runs). That was 1.1 to 1.2 MiB for each slow client in these four runs, and less in the others.

**Decision (EM/PO, 2027-01-01):** the goal of `QS-011` is now at most 2 MiB for each slow client instead of 20%. 20% of about 160 MiB are 32 MiB, but 50 queues may take 50 MiB on purpose, so the old goal and the design could not both hold. **The goal changed, not the system.** By the new goal `QS-011` is met with the measurements above. A limit for each client is none for all of them together: that comes with STORY-0410.

**DoD of this document:** every `QS` from `QS-001` to `QS-022` (including the variant `QS-008b`) has a row in the table above with a measure and a measurement method. `QS-008` (failover with a standby) applies only to the reference topology and is not run in Phase 1.

**Many live messages in the web client (STORY-0409, 2026-12-31):** measured on the same development machine, in front of the real servers, with Chromium. 10 people write 1,000 messages into one group at about 200 per second. Time from the arrival of the last frame until the page shows it, median (smallest to largest) of 5 runs; the last row is one single message:

| Page | One change of the store per frame | Waiting frames together |
|---|---|---|
| Conversation open, at the end | not within 45 s; everything stored after 38.4 s (15.2–40.6) | 0.39 s (0.37–0.48) |
| Conversation open, reader further up | 39.7 s (38.8–41.0) | 0.30 s (0.24–0.35) |
| Another conversation open | 0.87 s (0.05–0.93) | 0.07 s (0.05–0.07) |
| Only the list | 0.42 s (0.06–0.49) | 0.07 s (0.01–0.08) |
| One message, conversation open | 36 ms (29–76) | 37 ms (32–46) |

Typing beside it took at most 56 ms before and 40 ms after until the page had answered; no task was longer than 50 ms. The goal of 3 s and 200 ms stays an `ASSUMPTION`: no requirement names one. The test in `web/e2e/many-messages.e2e.ts` allows 15 s, five times the goal, for busy machines.

## 3. Additional chaos experiments

| ID | Failure mode | Stimulus | Expected result |
|---|---|---|---|
| `CE-01` | FM-17 | Cut the DB connection of the worker holding the relay advisory lock | The second relay instance takes over; events may be duplicated but not lost |
| `CE-02` | FM-16 | Put an event with a payload that violates the schema on the stream | The consumer moves it to the DLQ after 10 attempts; other events keep flowing |
| `CE-03` | FM-06 | Toxiproxy adds 2 s of latency to PostgreSQL | Timeouts, circuit breaker; no retry storm; recovery when removed |
| `CE-04` | FM-04 | Cut the gateway stream `MAXLEN` to a very small value + pause the gateway | The gateway detects the trimmed stream and sends `resync_required`; clients sync correctly |
| `CE-05` | FM-09 | Skew the api container clock by +5 minutes | Ordering unchanged; JWTs still valid within the tolerance or clearly rejected |
| `CE-06` | FM-23 | Under message-sending load: `docker kill -s KILL valkey`, with a variant that deletes the Valkey volume; restart, then replay the outbox from the kill time minus 5 minutes (RB-06) | Consumers recreate their groups; every event in the outbox for that interval is processed by every consumer (event reconciliation: compare `id` in the outbox with each consumer's `processed_events`); 0 acknowledged messages lost. Run in STORY-0302's integration tests, repeated in the official M4 round |

## 4. Report template

Each round: version, host configuration, time, load, result per criterion (pass/fail), dashboard screenshots, reconciliation results, issues and resulting stories. Stored in `docs/07-quality/reports/YYYY-MM-DD-<round>.md`.

## Recommendations & future extensions

- Move the shortened versions of QS-004 and QS-009 to nightly once they are stable.

---
title: "RFC-0001: chat-core design (Phase 1, CORE messaging)"
status: historical
related:
  - ../00-product/prd.md
  - ../01-requirements/srs.md
  - ../01-requirements/quality-attributes.md
  - ./architecture.md
  - ./extensibility.md
  - ./failure-modes.md
  - ./design-review-log.md
---

# RFC-0001: chat-core design (Phase 1, CORE messaging)

> **Historical record.** Kept as written and no longer updated. Current design: [architecture.md](./architecture.md) and the [ADRs](../04-decisions/).

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Presents the whole Phase 1 design in one document for review at gate G1. It summarises and links to detailed documents and does not repeat the ADR comparison tables. |
| **Who reads it** | EM/PO (approves G1); reviewers in the 5 roles. |
| **When to update** | Never; record later research and reviews in ADRs or PRs. |

The template follows design doc practice (Google) and RFCs (Rust, Kubernetes KEP): context, goals and non-goals, design, alternatives considered, crosscutting concerns, implementation plan, open questions.

---

## 1. Context

chat-core is a realtime 1-1 and group messaging platform, web first, running on multiple servers ([PRD](../00-product/prd.md)). It is a portfolio project that simulates a company process: one engineer and a minimal budget, but with production standards and all control gates. Phase 2 will bring AI agents into conversations as full members; Phase 1 must leave the extension points in place so that Phase 2 does not rewrite the core.

The three hardest problems of Phase 1:
1. **Correctness when distributed:** messages are not lost, not duplicated and in order, even when clients lose the network, servers crash or the broker disconnects.
2. **Realtime across multiple gateways:** the sender and the recipient are on different gateways; deploys do not cause a reconnect storm.
3. **Open without being complicated:** enough extension points for Phase 2, yet still buildable and operable by one person.

## 2. Goals and non-goals

### 2.1. Goals

| Goal | Measure |
|---|---|
| All 38 Must FRs ([SRS](../01-requirements/srs.md)) | Every Must FR has a diagram, story and test (steps 6–9) |
| Send-to-receive latency p95 < 300 ms | QS-001 |
| 0 messages lost after ACK, 0 duplicates, 0 ordering errors | QS-003, QS-004, reconciliation tool |
| Availability 99.9%/month | SLO (step 7) |
| 1,000 concurrent connections, 100 messages/second, ×10 headroom on connections | QS-002 |
| Add message types, consumers and adapters without modifying the core | QS-015, QS-016, Phase 2 checklist |
| ASVS L2, session revocation ≤ 5 s | NFR-020, QS-014 |

### 2.2. Non-goals

AI agents; E2EE; voice/video calls; federation; native mobile; multi-tenancy and SSO; semantic search; multi-region; groups > 500 people; one-way broadcast channels. Each has an extension path in [extensibility.md §6](./extensibility.md#6-extension-paths-for-out-of-scope-items).

## 3. Design overview

```mermaid
flowchart LR
    C["Web SPA<br/>IndexedDB + sync engine"]
    LB["Load balancer"]
    API["api<br/>REST, writes data,<br/>fan-out after commit"]
    GW["gateway ×N<br/>WebSocket, no DB"]
    WK["worker<br/>outbox relay, consumers"]
    PG[("PostgreSQL<br/>source of truth")]
    RS[("Redis/Valkey<br/>Streams, Pub/Sub,<br/>registry, cache")]
    S3[("Object storage")]

    C -- "REST: send, edit, sync" --> LB --> API
    C <-- "WSS: events down;<br/>receipts, typing up" --> LB
    LB --> GW
    API -- "transaction: seq + message + outbox" --> PG
    API -- "XADD to the gateway's stream" --> RS
    GW -- "XREAD its own stream" --> RS
    WK -- "outbox → events:*" --> RS
    WK --> PG
    C -- "presigned POST/GET" --> S3
```

**The core idea in three sentences:**
1. The client **writes over REST** (the HTTP response is the ACK, returned only after commit) and **receives over WebSocket**.
2. Every message gets a **contiguous per-conversation `seq`**, allocated in the same transaction that stores it; every transport may lose or duplicate, because the client uses `seq` to deduplicate and catch up.
3. Every important change writes an **event to the outbox** in the same transaction; every durable side effect (push, image processing, search, later AI) is an event consumer.

Detailed architecture: [architecture.md](./architecture.md).

## 4. Details of the main decisions

| # | Topic | Decision | Why (short) | ADR |
|---|---|---|---|---|
| 1 | Structure | Modular monolith, one .NET image, three roles `api`/`gateway`/`worker`; Conversation merged into Messaging | Operated by 1 person; the gateway scales separately; the `seq` + membership invariant needs one transaction | 0002 |
| 2 | Language | .NET 10 LTS, contract-first to generate client types | EM/PO decision; good WebSocket performance | 0003 |
| 3 | Protocol | Plain WebSocket, own envelope, capabilities; writes over REST; **not sticky** | Control over versioning, draining and backpressure; the gateway needs no DB | 0004 |
| 4 | Fan-out | Per-gateway Redis Streams; Pub/Sub only for typing/presence | No events lost when a gateway disconnects briefly; no extra infrastructure | 0005 |
| 5 | Storage | Managed PostgreSQL, key `(conversation_id, seq)`; partition at > 200 million rows | Transactions for `seq` + outbox; one store | 0006 |
| 6 | Ordering | UUIDv7 for IDs; `seq` and `mod_seq` allocated by locking the conversation row in the transaction | No gaps; no dependence on clocks | 0007 |
| 7 | Delivery | At-least-once + `client_msg_id`, ACK after commit | A verifiable promise | 0008 |
| 8 | Sync | Compare conversation heads, then catch up by `seq`/`mod_seq`, limited to 1,000 messages | Correct without a per-user change stream | 0009 |
| 9 | Receipts | Per-member pointers, written by a batching worker; O(1) unread count | Writes are not proportional to messages × members | 0010 |
| 10 | Presence | Heartbeat + TTL; subscriptions by who is on screen; 1 change/10 s | Traffic proportional to the people being viewed | 0011 |
| 11 | Files | Presigned POST (size limit in storage), magic bytes check, image processing in the worker, separate domain | The API carries no bandwidth; prevents MIME spoofing and XSS | 0012 |
| 12 | Authentication | 5-minute JWT in memory + rotating refresh in a cookie; revocation through a set in Redis/Valkey; single-use WebSocket ticket | Revocation ≤ 5 s; no tokens in URLs | 0013 |
| 13 | Events | Outbox + in-house relay → Redis Streams, CloudEvents 1.0 | No lost events; no dependency on libraries with changing licences | 0014 |
| 14 | Message content | Type registry, content blocks, mandatory `fallback`, `status` with a lifecycle | Message types are added without modifying the core; old clients do not break | 0015 |
| 15 | Versioning | `/v1`, `chatcore.v1`, capabilities, additive changes only, ≥ 6 months for old versions | Old clients, mobile and agents keep working | 0016 |
| 16 | Observability | OpenTelemetry + self-hosted Prometheus/Loki/Tempo/Grafana | Predictable cost; telemetry stays in the same region | 0017 |
| 17 | Client | React + Vite; IndexedDB + in-house sync engine; one tab holds the connection | Fast reopening; one place responsible for correctness | 0018 |
| 18 | Infrastructure | 2 Docker Compose VMs; managed PostgreSQL, Valkey, storage and LB | Cheap, HA at the application tier, ready for K8s | 0019 |
| 19 | Release | Build once, sign the image; blue-green API, rolling + draining with jitter for the gateway | No reconnect storm; fast rollback | 0020 |
| 20 | Secrets | GitHub Environments → read-only files on the VM; rotation with `kid` | No cost; least privilege per role | 0021 |
| 21 | Data | Account deletion: 30-day grace period, anonymisation; backups expire in ≤ 35 days | Does not break other people's history; the right to deletion is verifiable | 0022 |
| 22 | Actual operation (G1) | One Docker Compose host started on demand, Cloudflare Tunnel, WAL-G to outside the host; cost ~0 | EM/PO decision on budget and running mode; keeps parity with the reference topology | 0023 |

### 4.1. The send flow (hot path)

| Step | Where | In the transaction? | Notes |
|---|---|---|---|
| 1. Authentication, rate limits (user, conversation) | api | No | Redis/Valkey |
| 2. `before_persist`: schema, size, blocking, files, `fallback` | api | No | ≤ 50 ms p95 |
| 3. Lock the conversation row, check membership and window, allocate `seq` | PostgreSQL | Yes | |
| 4. Insert the message; advance the sender's `last_read_seq`; write the outbox | PostgreSQL | Yes | |
| 5. Commit → return `201` (ACK) | api | — | |
| 6. `after_persist`: registry lookup, `before_deliver`, `XADD` per gateway | api | No | Best-effort; FanoutRepair fixes anything missed |
| 7. The gateway reads its stream and pushes frames to devices | gateway | — | Bounded send queue |
| 8. The relay brings events to consumers (push, images, search, analytics) | worker | — | Not on the realtime path |

### 4.2. The delivery promise

> An acknowledged message is stored durably, has a unique `seq` in its conversation, and will reach every device of every member with read access at least once; the client displays each message exactly once, in `seq` order. ([ADR-0008](../04-decisions/ADR-0008-delivery-semantics.md))

## 5. Alternatives considered at system level

| Alternative | Why not chosen |
|---|---|
| Microservices from the start | Operating and distribution costs too early for 1 person; wrong boundaries are expensive (ADR-0002) |
| SignalR | Hard to control the envelope, versioning and capabilities; cross-platform clients depend on its library (ADR-0004) |
| Sending messages over WebSocket | The gateway would need DB access or RPC; loses REST's existing idempotency, rate limiting and Problem Details (ADR-0004) |
| Redis Pub/Sub for fan-out | Loses messages when a subscriber drops (ADR-0005, FM-04) |
| Kafka/NATS from the start | Adds an infrastructure system before it is needed; a migration path exists behind the port (ADR-0005, 0014) |
| ScyllaDB for messages | No transactions, which `seq` + outbox need; the minimum cluster is expensive (ADR-0006) |
| Ordering by time | Not contiguous, depends on clocks (ADR-0007) |
| Kubernetes from the start | Heavy to operate for 1 person; ready to migrate (ADR-0019) |

## 6. Crosscutting concerns

### 6.1. Security

- **Authentication:** short-lived JWT, rotating refresh with reuse detection, single-use WebSocket ticket, MFA for administrators (ADR-0013).
- **Authorization:** all access to conversation data goes through `IMembershipQuery` with the `seq` window; no permission returns `404`; negative authorization tests for every endpoint and frame (`NFR-021`, QS-012).
- **Input:** JSON Schema at the boundary; size limits for bodies, frames and files; displayed through text nodes; strict CSP (ADR-0015).
- **Files:** size enforced in storage, real type by magic bytes, metadata removed, separate domain, `Content-Disposition: attachment` (ADR-0012).
- **Abuse:** three-tier rate limits, blocking, limited reports (`BR-023`, `BR-025`).
- **Supply chain:** SBOM, scanning, image signing, provenance (ADR-0020).
- The full STRIDE threat model comes in step 7.

### 6.2. Privacy

- No message content or tokens in logs/traces (`NFR-030`), with additional filtering in the Collector.
- EXIF/GPS is removed from images before others see them.
- Data export ≤ 48 hours; account deletion with a grace period, anonymisation, and backups expiring in ≤ 35 days (ADR-0022).
- Each module implements `IPersonalDataHandler`, so a new module cannot be left out of the deletion process.
- Lightweight DPIA and data inventory in step 7; the legal question is `OQ-017`.

### 6.3. Reliability

> **Note after G1:** sections 6.3 and 6.4 describe the reference topology at the time of review (2 VMs, managed services, interim budget of 150 USD). G1 fixed a near-zero budget: the system actually runs on the single-host demo profile ([ADR-0023](../04-decisions/ADR-0023-demo-on-demand-deployment.md)); the current list of failure modes is in [failure-modes.md](./failure-modes.md).

- No single point of failure at the application tier (2 VMs); data on managed services with a standby/replica.
- Graceful degradation: if Redis/Valkey or the event bus fails, REST can still send and read (`NFR-015`).
- 22 failure modes with detection, prevention and recovery ([failure-modes.md](./failure-modes.md)).
- Deploys with draining and jitter; expand → contract migrations; rollback by redeploying the old digest.

### 6.4. Cost

- Constraint: budget `OQ-013` (interim ≤ 150 USD/month for production, ≤ 50 USD/month for staging, `ASSUMPTION`).
- Largest expected items: PostgreSQL with a standby (especially if synchronous), managed Redis/Valkey with a replica, 3 VMs (2 application, 1 observability), load balancer.
- Levers for reducing cost when needed: merge the observability VM into an application VM on staging; turn staging off outside working hours; Grafana Cloud instead of the observability VM (ADR-0017); one application VM if a lower SLO is acceptable (`OQ-004`).
- The cost model per 1,000 MAU is in `capacity-and-cost.md` (step 7).

### 6.5. Observability

- OpenTelemetry for traces across REST → DB → outbox → consumer and WebSocket (traceparent in the envelope).
- Key metrics: send-to-receive latency, ACK, conversation row lock wait, send queue depth, gateway stream length, outbox age, number of connections, new connections/second, `resync_required`.
- An external synthetic probe measures the real send-and-receive journey.
- SLOs, error budgets and alerts linked to runbooks in step 7.

## 7. Implementation and rollout plan

Range estimates are in `roadmap-and-milestones.md` (step 8).

| Milestone | Contents | Risks verified early |
|---|---|---|
| **M0 Foundation** | Repo, CI/CD, environments, architecture tests, contract-first; **walking skeleton**: one message travels A → API → PostgreSQL → Redis Streams → another gateway → B | ADR-0004, 0005, 0008 on the real path |
| **M1 Core messaging** | Accounts, 1-1, groups, history, ACK, `seq`, outbox; message reconciliation tool | ADR-0007, 0014; QS-015 in code |
| **M2 Reliability & scale-out** | Multiple gateways, reconnection, multi-device, receipts, presence, draining; first load test | QS-001, 004, 005, 009, 011 |
| **M3 Media, notifications, trust & safety** | Files, Web Push, blocking, reports, administration, data export/deletion | QS-020; deletion flow |
| **M4 Production readiness** | Full observability, official load/chaos tests, security review, PRR (G3) → closed beta | All QS |

Rollout: internal → alpha (synthetic load) → closed beta (G3) → public demo (G4), as in PRD section 10. New features after launch go behind a feature flag.

## 8. Decisions at G1 (2026-11-17)

The EM/PO approved G1. Questions closed:

| ID | Question | Decision | Consequence |
|---|---|---|---|
| `OQ-003`, `OQ-013` | PostgreSQL with a synchronous replica? Budget? | **Near-zero budget, free options preferred** | New ADR-0023: single-host demo profile; ADR-0019 becomes the reference topology; `NFR-010`, `011`, `013`, `070` adjusted |
| `OQ-004` | Does production run 24/7? | **No; only when needed for demos/learning** | SLOs are measured within the active window |
| `OQ-006` | SignalR or plain WebSocket? | Plain WebSocket + writes over REST (as recommended) | ADR-0004 |
| `OQ-011` | MFA for whom? | Administrators only (as recommended) | BR-027 |
| `OQ-012` | Does a person removed from a group keep the history? | Yes (as recommended) | BR-008 |
| `OQ-014` | Drop sticky sessions? | Drop (as recommended) | ADR-0004 |
| `OQ-019` | Rate limiter when Redis/Valkey is lost? | Fail open with local limits (as recommended) | FM-13 |

All ADRs 0001–0022 moved to `accepted`; ADR-0023 was added and `accepted`. For questions still open, see the index in [docs/README.md §8](../README.md#8-open-questions-index).

## Recommendations & future extensions

1. **Approve G1 in two layers:** approve the overall architecture and the 18 ADRs that are hard to reverse (0002–0016, 0018, 0019, 0022) now; the 4 ADRs on process and operations (0001, 0017, 0020, 0021) can be adjusted after choosing a provider (`OQ-016`) without affecting the design.
2. **Choose the cloud provider before M0**, because it determines `OQ-003` and the real cost.
3. Extension paths after Phase 1 and Phase 2 are in [extensibility.md](./extensibility.md).

## Open questions

See section 8. The index of all open questions is in [docs/README.md](../README.md#8-open-questions-index).

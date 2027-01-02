---
title: "chat-core architecture (arc42 + C4)"
status: approved
related:
  - ./rfc-0001-chat-core-design.md
  - ./extensibility.md
  - ./failure-modes.md
  - ../01-requirements/srs.md
  - ../01-requirements/quality-attributes.md
  - ../04-decisions/
---

# chat-core architecture (arc42 + C4)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Describes the system architecture following the 12 sections of arc42, with C4 diagrams (Context, Container, Component for Messaging and Gateway, Deployment). It is the architecture reference; the rationale of each decision is in the ADRs. |
| **Who reads it** | Implementing engineers; design reviewers; operators. |
| **When to update** | When an ADR is accepted or superseded; when a module, role or infrastructure dependency is added. |

**How the standards are applied:** arc42 is the table of contents, so that no viewpoint is missed; C4 provides the four diagram levels; each view answers the concerns of a stakeholder group in the spirit of ISO/IEC/IEEE 42010 (table in section 1.3). Diagrams are written as Mermaid `flowchart` rather than Mermaid's experimental C4 syntax so that they render reliably on GitHub.

---

## 1. Introduction and goals

### 1.1. Requirements summary

A realtime 1-1 and group messaging platform (≤ 500 people), web first, running on multiple servers. Functional scope: 55 FRs in [srs.md](../01-requirements/srs.md). Phase 2 adds AI agents as conversation members without rewriting the core.

### 1.2. Top quality goals

| Priority | Goal | Scenarios |
|---|---|---|
| 1 | **Message durability and correctness:** 0 lost after ACK, no duplicates, correct order | QS-003, QS-004 |
| 2 | **Low latency:** send-to-receive p95 < 300 ms | QS-001, QS-010 |
| 3 | **Extensible by adding:** message types, consumers, adapters | QS-015, QS-016 |
| 4 | **Operable by 1 person:** few components, self-healing, fully observable | QS-005, QS-007, QS-009 |
| 5 | **Security and privacy:** ASVS L2, no IDOR, session revocation ≤ 5 s | QS-012 – QS-014 |

### 1.3. Stakeholders

| Stakeholder | Concerns | Views that answer them |
|---|---|---|
| EM/PO | Scope, cost, risk, schedule | 1, 2, 11; RFC-0001 |
| Engineers | Modules, contracts, flows | 4, 5, 6, 8 |
| SRE (same person) | Deployment, observability, recovery | 7, 8, 10; failure-modes |
| Security | Trust boundaries, sensitive data | 3, 8; threat-model (step 7) |
| Portfolio reviewers | Rationale of decisions | 4, 9 |
| Phase 2 developers | Extension points | [extensibility.md](./extensibility.md) |

---

## 2. Constraints

The full list is in [srs.md](../01-requirements/srs.md), section 4. The constraints with the greatest effect on the architecture:

| Constraint | Architectural consequence |
|---|---|
| CON-001 one engineer | Modular monolith, managed data services, few infrastructure systems (ADR-0002, 0019) |
| CON-002 .NET | ASP.NET Core, contract-first to share types with the client (ADR-0003) |
| CON-004 minimal budget | Redis/Valkey serves as pub/sub, event bus and cache (ADR-0005, 0014) |
| CON-005 one region | No multi-region consistency needed; multi-region is an extension path |
| CON-007 ID and contract standards | UUIDv7, RFC 3339, OpenAPI 3.1, AsyncAPI 3, RFC 9457 |
| CON-008 architecture open for Phase 2 | Ports & adapters, outbox, type registry, hook pipeline, `member_type` |
| CON-009 no E2EE | The server reads content: search, moderation and agents are possible |

---

## 3. Context and scope

### 3.1. C4 level 1: System Context

```mermaid
flowchart TB
    user["👤 User<br/>(PER-01, 02, 03)<br/>Web browser"]
    admin["👤 Platform administrator<br/>(PER-04)"]
    system["chat-core<br/>Realtime messaging platform"]
    push["Browser Web Push<br/>services<br/>(FCM, Mozilla, Apple)"]
    email["Transactional<br/>email service"]
    future["Phase 2: AI agents,<br/>LLM providers, webhooks"]

    user -- "HTTPS (REST), WSS" --> system
    admin -- "HTTPS, own host (ADR-0033), MFA" --> system
    system -- "Web Push (VAPID, RFC 8030/8291)" --> push
    push -- "Notifications" --> user
    system -- "SMTP/API" --> email
    email -- "Verification, password reset" --> user
    system -. "Events, API (not built yet)" .-> future

    classDef sys fill:#1168bd,color:#fff,stroke:#0b4884
    classDef ext fill:#999,color:#fff,stroke:#666
    classDef person fill:#08427b,color:#fff,stroke:#052e56
    class system sys
    class push,email,future ext
    class user,admin person
```

### 3.2. External interfaces

| Partner | Protocol | Outgoing data | Notes |
|---|---|---|---|
| Browser | HTTPS REST `api.<domain>`, WSS `rt.<domain>`, files through `files.<domain>` (storage domain) | All data the user is allowed to see | Main trust boundary |
| Web Push services | HTTPS, VAPID, payload encrypted per RFC 8291 | Payload encrypted for the browser; the push service cannot read the content | Port `PushProvider` |
| Email service | API or SMTP | Email address, links with tokens | Port `EmailSender`; SMTP, to Mailpit in `local` and `demo` |
| Pwned Passwords | HTTPS (range API) | First 5 characters of the SHA-1 hash of a new password | Port `BreachedPasswordCheck`; without an answer nobody can set a password (`503`) |
| Object storage | S3 API | User files | Port `ObjectStorage` |

---

## 4. Solution strategy

| Goal | Strategy | ADR |
|---|---|---|
| Message correctness | Contiguous `seq` allocated in the transaction; at-least-once + `client_msg_id`; ACK after commit; the client deduplicates and catches up by `seq` | 0007, 0008, 0009 |
| Low latency | Send over REST, push down over WebSocket; fan-out right after commit through per-gateway Redis Streams; synchronous hooks run outside the transaction | 0004, 0005 |
| No loss when pub/sub fails | Durable per-gateway streams instead of Pub/Sub; `seq` as the final safety net; missed fan-out repaired from the outbox | 0005, 0014 |
| Extending by adding | Modular monolith with ports & adapters; outbox + CloudEvents; type registry; hook pipeline | 0002, 0014, 0015 |
| Operated by 1 person | One image, three roles; managed data services; observability with OTel | 0002, 0017, 0019 |
| Security | Short-lived JWT + rotating refresh; single-use WebSocket tickets; membership checks everywhere; files through presigned URLs on a separate domain | 0012, 0013 |
| Uninterrupted deploys | Blue-green for the API, rolling with draining and jitter for the gateway; expand → contract migrations | 0020 |

**Three principles that guide every detailed design:**
1. **PostgreSQL is the source of truth; everything else is a rebuildable copy.** Redis/Valkey, gateway streams, caches, search indexes and the client's local store can all be derived from PostgreSQL.
2. **Correctness comes from `seq`, not from the transport.** Every realtime channel may lose, duplicate or delay; clients and consumers correct this with `seq` and idempotency.
3. **The core does not know its consumers.** The core writes events to the outbox; whoever needs them subscribes.

---

## 5. Building block view

### 5.1. C4 level 2: Container

```mermaid
flowchart TB
    browser["Web SPA<br/>React, TypeScript, IndexedDB<br/>Service Worker"]

    subgraph edge["Edge"]
        cdn["CDN + Object storage<br/>(static SPA)"]
        lb["Managed load balancer<br/>TLS, least-connections"]
    end

    subgraph app["chat-core (one .NET 10 image, three roles)"]
        api["api<br/>REST /v1, all modules<br/>Fan-out after commit"]
        gw["gateway<br/>WebSocket, routing to devices<br/>No DB access"]
        worker["worker<br/>Outbox relay, consumers,<br/>scheduled jobs"]
    end

    pg[("Managed PostgreSQL<br/>Source of truth<br/>one schema per module")]
    redis[("Managed Redis/Valkey<br/>Tickets, registry, cache,<br/>Streams, Pub/Sub, rate limits")]
    s3[("Object storage<br/>uploads, media, exports")]
    obs["Observability stack<br/>OTel Collector, Prometheus,<br/>Loki, Tempo, Grafana"]
    pushsvc["Web Push services"]
    mail["Email service"]

    browser --> cdn
    browser -- "HTTPS REST" --> lb
    browser -- "WSS" --> lb
    browser -- "presigned POST/GET" --> s3
    lb -- "api.*" --> api
    lb -- "rt.*" --> gw
    api -- "SQL (transactions)" --> pg
    api -- "XADD rt:gw:*, cache, tickets" --> redis
    api -- "presign, HEAD" --> s3
    gw -- "XREAD rt:gw:{id}, Pub/Sub, tickets, registry" --> redis
    gw -- "XADD cmd:receipts" --> redis
    worker -- "outbox, receipts, jobs" --> pg
    worker -- "XADD/XREADGROUP events:*" --> redis
    worker -- "image processing" --> s3
    worker -- "Web Push" --> pushsvc
    worker -- "email" --> mail
    api -. "OTLP" .-> obs
    gw -. "OTLP" .-> obs
    worker -. "OTLP" .-> obs
```

### 5.2. Modules (bounded contexts)

The detailed rationale is in [ADR-0002](../04-decisions/ADR-0002-modular-monolith.md).

| Module | Responsibility | Data owned (schema) | Main public interfaces | Events published (examples) | Runs in role |
|---|---|---|---|---|---|
| Identity | Registration, sign-in, sessions, devices, profile, coordination of data export/deletion | `identity`: users, credentials, sessions, devices | `IUserDirectory`, `ISessionValidator`, `IHiddenPeople` | `user.registered`, `user.deleted`, `session.revoked` | api, worker |
| Messaging | Conversations, members, roles, messages, `seq`, reactions, receipts, sync | `messaging`: conversations, conversation_members, messages, reactions | `IMembershipQuery`, `IConversationHeads`, `IMessageTypeRegistry` | `message.created`, `message.edited`, `message.recalled`, `member.added`, `member.removed` | api, worker |
| Realtime Gateway | Holds WebSocket connections, validates tickets, delivers events to devices, transient signals, draining | None in PostgreSQL; registry in Redis/Valkey | Streams `rt:gw:{id}` (in), `cmd:receipts` (out) | — | gateway |
| Presence | Online, last seen, presence subscriptions, typing | `presence`: last_seen; TTL keys in Redis/Valkey | `IPresenceConnections`, `IPresenceViewers`, `IPageActivity`, `IPresenceQuery` | `presence.changed` (transient, not through the outbox) | gateway, worker |
| Media | Upload requests, real type checks, image processing, download permissions | `media`: attachments | `IAttachmentQuery` | `attachment.uploaded`, `attachment.ready`, `attachment.rejected`, `attachment.unavailable` | api, worker |
| Notification | Push subscriptions, deciding whether to push, grouping, sending | `notification`: push_subscriptions, notification_state | — | — | api, worker |
| Trust & Safety | Blocking, reports, account suspension, admin tools | `trust`: blocks, reports | `IBlockQuery` | `user.blocked`, `report.created`, `user.locked` | api, worker |
| Analytics | Product metrics (`KPI-01`) from domain events | `analytics`: conversation_senders | — | — | worker |
| Search (Could) | Message search index and queries | `search`: message_index | `ISearchQuery` | — | api, worker |
| Platform | Outbox, event bus, hook pipeline, audit log, feature flags, rate limiting, idempotency | `platform`: outbox_events, processed_events, audit_logs, idempotency_keys | `IOutboxWriter`, `IAuditLog`, `IFeatureFlags`, `IRateLimiter` | — | all roles |

**Workspace:** every business table has `workspace_id`; Phase 1 uses one default workspace (`extensibility.md`).

### 5.3. C4 level 3: Messaging components

```mermaid
flowchart TB
    subgraph messaging["Messaging module (api + worker roles)"]
        ep["REST endpoints<br/>conversations, members,<br/>messages, sync, receipts"]
        app_svc["Application services<br/>SendMessage, EditMessage, RecallMessage,<br/>AddMember, RemoveMember, ChangeRole,<br/>SyncInbox, SyncConversation"]
        hooks["Hook pipeline<br/>before_persist, after_persist,<br/>before_deliver"]
        registry["Message type registry<br/>handler + JSON Schema + fallback"]
        domain["Domain<br/>Conversation aggregate:<br/>members, roles, seq, mod_seq,<br/>read window"]
        store["Repositories<br/>(port MessageStore,<br/>PostgreSQL adapter)"]
        fanout["FanoutPublisher<br/>(port RealtimeFanout,<br/>Redis Streams adapter)"]
        memcache["MembershipCache<br/>(members in Redis/Valkey)"]
        receipts["ReceiptApplier (worker)<br/>batches cmd:receipts"]
        repair["FanoutRepair (worker)<br/>message.created consumer"]
    end
    outbox["Platform: IOutboxWriter"]
    other["Other modules through Contracts:<br/>IBlockQuery, IAttachmentQuery,<br/>IUserDirectory"]

    ep --> app_svc
    app_svc --> hooks
    hooks --> registry
    app_svc --> domain
    app_svc --> store
    app_svc --> outbox
    app_svc --> fanout
    app_svc --> other
    domain --> store
    fanout --> memcache
    receipts --> store
    receipts --> fanout
    repair --> fanout
```

**The send path in Messaging** (detailed sequence diagram in section 6):
1. The endpoint checks the token, rate limits and idempotency.
2. `before_persist` hooks (outside the transaction): schema check through the type registry, size limits, blocking (`IBlockQuery`), files (`IAttachmentQuery`), `fallback` generation.
3. Transaction: lock the conversation row (obtaining the new `seq` and `membership_version`) → check membership and window → insert the message → update the sender's `last_read_seq` → write the outbox → commit.
4. Return the ACK; in parallel, `after_persist` hooks: get the member list from the cache **only if `membership_version` matches** (otherwise reread from PostgreSQL) → `before_deliver` (filter recipients) → `FanoutPublisher`.

### 5.4. C4 level 3: Realtime Gateway components

```mermaid
flowchart TB
    subgraph gateway["gateway role"]
        acceptor["ConnectionAcceptor<br/>checks Origin, consumes the ticket (GETDEL),<br/>limits connections"]
        codec["ProtocolCodec<br/>envelope v1, hello/capabilities,<br/>frame size limits"]
        conn["Connection<br/>read loop, write loop,<br/>bounded send queue (Channel)"]
        local["LocalConnectionRegistry<br/>user/device → connection in the process"]
        route["RouteRegistry<br/>device → gateway in Redis/Valkey,<br/>refreshed by heartbeat"]
        inbox["GatewayInboxConsumer<br/>XREAD rt:gw:{id} from the last ID,<br/>detects a trimmed stream → resync_required"]
        dispatch["Dispatcher<br/>delivers events to target devices"]
        ephem["EphemeralHub<br/>typing, presence over Pub/Sub,<br/>subscription rights, frequency limits"]
        cmd["CommandForwarder<br/>ack_delivered, mark_read → cmd:receipts"]
        hb["HeartbeatMonitor<br/>ping 25 s, timeout 60 s"]
        drain["DrainController<br/>SIGTERM → not ready → reconnect with jitter<br/>→ close 1012"]
        control["ControlListener<br/>session.revoked, member.removed,<br/>user.locked → close/cut subscriptions"]
    end

    acceptor --> codec --> conn
    conn --> local
    conn --> route
    inbox --> dispatch --> local
    conn --> ephem
    conn --> cmd
    hb --> conn
    drain --> conn
    control --> local
```

**Backpressure:** each connection has a send queue bounded at 1,000 frames or 1 MiB (`ASSUMPTION`). When it is full, the connection is closed as a slow consumer (`4008`, or without a close frame when the client does not read again within 5 s); the client reconnects and catches up by `seq`. One slow client can never grow memory without limit (QS-011); a limit for all queues of a gateway together comes with STORY-0410.

---

## 6. Runtime view

These are the three key scenarios. The full set of 13 flow diagrams is in `message-flows.md` (step 6).

### 6.1. Sending a 1-1 message when the recipient is on another gateway

```mermaid
sequenceDiagram
    autonumber
    participant A as Client A
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant G2 as gateway-2
    participant B as Client B

    A->>A: Generate client_msg_id, store in the IndexedDB queue
    A->>API: POST /v1/conversations/{id}/messages
    API->>API: Auth, rate limit, before_persist (schema, blocking)
    API->>PG: BEGIN; UPDATE conversations SET last_seq=last_seq+1 RETURNING
    API->>PG: Check membership; INSERT message (seq); INSERT outbox; COMMIT
    API-->>A: 201 {id, seq} (ACK)
    A->>A: Remove from the queue, show "sent"
    API->>R: Get members (cache), look up registry → device B on gateway-2
    API->>R: XADD rt:gw:gateway-2 {message, targets}
    G2->>R: XREAD BLOCK rt:gw:gateway-2
    G2->>B: frame message.new {seq}
    B->>B: Deduplicate, check for seq gaps, display
    B->>G2: ack_delivered {conversation_id, seq}
    G2->>R: XADD cmd:receipts
```

### 6.2. Retry after a lost ACK

```mermaid
sequenceDiagram
    autonumber
    participant A as Client A
    participant API as api
    participant PG as PostgreSQL

    A->>API: POST message (client_msg_id = X)
    API->>PG: Store, COMMIT (seq = 42)
    API--xA: Response lost (network drop)
    A->>A: Timeout 10 s, backoff + jitter
    A->>API: POST message (client_msg_id = X), 2nd attempt
    API->>PG: INSERT violates UNIQUE(conversation_id, sender_id, client_msg_id)
    API->>PG: SELECT the stored message
    API-->>A: 200 {id, seq = 42} (no second fan-out)
```

### 6.3. Reconnection and catch-up

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant LB as Load balancer
    participant API as api
    participant G as gateway (any)

    C->>C: Connection lost; backoff with jitter (1 s → 30 s)
    C->>API: POST /v1/realtime/tickets
    API-->>C: ticket (30 s, single use)
    C->>LB: WSS /v1?ticket=…
    LB->>G: Forward to the gateway with the fewest connections
    G-->>C: hello_ok (capabilities)
    Note over C,G: From here on new events are pushed down;<br/>the client buffers them until catch-up is done
    C->>API: GET /v1/sync/inbox (pages 1…n)
    API-->>C: Conversation heads: last_seq, last_mod_seq, read pointers
    loop Each conversation that differs (the open one first)
        C->>API: GET …/messages?after_seq=… (≤ 1,000 messages)
        C->>API: GET …/changes?after_mod_seq=…
    end
    C->>C: Apply the catch-up, then the buffered events (deduplicate by seq)
```

---

## 7. Deployment view (C4 Deployment)

```mermaid
flowchart TB
    subgraph internet["Internet"]
        browser["Browser"]
        probe["External synthetic probe"]
    end

    subgraph region["Singapore or Vietnam region (OQ-016)"]
        cdn["CDN + SPA bucket"]
        lb["Managed load balancer<br/>api.*, rt.*; idle timeout ≥ 120 s"]

        subgraph vm1["VM app-1 (Docker Compose, local Traefik)"]
            api1["api"]
            gw1["gateway"]
            wk1["worker"]
        end
        subgraph vm2["VM app-2 (Docker Compose, local Traefik)"]
            api2["api"]
            gw2["gateway"]
            wk2["worker"]
        end

        pg[("Managed PostgreSQL<br/>primary + standby")]
        redis[("Managed Redis/Valkey<br/>primary + replica")]
        s3[("Object storage<br/>uploads, media, exports, backups")]

        subgraph vmobs["VM obs"]
            otel["OTel Collector"]
            lgtm["Prometheus, Loki,<br/>Tempo, Grafana, Alertmanager"]
        end
    end

    subgraph offsite["Another zone"]
        bkp[("Logical backup bucket<br/>daily")]
    end

    gh["GitHub Actions + GHCR"]

    browser --> cdn
    browser --> lb
    browser --> s3
    probe --> lb
    lb --> api1 & api2
    lb --> gw1 & gw2
    api1 & api2 & wk1 & wk2 --> pg
    api1 & api2 & gw1 & gw2 & wk1 & wk2 --> redis
    api1 & api2 & wk1 & wk2 --> s3
    api1 & gw1 & wk1 & api2 & gw2 & wk2 -.-> otel --> lgtm
    pg -. "daily pg_dump (worker)" .-> bkp
    gh -- "deploy (SSH), signed image" --> vm1 & vm2
```

The diagram above is the **reference topology** (ADR-0019). By the G1 decision, Phase 1 actually runs on the **demo profile** ([ADR-0023](../04-decisions/ADR-0023-demo-on-demand-deployment.md)): one Docker Compose host started on demand, with the same image and configuration.

```mermaid
flowchart LR
    browser["Browser"] -- "HTTPS (public demo)" --> cf["Cloudflare Tunnel"]
    k6["k6 (local network)"] --> tr
    subgraph host["Demo host (personal machine or free VM), Docker Compose"]
        cf --> tr["Traefik"]
        tr --> api["api ×2"]
        tr --> gw["gateway ×2"]
        wk["worker"]
        pg[("PostgreSQL + WAL-G")]
        vk[("Valkey (AOF)")]
        os[("Object storage")]
        lgtm["otel-lgtm"]
        mp["Mailpit"]
    end
    pg -. "WAL + base backup" .-> bk[("Backup target outside the host")]
```

| Environment | Differences |
|---|---|
| Local | Compose profile `local`; the application can run outside a container for debugging; 2 gateways |
| CI | Testcontainers for PostgreSQL, Valkey, object storage; Toxiproxy for network fault tests |
| Demo (staging + presentation) | Compose profile `demo` as in the diagram above; signed image from GHCR |
| Reference | The first diagram of this section; used only when there are real users |

Configuration details are in `environments-and-config.md` (step 7).

---

## 8. Crosscutting concepts

| Concept | Convention | Details |
|---|---|---|
| **Identifiers and time** | UUIDv7 generated on the server; `client_msg_id` generated by the client; time in RFC 3339 UTC; business ordering only by `seq`/`mod_seq` | ADR-0007 |
| **Authorization** | All access to conversation data goes through `IMembershipQuery` with the window `joined_at_seq < seq ≤ left_at_seq`; no permission returns `404`; negative authorization tests for every endpoint and frame | SRS §1, BR-008 |
| **Idempotency** | Sending messages: `client_msg_id`. Other REST calls: `Idempotency-Key` header, table `idempotency_keys` for 24 hours. Consumers: `processed_events` by `event.id` | ADR-0008, 0014 |
| **Errors** | REST: RFC 9457 with a stable `type` URI; WebSocket: `error` frame and close codes `4xxx`; no stack traces exposed | `api-guidelines.md` |
| **Pagination** | By cursor (`seq` or an encoded sort key), no `OFFSET`; `limit` at most 100 | Prompt §7.9 |
| **Rate limiting** | Three tiers: IP at the load balancer/application; user and conversation in Redis/Valkey (token bucket in a Lua script); frames per connection in the gateway | BR-025 |
| **Feature flags** | Port `FeatureFlags`, default adapter internal configuration (Microsoft.FeatureManagement); every new feature has a flag | Prompt §8.7 |
| **Configuration** | 12-Factor: environment variables for configuration, files for secrets | ADR-0021 |
| **Observability** | OpenTelemetry: W3C traces through HTTP, the WebSocket envelope and CloudEvents; JSON logs; RED/USE metrics per role | ADR-0017 |
| **Input security** | JSON Schema checks at the boundary; body and frame size limits; display only through text nodes; strict CSP | ADR-0015 |
| **Outgoing requests** | The server only calls known destinations: Web Push endpoints must be on the allowed host list; webhooks (Phase 2) block internal addresses. Never call arbitrary user-supplied URLs (prevents SSRF) | FR-080, extensibility §2.4 |
| **Audit** | `IAuditLog.WriteAsync` in the same transaction as the sensitive action; the table is append-only. `AuditDetails` takes only IDs, numbers, flags and enum members, so an entry cannot contain a password, token or message | FR-095 |
| **Personal data** | Each module implements `IPersonalDataHandler` (export, delete) | ADR-0022 |
| **Migration** | Forward-only SQL scripts, expand → migrate → contract, `CREATE INDEX CONCURRENTLY`, `lock_timeout` | ADR-0020 |
| **Testing** | Pyramid: domain unit → integration (Testcontainers) → contract → e2e (Playwright) → load (k6) → chaos (Toxiproxy) | `test-strategy.md` |
| **i18n** | Display strings go through translations; the server returns stable error codes that the client translates | FR-110 |

---

## 9. Architecture decisions

| ADR | Decision | Status |
|---|---|---|
| [0001](../04-decisions/ADR-0001-record-architecture-decisions.md) | Record decisions as MADR in the repo | accepted |
| [0002](../04-decisions/ADR-0002-modular-monolith.md) | Modular monolith, one image, three roles; Conversation merged into Messaging | accepted |
| [0003](../04-decisions/ADR-0003-backend-language-framework.md) | .NET 10 LTS, ASP.NET Core Minimal API | accepted |
| [0004](../04-decisions/ADR-0004-realtime-protocol.md) | Plain WebSocket + own envelope; writes over REST; not sticky | accepted |
| [0005](../04-decisions/ADR-0005-gateway-pubsub.md) | Per-gateway Redis Streams for fan-out; Pub/Sub for transient signals | accepted |
| [0006](../04-decisions/ADR-0006-message-storage.md) | Managed PostgreSQL; hash partitioning by `conversation_id` when needed | accepted |
| [0007](../04-decisions/ADR-0007-ids-and-ordering.md) | UUIDv7; per-conversation `seq` and `mod_seq` allocated in the transaction | accepted |
| [0008](../04-decisions/ADR-0008-delivery-semantics.md) | At-least-once + idempotent; ACK after commit | accepted |
| [0009](../04-decisions/ADR-0009-reconnect-multidevice-sync.md) | Compare conversation heads, then catch up by `seq`/`mod_seq`, with limits | accepted |
| [0010](../04-decisions/ADR-0010-receipts-read-pointers.md) | Per-member receipt pointers, written by a batching worker | accepted |
| [0011](../04-decisions/ADR-0011-presence.md) | Presence by heartbeat + TTL + subscriptions by visibility | accepted |
| [0012](../04-decisions/ADR-0012-file-storage.md) | S3-compatible object storage, presigned POST, magic bytes check | accepted |
| [0013](../04-decisions/ADR-0013-authentication-sessions.md) | 5-minute JWT + rotating refresh; single-use WebSocket ticket (grace for a replaced refresh token: [0030](../04-decisions/ADR-0030-refresh-token-grace.md)) | accepted |
| [0014](../04-decisions/ADR-0014-transactional-outbox.md) | Outbox + in-house relay → Redis Streams, CloudEvents | accepted |
| [0015](../04-decisions/ADR-0015-message-content-model.md) | Type registry, content blocks, mandatory `fallback`, `status` lifecycle | accepted |
| [0016](../04-decisions/ADR-0016-protocol-api-versioning.md) | Major versions + additive changes + capabilities | accepted |
| [0017](../04-decisions/ADR-0017-observability-stack.md) | OTel + self-hosted LGTM | accepted |
| [0018](../04-decisions/ADR-0018-client-state-sync.md) | React + Vite; IndexedDB + in-house sync engine; one tab holds the connection | accepted |
| [0019](../04-decisions/ADR-0019-hosting-platform.md) | 2 VMs + Docker Compose, managed data services | accepted |
| [0020](../04-decisions/ADR-0020-cicd-release-strategy.md) | GitHub Actions; blue-green API, rolling + draining gateway | accepted |
| [0021](../04-decisions/ADR-0021-secrets-management.md) | GitHub Environments → read-only secret files; rotation with `kid` | accepted |
| [0022](../04-decisions/ADR-0022-data-retention-deletion.md) | Grace period + anonymisation; backups expire naturally | accepted |
| [0023](../04-decisions/ADR-0023-demo-on-demand-deployment.md) | On-demand demo profile at near-zero cost (G1 decision) | accepted |

All ADRs 0001–0023 were `accepted` at G1 (2026-11-17).

---

## 10. Quality requirements

Quality tree; details and measures in [quality-attributes.md](../01-requirements/quality-attributes.md).

```mermaid
flowchart LR
    Q["chat-core quality"]
    Q --> R["Reliability"]
    Q --> P["Performance"]
    Q --> S["Security"]
    Q --> M["Maintainability"]
    Q --> F["Flexibility"]
    Q --> I["Interaction capability"]
    R --> R1["QS-003 durability during failures"]
    R --> R2["QS-004 gateway crash"]
    R --> R3["QS-005 reconnect storm"]
    R --> R4["QS-007 Redis restart"]
    R --> R5["QS-009 deploy draining"]
    R --> R6["QS-018 event bus interruption"]
    P --> P1["QS-001 latency"]
    P --> P2["QS-002 concurrent connections"]
    P --> P3["QS-010 hot conversation"]
    P --> P4["QS-011 slow client"]
    S --> S1["QS-012 IDOR"]
    S --> S2["QS-013 stolen token"]
    S --> S3["QS-014 session revocation"]
    M --> M1["QS-015 add a message type"]
    M --> M2["QS-016 replace the event bus"]
    F --> F1["QS-006 add a gateway"]
    I --> I1["QS-017 screen reader"]
```

---

## 11. Risks and technical debt

### 11.1. Technical risks

IDs continue from `RISK-001`–`008` in the PRD; the full risk register is in `risks.md` (step 8).

| ID | Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|---|
| `RISK-009` | Redis/Valkey is a critical dependency of realtime, tickets and rate limiting | Medium | High | Managed with a replica; REST can still send/read when it fails (`NFR-015`); `seq` repairs any loss; QS-007 |
| `RISK-010` | The conversation row lock becomes a bottleneck for hot conversations | Low at launch | Medium | Short transactions; hooks outside the transaction; lock wait metric; QS-010; batching/actor path (ADR-0007) |
| `RISK-011` | Subtle bugs in the client sync engine (duplicates, gaps, wrong order) | Medium | High | Property tests; reconciliation tool in load/chaos tests |
| `RISK-012` | In-house code for draining, heartbeat and the outbox relay | Medium | Medium | Integration tests with Toxiproxy; QS-004, QS-009, QS-018 |
| `RISK-013` | Low-cost providers only offer an asynchronous PostgreSQL replica | Medium | Medium | Explicit decision in `OQ-003`; record the real RPO in the SLO |
| `RISK-014` | .NET dependency licences change (already happened with MediatR and MassTransit; ImageSharp has its own licence) | Medium | Low | Prefer Microsoft libraries and MIT/Apache licences; check licences in CI |

### 11.2. Technical debt accepted on purpose

| Debt | Why accepted | When to repay |
|---|---|---|
| Fan-out looks up the registry by user instead of routing by conversation | Simple, sufficient for groups ≤ 500 | Condition in ADR-0005 |
| `messages` is not partitioned | Below the threshold at launch | > 200 million rows (ADR-0006) |
| `NoopScanner` instead of malware scanning | Cost; images are reprocessed, other files are downloaded as attachments | `OQ-015` |
| The unread count includes system and recalled messages | Keeps the calculation O(1) | When users give feedback (ADR-0010) |

### 11.3. Scaling path

| Level | Expected bottleneck | Next step |
|---|---|---|
| 10,000 MAU | None | Current architecture |
| ~100,000 MAU | Connections per gateway; DB read load | Add gateway VMs; read replica for history; connection pooler |
| ~1,000,000 MAU | DB writes, Redis/Valkey throughput, size of `messages` | Partition `messages`; Redis/Valkey cluster or NATS JetStream for fan-out; separate gateway service; Kubernetes |
| > 1,000,000 MAU | A single PostgreSQL primary | `MessageStore` on ScyllaDB; `seq` allocated by a per-conversation actor; multi-region |

---

## 12. Glossary

Use the shared glossary in [docs/README.md](../README.md#7-glossary). Additional terms from this document:

| Term | Meaning |
|---|---|
| Role (process) | How the same image is run: `api`, `gateway`, `worker` |
| `mod_seq` | Per-conversation change sequence number, incremented on edits, recalls and reaction changes |
| Gateway stream | Redis Stream `rt:gw:{gateway_id}` holding events to be delivered to devices on that gateway |
| Routing registry | Device → gateway mapping in Redis/Valkey |
| Ticket | Single-use code, valid for 30 s, for opening the WebSocket |
| Draining | The process in which a gateway stops accepting connections and gradually moves clients to another instance before shutting down |
| Tombstone | The row of a recalled message, which keeps its `seq` but has no content |

## Recommendations & future extensions

1. **The M0 walking skeleton should follow exactly the path of section 6.1**, including two gateways and Redis Streams, to verify the hardest decision (ADR-0005) early.
2. **Write architecture tests before module code** so that the boundary rules apply from the first commit.
3. Extension paths for each out-of-scope item (AI agents, E2EE, WebRTC, federation, mobile, multi-tenancy, vector search, multi-region) are in [extensibility.md](./extensibility.md).

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-003` | PostgreSQL with a synchronous replica? | NFR-011, RISK-013 | Yes | EM/PO, G1 |
| `OQ-014` | Drop sticky sessions? | Load balancer configuration | Drop | EM/PO, G1 |
| `OQ-016` | Cloud provider and region | All of section 7 | Singapore | EM/PO, before M0 |

---
title: "Extensibility: ports, adapters, extension points and extension paths"
status: approved
related:
  - ./architecture.md
  - ../04-decisions/ADR-0002-modular-monolith.md
  - ../04-decisions/ADR-0014-transactional-outbox.md
  - ../04-decisions/ADR-0015-message-content-model.md
  - ../04-decisions/ADR-0016-protocol-api-versioning.md
---

# Extensibility: ports, adapters, extension points and extension paths

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Demonstrates that the architecture is not closed: lists every port and adapter and every extension point with its interface and constraints; gives step-by-step guides for common extensions; proves each line of the Phase 2 readiness checklist; describes extension paths for every out-of-scope item. |
| **Who reads it** | Engineers adding features; Phase 2 developers (PER-05); Staff Engineers during review. |
| **When to update** | When a port, adapter or extension point is added; when an extension path is carried out. |

Principle: **extend by adding** (adapters, handlers, message types, consumers), without modifying the core. "Core" here means: the send pipeline, `seq` allocation, message storage, fan-out, sync and authentication.

---

## 1. Catalogue of ports and adapters

Every infrastructure dependency sits behind a port. Each port has a **shared contract test suite**: every adapter must pass the same tests before use.

| Port | Module | Responsibility | Default adapter | Replacement adapters when scaling | ADR |
|---|---|---|---|---|---|
| `MessageStore` | Messaging | Store and read messages by `(conversation_id, seq)`, allocate `seq` | PostgreSQL | Partitioned PostgreSQL; ScyllaDB for messages + a `seq` allocation service | 0006, 0007 |
| `EventBus` | Platform | Publish and subscribe to domain events (at-least-once, consumer groups) | Redis Streams | NATS JetStream; Kafka | 0014 |
| `OutboxWriter` | Platform | Write events in the transaction | PostgreSQL table | — (tied to the primary DB) | 0014 |
| `RealtimeFanout` / `GatewayInbox` | Messaging / Gateway | Bring events to the gateway holding the target device | Per-gateway Redis Streams | NATS JetStream (subject per gateway or conversation) | 0005 |
| `EphemeralBus` | Gateway, Presence | Transient signals (typing, presence) | Redis Pub/Sub | NATS core | 0011 |
| `ConnectionRegistry` | Gateway | Device → gateway | Redis/Valkey | NATS KV; separate registry service | 0005 |
| `PresenceStore` | Presence | Online state by TTL | Redis/Valkey TTL | — | 0011 |
| `ActivityStore` | Presence | On which devices the page was visible lately (`BR-020`) | Redis/Valkey, one time per device | — | 0004 |
| `ObjectStorage` | Media | Presign, read, delete objects | S3-compatible (Garage locally) | AWS S3; GCS (through the S3 compatibility layer) | 0012, 0024 |
| `MalwareScanner` | Media | Scan files | `NoopScanner` | ClamAV; a provider's scanning service | 0012 |
| `ImageProcessor` | Media | Safe decoding, metadata removal, thumbnails | NetVips (libvips) in a process of its own, `ChatCore.ImageProcessor` | Managed image processing service | 0012 |
| `PushProvider` | Notification | Send notifications to devices | Web Push (VAPID) | FCM; APNs | — |
| `EmailSender` | Identity | Send transactional email | SMTP (Mailpit locally) | An email provider's API | — |
| `IdentityProvider` | Identity | Authenticate users | Local credentials | OIDC; enterprise SSO (SAML through a broker) | 0013 |
| `PasswordHasher` | Identity | Hash passwords | Argon2id (NSec, libsodium) | — | 0013 |
| `BreachedPasswordCheck` | Identity | Check for breached passwords | k-anonymity API (Pwned Passwords) | Local list | 0013 |
| `SearchIndex` | Search | Index and query | PostgreSQL full-text (`unaccent`) | OpenSearch; Meilisearch; vector index (pgvector) | — |
| `FeatureFlags` | Platform | Turn features on/off by audience | Internal configuration (Microsoft.FeatureManagement) | An OpenFeature-compatible provider | — |
| `RateLimiter` | Platform | Distributed token bucket | Redis/Valkey + Lua | Rate limiting in a dedicated API gateway | — |
| `SecretSource` | Platform | Read secrets | Files (key-per-file) | Cloud secret manager; Vault | 0021 |
| `AIProvider` (Phase 2) | Agents | Call models and tools | — | LLM APIs; decision models; MCP tools | — |

**Rules for adapters (MUST):**
1. Domain and application code only reference ports (`*.Contracts` or `*.Application.Ports`), not infrastructure SDKs. Checked by architecture tests (`NFR-040`).
2. Adapters are selected by configuration at startup, not with `if` in business code.
3. A new adapter passes the port's contract tests, and has metrics and traces following the shared conventions.

---

## 2. Extension points

### 2.1. Type registry for message types

| | |
|---|---|
| **Purpose** | Add message types (polls, action cards, agent messages) without modifying the pipeline |
| **Interface** | See below |
| **Examples in the core** | `text`, `system.group_created`, `system.member_added`, `system.member_removed`, `system.member_left`, `system.role_changed` and `system.owner_transferred` are registered through the registry; so are `media` and `file` (STORY-0703), whose check of the file is a `before_persist` hook with the order 500; `system.conversation_renamed` (STORY-0206) will be: the core uses its own extension point |
| **Limits** | `content` ≤ 16 KiB; `fallback` ≤ 1,000 characters; handlers do no network I/O |
| **Security** | The handler declares who may create the message type (`user`, `system`, `bot`, `agent`); the pipeline checks this before calling the handler. No type may contain HTML |

```csharp
public interface IMessageTypeHandler
{
    string Type { get; }                          // "poll", "agent.response"...
    PrincipalKinds AllowedCreators { get; }       // User | System | Bot | Agent
    bool IsEditable { get; }
    Result<JsonElement> Validate(JsonElement content); // checks the JSON Schema of the type, keeps only known fields
    string BuildFallback(JsonElement content);    // plain text, cut after 1,000 characters
}
```

The interfaces of this section and section 2.2 are in `ChatCore.Messaging.Contracts`. A handler checks its content in code instead of evaluating the JSON Schema at run time: the maintained .NET library for JSON Schema 2020-12 (`JsonSchema.Net` 9) is distributed under its own EULA, which the licence table does not allow (`oss-research` skill). The contract tests compare what the server returns with the schemas; as a test dependency they use `LateApexEarlySpeed.Json.Schema` (BSD-3-Clause).

### 2.2. Hook pipeline

| Hook | When it runs | Synchronous? | What it may do | Examples in the core |
|---|---|---|---|---|
| `before_persist` | Before the transaction that stores the message | Synchronous, in `Order` | Reject (returning a Problem Details error), enrich (`fallback`, mentions, `metadata`) | Schema check; size limits; blocking check; attachment check; `fallback` generation |
| `after_persist` | Right after commit, in the process | Asynchronous, best-effort | Side effects that need low latency and may be lost | Realtime fan-out; marking "fanned out" |
| `before_deliver` | During fan-out, once per message | Synchronous | Filter or annotate the list of receiving devices | Flag "sender blocked by you" so that the client collapses the message (`BR-018`) |

```csharp
public interface IBeforePersistHook
{
    int Order { get; }                            // the core uses 100 (content) and 900 (fallback); size limits follow the last hook
    ValueTask<Result<MessageDraft>> OnBeforePersistAsync(MessageDraft draft, SendContext context, CancellationToken ct);
}
public interface IAfterPersistHook
{
    ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken ct);
}
public interface IBeforeDeliverHook
{
    ValueTask<DeliveryPlan> OnBeforeDeliverAsync(PersistedMessage message, DeliveryPlan plan, CancellationToken ct);
}
```

**Limits and constraints (MUST):**
- Total `before_persist` time ≤ 50 ms p95 (`ASSUMPTION`); each hook has a timeout; a hook that times out fails the request with a retryable `503` (security checks are never silently skipped).
- `before_persist` does not run inside the transaction (so as not to hold the conversation row lock, ADR-0007).
- The `ct` of `after_persist` is the application-lifetime token with a timeout, **not** the request token: a client disconnecting after commit must not cancel fan-out (`CG-31`).
- `after_persist` **is not used for side effects that must be durable**. Durable side effects are event consumers (section 2.3).
- Hooks are registered only at startup (DI); nothing is loaded dynamically from outside in Phase 1.

### 2.3. Domain event consumers

| | |
|---|---|
| **Purpose** | React to state changes without modifying the module that publishes the event |
| **Interface** | `IEventConsumer<TEvent>` with `HandleAsync(CloudEvent<TEvent> e, CancellationToken ct)`; registered with `AddEventConsumer(name, …)`, which creates its own consumer group. The framework records completed events per consumer in `platform.processed_events` and skips them; after a crash halfway an event comes again |
| **Examples in the core** | Notification (push), Media (image processing), Search (indexing), FanoutRepair, Analytics (`KPI-01`), audit for some events |
| **Limits** | At-least-once; consumers MUST be idempotent by `event.id`; more than 10 failures move the event to the dead-letter queue |
| **Security** | Consumers run in the `worker` role with least-privilege credentials; event payloads contain only IDs and necessary data; message content appears only in `message.*` events |

### 2.4. Outgoing webhooks (designed; implemented in Phase 2)

| | |
|---|---|
| **Purpose** | Notify external systems (bots, integrations) |
| **Interface** | A `WebhookDispatcher` consumer of domain events; per-workspace configuration: URL, event types, secret |
| **Example** | Send the `message.created` events of a conversation to a support bot |
| **Limits** | Timeout 5 s; retries with backoff for up to 24 hours; disabled automatically after 3 days of continuous failure (`ASSUMPTION`) |
| **Security** | HMAC-SHA256 signature following the Standard Webhooks specification (`webhook-id`, `webhook-timestamp`, `webhook-signature`); SSRF protection (block internal addresses, HTTPS only, resolve DNS once and then check the IP); send only events of conversations in which the bot is a member |

### 2.5. Bot/agent members (reserved)

| | |
|---|---|
| **Purpose** | Bots and agents are full members of a conversation |
| **Interface** | `conversation_members.member_type ∈ {user, bot, agent}`; the principal of a bot/agent is a row in `identity.users` with the matching `kind`; separate tokens scoped to conversations (ADR-0013) |
| **Examples in the core** | None yet. All permission and rate limit queries already take `member_type` as a parameter |
| **Limits** | Phase 1: the API refuses to create `member_type ≠ user` (feature flag `members.non_user` off) |
| **Security** | Bots/agents obey the same `joined_at_seq` read window (no history from before they were added); permissions are granted by the owner; separate rate limits and budgets (section 5) |

### 2.6. Personal data

`IPersonalDataHandler` with `ExportAsync(userId)` and `EraseAsync(userId)`; implemented by each module. A new module (e.g. Agents in Phase 2) only has to implement the interface to be included in the export/deletion process (ADR-0022).

### 2.7. Realtime protocol capabilities

A new realtime feature declares a capability (`stream.v1`, `call.v1`...); the server only sends frames of capabilities the client declared in `hello` (ADR-0016).

---

## 3. Compatibility policy

| Contract | Policy | Check |
|---|---|---|
| REST | `/v1`, additive changes only; old major versions supported for ≥ 6 months | OpenAPI diff in CI |
| WebSocket | Subprotocol `chatcore.v1`, capabilities, unknown fields/frames ignored | AsyncAPI diff, contract tests |
| Domain events | `type` has `.v{n}`, only optional fields are added; a new version is published alongside the old one for at least 1 release | JSON Schema check |
| Message types | A new type is an additive change; old clients use `fallback` | Client test with an unknown type |
| Hook, port and consumer interfaces | .NET interfaces in the `Contracts` project; breaking change = new interface (`IBeforePersistHookV2`) | Architecture tests, review |

Details in [ADR-0016](../04-decisions/ADR-0016-protocol-api-versioning.md).

---

## 4. Step-by-step guides

### 4.1. Add a message type (example: `poll`)

1. Describe the block in [message.schema.json](../03-design/contracts/schemas/message.schema.json), where all blocks are: a new definition next to `TextBlock`, listed in `ContentBlock`, and the type in the examples of `MessageType`. For a type that users send, also the `type` and the `content` of `MessageDraft`, which lists what may be sent. (Corrected in STORY-0309: a folder with one file per type was planned and never needed.) Then run `node scripts/generate-api-types.mjs`.
2. Add `PollMessageTypeHandler : IMessageTypeHandler` (schema, `AllowedCreators = User`, `Editable = false`, fallback "📊 Poll: {question}").
3. Register the handler in `MessagingModule`. For a type that users send, behind the feature flag `messages.type.poll`; a system message needs none of its own: a flag belongs to the use case that writes it, such as `conversations.change_roles`.
4. If separate state is needed (votes): add a table in the `messaging` schema and new endpoints; a vote change increments the message's `mod_seq` through `IConversationHeads` so that sync works.
5. Client: add a renderer for `type = poll`; old clients show the `fallback` automatically.
6. Tests: schema contract test; old client with an unknown type (`FR-049`); permission tests.
7. Verification: `git diff` does not touch the send pipeline, storage or fan-out (`QS-015`).

**A system message** (`system.*`) takes a shorter way, because users do not send it:

1. Contract: the event and its data in the description of `SystemBlock`, and the type in the examples of `MessageType`. Then run `node scripts/generate-api-types.mjs`.
2. A handler with `AllowedCreators = System`, or one more type in an existing handler, and its registration.
3. The use case prepares the message with `SystemMessages.PrepareAsync` before its transaction, stores it in the transaction of the change (`SystemMessageRows`, `INV-22`) and hands it over with `SystemMessages.Deliver` after the commit.
4. Client: the sentence in vi and en. Until then the client shows the `fallback`.
5. If the type changes what clients keep (members, roles), the rule for applying it in [realtime-protocol §7](../03-design/realtime-protocol.md).

**Proof of `QS-015`** (STORY-0309, 2026-12-26). No type was invented for it: six types have been added since the pipeline was built, and git shows what each addition touched. The core are the files of the send pipeline (`SendMessageHandler`, `MessageTypes`, `BeforePersistPipeline`, `AfterPersistDispatcher`, `CoreHooks`, `DraftLimits`), of the way of system messages (`SystemMessages`, `SystemMessageRows`), of the storage (`IMessageStore`, `PostgreSqlMessageStore`), of the fan-out (`RealtimeFanoutHook`, `IRealtimeFanout`, `ValkeyRealtimeFanout`) and the contracts of the extension points (`IMessageTypeHandler`, `SendHooks`).

| Commit | Types | Lines changed in the core |
|---|---|---|
| `9b6e3f9` (STORY-0204) | `system.role_changed`, `system.owner_transferred` | **0**: this is the proof. `MembershipChangedHook` changed, too: it is an `IAfterPersistHook`, so it uses the extension point and does not belong to the core |
| `56c920e` (STORY-0203) | `system.member_added`, `system.member_removed`, `system.member_left` | 0 in the send pipeline, `PostgreSqlMessageStore` and the fan-out. Once, the way of system messages was made reusable: the `INSERT` moved from `PostgreSqlConversationStore` into the new `SystemMessageRows`, and `SystemMessages` was added |
| `4999aa7` (STORY-0202), the first one | `system.group_created` | 2, in `SendHooks`: `PersistedMessage.ClientMsgId` became optional, because system messages have none (ADR-0028). It brought the first `INSERT` for system messages, in `PostgreSqlConversationStore` |

So the first two additions still paid for the way of system messages, and the third one used it unchanged. To repeat it: `git show --stat 9b6e3f9 -- src/Modules/Messaging`. A type that users send needs no change either: `SendPipelineTests` registers a `poll` handler only in the test, sends a poll through the API and receives it over the WebSocket.

### 4.2. Replace the event bus (example: with NATS JetStream)

1. Add a project `Platform.EventBus.Nats` that implements `IEventBus` (publish, subscribe with consumer group = durable consumer, ack, dead-letter).
2. Run the `IEventBus` contract tests against NATS in Testcontainers.
3. Add the configuration `EventBus:Provider = nats`.
4. Migrate gradually: the relay publishes to **both** buses (a temporary "dual-publish" adapter); switch consumers one by one to reading from NATS; when all have moved, turn off Redis Streams for events.
5. Nothing changes in domain/application (`QS-016`).

### 4.3. Add a push provider (example: FCM for Android)

1. Implement `IPushProvider` for FCM (sending, classifying permanent errors to delete subscriptions).
2. Extend `push_subscriptions` with `provider` (the column already exists, with the value `webpush` in Phase 1).
3. The registration endpoint also accepts `provider = fcm` (additive change).
4. Notification chooses the adapter by each subscription's `provider`; the grouping and mute logic does not change.
5. FCM secrets follow ADR-0021.

### 4.4. Add an event consumer (example: analytics)

Carried out in STORY-0308 with the module `Analytics` (`src/Modules/Analytics`), which counts `KPI-01`. The steps below include what was missing then.

1. **Where:** the module that owns the result, or a new module. A new module needs its two projects (`CG-11`) in `ChatCore.slnx`, a reference and `Add<Module>Module` in `ChatCore.Host`, its schema in `ModuleBoundaries.cs` of the architecture tests (they fail until then), and a row in architecture §5.2.
2. **Consumer:** a class in `Application` implementing `IEventConsumer<MessageCreatedV1>`, with the event type from the `Contracts` project of the publisher; that is the only reference to it. It writes through a port of its own module.
3. **Registration:** `AddEventConsumer(name, …)` with `On<MessageCreatedV1>(MessageCreatedV1.EventType)`, only in the `worker` role. The name is the consumer group and never changes; add it to [events-catalog.md](../03-design/events-catalog.md) §3.
4. **Feature flag:** decide **at startup** whether to register the consumer. A flag checked in the handler would lose events, because what the handler skips counts as processed. While a consumer that has run before is off, its events wait on the stream for up to 7 days (ADR-0032), and they take memory in Valkey. At least one consumer of every stream has no flag, because only consumers trim; a test checks this.
5. **Older events:** a new group always starts at the beginning of the stream, so it gets at least the last 24 hours without any setting; for older events use `replay-outbox`, at most 24 hours at once (RB-06). Two gaps need a backfill, and there is no public interface for it yet, so the publishing module would have to add one to its `Contracts` first: data older than the 7 days of the outbox, and a type that is added to an **existing** group with `On<…>`, because the group has already acknowledged the earlier events of that type.
6. **Repetition and order:** the framework skips completed events (`processed_events`), but one that is interrupted comes again, and the order is not guaranteed. So the write itself must give the same result for copies and in any order, for example an upsert with `least`/`greatest` or a comparison of `seq`; "the last event wins" is wrong. Test both, also with `processed_events` emptied in between.
7. **Read the payload critically:** `sender_type = user` also holds for system messages (`type` starts with `system.`), whose sender is the person who caused them. Only `message.created` and `message.edited` contain content; pass on only the fields that are needed.
8. **Tables:** a migration with the grants for `app_rw` and `app_readonly`, [data-model.md](../03-design/data-model.md) §2 and §6 (retention). Personal data, which includes user IDs, also needs a row in [data-inventory-and-retention.md](../05-security-privacy/data-inventory-and-retention.md) §2 and in [privacy-requests.md](../05-security-privacy/privacy-requests.md) §2 and §3.
9. **Operation:** nothing to write. The framework measures lag, errors and dead letters per group (`chat_consumer_lag`, `chat_consumer_errors_total`, `chat_dlq_size`), and the alert `ConsumerBacklog` covers every group.
10. **Proof:** `git diff` shows no change in the publishing module.

### 4.5. Split the Realtime Gateway into a service

The gateway is already a separate role, does not access PostgreSQL and communicates only through Redis/Valkey (ADR-0004, 0005). Steps:
1. Move the gateway project and the `Contracts` it uses (envelope, format of the `rt:gw:*` streams, `cmd:receipts`, tickets) into a separate repo or solution with its own image.
2. The format of stream entries and commands becomes a versioned public contract (already described in `asyncapi.yaml`).
3. Its own pipeline; deployed independently (already independent by role, ADR-0020).
4. No change is needed in the API or worker.

Estimate: 3–5 working days (`ASSUMPTION`).

### 4.6. Plug in the AI agent layer (Phase 2)

| Phase 2 capability | Where it plugs in | What the core already has |
|---|---|---|
| Agents as full members | `member_type = agent`, principal `kind = agent`, new module `Agents` | Section 2.5 |
| Triggering an agent on a message | `message.created` consumer in `Agents` | Outbox + EventBus (section 2.3) |
| Streaming tokens to several people | An `agent.response` message is created with `status = streaming` (and has a `seq`); deltas go through `RealtimeFanout` in `message.delta` frames, only to clients with the `stream.v1` capability; interim content is saved periodically; `completed` increments `mod_seq` | `status`, capabilities, `mod_seq`, gateway streams |
| Tasks that survive server crashes (durable execution) | The `Agents` module uses a workflow engine (state tables in PostgreSQL or Temporal), running in a new `agent-worker` role | Process roles, outbox, idempotency |
| Action approval cards, exactly-once side effects | Message type `agent.action_request`; approval over REST with an `Idempotency-Key`; `action.approved` event → the executor records the result through the outbox; every action has an idempotency key with the external system | Type registry, idempotency, outbox |
| Context permissions for agents | An agent only reads messages in its own `joined_at_seq` window; file access goes through the same permission check | `IMembershipQuery`, BR-008 |
| Budgets, preventing agent–agent loops | A `before_persist` hook checks `conversation.settings.agent_budget` and `metadata.causation.chain_depth` | Section 5 |
| Asynchronous AI pipeline (embeddings, summaries, classification) | New consumers; results stored in their own schema; `IPersonalDataHandler` implemented | EventBus, section 2.6 |

**Not modified:** the send pipeline, `seq` allocation, fan-out, sync, user authentication.

---

## 5. Phase 2 readiness checklist (prompt section 8.8)

| Item | Evidence in the design | Document | Verified in Phase 1 by |
|---|---|---|---|
| `member_type` | A column on `conversation_members` with the values `user`, `bot`, `agent`; permissions, rate limits and the `KPI-01` metric all filter by it | Section 2.5; SRS §3.1; success-metrics | Test: creating `member_type = agent` is refused when the flag is off; accepted and subject to the read window when the flag is on (in tests) |
| `message.status` | Lifecycle `pending → streaming → completed \| cancelled \| failed`; Phase 1 only uses `completed` | ADR-0015 | The DB schema and contracts have all values; the client displays every value correctly (test) |
| `message.metadata` | JSON ≤ 4 KiB, not displayed | ADR-0015 | Contract test |
| Content blocks | `content` is an array of typed blocks; unknown blocks are ignored and `fallback` is used | ADR-0015 | `FR-049`, `QS-015` |
| Event outbox | Every important state change is written to the outbox in the transaction; CloudEvents; consumer groups | ADR-0014 | `QS-018`; the Analytics consumer is an example of adding a consumer without modifying the core |
| Hook pipeline | `before_persist`, `after_persist`, `before_deliver` with interfaces and limits | Section 2.2 | The core itself uses hooks for blocking checks and fan-out |
| Read access by `joined_at_seq` | The window `joined_at_seq < seq ≤ left_at_seq` applies to history, sync, files, search and receipts | BR-008; ADR-0007 | Negative authorization tests (`QS-012`) |
| Per-conversation rate limits and budgets (`conversation.settings`) | The `settings` JSONB has `rate_limits` (overriding `BR-025` per conversation) and the reserved field `agent_budget` (`max_agent_messages_per_hour`, `max_tokens_per_day`, `max_chain_depth`); messages have `metadata.causation` (`triggered_by`, `chain_depth`) | This section; BR-025 | Per-conversation rate limiting uses `settings.rate_limits` from Phase 1 (test) |

---

## 6. Extension paths for out-of-scope items

Estimates are `ASSUMPTION` for 1 engineer, in working weeks, excluding external security testing.

| Item | What has to change | Where it plugs in | Effect on the core | Estimate |
|---|---|---|---|---|
| **AI agent layer** | `Agents` module, `agent-worker` role, `AIProvider`, `agent.*` message types, `stream.v1` capability | Section 4.6 | None modified; only a flag is turned on | 8–12 weeks |
| **Group E2EE (MLS, RFC 9420)** | Key package service, block type `mls.ciphertext`, per-conversation `e2ee` flag, MLS client | Type registry; new endpoints; `mls.v1` capability | E2EE conversations lose server search, content moderation and agents reading context (`OQ-007`); `seq`, fan-out and sync stay the same because they only transport ciphertext | 12–20 weeks |
| **Voice/video calls (WebRTC)** | Signalling through WebSocket frames (`call.v1` capability); STUN/TURN (coturn); SFU (e.g. LiveKit) for groups; message type `system.call_summary` | Gateway (new frames), `Calls` module | Not modified | 6–10 weeks |
| **Federation (with reference to Matrix)** | Server–server API, signed events, identifiers with domains, resolving ordering conflicts between servers | `Federation` module, `EventBus` | **Significant:** a contiguous `seq` allocated by one server does not work when several servers write; conversations need a "home server" that allocates `seq` | ≥ 16 weeks |
| **Native mobile** | iOS/Android apps; FCM and APNs adapters; port of the sync engine (ADR-0018) | `PushProvider`; the same REST/WebSocket | Not modified | 8–12 weeks per platform (less with a cross-platform framework) |
| **Multi-tenancy, enterprise SSO** | Create multiple `workspace` records; Row-Level Security by `workspace_id`; OIDC/SAML adapters; per-workspace administration; SCIM | `IdentityProvider`; `workspace_id` already exists | Add a workspace condition to queries (the column exists) | 4–8 weeks |
| **Semantic search** | A consumer that generates embeddings (`AIProvider`); a `SearchIndex` adapter using pgvector or a vector DB; filtering by read window | `SearchIndex`, EventBus | Not modified | 3–5 weeks (once `AIProvider` exists) |
| **Multi-region** | Conversations have a home region (which allocates `seq`); gateways in each region; cross-region fan-out through a NATS supercluster or Kafka; data by residency | `RealtimeFanout`, `MessageStore`, routing | Add `home_region` to conversations; cross-region writes have extra latency | ≥ 12 weeks |

### 6.1. Workspace

`workspaces` already exists; every business table has `workspace_id` (NOT NULL, defaulting to the default workspace); every query goes through a repository that takes `workspace_id` from the authentication context (`wid` in the token). Phase 1 has only one workspace, so the condition is always true, but the code already passes it.

---

## Recommendations & future extensions

1. **Prove it with code in M1:** add a new system message type following section 4.1 and an Analytics consumer following section 4.4 (done in STORY-0308); this is the most concrete evidence of "open by adding".
2. **Contract tests for every port from M0**, even with only one adapter: low initial cost, large savings when replacing an adapter.
3. **Phase 2 should start with an ADR on durable execution** (in-house state tables versus Temporal), because it is the largest decision not yet made in Phase 1.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-007` | How do E2EE and agents coexist? (defined in the PRD) | Section 6 | E2EE is a per-conversation option that disables agents in that conversation | EM/PO, before Phase 2 |
| `OQ-018` | Are bots/agents rows in `identity.users` with a `kind`, or a separate principal table? | Data model (step 6), Identity | **Closed in step 6:** rows in `users` with a `kind` ([domain-model.md](../03-design/domain-model.md)) | Principal Engineer |

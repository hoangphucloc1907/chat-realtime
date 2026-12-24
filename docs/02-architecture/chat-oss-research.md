---
title: "Research: how open-source chat projects solve the same problems"
status: historical
related:
  - ./rfc-0001-chat-core-design.md
  - ./design-review-log.md
  - ../04-decisions/ADR-0005-gateway-pubsub.md
  - ../04-decisions/ADR-0007-ids-and-ordering.md
  - ../04-decisions/ADR-0008-delivery-semantics.md
  - ../04-decisions/ADR-0009-reconnect-multidevice-sync.md
  - ../04-decisions/ADR-0010-receipts-read-pointers.md
---

# Research: how open-source chat projects solve the same problems

> **Historical record.** Kept as written and no longer updated. Current design: [architecture.md](./architecture.md) and the [ADRs](../04-decisions/).

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Compares the four Phase 1 decisions that are hardest to reverse (ADR-0005, 0007, 0008, 0009) with how five open-source projects solved the same problems, as required by CLAUDE.md §6. Concludes for each ADR: confirmed, needs an addition, or needs to be revisited. This outside view partly replaces the "independent review" recommended by [design-review-log.md](./design-review-log.md). |
| **Who reads it** | EM/PO (decides whether anything changes); engineers before STORY-0009 and STORY-0301. |
| **When to update** | Never; record later research and reviews in ADRs or PRs. |

## 1. Method and limitations

- **Scope:** 5 projects × 4 problems (Rocket.Chat was added the same day at the EM/PO's request): (1) message IDs and ordering; (2) delivery and deduplication; (3) fan-out across processes/nodes; (4) reconnection and catch-up. Receipts, presence and the content model are left for the corresponding stories.
- **Sources:** only the projects' own official documentation and source code, read on 2026-12-19 (list in section 8). No third-party blogs. "Latest" documentation can change; the release versions visible at reading time are given in section 2. The Mattermost source was read on the `master` branch (no version number shown on the page).
- **Not verified** (stated explicitly rather than guessed): how Zulip generates message IDs and shards Tornado; Matrix: the event ID format and how Synapse handles a `since` token that is too old; Mattermost: the post sorting field and the path by which WebSocket events reach other nodes (only the cluster interface was visible, not the implementation); Centrifugo: behaviour when a client's send queue is full; Rocket.Chat: how the default `_id` is generated, the DB watcher implementation, the method for fetching missed messages on reconnection, and DDP behaviour on reconnection (some source paths returned 404).
- **Bias to be aware of:** the author of this document also wrote the ADRs being compared.

## 2. Projects and licences

| Project | What it is | Version seen | Licence (read from files in the repo) | How it can be used with an MIT project |
|---|---|---|---|---|
| **Zulip** (`zulip/zulip`) | Topic-based group chat; Django + Tornado | Server 13.5 | Apache License 2.0 | Read and learn; snippets can be copied if the notice is kept |
| **Matrix Synapse** (`element-hq/synapse`) | Homeserver of the Matrix protocol (federated) | v1.167.1 | Dual-licensed: GNU AGPL v3 (`LICENSE-AGPL-3.0`) or Element's commercial licence (`LICENSE-COMMERCIAL`) | Read only, to learn from the design; do not copy code |
| **Mattermost** (`mattermost/mattermost`) | Enterprise group chat; Go | `master` | Mattermost's compiled builds: MIT; source code: AGPL v3 or commercial; some folders (templates, i18n, public, webapp) Apache 2.0; also `LICENSE.enterprise` | Read only, to learn from the design |
| **Centrifugo** (`centrifugal/centrifugo`) | Language-agnostic realtime pub/sub server; Go | v6.10.6 | Apache License 2.0 (the PRO edition is commercial and separate) | Read and learn; can be used as a service |
| **Rocket.Chat** (`RocketChat/Rocket.Chat`) | Group chat; Meteor (Node.js) + MongoDB | 9.1 (per the system requirements page) | MIT (Expat), except the `ee/` and `apps/meteor/ee/` folders under a separate licence; the WebSocket layer `ddp-streamer` of the microservices edition is in `ee/` | Read and learn from the MIT part; MIT snippets can be copied if the notice is kept; do not use the `ee/` part |

## 3. Message IDs and ordering (compared with ADR-0007)

| | Approach | Order the client relies on | Contiguous sequence number per conversation? |
|---|---|---|---|
| Zulip | How message IDs are generated is not stated in the documentation read. The client temporarily gives a message being sent the ID "largest ID seen + 0.01" so that it sits at the end of the list | Message ID | Not stated |
| Matrix/Synapse | Events in a room form a DAG through `prev_events` (for federation); the server "linearises" the DAG into an event stream. Synapse stream IDs "can have gaps" because events do not complete in order | When the event reaches the homeserver (`/sync` API) | **No**, deliberately: multiple writers, federation |
| Mattermost | `Id` = UUIDv4 encoded in base32 (26 characters); `CreateAt` = milliseconds from the server clock, set in `PreSave()` | Not verified (the query layer was not read) | Not seen |
| Centrifugo | Each channel is a stream; each publication has an increasing `offset` (`uint64`) and the stream has an `epoch` (changes when the stream is lost/rebuilt) | `offset` within the same `epoch` | The documentation says "increasing" and recovers only when "no publications are missing", which implies contiguity without an explicit guarantee |
| Rocket.Chat | `_id` can be supplied by the client; `ts` defaults to server time, but the client may send its own `ts`: if it is off by more than 10 s it is replaced with server time, and beyond 60 s the error `error-message-ts-out-of-sync` is returned | `ts` (history queries use `sort: { ts: -1 }`) | Not seen |
| **chat-core (ADR-0007)** | UUIDv7 for IDs; `seq` allocated by locking the conversation row in the transaction that stores the message; `data_epoch` when restoring a backup | `seq` | **Yes**, explicitly guaranteed |

**Observations:**
- The guarantee in ADR-0007 is stricter than in all five projects. The closest is Centrifugo (`offset` + `epoch`), and that pair matches the idea of `seq` + `data_epoch` in chat-core.
- According to Synapse's own documentation, it has no contiguous numbers because multiple writers write in parallel. This is exactly the trade-off ADR-0007 accepted: a conversation has a write throughput ceiling (`QS-010`), and in return the client can detect gaps. Chat-core Phase 1 has no federation and each conversation has only one writer at a time, so Synapse's reason does not apply.
- Mattermost, Rocket.Chat and Synapse order by clock or by arrival at the server. Rocket.Chat even lets the client clock affect the order within a 10 s window. ADR-0007 avoids both so as not to depend on clock skew (`FM-09`), and CLAUDE.md §5 forbids ordering by client clocks.

**Conclusion for ADR-0007: confirmed.** The existing condition for revisiting (lock wait p95 > 50 ms in `QS-010`) is still the right signal; if the ceiling is hit, Synapse's direction (sharding writers by conversation, accepting gaps in IDs) is an option with precedent.

## 4. Delivery and deduplication (compared with ADR-0008)

| | Deduplication mechanism | Scope, duration | Duplicate request running in parallel |
|---|---|---|---|
| Zulip | `Idempotency-Key` header; the cached result is stored, and a repeat returns the earlier result or error. Also `queue_id` + `local_id` to replace the temporarily displayed message (local echo) | Deleted after 1 day | Returns `409` |
| Matrix | `txnId` in the path `PUT …/send/{eventType}/{txnId}`; a duplicate returns "the same code and content" as the first time. The event returned to the sending client has a `transaction_id` | One device, one endpoint | Not stated |
| Mattermost | Field `pending_post_id` on the post | No comment in the source code read | Not seen |
| Centrifugo | `idempotency_key` when publishing | Per channel, 5-minute window; the NATS broker ignores this key | Not stated |
| Rocket.Chat | Client-supplied `_id`; if a message with the same `_id` exists, it returns silently without an error or update. Checked with `findOneById` before `insertOne` | For the lifetime of the message (`_id` is the MongoDB primary key) | It checks first and then writes, so two parallel requests both pass the check; the later one is stopped only by the uniqueness of `_id`. The response in that case: not verified |
| **chat-core (ADR-0008)** | `UNIQUE (conversation_id, sender_id, client_msg_id)` in PostgreSQL; duplicate → `200` with the stored message | Permanent (for the lifetime of the message) | **Not specified yet** |

Send response versus realtime event: Zulip states explicitly that the HTTP response can arrive **before or after** the event for the same message. ADR-0008 step 7 already handles this case correctly (matching by `client_msg_id`).

On delivery guarantees: Centrifugo states explicitly that PUB/SUB between nodes is **at-most-once** and only recovery from history compensates; there is no at-least-once guarantee. Zulip and Matrix rely on event queues or `/sync` to catch up.

**Observations:**
- Chat-core's deduplication through a unique DB constraint is more durable than the time windows of Zulip (1 day) and Centrifugo (5 minutes): a client that was offline for a long time and resends still creates no duplicate. Rocket.Chat also deduplicates permanently, through a client-generated `_id`.
- Rocket.Chat returns the response after `insertOne` completes and sends notifications without waiting (`void notifyOnRoomChangedById`), the same "ACK after writing, publish afterwards" order as chat-core.
- `Idempotency-Key` for other `POST` requests ([api-guidelines.md](../03-design/api-guidelines.md) §6: kept for 24 hours, `409 request_in_progress`) is similar to Zulip's approach.
- Returning `client_msg_id` only to the sender (`SEC-021`) matches how Matrix attaches `transaction_id` only for the client that sent the event.
- **Gap:** Zulip has a dedicated `409` code for duplicate requests running in parallel, which shows this really happens (the client resends before the first request has returned). ADR-0008 does not say what chat-core does when two requests with the same `client_msg_id` arrive simultaneously. In the current design, the second request waits for the conversation row lock, then increments `last_seq` and hits the unique constraint. If the code only checks for duplicates before opening the transaction, this request returns `500` instead of `200`. Rocket.Chat uses exactly this "check, then write" pattern (`findOneById` before `insertOne`), so the risk is not merely theoretical.

**Conclusion for ADR-0008: confirmed, with one implementation criterion to add** (the decision does not change): check `client_msg_id` **after** locking the conversation row in the transaction (or catch the unique constraint violation), then roll back the transaction (so that `last_seq` does not increase) and return `200` with the stored message. Test: two simultaneous requests with the same `client_msg_id` → one `201`, one `200`, the same `id` and `seq`, and `last_seq` increases by only one (recommendation R1).

## 5. Fan-out across processes/nodes (compared with ADR-0005)

| | Path of a new event | Durable when the receiving node temporarily loses its connection? | Scaling |
|---|---|---|---|
| Zulip | Inside the send transaction, `send_event_on_commit` queues the event to be sent after commit → RabbitMQ queue `notify_tornado` → Tornado puts it in the event queue of each recipient's client. Tornado saves the queues to disk on restart | Yes, through per-client event queues | Tornado holds "tens of thousands" of long-poll connections; sharding is not described in detail |
| Matrix/Synapse | The worker that creates the event sends it to an event persister over HTTP replication; the persister writes to the DB and updates the `events` stream; processes receive the replication stream through Redis Pub/Sub; the `/sync` worker is woken up | Catch-up by stream ID and `/sync` | Event persisters sharded by room ID (experimental); a person's `/sync` should be routed to one instance |
| Mattermost | Each connection has a sequence number and a ring "dead queue" of the latest 128 events (`deadQueueSize = 128`). When a client reconnects to another node, that node asks the others for the old connection's queue (`GetWSQueues`). The path of ordinary events to other nodes: not verified | Yes, within 128 events per connection | The cluster interface is in the open-source code; the implementation was not verified |
| Centrifugo | Nodes are connected through the broker's PUB/SUB; a publication is delivered to nodes with subscribers of the channel. Each channel's history is stored in Redis Streams (default) for recovery | PUB/SUB is at-most-once; compensated by history by `offset` | Application-level Redis sharding with jump consistent hashing by channel; supports Redis Cluster |
| Rocket.Chat | After writing the message, the server emits the event `watch.messages` through `api.broadcast`: emitted in-process, then pushed to other instances through a "cluster transport". The multi-instance deployment documentation uses NATS (`NATS_URL`) between instances. A DB watcher mechanism exists (implementation not verified) | Not verified | Requires a MongoDB replica set (3 nodes recommended); the microservices edition is supported only on Kubernetes; the WebSocket layer `ddp-streamer` belongs to the `ee/` part |
| **chat-core (ADR-0005)** | After commit, the API looks up the device registry → `XADD` one entry per relevant gateway to the stream `rt:gw:{id}` (Valkey Streams); the gateway continues reading from its last ID; FanoutRepair fixes the case where the API dies between commit and `XADD` | Yes, within the stream limit (`MAXLEN` or 10 minutes); beyond it, `resync_required` | One Valkey node; a path to NATS JetStream exists behind the port |

**Observations:**
- Both Zulip and chat-core publish events **after commit**, not inside the transaction. Chat-core adds FanoutRepair (an outbox consumer) for a process dying between commit and publish; Zulip ties publishing to the transaction's after-commit hook.
- There are two schools. Zulip, Mattermost and chat-core keep a **durable queue per receiver** (per client, per connection, per gateway). Centrifugo and Synapse use **non-durable PUB/SUB and then catch up by position in the stream/history**.
  - The second school is simpler: no device registry and no cleaning up streams of dead gateways.
  - In exchange, every network flicker leads to recovery from history.
  - Chat-core has `seq` as a safety net, so in principle it could take either path. ADR-0005 chose per-gateway streams so that short disconnections do not cause mass catch-up (`QS-005`, `QS-007`). This choice has precedent in Mattermost (per-connection queue) and Zulip (per-client queue).
- Rocket.Chat belongs to the school that broadcasts to every instance (like Centrifugo), and the separately scalable WebSocket layer (`ddp-streamer`) is under the enterprise licence. In chat-core, separating the gateway into its own role is a core part of the architecture (ADR-0002) and does not depend on closed components.
- Scaling direction when one Valkey node is not enough: both Synapse (writers sharded by room) and Centrifugo (consistent hashing by channel) shard by **conversation unit**. ADR-0005 does not yet record a sharding direction.

**Conclusion for ADR-0005: confirmed.** Note Centrifugo (PUB/SUB + per-channel history) as an alternative with precedent if registry lookups become a bottleneck in `QS-010`, and sharding by conversation as a future direction (recommendations R2, R3). No new ADR is needed.

## 6. Reconnection and catch-up (compared with ADR-0009)

| | Position kept by the client | Server-side buffer limit | When catch-up is impossible |
|---|---|---|---|
| Zulip | `queue_id` + `last_event_id`; heartbeat at least every ~45 s | The queue is reclaimed after 10 minutes of client inactivity | "Queue not found" error → the client **restarts and reloads all initial data** |
| Matrix | `since`/`next_batch` token; `prev_batch` per room | With too many events, a `limited` timeline containing only the latest messages is returned | The client fills the gap itself through `/rooms/{roomId}/messages`, deduplicating by event ID |
| Mattermost | `connection_id` + sequence number | 128 events per connection | The server issues a new `connection_id`, resets the sequence number to 0 and sends a new `hello`; the client reloads (client behaviour not verified) |
| Centrifugo | `offset` + `epoch` per channel | `history_size`, `history_ttl`; returns at most 300 publications on recovery (default) | `recovered: false`, **never a partial recovery**; the client reloads its state from the backend |
| Rocket.Chat | DDP session (Meteor's WebSocket protocol); reconnection behaviour not verified | Not verified | History is fetched by timestamp (`latest`, `oldest`) plus `offset`, 20 messages by default (`getChannelHistory`); the method for missed messages on reconnection was not verified |
| **chat-core (ADR-0009)** | Conversation heads (`last_seq`, `last_mod_seq`, `membership_version`) per conversation; system-wide `data_epoch` | Gateway stream `MAXLEN` or 10 minutes; catch-up of at most 1,000 messages per conversation | `resync_required` → compare conversation heads and catch up by `seq`/`mod_seq`; beyond 1,000 messages, load the latest page and mark "older messages available" |

**Observations:**
- Zulip and Mattermost handle buffer loss by **reloading everything**; Centrifugo does the same at channel level.
- Chat-core is closest to Matrix: it catches up per conversation, accepts a gap in the middle and fills it as the user scrolls. Here ADR-0009 does better than a full reload during a reconnect storm (`QS-005`), because the cost is proportional to the number of changed conversations, not to all the data.
- Centrifugo's "never recover partially" principle differs from chat-core. Chat-core allows a **marked** partial recovery ("older messages available"), like Matrix's `limited` + `prev_batch`. This is correct as long as the client never treats a marked gap as "no messages". This is a sync engine invariant that needs property tests (already covered by `FM-22` and the event application tests in ADR-0018).
- Rocket.Chat paginates history by timestamp plus `offset`. Two messages with the same `ts`, or a new message inserted while paginating, can shift or repeat pages. Chat-core paginates with a `seq` cursor and forbids `OFFSET` (CLAUDE.md §5, [api-guidelines.md](../03-design/api-guidelines.md) §5), so it does not have this problem.
- Configuration values are of similar magnitude: Zulip's queue is kept for 10 minutes; chat-core's gateway stream also for 10 minutes. Mattermost keeps only 128 events per connection, which is much smaller.

**Conclusion for ADR-0009: confirmed.**

## 7. Conclusions by ADR

| ADR | Conclusion | Action |
|---|---|---|
| ADR-0007 IDs and ordering | **Confirmed** | None |
| ADR-0008 Delivery | **Confirmed, implementation criterion added** | R1: specify and test duplicate `client_msg_id` requests running in parallel. **Added to STORY-0301 (2026-12-19)** |
| ADR-0005 Fan-out | **Confirmed** | R2, R3: note the alternative and the sharding direction (no new ADR needed) |
| ADR-0009 Sync | **Confirmed** | None |
| ADR-0010 Receipts (out of scope, noted) | Supporting evidence | Zulip stores one `UserMessage` row per recipient per message; Zulip's documentation says this used to cost "about 1 second per 2,000 users" and required a "soft deactivation" mechanism. ADR-0010 uses per-member pointers to avoid exactly this problem |

No finding requires changing an `accepted` decision.

## 8. Sources

Read on 2026-12-19.

**Zulip**
- [Events system](https://zulip.readthedocs.io/en/latest/subsystems/events-system.html)
- [Sending messages](https://zulip.readthedocs.io/en/latest/subsystems/sending-messages.html)
- [Unread messages](https://zulip.readthedocs.io/en/latest/subsystems/unread_messages.html)
- [Architecture overview](https://zulip.readthedocs.io/en/latest/overview/architecture-overview.html)
- [LICENSE](https://github.com/zulip/zulip/blob/main/LICENSE)
- [Release 13.5](https://github.com/zulip/zulip/releases/tag/13.5)

**Matrix / Synapse**
- [Client-Server API: Syncing, Transaction identifiers](https://spec.matrix.org/latest/client-server-api/)
- [Server-Server API: PDUs](https://spec.matrix.org/latest/server-server-api/)
- [Synapse workers](https://element-hq.github.io/synapse/latest/workers.html)
- [Synapse streams](https://element-hq.github.io/synapse/latest/development/synapse_architecture/streams.html)
- [LICENSE-AGPL-3.0](https://github.com/element-hq/synapse/blob/develop/LICENSE-AGPL-3.0)
- [Release v1.167.1](https://github.com/element-hq/synapse/releases/tag/v1.167.1)

**Mattermost**
- [`server/public/model/post.go`](https://github.com/mattermost/mattermost/blob/master/server/public/model/post.go)
- [`server/public/model/utils.go`](https://github.com/mattermost/mattermost/blob/master/server/public/model/utils.go)
- [`server/channels/app/platform/web_conn.go`](https://github.com/mattermost/mattermost/blob/master/server/channels/app/platform/web_conn.go)
- [`server/channels/app/platform/web_hub.go`](https://github.com/mattermost/mattermost/blob/master/server/channels/app/platform/web_hub.go)
- [`server/einterfaces/cluster.go`](https://github.com/mattermost/mattermost/blob/master/server/einterfaces/cluster.go)
- [LICENSE.txt](https://github.com/mattermost/mattermost/blob/master/LICENSE.txt)

**Centrifugo**
- [History and recovery](https://centrifugal.dev/docs/server/history_and_recovery)
- [Engines](https://centrifugal.dev/docs/server/engines)
- [Server API](https://centrifugal.dev/docs/server/server_api)
- [Client API](https://centrifugal.dev/docs/transports/client_api)
- [Cache recovery](https://centrifugal.dev/docs/server/cache_recovery)
- [Configuration](https://centrifugal.dev/docs/server/configuration)
- [LICENSE](https://github.com/centrifugal/centrifugo/blob/master/LICENSE)
- [Releases](https://github.com/centrifugal/centrifugo/releases/latest)

**Rocket.Chat**
- [`apps/meteor/server/lib/messages/sendMessage.ts`](https://github.com/RocketChat/Rocket.Chat/blob/develop/apps/meteor/server/lib/messages/sendMessage.ts)
- [`apps/meteor/server/meteor-methods/messages/sendMessage.ts`](https://github.com/RocketChat/Rocket.Chat/blob/develop/apps/meteor/server/meteor-methods/messages/sendMessage.ts)
- [`apps/meteor/server/meteor-methods/messages/getChannelHistory.ts`](https://github.com/RocketChat/Rocket.Chat/blob/develop/apps/meteor/server/meteor-methods/messages/getChannelHistory.ts)
- [`apps/meteor/server/lib/notifyListener.ts`](https://github.com/RocketChat/Rocket.Chat/blob/develop/apps/meteor/server/lib/notifyListener.ts)
- [`packages/core-services/src/LocalBroker.ts`](https://github.com/RocketChat/Rocket.Chat/blob/develop/packages/core-services/src/LocalBroker.ts)
- [`ee/apps/ddp-streamer/src/DDPStreamer.ts`](https://github.com/RocketChat/Rocket.Chat/blob/develop/ee/apps/ddp-streamer/src/DDPStreamer.ts)
- [Running multiple instances](https://docs.rocket.chat/docs/running-multiple-instances)
- [Microservices](https://docs.rocket.chat/docs/microservices)
- [System requirements](https://docs.rocket.chat/docs/system-requirements)
- [LICENSE](https://github.com/RocketChat/Rocket.Chat/blob/develop/LICENSE)

## Recommendations & future extensions

1. **R1 (done, EM/PO agreed 2026-12-19):** the acceptance criteria of STORY-0301 now also include: check `client_msg_id` after locking the conversation row or catch the unique constraint violation; roll back so that `last_seq` does not increase; return `200` with the stored message; test two simultaneous requests with the same `client_msg_id`. The estimate does not change.
2. **R2:** when writing the conditions for revisiting fan-out in the next ADR revision (if any), name Centrifugo (PUB/SUB + per-channel history) as an alternative with precedent.
3. **R3:** when a single Valkey node reaches its limit (reference topology), shard by conversation as Synapse and Centrifugo do; record it in [extensibility.md](./extensibility.md) §6 at that time.
4. **Next research, when due:** receipts and presence before M2 (add Signal-Server and Zulip's unread handling); content model and bots before Phase 2.

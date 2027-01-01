---
title: "ADR-0014: Transactional outbox with an in-house relay, publishing to Redis Streams as CloudEvents"
status: approved
adr_status: accepted
related:
  - ./ADR-0002-modular-monolith.md
  - ./ADR-0005-gateway-pubsub.md
  - ./ADR-0016-protocol-api-versioning.md
  - ../02-architecture/extensibility.md
---

# ADR-0014: Transactional outbox with an in-house relay, publishing to Redis Streams as CloudEvents

> **Supplemented by [ADR-0027](./ADR-0027-automatic-outbox-replay.md):** a relay that takes over publishes the last 10 seconds again. This decision stays in force.
>
> **Supplemented by [ADR-0032](./ADR-0032-event-stream-retention.md):** it replaces how long event streams are kept (item 8): 24 hours once every consumer has confirmed an event, 7 days at most. The outbox stays at 7 days.

## Purpose & audience

Fixes how domain events are published reliably so that new consumers (push, search, analytics, webhooks, audit, AI pipeline) can subscribe without modifying the core. Audience: engineers. Revisit when changing the event bus.

## Context

- Prompt section 8.3: important state changes MUST publish events through a transactional outbox; envelope per CloudEvents 1.0; JSON Schema payloads; versioned.
- Writing to the DB and then publishing separately (dual write) can lose events when the process dies between the two steps.
- An outbox backlog when the event bus fails is a mandatory failure mode.

## Decision drivers

1. No events lost when a process or the event bus fails.
2. Event order per aggregate (conversation, user).
3. Few components to operate.
4. A standard envelope and a replaceable event bus.

## Options

**A. Outbox + in-house relay:** an `outbox_events` table written in the same transaction; the relay reads in batches and publishes to the event bus.
**B. An existing outbox library** (DotNetCore.CAP, Wolverine; MassTransit v9 moved to a commercial licence and is excluded).
**C. Change Data Capture** (Debezium reading PostgreSQL's WAL).
**D. Dual write** (write to the DB, then publish directly).

## Comparison

| Criterion | A. In-house | B. CAP / Wolverine | C. CDC (Debezium) | D. Dual write |
|---|---|---|---|---|
| Operational complexity | Low | Low | High (Kafka Connect or Debezium Server) | Lowest |
| Performance | Good; latency of a few dozen ms | Good | Good | Best |
| Scalability | Enough for thousands of events/second | Similar | Very good | Good |
| Cost | Writing ~a few hundred lines | Low | High | 0 |
| Risk | Own bugs (reduced by tests) | Message format and table schema follow the library, making standard CloudEvents hard to apply; library upgrades | Adds complex infrastructure | **Events lost** |
| Lock-in | None | Medium (the library's format) | Low | None |
| Maturity | Standard pattern | High | High | — |
| Hiring difficulty | Easy | Medium | Hard | Easy |

## Decision

Choose **A**, behind the ports `EventBus` (publish/subscribe) and `OutboxWriter`.

1. **Writing:** `IOutboxWriter.Add(event)` in the same transaction as the business change. Table `platform.outbox_events (id UUIDv7, aggregate_type, aggregate_id, type, payload jsonb, occurred_at, published_at)`.
2. **Relay:** runs in the `worker` role; **one active relay** at a time (lock `pg_try_advisory_lock`), with other instances waiting to take over. Woken by `LISTEN/NOTIFY`, with a 1 s periodic read as a fallback. It reads batches ≤ 500 in `id` order, runs `XADD` to the stream `events:{context}` (e.g. `events:messaging`), and then sets `published_at`.
3. **Durability on the Redis/Valkey side:** after each `XADD` batch, the relay calls `WAIT 1 <timeout>` to wait for a replica's acknowledgement (if there is a replica), reducing the risk of losing events at a Redis/Valkey failover.
4. **At-least-once:** the relay may republish after an incident; consumers MUST be idempotent by the event's `id` (a `processed_events` table per consumer, or a naturally idempotent operation).
5. **Ordering** (revised after comment `RV-007`): the relay reads `WHERE published_at IS NULL ORDER BY id`, so it **never skips** events of transactions that commit late; but because the `id` (UUIDv7) is generated before commit, the publishing order only **approximates** the commit order. The system **does not promise strict ordering** between events. Consumers that need per-aggregate ordering MUST use `seq`/`mod_seq` (for conversations) or `version` (for other aggregates) in the payload, and ignore events older than the state already applied.
6. **Consumers:** Redis Streams consumer groups, one group per consumer; errors are retried with backoff, and after more than 10 attempts the event moves to the dead-letter stream `events:dlq:{consumer}` (`ASSUMPTION`).
7. **CloudEvents 1.0 envelope** (JSON): `specversion`, `id`, `source` (`/chat-core/{context}`), `type` (`chatcore.{context}.{entity}.{action}.v{n}`), `time`, `subject` (aggregate ID), `datacontenttype`, `dataschema` (JSON Schema URI), `data`. The catalogue of `EVT-xxx` events is in `events-catalog.md` (step 6).
8. **Cleanup:** delete published outbox rows after 7 days (`ASSUMPTION`); keep event streams for 7 days or the corresponding `MAXLEN`.
9. **Backlog:** metrics for the number of unpublished events and the age of the oldest; an alert when the age > 60 s (`QS-018`). Sending messages still works when the event bus fails, because it only writes to the DB.

## Consequences

- Positive: no lost events; a new consumer only needs to register a new group, reading from the start of the stream if needed; a standard envelope.
- Negative: events are delayed by a few dozen ms (not on the realtime delivery path, ADR-0005); the outbox table adds writes.
- Follow-up: contract tests for the envelope and JSON Schemas; a tool for replaying events from the DLQ.

## Conditions for revisiting

- Sustained event volume > 2,000/second, or events must be kept long term for replay over many months: move `EventBus` to NATS JetStream or Kafka.
- Several relays are needed in parallel: shard the outbox by `aggregate_id`.

## Recommendations & future extensions

- Phase 2: the AI pipeline (embeddings, summaries, classification) is a new consumer of `message.created`; outbound webhooks are a consumer with HMAC signatures (`extensibility.md`).

---
title: "ADR-0005: Fan-out between gateways through per-gateway Redis Streams"
status: approved
adr_status: accepted
related:
  - ./ADR-0004-realtime-protocol.md
  - ./ADR-0008-delivery-semantics.md
  - ./ADR-0009-reconnect-multidevice-sync.md
  - ./ADR-0014-transactional-outbox.md
  - ../02-architecture/failure-modes.md
---

# ADR-0005: Fan-out between gateways through per-gateway Redis Streams

> **Partly superseded by [ADR-0024](./ADR-0024-self-hosted-data-services.md):** Valkey 9.1 instead of Valkey 8. The rest stays in force.

## Purpose & audience

Fixes how a message stored by the API reaches exactly the gateways holding the recipients' connections. Audience: engineers, SRE. Revisit when the number of gateways or the fan-out volume exceeds the thresholds at the end of the file.

## Context

- Multiple gateways (`NFR-050`); a recipient may have devices on several gateways.
- Redis Pub/Sub is fire-and-forget: a subscriber that disconnects for a moment loses messages (mandatory failure mode, prompt section 10).
- Redis/Valkey is already there for cache, tickets, rate limiting and presence; the budget does not allow a separate messaging system at launch.
- Send-to-receive latency p95 < 300 ms (`NFR-001`).

## Decision drivers

1. No events lost when a gateway briefly loses its broker connection.
2. Low latency (a few ms per step).
3. No new infrastructure system at launch.
4. A migration path to a dedicated broker behind the `RealtimeFanout` port.

## Options

**A. Redis Pub/Sub with user or conversation channels.** The gateway subscribes to the channels of connected users.
**B. Per-gateway Redis Streams.** A registry maps device → gateway; the API writes (`XADD`) events to the stream `rt:gw:{gateway_id}` of each relevant gateway; the gateway reads sequentially (`XREAD BLOCK`) from the last processed ID.
**C. NATS (core for transient, JetStream for durable).**
**D. Kafka.**

## Comparison

| Criterion | A. Redis Pub/Sub | B. Per-gateway Redis Streams | C. NATS JetStream | D. Kafka |
|---|---|---|---|---|
| Operational complexity | Low | Low (same Redis/Valkey) | Medium; one more cluster | High |
| Performance | Very low latency | Low latency (~1 ms per command in the same region, `ASSUMPTION`) | Low latency | Higher latency, optimised for throughput |
| Scalability | Good up to tens of thousands of channels | Good up to dozens of gateways; limited by one Redis node | Very good | Very good |
| Cost | 0 extra | 0 extra | One more VM/service | High |
| Risk | **Messages lost when a subscriber drops**, compensated entirely by sync through `seq` | Messages lost only when the stream is trimmed beyond the limit or Redis loses data at failover | One more system to learn and monitor | Too heavy to operate for 1 person |
| Lock-in | Low | Low (behind the port) | Low | Low |
| Ecosystem maturity | High | High (Streams since Redis 5) | High | Very high |
| Hiring difficulty | Easy | Easy | Medium | Medium |

## Decision

Choose **B** for events that must be delivered (new messages, edits, recalls, reactions, membership changes, receipts), and **A** for transient signals that may be lost (typing, presence; ADR-0011).

Mechanism:

1. **Registry:** when a connection is authenticated, the gateway writes `device_id → gateway_id` into the user's routing structure in Redis/Valkey, refreshes it by heartbeat, and it expires if the gateway dies.
2. **Fan-out after commit:** after the transaction storing the message commits, the API gets the member list (cached in Redis/Valkey, maintained by Messaging), looks up the registry, groups devices by gateway and runs `XADD` with one entry per relevant gateway (in one pipeline). A group of 500 people with 150 online devices on 2 gateways produces 2 `XADD` commands, not 150.
   - **Membership version** (added after comment `RV-006`): the `conversations` row has a `membership_version`, incremented in every transaction that adds/removes members. The send transaction reads this value while locking the conversation row (in the same `RETURNING` as `seq`). The membership cache stores its version; fan-out **uses the cache only when the version matches**, and otherwise rereads the list from PostgreSQL and overwrites the cache. As a result, someone just removed from the group never receives a message with a `seq` after the removal, even if the cache has not been updated yet.
3. **Reading at the gateway:** each gateway reads its own stream from the last processed ID. When it loses and regains its Redis connection, it continues from that ID: **no events are lost** within the stream's limits.
4. **Stream limits:** `MAXLEN ~ 100000` or 10 minutes (`ASSUMPTION`). If a gateway finds that its last ID has been trimmed (interruption too long), it sends `resync_required` to all connections; clients catch up by `seq` (ADR-0009).
5. **The final safety net is `seq`:** any realtime delivery path may fail; the client detects a `seq` gap and catches up by itself. Fan-out determines only latency, not correctness.
6. **Repairing missed fan-out:** if the API dies between commit and `XADD`, a consumer of the `message.created` event (from the outbox, ADR-0014) checks the message's "fanned out" mark (a Redis/Valkey key with a TTL); if it is missing after 5 s (`ASSUMPTION`), it fans out again. Clients deduplicate by `seq`.
7. **Ports:** `RealtimeFanout` (written by the API) and `GatewayInbox` (read by the gateway). The default adapter is Redis Streams, replaceable with NATS JetStream when needed.
8. **Dead gateways** (added after comment `RV-013`): each gateway instance has a new ID on every start and holds a liveness key `rt:gw:{id}:alive` (TTL 30 s, refreshed every 10 s). Fan-out skips gateways without a liveness key; registry entries pointing to that gateway expire by TTL; a scheduled job in the worker deletes the stream of a gateway that has been dead for more than 10 minutes. Devices of the dead gateway reconnect elsewhere and catch up by `seq`.

Redis/Valkey: use **Valkey 8** (BSD) or a protocol-compatible Redis; all code uses commands common to both (provider details in ADR-0019).

## Consequences

- Positive: no events lost when a gateway briefly disconnects; the number of fan-out commands is proportional to gateways, not members; no extra infrastructure.
- Negative: the API must look up the registry for every message; Redis/Valkey becomes a critical dependency of the realtime path (the REST path still works when it fails, `NFR-015`). A single Redis node limits throughput.
- Follow-up: metrics for stream length per gateway and read lag; an alert when a gateway falls behind.

## Conditions for revisiting

- Fan-out throughput > 20,000 `XADD`/second or sustained Redis/Valkey CPU > 60% (`ASSUMPTION`).
- Number of gateways > 50, or groups > 500 members (then move to routing by conversation: the gateway subscribes to the conversations of connected users, as Discord fans out by guild).
- Moving to multi-region.

Then: replace the adapter with NATS JetStream (subject per gateway or per conversation).

## Recommendations & future extensions

- Measure `XADD` per message in M2 to confirm the assumption about grouping by gateway.
- Phase 2: agent token streaming also goes through the gateway streams, but deltas are merged over about 50 ms to limit the number of commands.

---
title: "ADR-0008: At-least-once with idempotent processing; ACK after durable storage"
status: approved
adr_status: accepted
related:
  - ./ADR-0004-realtime-protocol.md
  - ./ADR-0005-gateway-pubsub.md
  - ./ADR-0007-ids-and-ordering.md
  - ./ADR-0009-reconnect-multidevice-sync.md
---

# ADR-0008: At-least-once with idempotent processing; ACK after durable storage

## Purpose & audience

States exactly what the system promises about message delivery, and the mechanism that keeps the promise. Audience: backend and frontend engineers, QA. This is the ADR that the reconciliation tool (`KPI-13`, `18`, `19`) verifies.

## Context

- Unstable networks: a send request may reach the server while the response does not reach the client.
- `NFR-011`: 0 messages lost after ACK; `NFR-012`: no duplicates and no ordering errors on the client.
- Exactly-once over a network is unattainable; only *effectively* exactly-once is possible, through at-least-once plus deduplication.

## Decision drivers

1. A simple promise that can be verified by tests.
2. No duplicate messages when the client resends.
3. The client knows for certain when a message is safe.

## Options

**A. At-least-once + idempotent:** the client resends until it gets an ACK; the server deduplicates by `client_msg_id`; ACK only after commit.
**B. At-most-once:** send once, never resend; messages are lost on network errors.
**C. ACK before durable storage** (e.g. after placing it in an in-memory queue) to reduce latency.

## Comparison

| Criterion | A. At-least-once + idempotent | B. At-most-once | C. Early ACK |
|---|---|---|---|
| Operational complexity | Low | Low | Medium |
| Performance | The ACK waits for one commit (~a few ms) | Fastest | Fast |
| Scalability | Good | Good | Good |
| Cost | One additional unique index | 0 | 0 |
| Risk | Low | **Messages lost** | **Acknowledged messages lost** when the process dies |
| Lock-in | None | None | None |
| Maturity | Standard pattern (WhatsApp, Matrix `txnId`) | — | — |
| Hiring difficulty | Easy | Easy | Easy |

## Decision

Choose **A**. The system's promise:

> **An acknowledged message has been stored durably, has a unique `seq` in its conversation, and will reach every device of every member with read access at least once; the client displays each message exactly once, in `seq` order.**

Mechanism:

| Step | Side | Mechanism |
|---|---|---|
| 1 | Client | Generates the `client_msg_id` when composing; stores the message in a durable send queue (IndexedDB) before sending (`FR-050`) |
| 2 | Client | `POST /v1/conversations/{id}/messages` with the `client_msg_id`; timeout 10 s; resends with exponential backoff + jitter and the same `client_msg_id` |
| 3 | Server | Constraint `UNIQUE (conversation_id, sender_id, client_msg_id)`. If it already exists: return `200` with the stored message (same `id`, `seq`), create nothing new, and do not fan out again |
| 4 | Server | Stores the message, allocates the `seq` and writes the outbox in one transaction; returns `201` (ACK) **only after commit** |
| 5 | Server | Fans out after commit (ADR-0005), with a mechanism to repair missed fan-out |
| 6 | Receiving client | Deduplicates by `(conversation_id, seq)`; on a `seq` gap, fetches the missing messages before displaying; sends `ack_delivered` |
| 7 | Sending client | On ACK, replaces the temporary message with the one that has a `seq`; if the realtime event for this message arrives before the ACK, it is matched by `client_msg_id` |

**Deviation from the prompt:** the prompt specifies the constraint `UNIQUE(sender_id, client_msg_id)`. `conversation_id` is added in front so that (a) every unique index of `messages` contains the partition key, allowing partitioning later without changing constraints (ADR-0006); (b) the deduplication scope is still correct, because `client_msg_id` is a UUID and collisions between two conversations do not occur in practice.

**Keeping deduplication records:** indefinitely (they are the message rows themselves). Sending messages needs no separate idempotency table. Other REST endpoints use the `idempotency_keys` table with 24-hour retention (`ASSUMPTION`).

**Resend limit:** the client stops resending automatically when it receives a permanent error (`4xx` except `408`, `429`) and marks the message as "failed".

## Consequences

- Positive: a clear, verifiable promise; acknowledged messages are never lost.
- Negative: ACK latency includes one commit (already accounted for in `NFR-002`); a more complex client (durable queue, deduplication).
- Follow-up: the reconciliation tool runs in load tests and chaos tests (`QS-003`).

## Conditions for revisiting

- Commit latency p95 > 50 ms prevents `NFR-002` from being met.

## Recommendations & future extensions

- Phase 2: agent actions with side effects (approval cards) use the same idempotency key pattern plus the outbox to achieve *effectively* exactly-once with external systems.

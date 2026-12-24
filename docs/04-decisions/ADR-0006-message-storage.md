---
title: "ADR-0006: Store messages in PostgreSQL"
status: approved
adr_status: accepted
related:
  - ./ADR-0007-ids-and-ordering.md
  - ./ADR-0019-hosting-platform.md
  - ./ADR-0022-data-retention-deletion.md
  - ../01-requirements/quality-attributes.md
---

# ADR-0006: Store messages in PostgreSQL

## Purpose & audience

Fixes the primary store for messages and business data, and its scaling path. Audience: engineers, SRE. Revisit when storage or throughput reaches the thresholds at the end of the file.

## Context

- Load model (`quality-attributes.md`, section 1): ~120,000 messages/day, ~45 million rows/year at launch; ~4.5 billion rows/year at 1 million MAU (`ASSUMPTION`).
- Transactions are needed to allocate a contiguous `seq` and check membership atomically (ADR-0007), with the outbox in the same transaction (ADR-0014).
- 0 messages lost after ACK (`NFR-011`); operated by one engineer.

## Decision drivers

1. ACID transactions for `seq` allocation and the outbox.
2. One store for all business data at launch, reducing operations.
3. A managed offering with backups and PITR.
4. A scaling path to billions of rows.

## Options

**A. PostgreSQL** (managed), one primary + standby; partitioned when needed.
**B. ScyllaDB/Cassandra** for messages, PostgreSQL for the rest.
**C. MongoDB.**

## Comparison

| Criterion | A. PostgreSQL | B. ScyllaDB + PostgreSQL | C. MongoDB |
|---|---|---|---|
| Operational complexity | Low when managed | High: two stores, ScyllaDB needs ≥ 3 nodes | Medium |
| Performance | More than enough at launch (a few dozen messages/second) | Very high writes | Good |
| Scalability | One write primary; enough for a few thousand messages/second with partitioning (`ASSUMPTION`) | Nearly linear horizontally | Built-in sharding |
| Cost | Low | High (minimum cluster) | Medium |
| Risk | Write bottleneck at very large scale | No multi-row transactions as needed for `seq` + outbox; requires a different design | Multi-document transactions exist but are less natural; a poorer fit for an outbox |
| Lock-in | Low | Low | Medium |
| Ecosystem maturity | Very high (Npgsql, EF Core) | High | High |
| Hiring difficulty | Easy | Hard | Easy |

## Decision

Choose **A. PostgreSQL 17 or later, managed**, behind the `MessageStore` port (and the other repositories of each module).

- The `messages` table has the primary key `(conversation_id, seq)` plus a unique UUIDv7 `id`. History queries are always by `conversation_id` and a `seq` range (cursor, no `OFFSET`).
- Not partitioned at launch. **Partitioning threshold:** when `messages` > 200 million rows or the indexes no longer fit in memory (`ASSUMPTION`), move to hash partitioning by `conversation_id` (queries always include `conversation_id`). Every unique index already contains `conversation_id`, so partitioning is possible without changing constraints (ADR-0008).
- Durability: `synchronous_commit = on`, managed with a standby. **"0 messages lost when a node is lost" is only true when the standby is a synchronous replica** (e.g. AWS RDS Multi-AZ, Google Cloud SQL HA). Many low-cost providers use asynchronous replicas, in which case the RPO at failover is a few seconds. This choice is submitted to G1 (`OQ-003`).
- Backup: the provider's PITR, kept for 30 days; a daily logical backup to a bucket in another zone (ADR-0022, `backup-and-disaster-recovery.md`).

## Consequences

- Positive: one store, simple transactions, many tools; a natural outbox.
- Negative: a single primary limits write throughput; a partitioning plan and non-blocking migrations are needed (ADR-0020).
- Follow-up: include `conversation_id` in primary keys from the start; PgBouncer (or the provider's pooler) in transaction mode as connections increase.

## Conditions for revisiting

- Sustained message writes > 2,000 messages/second, or primary CPU > 60% for a long time after optimisation (`ASSUMPTION`).
- `messages` > 2 billion rows.
- Then: add a `MessageStore` adapter for ScyllaDB, keep PostgreSQL for conversations, members and the outbox; `seq` allocation moves to a per-conversation numbering service (see ADR-0007).

## Recommendations & future extensions

- Cold storage: messages older than N years can move to a compressed table/partition or object storage, read through the same port.
- A read replica for history reads when reads exceed 70% of the DB load.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-003` | Managed PostgreSQL with a synchronous replica (higher cost) or asynchronous (RPO of a few seconds at failover)? | `NFR-011`, `NFR-013`, cost | **Closed at G1:** Phase 1 runs self-hosted single-node PostgreSQL in the demo profile (ADR-0023), RPO ≤ 1 minute through WAL archiving; the synchronous replica stays in the reference topology | EM/PO |

---
title: "ADR-0010: Receipts as per-member last_delivered_seq and last_read_seq pointers"
status: approved
adr_status: accepted
related:
  - ./ADR-0007-ids-and-ordering.md
  - ./ADR-0009-reconnect-multidevice-sync.md
  - ../01-requirements/srs.md
---

# ADR-0010: Receipts as per-member `last_delivered_seq` and `last_read_seq` pointers

## Purpose & audience

Fixes how delivered and read states and the unread count are stored and propagated. Audience: engineers. Revisit when receipt updates make up most of the DB write load.

## Context

- `FR-060`, `061`, `071`, `BR-013`–`015`.
- A group of 500 people: storing receipts per message × per person means 500 rows per message.
- Counting unread messages with `COUNT(*)` per conversation causes N+1 and overloads the DB (mandatory failure mode).

## Decision drivers

1. O(1) writes each time a device reports delivered/read, not O(number of messages).
2. O(1) unread count per conversation.
3. The send path is not slowed down.

## Options

**A. Per-member pointers:** `last_delivered_seq` and `last_read_seq` on `conversation_members`, only increasing. A message's state is derived by comparing `seq`.
**B. A receipt table per message** (`message_id`, `user_id`, `delivered_at`, `read_at`).
**C. Pointers only in Redis/Valkey**, written to the DB periodically.

## Comparison

| Criterion | A. Pointers in the DB | B. Per message | C. Pointers in Redis/Valkey |
|---|---|---|---|
| Operational complexity | Low | Low | Medium (two storage places) |
| Performance | 1 `UPDATE` per report | N rows per message | Fastest |
| Scalability | Good; writes can be batched | Poor for large groups | Good |
| Cost | Low | High (storage) | Low |
| Risk | Hot writes when a large group reads at once | The table grows quickly | The latest updates are lost if Redis fails (acceptable) |
| Lock-in | None | None | None |
| Maturity | Pattern used by Matrix (read marker), Slack (`last_read`) | Common in small systems | — |
| Hiring difficulty | Easy | Easy | Easy |

## Decision

Choose **A**, written through a batching worker.

1. The client sends the frames `ack_delivered {conversation_id, seq}` and `mark_read {conversation_id, seq}` over WebSocket, at most once/second per conversation (batched on the client). Without a WebSocket, the equivalent REST calls are used.
2. The gateway pushes the commands to the stream `cmd:receipts` (Redis Streams). The worker reads in batches (≤ 500 commands or 200 ms, `ASSUMPTION`), merges by `(conversation_id, user_id)` keeping the largest `seq`, and then runs `UPDATE ... SET last_read_seq = GREATEST(last_read_seq, $seq)` after checking read access (`seq` within the `BR-008` window).
3. After writing, the worker fans out a `read_marker` event to **that person's other devices** (multi-device sync) and a `receipt` event to the senders of the related messages: always in 1-1; to all online members in groups ≤ 50 people; in groups > 50 people only the count is updated, batched every 2 s (`BR-015`).
4. **Unread count** = `conversations.last_seq − member.last_read_seq` (`BR-013`). Sending a message updates the sender's `last_read_seq` within the send transaction.
5. "Delivered" in a group = `min(last_delivered_seq)` of the other members ≥ `seq`; computed when needed for the viewer's own messages and not stored.

**Accepted trade-off:** the unread count includes system messages and recalled messages. In return the calculation is O(1), with no counting.

## Consequences

- Positive: writes are proportional to the number of reports, not messages; the unread count is cheap.
- Negative: receipts lag by up to ~1–2 s; the unread count can differ slightly from the number of "real" messages (system messages, recalled messages).
- Follow-up: a metric for receipt application lag; `QS-019`.

## Conditions for revisiting

- Receipt updates > 50% of all DB write statements.
- Users report significantly wrong unread counts: switch to counting "countable" messages with a separate counter.

## Recommendations & future extensions

- Phase 2: agents have their own read pointer (`member_type = agent`), used to know how far the context has been processed.

---
title: "ADR-0009: Sync on reconnect and across devices: compare conversation heads, then catch up by seq"
status: approved
adr_status: accepted
related:
  - ./ADR-0007-ids-and-ordering.md
  - ./ADR-0008-delivery-semantics.md
  - ./ADR-0010-receipts-read-pointers.md
  - ./ADR-0018-client-state-sync.md
---

# ADR-0009: Sync on reconnect and across devices: compare conversation heads, then catch up by `seq`

> **Partly superseded by [ADR-0026](./ADR-0026-no-inbox-cache.md):** the 2 s inbox cache in point 7 of the decision is dropped. The code still has it until STORY-0408. The rest stays in force, including the rate limit and the jitter in point 7.

## Purpose & audience

Fixes how a client recovers exactly what it missed after losing its connection, and how devices stay consistent. Audience: backend and frontend engineers. The endpoints are specified in step 6.

## Context

- `FR-070`–`072`: multiple devices, read state sync, bounded catch-up without duplicates or gaps.
- There are two different questions: (1) **which conversations** changed; (2) **within a conversation**, what changed.
- A reconnect storm (`QS-005`) can make 1,000 clients sync at once.

## Decision drivers

1. Correct: no change is missed, even when transactions commit out of order.
2. Bounded: thousands of messages are not dumped at once.
3. Cheap for the server when many clients sync simultaneously.
4. The client is not forced to keep overly complex state.

## Options

**A. Global sync token** (like Matrix `/sync`): the server keeps a change stream per user; the client sends a token and receives every change after it.
**B. Compare conversation heads** (inbox heads): the client fetches its conversation list by latest activity, each item with `last_seq`, `last_mod_seq` and the read pointer; it compares this with its local copy and catches up by `seq` and `mod_seq` on any conversation that differs.
**C. The client sends its entire local state** (`{conversation_id: seq}` for every conversation) and the server returns the difference.

## Comparison

| Criterion | A. Global token | B. Compare conversation heads | C. Send the entire state |
|---|---|---|---|
| Operational complexity | High; needs a change stream per user (N row writes per group message) or a transaction watermark | Low; uses existing data | Low |
| Performance | Good for reads; expensive for writes | One indexed query per page of 50 conversations | Large payload for people with many conversations |
| Scalability | Good if done right | Good; for most users only the first few conversations differ | Poor |
| Cost | High (write amplification) | Low | Low |
| Risk | A token based on a global sequence can **miss** transactions that commit late with a smaller number | Low; correctness is based on each conversation's `seq` | Low |
| Lock-in | None | None | None |
| Maturity | Matrix | Common pattern (IMAP CONDSTORE, many chat apps) | — |
| Hiring difficulty | Medium | Easy | Easy |

## Decision

Choose **B**.

1. **Step 1, which conversations changed:** `GET /v1/sync/inbox` returns pages of conversations ordered by `last_activity_at` descending, each with `last_seq`, `last_mod_seq`, `my_last_read_seq`, `my_last_delivered_seq`, personal settings and the conversation metadata version. The client compares them with its local copy and **stops paginating** when it reaches a page where every item matches and `last_activity_at` is older than the previous successful sync minus 5 minutes (`ASSUMPTION`, a safety margin far larger than the maximum duration of a transaction). `last_activity_at` is set from the DB primary's clock in the send transaction.
2. **Step 2, within a conversation:**
   - New messages: `GET .../messages?after_seq={local_last_seq}&limit=100`, repeated until done or until the **limit of 1,000 messages**. Beyond the limit, the client skips the middle part, loads the latest page and marks "older messages available" to be loaded on scroll (`FR-072`).
   - Changes to old messages: `GET .../changes?after_mod_seq={local_last_mod_seq}` returns messages that were edited, recalled or had reactions changed.
3. **Priority:** sync the open conversation first, then the conversations visible on screen, then the rest in the background.
4. **While online:** realtime events update directly; on a gap in `seq` or `mod_seq`, only that conversation catches up.
5. **When a full sync runs:** after every reconnection, on receiving `resync_required`, and when a tab becomes visible after being hidden > 60 s.
6. **Multi-device:** all of a person's devices are a single "member" for permissions and read pointers; the read pointer is shared per user (`conversation_members`), not per device. Read pointer changes are pushed to that person's other devices (ADR-0010).
7. **Reconnect storm protection:** sync endpoints have their own per-user rate limit; clients spread their reconnection with jitter (ADR-0004, `realtime-protocol.md`); inbox pages are cached briefly per user in the API (TTL 2 s, `ASSUMPTION`).

## Consequences

- Positive: correctness relies entirely on per-conversation `seq`/`mod_seq`; no write amplification.
- Negative: people with very many conversations that changed during a long offline period must load several inbox pages; accepted, because it is bounded and spread out in the background.
- Follow-up: index `conversation_members (user_id)` + `conversations (last_activity_at)`; sync tests with transactions committing in reversed order.

## Conditions for revisiting

- Catch-up p95 (`NFR-004`) > 3 s, or a typical user has > 500 active conversations.
- Phase 2 adds many kinds of changes not tied to a conversation: consider a per-user change stream (option A) for those only.

## Recommendations & future extensions

- Native mobile uses this mechanism as is; a "silent" push can trigger a background sync.

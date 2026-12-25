---
title: "ADR-0026: No inbox cache: every sync reads PostgreSQL"
status: approved
adr_status: accepted
related:
  - ./ADR-0009-reconnect-multidevice-sync.md
  - ../03-design/realtime-protocol.md
  - ../02-architecture/failure-modes.md
---

# ADR-0026: No inbox cache: every sync reads PostgreSQL

## Purpose & audience

Closes `OQ-028`: a cached inbox page can hide a message from a client that has just connected. Audience: backend and frontend engineers. It replaces **only the cache** in ADR-0009 §7; the per-user rate limit and the reconnection jitter there stay in force, as does the rest of ADR-0009. **The code still has the cache until STORY-0408 is done.**

## Context

- ADR-0009 §7 caches inbox pages for 2 s per user (`ASSUMPTION`) to protect the database in a reconnect storm (`FM-01`, `QS-005`).
- The cache can lose a message for the client (`FR-072`): a page is cached, a message is stored and fanned out, the client connects, and its sync gets the cached page. The message is in neither, and it stays invisible until the next event in that conversation or the next full sync.
- The cache key contains the user ID (data-model §4). An entry can be used again only when the **same** user requests the **same** page within 2 s. In a storm 1,000 different users reconnect, so their first requests all miss.
- The other callers hardly profit either: polling without a WebSocket runs every 15 s, following pages have a cursor of their own, and the tabs of one browser are to share one connection (STORY-0405). What is left is several devices of one user, or a client that repeats a request.
- Measured in STORY-0205 with `EXPLAIN` on the development machine: the query took 12.6 ms for a user with 1,000 of 50,000 conversations. This is one run, not a load test.

## Decision drivers

1. No message is missed after a connection.
2. The database survives a reconnect storm.
3. Few rules that a client can get wrong.

## Options

**A. No cache.** Every request reads PostgreSQL; the per-user rate limit and the jitter protect it.
**B. Skip the cache after a connection.** The client marks the sync that follows `hello_ok`, for example with a query parameter; other requests may use the cache.
**C. Keep the cache as decided.** A client closes the gap itself, by comparing `server_time` of the page and of `hello_ok`.

## Comparison

| Criterion | A. No cache | B. Skip after a connection | C. Keep it |
|---|---|---|---|
| Operational complexity | Lowest; one mechanism less | A parameter in the contract and two paths to test | A rule in every client |
| Performance | One query per request (12.6 ms measured for a large inbox) | The same in a storm, because every sync after a connection skips the cache | The same in a storm, because different users never share an entry |
| Scalability | Limited by PostgreSQL | Same as A in a storm | Same as A in a storm |
| Cost | Removes code | Adds code to the server and every client | None now; client code later |
| Risk | More queries when one user repeats requests; bounded by the rate limit | A client that forgets the marker misses messages without an error | The clocks of `api` and `gateway` differ, so the comparison can be wrong |
| Lock-in | None | The parameter becomes part of the API | The rule becomes part of the protocol |
| Ecosystem maturity | Ordinary | Ordinary | Unusual |
| Hiring difficulty | Easy | Easy | Medium |

## Decision

Choose **A** (approved by the EM/PO on 2026-12-25). The cache does not help in the case it was made for, and it can hide a message. B is correct when every client follows it, but it then skips the cache exactly in a storm, so it keeps the complexity without the benefit.

1. `GET /v1/sync/inbox` always reads PostgreSQL. The key `inbox:cache:*` is removed.
2. Kept from ADR-0009 §7: the per-user limit on sync endpoints (60 requests per 10 s, `ASSUMPTION`) and the full jitter of the client.
3. The page contains everything committed before its query started. A client that subscribes first (`hello_ok`) and then syncs therefore receives every message on at least one of the two ways, and removes duplicates by `seq`.

## Consequences

- Positive: `OQ-028` is closed without a rule for clients; less code, and no wait of up to 100 ms for a cache that does not answer.
- Negative: repeated requests of one user reach the database, at most as many as the limit allows.
- Follow-up in STORY-0408, before STORY-0404: remove `IInboxCache` and `ValkeyInboxCache`; add a test in which a message sent just before the request is always in the page; update data-model §4, `FM-01`, RB-03 ("keep the inbox cache on"), realtime-protocol and `docs/README.md` §8.
- Follow-up in STORY-1202 and STORY-1203: check the load on PostgreSQL in `QS-005`.

## Conditions for revisiting

- In `QS-005`, more than 1% of the API answers are `5xx`, or not every client is back within 60 s, **and** the inbox query is the cause. The first step is then the query or its indexes. A new cache has to be shared by different users or be invalidated on write.

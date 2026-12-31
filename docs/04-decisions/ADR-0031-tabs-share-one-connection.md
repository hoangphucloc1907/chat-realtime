---
title: "ADR-0031: One tab has the connection, every tab reads for its own screen, and a frozen tab loses its turn"
status: approved
adr_status: accepted
related:
  - ./ADR-0018-client-state-sync.md
  - ./ADR-0008-delivery-semantics.md
  - ./ADR-0011-presence.md
  - ../03-design/realtime-protocol.md
---

# ADR-0031: One tab has the connection, every tab reads for its own screen, and a frozen tab loses its turn

## Purpose & audience

Makes the item "Multiple tabs" of [ADR-0018](./ADR-0018-client-state-sync.md) precise, where the code of STORY-0405 is not literally what it says. **Everything else in ADR-0018 stays in force.** Audience: frontend engineers.

## Context

- ADR-0018: "only one tab holds the WebSocket **and runs the sync engine** (elected with the Web Locks API); the others receive updates through `BroadcastChannel` and read the same IndexedDB."
- Since STORY-0305 every tab has an engine of its own. Each change of the store is a transaction that can be repeated, so several engines do no harm.
- The Web Locks API passes a lock on when a tab closes or crashes, but not when the browser has frozen it: such a tab keeps the lock and does nothing.
- The gateway closes a connection that is silent for 60 s, and a person whose last connection has closed is offline after 5 s (F08).

## Decision drivers

1. No message is lost, sent twice or shown twice when another tab takes over.
2. The person does not appear offline while one tab lives.
3. A tab that does not answer holds nobody up.
4. Little code, no new dependency.

## Options

**A. Literally ADR-0018:** one engine. The other tabs ask it for every page, every opened conversation and every message to send, and wait for its answer.
**B. One connection, an engine in every tab.** The tab with the connection stores all events. The others read over REST only what their own screen needs, and send what was written in them. Whoever waits for a turn asks whether its holder is still there, and takes it when nobody answers.
**C. A `SharedWorker`** has the connection and the engine for all tabs.

## Comparison

| Criterion | A. One engine | B. One connection, engines in all tabs | C. `SharedWorker` |
|---|---|---|---|
| Operational complexity | High: a request protocol between tabs, with time limits and repetition | Low: ten small messages without answers that anybody waits for | Medium: one more bundle, and a session for the worker |
| Performance | Fewest requests | A conversation that is open in two tabs is read twice | Fewest requests |
| Scalability | One connection per browser | One connection per browser | One connection per browser |
| Cost | Rewrites the engine | About 700 lines | Rewrites the engine and the session |
| Risk | A frozen or slow tab holds up what others show and send | Two tabs may do the same for a moment; every step is safe to repeat | Not in Chrome for Android; the access token leaves the tab (ADR-0013) |
| Lock-in | None | None | None |
| Maturity | Common | Web Locks and `BroadcastChannel` are in every supported browser (`NFR-056`) | Older, less used |
| Hiring difficulty | Medium | Easy | Medium |

Support of `SharedWorker` in Chrome for Android is from memory and was not verified.

## Decision

Choose **B**.

1. The lock `chat-core.connection.{user}` decides which tab connects, also in the background. The lock `chat-core.send.{user}.{conversation}` decides which tab sends for a conversation, as before.
2. A tab that waits for more than 10 s asks over the channel. After two questions without an answer within 5 to 7.5 s each it takes the lock (`steal`), at most 25 s after the last sign of life (all `ASSUMPTION`). With a last ping up to 25 s earlier this stays below the 60 s of the gateway.
3. A tab that the browser is about to freeze (`freeze`, `pagehide`) gives its locks back at once and does not touch the local store before it goes on.
4. A tab without the connection reports what was read over REST (`POST …/read`), and asks over REST for what its screen shows.
5. The channel never carries message content or tokens, only IDs, states and presence.
6. Without Web Locks or `BroadcastChannel` every tab connects by itself while somebody looks at it, and the newest one replaces the others (`4002`).

## Consequences

- Positive: closing, crashing or freezing a tab is one case, and a tab never waits for another one to show something.
- Negative: reading in a tab without the connection costs one REST request per second and conversation at most.
- Negative: a tab that is stopped in the middle of an IndexedDB transaction holds up the store for all tabs. The application cannot end somebody else's transaction. Chrome does not freeze a tab whose lock or transaction others wait for (see References).

## Conditions for revisiting

- A client that works offline with a Service Worker: it could have the connection.
- `POST …/read` or the reads of a second tab show in the load of the api.

## References

Read on 2026-12-31 at these tags; no code was copied.

- `pubkey/broadcast-channel` 7.3.0, MIT: `src/leader-election-web-lock.js`. Waits for the lock without a limit, so a frozen leader is never replaced. Four dependencies.
- `supabase/supabase-js` v2.121.0, MIT: `packages/core/auth-js/src/lib/locks.ts`. Takes the lock after a fixed time, also from a holder that is alive; it describes why the loser must not take it back. That rule was adopted: the loser gets in line again.
- Chrome, "Freezing on Energy Saver", <https://developer.chrome.com/blog/freezing-on-energy-saver>: which tabs are not frozen.

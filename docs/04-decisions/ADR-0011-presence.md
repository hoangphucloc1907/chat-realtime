---
title: "ADR-0011: Presence through heartbeats, TTL and subscriptions to people on screen"
status: approved
adr_status: accepted
related:
  - ./ADR-0005-gateway-pubsub.md
  - ../01-requirements/srs.md
---

# ADR-0011: Presence through heartbeats, TTL and subscriptions to people on screen

## Purpose & audience

Fixes how online status, last seen and typing are computed and broadcast. Audience: engineers. Revisit when presence makes up most of the realtime traffic.

## Context

- `FR-062`–`064`, `BR-016`, `BR-017`.
- Presence is the largest source of traffic in many chat systems if every status change is broadcast to everyone related.
- Losing some updates is acceptable; durability is not needed.

## Decision drivers

1. Traffic proportional to the number of people **viewing** the status, not to the total number of contacts.
2. Respect status hiding and viewing rights.
3. No DB write per heartbeat.

## Options

**A. Push to everyone related** on every status change.
**B. Subscribe to people on screen:** the client subscribes to the presence of at most N people visible on screen; the gateway subscribes to the corresponding presence channels.
**C. The client polls** the status of the people on screen periodically.

## Comparison

| Criterion | A. Broadcast to everyone related | B. Subscribe by visibility | C. Polling |
|---|---|---|---|
| Operational complexity | Low | Medium | Low |
| Performance | Poor: one person in 10 groups of 500 people → 5,000 broadcasts | Good | High latency, large read load |
| Scalability | Poor | Good | Medium |
| Cost | High | Low | Medium |
| Risk | Presence storm during a reconnect storm | The number of subscriptions must be limited | Wasteful when nobody's status changes |
| Lock-in | None | None | None |
| Maturity | Common in small systems | Slack moved to a subscription model (presence subscription) as it scaled | Common |
| Hiring difficulty | Easy | Easy | Easy |

## Decision

Choose **B**.

1. **Source of truth:** a user is online if at least one connection is alive. The gateway holds the key `presence:{user_id}` in Redis/Valkey with a TTL of 60 s, refreshed by heartbeat (client ping every 25 s). When the key expires or the last connection closes, the user is offline.
2. **Last seen:** written to the DB on the online → offline transition, and at most once every 5 minutes while online (`ASSUMPTION`); not on every heartbeat.
3. **Subscription:** the client sends `presence_subscribe {user_ids[]}` with at most 100 people (`ASSUMPTION`), replacing the previous list. The gateway checks permission (`BR-016`: shares at least one conversation; not hiding status; not blocked) through a cache in Redis/Valkey and then subscribes to the Pub/Sub channel `presence:{user_id}`.
4. **Publishing:** when a status changes, the gateway publishes to that person's channel; **limited to 1 change every 10 s per person** (`ASSUMPTION`), with the last state winning, to stop flicker on unstable networks.
5. **Hiding status:** a person who hides their status is never published; the gateway refuses subscriptions from someone who is hiding (mutual, `BR-016`).
6. **Typing:** Pub/Sub channel per conversation, subscribed only by gateways with a device that has the conversation open; disabled for groups > 100 people (`BR-017`).
7. Lost presence updates (fire-and-forget Pub/Sub) are accepted: the TTL and the next subscription correct them.
8. Port `PresenceStore`; Redis/Valkey adapter.

## Consequences

- Positive: presence traffic is proportional to viewers; no DB write per heartbeat.
- Negative: status lags by up to 10 s (`FR-062`); the client must manage its subscription list.
- Follow-up: metrics for subscriptions per gateway and presence publishes per second.

## Conditions for revisiting

- Presence traffic > 30% of the frames sent to clients.
- Presence is needed for very large groups ("123 people online"): add an approximate per-conversation counter.

## Recommendations & future extensions

- Phase 2: agents have a special presence ("thinking", "running a tool") over the same channel, with an extensible status type.

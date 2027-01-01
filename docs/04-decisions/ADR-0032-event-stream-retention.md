---
title: "ADR-0032: Keep event streams for 24 hours, but nothing that a consumer has not confirmed"
status: approved
adr_status: accepted
related:
  - ./ADR-0014-transactional-outbox.md
  - ./ADR-0023-demo-on-demand-deployment.md
  - ./ADR-0027-automatic-outbox-replay.md
  - ../06-operations/capacity-and-cost.md
  - ../07-quality/reports/2027-01-01-m2-load.md
---

# ADR-0032: Keep event streams for 24 hours, but nothing that a consumer has not confirmed

## Purpose & audience

Decides how long domain events stay in the streams `events:{context}` in Valkey. Audience: EM/PO, backend engineers, operators. It replaces the part of ADR-0014 §8 about event streams; the 7 days of the outbox stay. Built in STORY-0316; until then the code keeps 7 days by age. Revisit as described at the end.

## Context

- ADR-0014 §8 keeps event streams for 7 days (`ASSUMPTION`). STORY-1202 measured 1,212 bytes in the stream for one short text message. With the 120,000 messages a day of the load model that is 145 MB a day and **about 1 GB in 7 days** (calculated). The plan gives Valkey 512 MB.
- Valkey runs with `noeviction`. At its memory limit it refuses to write, also for the fan-out: messages are stored, but no longer arrive live. **The limit itself is only planned:** `deploy/valkey/valkey.conf` sets no `maxmemory` and Compose no limit, so today Valkey would take memory from everything else on the host until the system ends a process.
- The outbox in PostgreSQL has the same events, and `replay-outbox` publishes them again (RB-06).

Three things were found in the code and with Valkey 9.1.5 on 2027-01-01 while this was written:

| Finding | Evidence |
|---|---|
| **Events are deleted by age alone,** also when no consumer has read them | `XADD … MINID` in `ValkeyEventBus`; `XTRIM … MINID` in `ValkeyConsumerGroup`, every 10 s |
| **Nobody notices such a loss.** `chat_consumer_lag` even falls | A group had 90 entries to read. After 40 of them were trimmed its `lag` was 50, and 0 after all were trimmed; `max-deleted-entry-id` stayed `0-0` |
| **A replay goes back to Valkey as a whole.** | `replay-outbox` resets `published_at` for the interval, and the relay adds all of it to the stream again. 7 days at once would need the 1 GB that is not there |

**Why age alone is dangerous with 24 hours:** the demo profile runs on demand (ADR-0023). Suppose a host is switched off on Friday while a consumer still has events to read. On Monday all of them are older than 24 hours: each consumer reads up to 50 and then trims the rest, unread (read from the code, not tried). With 7 days a weekend does no harm.

## Decision drivers

1. Valkey does not run full in normal operation.
2. No event disappears unread without anybody noticing, also when the system was off or a consumer stood still.
3. Little code, and nothing new to operate.

## Options

**A. 7 days as today, with more memory for Valkey:** about 2 GB instead of 512 MB.
**B. 24 hours by age alone:** one constant changes.
**C. 24 hours, but nothing that a group has not confirmed, and 7 days at most:** an entry is deleted when it is older than 24 hours and every group of the stream has confirmed it, and in any case after 7 days.
**D. Delete at once what every group has confirmed,** and 7 days at most.

## Comparison

| Criterion | A. 7 days, more memory | B. 24 h by age | C. 24 h, confirmed only | D. At once |
|---|---|---|---|---|
| Operational complexity | Low | Low, but every pause longer than 24 h needs `replay-outbox` by hand | Low | Low; a new consumer needs a replay every time |
| Performance | Unchanged | Unchanged | One more look at the groups every 10 s | As C |
| Scalability | 1 GB for each 120,000 messages a day | 145 MB for the same | As B; grows while a consumer stands still | Smallest |
| Cost | 1.5 GB more on a host with 8 GB, of which ~6 GB are planned | One line | A small change in two classes and tests (estimate) | As C |
| Risk | The same limit comes back with seven times less growth | **Unread events are lost silently,** for example after a weekend | While a consumer stands still for more than about 3 days, the memory fills as today | New consumers and mistakes in a consumer find nothing to read again |
| Lock-in | None | None | None | None |
| Ecosystem maturity | Standard | Standard (`MINID`) | Own rule on standard commands (`XINFO GROUPS`, `XPENDING`, `XTRIM MINID`) | As C |
| Hiring difficulty | Easy | Easy | Easy | Easy |

## Decision

Choose **C** (approved by the EM/PO on 2027-01-01). It needs as little memory as B in normal operation and loses no more than today. B is simpler, but whatever is unread when the host is switched off for more than a day can be lost, and nobody would see it.

1. An entry of `events:{context}` is deleted when it is older than **24 hours** (`ASSUMPTION`: long enough to notice a mistake of a consumer the next day) **and** every consumer group of the stream has confirmed it.
2. After **7 days** it is deleted in any case, as today. So a group that nobody uses any more cannot keep entries for ever, and content does not stay longer than promised (data-model §4).
3. Only the consumers trim. The relay adds entries without `MINID`, because it does not know what was confirmed.
4. When rule 2 deletes entries that a group has not confirmed, the worker logs an error and counts them in a metric.
5. `replay-outbox` takes at most 24 hours at once. RB-06 says to wait until the consumers have caught up before the next part.
6. The outbox keeps published events for 7 days, as ADR-0014 decided.

### Limits

- **Age is no limit for the memory.** At the 100 messages per second of the load test the stream grows by 121 KB per second and would fill 512 MB in about 70 minutes, with every option but D. At the launch level a day has 120,000 messages, 1.4 per second on average. Long texts take more: a text has up to 4,000 characters (`BR-009`).
- A consumer that is switched off by its flag still has its group, so it holds entries back for up to 7 days. At the launch level Valkey would be full after about 3 days. An alert has to come before that.

## Consequences

- Positive: about 145 MB instead of 1 GB for event streams at the launch level (calculated). Copies of message content leave Valkey earlier. Losses become visible.
- Negative: a **new** consumer finds the last 24 hours instead of 7 days by itself; for more it needs `replay-outbox`, part by part. Every other consumer skips the copies (`processed_events`).
- Follow-up in STORY-0316, before the first deployment:
  - `maxmemory` for Valkey, so that the plan is true and a full Valkey cannot harm PostgreSQL on the same host;
  - the change in `ValkeyEventBus` and `ValkeyConsumerGroup`, the metric, and the limit of `replay-outbox`;
  - tests: a worker that starts after three days reads everything; a slow group holds entries back and another one does not lose them; after 7 days they go and are counted; a group without a consumer does not keep them for ever;
  - data-model §4, events-catalog, extensibility §4, environments-and-config, data-inventory, RB-06, `FM-23` and capacity-and-cost say 24 hours.
- Follow-up in STORY-1201: an alert when Valkey uses more than 70% of its memory (`ASSUMPTION`).

## Conditions for revisiting

- The streams take more than 250 MB on a normal day, or more than 200,000 messages a day are sent (`ASSUMPTION`, half of the memory of Valkey).
- A consumer needs events older than 24 hours regularly.
- Valkey can delete an entry by itself once all groups have confirmed it: then D costs nothing.

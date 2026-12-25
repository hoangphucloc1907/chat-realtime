---
title: "ADR-0027: Keep appendfsync everysec and replay the last 10 seconds of the outbox when a relay takes over"
status: approved
adr_status: accepted
related:
  - ./ADR-0014-transactional-outbox.md
  - ./ADR-0023-demo-on-demand-deployment.md
  - ../02-architecture/failure-modes.md
  - ../06-operations/runbooks.md
---

# ADR-0027: Keep `appendfsync everysec` and replay the last 10 seconds of the outbox when a relay takes over

## Purpose & audience

Closes `OQ-027`: events that are marked as published can be lost when the host crashes. Audience: backend engineers, operators. It adds to ADR-0014 (relay) and keeps the persistence setting of ADR-0023. **The code does not replay by itself until STORY-0314 is done;** until then the command `replay-outbox` is run by hand after a host crash (RB-06).

## Context

- The relay marks an event with `published_at` after `WAITAOF` has confirmed it (ADR-0014).
- With `appendfsync everysec`, Valkey 9.1.5 answers `WAITAOF` before the data is on disk: 20 of 20 confirmations came after a single `fdatasync` (`strace`, STORY-0302; [aof.c](https://github.com/valkey-io/valkey/blob/9.1.5/src/aof.c)). When the **host** crashes, events of about the last second are marked as published and are gone (`FM-23`).
- While a sync to disk is still running, `flushAppendOnlyFile` postpones the next write for up to 2 s, so the loss can be somewhat larger than 1 s.
- Killing only Valkey loses nothing: the operating system still has the data (`CE-06`).
- Messages are never affected. PostgreSQL is the source of truth; what is lost is the work of consumers.

### Do consumers really remove duplicates?

Checked in the code on 2026-12-25, branch `dev`:

| Question | Result |
|---|---|
| Which consumers exist? | **None in the application.** `AddEventConsumer` is called only in the integration tests. The nine consumers in events-catalog §3 are still to be built |
| Is there a common check? | Yes. Every consumer registered with `AddEventConsumer` runs in `ValkeyConsumerGroup`, which looks up `(consumer, event_id)` in `platform.processed_events`, calls the handler, records the event and then acknowledges it. A consumer cannot skip this by mistake |
| Is the check atomic with the work? | **No.** The lookup, the work and the record are separate steps. If the process dies after the work and before the record, the work runs again. If two processes receive two copies of one event at the same time, both can find it unprocessed |
| What does this mean here? | An event that was completed is skipped, so a replay is safe for it. An event **in progress** at that moment can run twice. A replay when a relay takes over makes this more likely than today, because during a deploy the old worker may still be handling the event |

So the framework covers the normal case, and the work of each consumer MUST still be safe to repeat (events-catalog §3, `IEventConsumer`). This has to be tested in the story of every consumer.

## Decision drivers

1. No event is lost in a host crash, without depending on an operator who remembers a command.
2. The normal path stays fast.
3. Little code, and a wrong step leads to duplicates, never to a loss.

## Options

**A. `everysec` with an automatic replay:** a relay that gets the lock first publishes the events again whose `published_at` lies within 10 s before the largest `published_at`.
**B. `appendfsync always`:** every write is on disk before the answer.
**C. `everysec` with the command by hand** (today, RB-06).

## Comparison

| Criterion | A. Automatic replay | B. `always` | C. By hand |
|---|---|---|---|
| Operational complexity | Low; nothing to do after a crash of the shared host | Lowest | High; an operator has to notice the crash and know the interval |
| Performance | Normal path unchanged; each takeover publishes about 10 s of events again | About 1.8 ms more per write round trip (development machine), also for realtime streams, limits and caches in the same Valkey | Unchanged |
| Scalability | The replay grows with the event rate × 10 s | Limited by the sync rate of the disk | Unchanged |
| Cost | A small change in the relay and its tests | One line of configuration | None |
| Risk | Covers only the case below; duplicates on every start | Slower realtime delivery on a slow disk; a lost volume is still lost | **Events stay lost when nobody runs it** |
| Lock-in | None | None | None |
| Ecosystem maturity | Own code on a standard pattern (at-least-once) | Standard setting | Own command |
| Hiring difficulty | Easy | Easy | Easy |

## Decision

Choose **A** (approved by the EM/PO on 2026-12-25).

1. Valkey keeps `appendfsync everysec`.
2. When a relay gets the advisory lock, and before it publishes anything new, it publishes again every event with `published_at >= max(published_at) - 10 s`.
3. The interval counts back from the largest `published_at`, not from now: the system may have been off for hours. The largest value is never later than the crash, and both values come from the clock of PostgreSQL.
4. **10 s is an `ASSUMPTION`:** about five times the 2 s for which Valkey postpones a write. To be checked with a crash of a virtual machine under load, by comparing the outbox with the streams.
5. **The events MUST NOT be reset to `published_at = NULL`**, as `replay-outbox` does. A relay gives up the lock after every error and takes it again. Each round would then move the largest `published_at` back by another 10 s, and an outage of Valkey would replay more and more of the outbox. The relay reads the interval, publishes it, and sets `published_at = now()` only after the confirmation; a failed round changes nothing.
6. `replay-outbox` stays for the cases below.

### Limits

- It is enough **only when Valkey and the worker run on the same machine**, as in the profiles `local` and `demo`: a crash of the host then also ends the relay, and the next start gets the lock again. When only the machine of Valkey crashes, the relay keeps its lock and nothing is replayed. The reference topology (ADR-0019) uses a replica and `WAIT` instead.
- **A lost Valkey volume still needs `replay-outbox`** (RB-06): events that consumers had not read can be much older than 10 s.
- Commands in `cmd:receipts` and entries of the gateway streams are not in the outbox and are not replayed (`FM-23`: accepted, clients catch up by `seq`).
- A disk that needs longer than 10 s to sync loses more than the replay covers.

## Consequences

- Positive: a host crash needs no manual step in the demo profile; the normal path keeps its speed.
- Negative: every start of a worker, also in a deploy, publishes up to 10 s of events twice; each copy costs every consumer one lookup in `processed_events`.
- Follow-up in STORY-0314, before M2: the change in `OutboxRelay`; tests for the interval, for repeated failures without moving further back, and for two workers during a takeover; update RB-06, `FM-23`, events-catalog, environments-and-config and `docs/README.md` §8.

## Conditions for revisiting

- Valkey and the worker move to different machines.
- A test or an incident shows a loss that is older than 10 s.
- The replay publishes more than 10,000 events per takeover (`ASSUMPTION`), or a consumer cannot be made safe to repeat.
- Valkey confirms `WAITAOF` only after the sync with `everysec`: the replay is then unnecessary.

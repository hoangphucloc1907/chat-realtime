---
title: "ADR-0018: Web client architecture and client-side state sync"
status: approved
adr_status: accepted
related:
  - ./ADR-0008-delivery-semantics.md
  - ./ADR-0009-reconnect-multidevice-sync.md
  - ./ADR-0003-backend-language-framework.md
  - ./ADR-0031-tabs-share-one-connection.md
---

# ADR-0018: Web client architecture and client-side state sync

## Purpose & audience

Fixes the web framework and how the client holds, updates and syncs conversation state. The item "Multiple tabs" of the decision is supplemented by [ADR-0031](./ADR-0031-tabs-share-one-connection.md). Audience: frontend engineers.

## Context

- `CON-003`: responsive web SPA; no SEO needed (every screen is behind sign-in).
- The client must: keep a durable send queue (`FR-050`), deduplicate and order by `seq`, detect gaps, catch up (ADR-0009) and apply realtime events.
- Several tabs of the same user in one browser.
- `NFR-007`: initial JS bundle ≤ 250 KB compressed.

## Decision drivers

1. Correctness of conversation state (by `seq`) is the responsibility of a single place in the client.
2. The app reopens quickly thanks to local data.
3. Little dependence on "black box" sync libraries.
4. One engineer can write and test it.

## Options

**A. Server state only:** TanStack Query fetches and caches in memory; WebSocket events invalidate the cache.
**B. A normalised local store in IndexedDB + an in-house sync engine** that applies events by `seq`; the UI reads from the store through reactive queries.
**C. An existing sync framework** (Replicache/Zero, ElectricSQL, PowerSync).

## Comparison

| Criterion | A. Server state only | B. Local store + sync engine | C. Sync framework |
|---|---|---|---|
| Operational complexity | Low | Medium | High (adds the framework's server component) |
| Performance | Reloads everything on reopening; many refetches on events | Reopens instantly; only the difference is synced | Good |
| Scalability | Poor with many events | Good | Good |
| Cost | Low | Writing the sync engine (`ASSUMPTION` 1–2 weeks) | Service fees or more operations |
| Risk | The durable send queue must still be written in-house; state diverges between caches | Own bugs; reduced by property-based tests for applying events | The framework dictates the data model and protocol, conflicting with ADR-0004, 0009 |
| Lock-in | Low | Low | High |
| Maturity | High | The base library (Dexie) is mature | Medium, changing quickly |
| Hiring difficulty | Easy | Medium | Hard |

## Decision

Choose **B**.

- **Framework:** React + TypeScript, built with Vite, a pure SPA (no Next.js, because SSR/SEO is not needed and a static SPA can be served from a CDN/object storage).
- **Local store:** IndexedDB through Dexie; tables `conversations`, `messages` (key `[conversation_id+seq]`), `pending_messages` (send queue), `sync_state` (pointers per conversation).
- **Sync engine** (a plain TypeScript module, independent of React and testable on its own): receives WebSocket events and REST results, applies them by the `seq`/`mod_seq` rules (ADR-0007, 0009), detects gaps, triggers catch-up, and manages the send queue and retries (ADR-0008).
- **Multiple tabs:** only one tab holds the WebSocket and runs the sync engine (elected with the Web Locks API); the others receive updates through `BroadcastChannel` and read the same IndexedDB. This saves connections and avoids duplicate processing.
- **UI:** reads from the store through reactive queries (`useLiveQuery`); TanStack Query for data outside sync (profile, settings, sessions).
- **Contracts:** TypeScript types generated from `openapi.yaml` and the JSON Schemas (ADR-0003).
- **Sign-out:** deletes the user's IndexedDB (`FR-004`).
- **Security:** IndexedDB holds message content on the device; accepted, as in every web chat app, and recorded in the threat model.

## Consequences

- Positive: fast reopening, works offline (reading and queueing sends), a single place responsible for correctness.
- Negative: the sync engine must be written and tested carefully; data is stored on the device.
- Follow-up: a test suite applying events with random order, duplicates and gaps.

## Conditions for revisiting

- Native mobile: reuse the sync engine design (ported to Swift/Kotlin) or consider a shared core.
- Sync bugs account for > 30% of bugs reported in beta: reconsider option C.

## Recommendations & future extensions

- A Service Worker for Web Push and static asset caching (an installable PWA, needed for Web Push on iOS).
- Phase 2: the sync engine also handles `message.delta` for `streaming` messages.

---
title: "ADR-0002: Modular monolith with process roles instead of microservices"
status: approved
adr_status: accepted
related:
  - ../02-architecture/architecture.md
  - ../02-architecture/extensibility.md
  - ./ADR-0004-realtime-protocol.md
  - ./ADR-0014-transactional-outbox.md
---

# ADR-0002: Modular monolith with process roles instead of microservices

## Purpose & audience

Fixes how the system is divided into modules and deployment units. Audience: engineers, and Staff Engineers during review. Revisit when the service-splitting conditions at the end of the file are met.

## Context

- One engineer (`CON-001`), minimal budget (`CON-004`).
- The WebSocket gateway behaves very differently from the rest: it holds long-lived connections, scales with the number of connections and needs draining during deploys. The API and worker scale with requests and with event volume.
- Phase 2 needs to add consumers, adapters and message types without modifying the core (`CON-008`).
- The prompt asks for a modular monolith that can be split into services, with the Realtime Gateway as the first candidate.

## Decision drivers

1. Operating and development costs suited to 1 person.
2. The gateway scales and deploys independently of the API from the start.
3. Clear, verifiable module boundaries, so that splitting out a service later only changes how calls are made.
4. Simple database transactions for the core invariants (`seq` allocation, membership).

## Options

**A. Single-process modular monolith:** every module in one process, including WebSocket.
**B. Modular monolith, one artifact, several process roles:** one codebase and one image, started with the role `api`, `gateway` or `worker`. Modules communicate through public in-process interfaces and domain events.
**C. Microservices from the start:** each bounded context is a service with its own database.

## Comparison

| Criterion | A. Single process | B. One artifact, several roles | C. Microservices |
|---|---|---|---|
| Operational complexity | Lowest | Low: 1 image, 3 ways to run | High: many pipelines, service discovery, mandatory distributed tracing |
| Performance | Good, but GC and REST load affect the gateway | Good; gateway resources are separate | Adds network latency between services |
| Scalability | Poor: the whole block must be replicated to add connections | Good: each role scales separately | Best in theory |
| Cost | Low | Low | High (many minimum instances) |
| Risk | Deploying the API drops every WebSocket connection | Module boundaries may erode if not checked | Distributed too early; wrong boundaries are expensive to fix |
| Lock-in | Low | Low | Low, but hard to merge back |
| Ecosystem maturity | High | High (a common pattern in .NET) | High |
| Hiring difficulty | Easy | Easy | Requires distributed systems experience |

## Decision

Choose **B**.

**Bounded contexts (modules):**

| Module | Owns | Notes |
|---|---|---|
| Identity | Users, credentials, sessions, devices, data export/deletion (coordination) | |
| Messaging | Conversations, members, messages, `seq`, reactions, receipts | **Merges Conversation and Messaging** from the prompt's suggestion, see below |
| Realtime Gateway | WebSocket connections, routing to devices | No database access |
| Presence | Online status, last seen | |
| Media | Files, presigned URLs, image processing | |
| Notification | Push subscriptions, grouping, sending push | |
| Trust & Safety | Blocking, reports, account suspension, admin tools | |
| Search | Message search index | Could |
| Platform (not a domain) | Outbox, event bus, hook pipeline, audit log, feature flags, rate limiting | Shared library |

**Why Conversation and Messaging are merged.** The most important invariant of the system, "contiguous `seq` and read access by `joined_at_seq`", needs **the same transaction** for both the membership table and the message table: adding a member must atomically allocate a `seq` for the system message and set `joined_at_seq`; sending a message must atomically check membership and allocate a `seq`. Splitting the two modules would create a circular dependency or a cross-module transaction. In DDD terms, a conversation is an aggregate, and the module boundary should contain the whole aggregate. Matrix (shared room state and timeline) and Slack (shared channel and messages) are organised the same way. Inside Messaging, the namespaces `Conversations`, `Messages` and `Receipts` remain separate.

**Process roles:**

| Role | What it runs | Scales with |
|---|---|---|
| `api` | REST of all modules; fan-out after storing messages | Requests/second |
| `gateway` | WebSocket; reads the routing stream; handles transient signals | Number of connections |
| `worker` | Outbox relay, event consumers (push, image processing, receipts, search, analytics), scheduled jobs | Event volume |

**Boundary rules (MUST):**
1. A module calls another module only through its public `*.Contracts` project (interfaces, DTOs, events) or through domain events.
2. Each module owns its own PostgreSQL schema (`identity`, `messaging`, …); no module queries another module's schema.
3. Synchronous calls between modules do not share a database transaction. Cross-module consistency is achieved with events and idempotent operations.
4. Rules 1–3 are checked by architecture tests in CI (`NFR-040`).
5. No commercial mediator library; in-process dispatch uses minimal in-house code (MediatR and MassTransit moved to commercial licences in 2025; verify again when dependencies are fixed).

**Criteria for splitting a module into a service** (≥ 2 criteria required):
- Resource needs or scaling rhythm very different from the rest.
- A different deploy rhythm (e.g. deploying this module interrupts others).
- Owned by its own team.
- Fault or security isolation is required (e.g. processing untrusted files).

**Expected splitting order:** Realtime Gateway (already a separate role; only the repo/image needs splitting) → Media processing (isolates untrusted file processing) → Notification → Search. Messaging and Identity are split last.

## Consequences

- Positive: 1 pipeline, 1 image; the gateway deploys and scales separately; simple transactions for the core invariants.
- Negative: the Messaging module is larger than suggested and needs namespace discipline inside. The `gateway` role still loads the code of all modules, so the image is larger than necessary (acceptable).
- Follow-up: architecture tests (ArchUnitNET or NetArchTest) in M0; each module has a `Contracts` project.

## Conditions for revisiting

- One role needs > 8 instances while the others need only 2: consider splitting that role into a service.
- Build/test time exceeds 15 minutes because of the monolith's size (`NFR-044`).
- The team grows to ≥ 3 people owning different modules.

## Recommendations & future extensions

- Splitting the Gateway: see the guide in [extensibility.md](../02-architecture/extensibility.md). The gateway does not access the database and only talks to the rest through Redis/Valkey, so splitting it is mostly a matter of splitting the image.
- Phase 2 adds an `Agents` module under the same boundary rules.

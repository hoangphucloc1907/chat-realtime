---
title: "ADR-0003: Backend language and framework: .NET 10 (ASP.NET Core)"
status: approved
adr_status: accepted
related:
  - ./ADR-0002-modular-monolith.md
  - ./ADR-0004-realtime-protocol.md
  - ./ADR-0018-client-state-sync.md
---

# ADR-0003: Backend language and framework: .NET 10 (ASP.NET Core)

## Purpose & audience

Records the choice of language, runtime and base libraries of the backend. The EM/PO chose .NET (2026-11-17); this ADR records the rationale, the rejected options and the sub-choices within the .NET ecosystem. Audience: engineers. Revisit when changing the LTS version.

## Context

- `CON-002`: .NET backend by EM/PO decision, based on the engineer's skills.
- Must handle ~1,000 WebSocket connections at launch, with ×10 headroom per gateway (`QS-002`).
- The web client is written in TypeScript; the benefit of sharing types is lost if the backend is not TypeScript.

## Decision drivers

1. Existing skills of the only engineer (most important for a 1-person team).
2. WebSocket and asynchronous I/O performance.
3. Ecosystem for PostgreSQL, Redis/Valkey, OpenTelemetry, Testcontainers.
4. Long-term support (LTS).
5. Sharing contracts with the TypeScript client.

## Options

**A. .NET 10 LTS, ASP.NET Core** (Minimal API, Kestrel, `System.Net.WebSockets`).
**B. Node.js + NestJS (TypeScript).**
**C. Go** (net/http, a WebSocket library such as `coder/websocket`).

## Comparison

| Criterion | A. .NET 10 | B. NestJS | C. Go |
|---|---|---|---|
| Operational complexity | Low; one container image | Low | Lowest; static binary |
| Performance | High; Kestrel and `System.IO.Pipelines` handle tens of thousands of connections per node | Medium; one event loop, needs a cluster for CPU | High; cheap goroutines |
| Scalability | Good | Good with multiple processes | Good |
| Cost | Low | Low | Low |
| Risk | Low for an engineer who knows it | The engineer must learn it; uneven library quality | The engineer must learn it; few "complete" frameworks |
| Lock-in | Low (open source, MIT) | Low | Low |
| Ecosystem maturity | High: EF Core, Npgsql, StackExchange.Redis, OpenTelemetry .NET, Testcontainers for .NET | High | High |
| Hiring difficulty | Easy in Vietnam (large .NET market) | Easy | Medium |

The only significant weakness of A compared with B is not sharing types with the client. This is reduced by working **contract-first**: `openapi.yaml` and `asyncapi.yaml`/JSON Schema are the source of truth, TypeScript types are generated for the client, and the server is checked with contract tests (ADR-0016).

## Decision

Choose **A. .NET 10 LTS** (supported until November 2028). Do not use .NET 11 (STS, released November 2026) until there is a specific reason.

Sub-choices:

| Need | Choice | Notes |
|---|---|---|
| Web framework | ASP.NET Core Minimal API | Lightweight, endpoints separated by module |
| WebSocket | `System.Net.WebSockets` in ASP.NET Core, not SignalR | Rationale in ADR-0004 |
| Data access | EF Core 10 + Npgsql for most modules; direct SQL through Npgsql (or Dapper) for Messaging's hot path | The hot path needs control over locking statements and `RETURNING` |
| Migration | Numbered SQL scripts, run by a migration tool (e.g. DbUp or Grate) in the pipeline | EF auto-generated migrations are not used for large tables; control over `CONCURRENTLY` is needed (ADR-0020) |
| Redis/Valkey | StackExchange.Redis | |
| Observability | OpenTelemetry .NET | ADR-0017 |
| Input validation | FluentValidation or an in-house validator from JSON Schema | Fixed in M0 |
| Tests | xUnit, Testcontainers for .NET, architecture tests (ArchUnitNET or NetArchTest) | |
| In-process queues, backpressure | `System.Threading.Channels` with bounded queues | ADR-0004 |

## Consequences

- Positive: uses existing skills; ample performance; LTS stability.
- Negative: client and server use different languages; code generation from contracts must be maintained.
- Follow-up: pipeline generating TypeScript types from the contracts in M0; licence check for every dependency (some popular .NET libraries have moved to commercial licences).

## Conditions for revisiting

- A gateway does not reach 10,000 connections with ≤ 2 vCPU in the load test (`QS-002`).
- .NET 10 goes out of support (11/2028): upgrade to the next LTS.

## Recommendations & future extensions

- Consider Native AOT for the `gateway` role when it becomes a separate service, to reduce memory and startup time.
- Native mobile at a later stage generates its client from the same contracts.

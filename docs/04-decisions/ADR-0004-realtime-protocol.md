---
title: "ADR-0004: Realtime protocol: plain WebSocket with its own envelope; writes over REST"
status: approved
adr_status: accepted
related:
  - ./ADR-0005-gateway-pubsub.md
  - ./ADR-0008-delivery-semantics.md
  - ./ADR-0013-authentication-sessions.md
  - ./ADR-0016-protocol-api-versioning.md
  - ../02-architecture/architecture.md
---

# ADR-0004: Realtime protocol: plain WebSocket with its own envelope; writes over REST

## Purpose & audience

Fixes the realtime protocol between client and server and the division of work between REST and WebSocket. Answers `OQ-006` (SignalR or a custom protocol). Audience: backend and frontend engineers. The detailed frame specification is in `realtime-protocol.md` (step 6).

## Context

- Messages, receipts, presence and typing must be pushed from server to client with low latency (`NFR-001`).
- The prompt requires: a versioned envelope, a handshake with capability negotiation, both sides ignoring unknown fields (section 8.4); draining during deploys, backpressure (section 7).
- Future clients include native mobile (Swift, Kotlin) and agents (Phase 2); the protocol should not force the use of one platform's client library.
- The prompt mentions a "sticky load balancer" in section 7.1.

## Decision drivers

1. Full control over the frame format, versioning and capability negotiation.
2. Cross-platform clients without a dependency on a proprietary library.
3. Control over draining, backpressure and close codes.
4. As little in-house code as possible with 1 engineer.
5. A write path (sending messages) that is reliable, idempotent and easy to test.

## Options

**A. Plain WebSocket (RFC 6455) with a custom JSON envelope.**
**B. ASP.NET Core SignalR** (hubs, JSON or MessagePack protocol, Redis backplane).
**C. SSE for server → client, HTTP for client → server.**
**D. Socket.IO** (needs a Node.js server or an unofficial .NET port).

Division of writes, applicable to A/B/C:
**W1.** Send messages through WebSocket frames.
**W2.** Send messages and operations with side effects over REST; WebSocket is used only to push events down and for transient signals (typing, presence, receipts).

## Comparison

| Criterion | A. Plain WebSocket | B. SignalR | C. SSE + HTTP | D. Socket.IO |
|---|---|---|---|---|
| Operational complexity | Medium; in-house heartbeat and draining | Low at first; SignalR's Redis backplane is non-durable pub/sub | Low; plain HTTP through every proxy | High; different from the backend stack |
| Performance | High; low overhead | High | Good; one connection per direction, HTTP/2 reduces the cost | Good |
| Scalability | Good; own control over routing | Good, but tied to the backplane mechanism, making per-device routing hard | Good | Good (adapter) |
| Cost | Writing ~a few thousand lines | Low | Low | High (adds a Node.js runtime) |
| Risk | Own bugs in heartbeat/reconnect | Envelope and versioning are inside the SignalR protocol, making capability negotiation hard to add; mobile clients depend on the SignalR library | HTTP/1.1 connection limit per domain; no upstream channel for high-frequency typing | Two runtimes |
| Lock-in | None | Yes (Microsoft's protocol and client library) | None | Yes (Socket.IO protocol) |
| Ecosystem maturity | High (web standard) | High in .NET | High | High in Node.js |
| Hiring difficulty | Easy | Easy for .NET developers | Easy | Easy for Node.js developers |

| Criterion | W1. Writes over WebSocket | W2. Writes over REST |
|---|---|---|
| Complexity | The gateway must access the DB or call an RPC into the API | The gateway needs no DB; the API is the only place that writes data |
| Performance | A few ms faster | Fast enough: HTTP/2 keeps the connection, and the ACK is the HTTP response |
| Reliability | In-house request/response, timeouts and idempotency over WS | Reuses REST's idempotency keys, rate limits, auth and Problem Details |
| Testability | Harder | Easy: OpenAPI contract tests |
| References | Slack (RTM, discontinued); Matrix does not do this | Discord (sends over REST, the gateway mostly pushes down), Matrix (sends over REST, receives through `/sync`) |

## Decision

Choose **A + W2**:

1. **Plain WebSocket** at `wss://rt.<domain>/v1`, subprotocol `chatcore.v1` (`Sec-WebSocket-Protocol`). The JSON envelope has a version field; the client's first frame is `hello` with a list of capabilities; the server returns `hello_ok` with the accepted capabilities (ADR-0016).
2. **Writes over REST:** sending, editing and recalling messages, reactions and all conversation changes go through REST with an `Idempotency-Key`/`client_msg_id`. The HTTP response after durable storage **is the ACK** (ADR-0008).
3. **Upstream WebSocket** has only: `hello`, `ping`, `activity`, `ack_delivered`, `mark_read`, `typing`, `presence_subscribe`. The gateway forwards `ack_delivered`/`mark_read` to the worker through a command stream (ADR-0010); `typing` and presence go through transient pub/sub (ADR-0011). The client sends `activity {state: visible | hidden}` when the page's visibility changes (Page Visibility API); the gateway records "active device" in Presence so that Notification can decide whether to push (`BR-020`; added after comment `RV-003`).
4. **The gateway does not access PostgreSQL.** It only uses Redis/Valkey (tickets, routing, membership cache, event streams).
5. **No sticky sessions.** A WebSocket connection is a single TCP connection, so it is tied to one gateway for its whole lifetime; there are no multiple HTTP requests that must return to the same node (unlike Socket.IO/SignalR long-polling). The load balancer distributes connections by least-connections. Cookie affinity would only break rebalancing after a deploy. This is an **intentional deviation** from section 7.1 of the prompt, submitted to design review (`RV`).
6. No long-polling fallback: every target browser (`NFR-056`) supports WebSocket. When WebSocket is blocked (corporate proxies), the client can still send and read messages over REST and only loses realtime.

## Consequences

- Positive: platform-neutral protocol; a simple gateway without a DB that is easy to split into a service; the write path shares REST's security and idempotency mechanisms.
- Negative: in-house heartbeat, reconnect, draining and backpressure (estimated at 1–2 working weeks, `ASSUMPTION`); one extra HTTP hop per message compared with W1.
- Follow-up: specify `realtime-protocol.md` and `asyncapi.yaml` (step 6); a small TypeScript client library for connection, backoff and queue.

## Conditions for revisiting

- ACK latency p95 (`NFR-002`) exceeds 150 ms mainly because of HTTP overhead: consider adding W1 as an optional capability.
- Share of users who cannot open a WebSocket > 2%: consider SSE as a fallback.

## Recommendations & future extensions

- Phase 2 uses the same WebSocket channel to stream agent tokens (frame `message.delta`), enabled through the `stream.v1` capability.
- MessagePack can be added as a binary encoding capability when bandwidth becomes a problem.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-006` | SignalR or a custom WebSocket protocol? | The whole realtime protocol | **Closed at G1:** plain WebSocket + writes over REST | EM/PO |
| `OQ-014` | Accept dropping sticky sessions (deviating from section 7.1 of the prompt)? | Load balancer configuration | **Closed at G1:** no stickiness | EM/PO |

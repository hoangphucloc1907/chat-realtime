---
title: "ADR-0016: Versioning of the realtime protocol, REST API and events"
status: approved
adr_status: accepted
related:
  - ./ADR-0004-realtime-protocol.md
  - ./ADR-0014-transactional-outbox.md
  - ./ADR-0015-message-content-model.md
---

# ADR-0016: Versioning of the realtime protocol, REST API and events

## Purpose & audience

Fixes the versioning scheme and compatibility policy for the three kinds of contract: WebSocket, REST and domain events. Audience: engineers and authors of future clients (mobile, agents).

## Context

- Prompt section 8.4: versioned envelope; capability negotiation; unknown fields ignored; additive changes only; deprecation policy.
- `NFR-055`: an old major version is supported for ≥ 6 months.
- The web client may be an old version left open in a tab for many days.

## Decision drivers

1. Old clients keep working after the server is upgraded.
2. New features are turned on gradually according to the client's capabilities.
3. Breaking changes are detected before deployment.

## Options

**A. Major version in the URL/subprotocol + additive changes + capability negotiation** for WebSocket.
**B. Date-based versions** (like Stripe: header `API-Version: 2026-11-17`, with the server converting between versions).
**C. No versions, additive changes only.**

## Comparison

| Criterion | A. Major version + additive | B. Date-based versions | C. No versions |
|---|---|---|---|
| Operational complexity | Low | High (version conversion layer) | Lowest |
| Performance | No effect | Adds conversion | No effect |
| Scalability | Good | Very good for public APIs with many partners | Poor when a breaking change is unavoidable |
| Cost | Low | High | Low |
| Risk | Low | Conversion bugs | No path for breaking changes |
| Lock-in | None | None | None |
| Maturity | Very common | Stripe | — |
| Hiring difficulty | Easy | Medium | Easy |

## Decision

Choose **A**.

| Contract | Major version | Additive changes | Optional features |
|---|---|---|---|
| REST | `/v1/...` in the URL | New endpoints, new optional fields, new enum values (clients MUST tolerate unknown enum values) | — |
| WebSocket | Subprotocol `chatcore.v1` + field `v` in the envelope | New frame types, new fields | Capabilities in `hello`/`hello_ok`, e.g. `receipts.v1`, `typing.v1`, `presence.v1`, later `stream.v1` |
| Domain events | Suffix `.v{n}` in the CloudEvents `type` + `dataschema` | New optional fields | — |
| Message types | The message's `type` (ADR-0015) | New types; clients use `fallback` | — |

**General rules (MUST):**
1. Both sides ignore unknown fields, unknown frames and unknown blocks.
2. Within a major version, meanings do not change, types do not change and fields are not removed.
3. Breaking change = new major version, running in parallel with the old one.
4. Deprecation: announced through the `Deprecation` (RFC 9745) and `Sunset` (RFC 8594) headers for REST and a `notice` frame for WebSocket; the old version is kept for ≥ 6 months after the new one is stable (`NFR-055`).
5. The server refuses versions that are no longer supported: REST returns `410`, WebSocket closes with code `4009` and a message asking the user to reload the app.
6. The web client sends its `client_version` in `hello`; the server can require a reload when the client is too old (`min_client_version` in `hello_ok`).

**Checks in CI:** compare `openapi.yaml`, `asyncapi.yaml` and the JSON Schemas with the main branch using a breaking change detector (e.g. oasdiff for OpenAPI); a breaking change blocks the merge unless the major version is increased.

## Consequences

- Positive: old tabs, future mobile clients and Phase 2 agents keep working; new features are turned on by capability.
- Negative: the old version's code must be kept for ≥ 6 months when there is a new major version.
- Follow-up: contract diff tooling in CI in M0.

## Conditions for revisiting

- External partners call the API (webhooks, public bots) with a different rhythm of change: consider option B for the public API.

## Recommendations & future extensions

- Publish the capability table in `realtime-protocol.md` as a reference for third-party clients.

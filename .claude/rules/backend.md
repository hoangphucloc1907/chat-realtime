---
paths:
  - "src/**"
  - "tests/**"
  - "docs/03-design/contracts/**"
---

# Backend architecture rules

Expands CLAUDE.md §5. Details: `docs/02-architecture/extensibility.md`. Each rule below can be checked in review or CI.

**Add, do not modify the core.** Core = send pipeline, `seq` allocation, message storage, fan-out, sync, authentication.
- New message type = handler + JSON Schema + renderer; `git diff` does not touch the core (`QS-015`).
- A new adapter does not change domain/application code (`QS-016`). A new durable side effect = a new event consumer.
- If a feature has to modify the core, stop, explain why, write a `proposed` ADR and wait for approval. This applies when the core change is outside an approved backlog story or contradicts an `accepted` ADR; stories that build the core as planned in the backlog proceed normally.

**Modules (ADR-0002)**
- Call another module only through its `*.Contracts` project or domain events. Do not query another module's PostgreSQL schema; do not share a transaction across modules (`NFR-040`).
- The gateway does not access PostgreSQL.

**Ports & adapters**
- Domain and application code do not reference infrastructure SDKs (Npgsql, Redis, S3…); they reference only ports.
- New infrastructure dependency = a port in `extensibility.md` §1 + a default adapter + a named replacement adapter + a contract test suite for the port.
- Select adapters by configuration at startup, not with `if` in business code.

**Transactional outbox (ADR-0014)**
- Important state changes write their event through `IOutboxWriter` **in the same transaction** as the data. Business handlers do not publish directly to the event bus.
- CloudEvents 1.0 envelope; `type` = `chatcore.{context}.{entity}.{action}.v{n}`; with a JSON Schema in `docs/03-design/contracts/schemas/` and an `EVT-` row in `events-catalog.md`.
- Consumers are idempotent by `event.id`; do not assume ordering between events (use `seq`/`mod_seq`/`version`).

**Message delivery (ADR-0007, 0008)**
- ACK only after commit. `seq` is allocated in the same transaction that stores the message. Deduplicate by `client_msg_id`. Do not order by client clocks.
- Every action that emits a client event has a state convergence case (`docs/07-quality/test-strategy.md` §2): applying the event must give the same state as reloading.
- Cursor-based pagination, no `OFFSET`. `POST` requests with side effects accept an `Idempotency-Key` (sending messages uses `client_msg_id`).

**Protocol versioning (ADR-0016)**
- REST `/v1`, WebSocket subprotocol `chatcore.v1` + field `v` + capabilities in `hello`, events `.v{n}`.
- Within a major version: do not remove fields, change types, change meanings, or add required request fields. Breaking change = new major version + ADR, keeping the old version for ≥ 6 months.
- Both sides ignore unknown fields, frames, blocks and enum values; unknown message types display `fallback`.
- **Contract-first:** edit `openapi.yaml` / `asyncapi.yaml` / schemas first, in the same PR as the code; update the related `realtime-protocol.md`, `message-flows.md` and `data-model.md`.

**Data and configuration**
- Migrations: numbered SQL scripts, forward-only, expand → migrate → contract, with `lock_timeout` and `CONCURRENTLY` indexes (`docs/03-design/data-model.md` §7).
- Configuration through environment variables/secret files; no secrets in the repo. New features are behind a feature flag.
- Do not log message content, tokens or emails. Every new endpoint/frame has an authorization check and a negative authorization test.

**Code conventions:** follow `docs/03-design/coding-guidelines.md` (`CG-xx` rules); in reviews, cite the ID of the rule that was broken.

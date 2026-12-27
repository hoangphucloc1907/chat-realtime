---
title: "Test strategy"
status: approved
related:
  - ./performance-and-chaos-plan.md
  - ../01-requirements/srs.md
  - ../01-requirements/traceability-matrix.md
  - ../05-security-privacy/security-requirements.md
---

# Test strategy

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The test layers, tools, environments, data, entry/exit criteria, test naming conventions and the test ↔ `FR`/`QS` mapping. |
| **Who reads it** | Engineers (writing tests); the QA Lead role; the person doing the PRR. |
| **When to update** | When adding a test layer or tool; when changing conventions. |

## 1. The pyramid

```mermaid
flowchart TB
    E2E["e2e (Playwright): journeys UJ-01…08<br/>few, slow, run nightly + before release"]
    CT["Contract tests: OpenAPI, AsyncAPI, JSON Schema, CloudEvents<br/>every PR"]
    IT["Integration (Testcontainers): real API + PostgreSQL + Valkey + object storage<br/>Acceptance tests AT-FRxxx · every PR"]
    UT["Unit: domain (INV-xx), client sync engine, business rules<br/>many, fast · every PR"]
    E2E --- CT --- IT --- UT
```

Alongside the pyramid: **load tests** (k6), **chaos tests** (Toxiproxy, killing containers), **security tests** (ZAP, negative authorization tests), **accessibility** (axe), **property-based tests** (FsCheck for .NET, fast-check for TypeScript).

## 2. The layers

| Layer | Scope | Tools | Run when | Target |
|---|---|---|---|---|
| Unit (backend) | Domain, application services with fake ports | xUnit, FsCheck | Every PR | Each `INV-xx` has at least one test; domain + application ≥ 80% of lines (`ASSUMPTION`) |
| Unit (client) | Sync engine, send queue, applying events, reconnect; screens with a replaced network (`web/src/**/*.test.tsx`) | Vitest, fast-check; Testing Library with happy-dom | Every PR | Property test: applying events in random order, with duplicates and gaps → same final state as applying them sequentially |
| Architecture | Module boundaries, no infrastructure SDK references from the domain | xUnit, ArchUnitNET | Every PR | 0 violations (`NFR-040`) |
| Integration / acceptance | Real endpoint + DB + Valkey; each FR has an `AT-FRxxx` suite implementing its Given/When/Then criteria | xUnit + `WebApplicationFactory` + Testcontainers | Every PR | 100% of Must FRs |
| Contract | Responses and frames match the schemas; breaking-change diff | Schema checks inside the integration tests (`Contract.cs`, `LateApexEarlySpeed.Json.Schema`); oasdiff | Every PR | 0 deviations |
| Realtime integration | Two real gateways, a test WebSocket client | xUnit + test WS client | Every PR | Flows F02, F03, F04, F06, F11 |
| State convergence | Every action that emits a client event: old state + events = state reloaded from REST. Server integration tests record the cases (state before, events, state after) against the real API; the sync engine tests replay them and compare. Since STORY-0305: `StateConvergenceTests` writes one file per action to `tests/StateConvergence/` when it runs with `CHATCORE_RECORD=1` and otherwise compares; `convergence.test.ts` replays the frames in the recorded and in the other order and twice, and once without them, as after a reconnection. Design taken from Zulip's `verify_action` ([events system](https://github.com/zulip/zulip/blob/main/docs/subsystems/events-system.md)) | xUnit + Testcontainers (record), Vitest (replay) | Every PR | 0 differences; an action without a recorded case fails the test |
| Negative authorization | Each endpoint/frame with an outsider, a former member, the wrong window. The list of endpoints comes from `openapi.yaml`: one that is built without a case makes the suite fail, and those that are not built yet are listed by name, not counted | `SEC_QS012_NegativeAuthorization` | Every PR | 100% of endpoints (`NFR-021`) |
| Browser | What only a real browser shows: cookies, locks and messages across tabs, the CSP; one short journey (`web/e2e/`) | Playwright (Chromium) against `api`, `worker`, both gateways, Traefik and Mailpit of Compose | Every PR | No lost session; one refresh at a time |
| e2e | Real browsers, the full Compose stack | Playwright (Chromium, Firefox, WebKit) | Nightly + before release | `E2E-UJ01`…`E2E-UJ08` |
| Accessibility | Main pages | axe-core in Playwright; manual checklist | Nightly; before G3 | `QS-017` |
| Load | `QS-001`, `002`, `010`, `011`, `020`, `021` | k6 (HTTP + WebSocket) | Nightly (short), M2/M4 (full) | `performance-and-chaos-plan.md` |
| Chaos | `QS-003`, `004`, `005`, `007`, `008b`, `009`, `018` | Toxiproxy, `docker kill`, scripts | M2, M4 | as above |
| Web budget | Initial JS bundle size of the production build (`NFR-007`) | size-limit or equivalent | Every PR | ≤ 250 KB compressed; exceeding it blocks the merge |
| Security | DAST, SAST, dependencies, secrets | ZAP, CodeQL, Trivy, gitleaks | Every PR (SAST…), nightly (ZAP) | `security-requirements.md` |
| Migration | Apply all migrations to a DB with sample data; migration rules | Testcontainers + Squawk/scripts | Every PR | 0 violations |

## 3. Naming and traceability conventions

| Type | ID | Example |
|---|---|---|
| Acceptance test per FR | `AT-FRxxx` (one test class, one method per G/W/T criterion) | `AT_FR040_SendText.Given_duplicate_client_msg_id_returns_original` |
| Invariant test | Name contains `INV-xx` | `Conversation_INV10_seq_is_gapless_under_concurrency` |
| Flow test | `FLOW-Fxx` | `FLOW-F11 GatewayCrash` |
| e2e | `E2E-UJxx` | `E2E-UJ04 offline-and-device-switch` |
| Load/chaos | `PERF-QSxxx`, `CHAOS-QSxxx` | `CHAOS-QS004` |

The full mapping FR → flow → story → test is in [traceability-matrix.md](../01-requirements/traceability-matrix.md).

## 4. Message reconciliation tool (`RV-023`)

Verifies `KPI-13`, `KPI-18`, `KPI-19` (0 lost, 0 duplicated, 0 out of order) in load and chaos tests:

1. The k6 client writes every ACK received `(conversation_id, seq, client_msg_id, message_id)` to a results file.
2. The receiving k6 client writes every `message.new` in display order `(conversation_id, seq)` after applying the sync engine rules (shared client library).
3. After the test, the reconciliation script checks: (a) every ACK is present in `GET …/messages` (lost?); (b) no `seq` is displayed twice (duplicated?); (c) each conversation's display sequence is increasing and contiguous (ordering?); (d) for chaos tests with deliberate data loss (QS-008b), it lists exactly the messages within the RPO interval.
4. The result is a pass/fail condition of the test.

## 5. Test data

- Unit/integration: builders generate the minimum data inside each test; no data shared between tests.
- e2e: fixed seed (accounts `alice`, `bob`, `carol`, a group of 3, a group of 60).
- Load: a script generates N users and conversations following the distribution in `quality-attributes.md §1`; `QS-021` needs a generator for 50 million `messages` rows (`RV-024`, `STORY-1205`).
- Never use real tester data for tests.

## 6. Entry/exit criteria

| Point | Entry | Exit |
|---|---|---|
| Merging a PR | The story meets the DoR | All PR-layer tests green; domain coverage does not fall below the threshold |
| Release | `main` green | e2e green; no new High in ZAP; nightly load test degraded by no more than 20% |
| G3 | M4 done | `production-readiness-checklist.md` sections 2, 5, 7 |

## 7. Flaky tests

Flaky tests are quarantined (label `quarantine`, does not block merging) for at most 5 days with an issue; after that they are fixed or deleted. Realtime tests wait on conditions, not on a fixed `sleep`.

## Recommendations & future extensions

- Mutation testing (Stryker.NET) for the Messaging module at M4 to check the quality of the core's tests.
- Phase 2: an evaluation (eval) suite for agents.

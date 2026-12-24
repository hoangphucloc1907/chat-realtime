---
title: "Backlog: epic → story"
status: approved
related:
  - ./roadmap-and-milestones.md
  - ./definition-of-ready-and-done.md
  - ./backlog.csv
  - ../01-requirements/srs.md
  - ../01-requirements/traceability-matrix.md
---

# Backlog: epic → story

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The implementation-ready backlog for Phase 1: epics, stories (`STORY-EENN`), acceptance criteria, estimates, dependencies, milestones, links to `FR`/`QS`/`ADR`. |
| **Who reads it** | Engineers (sprint planning); EM/PO (prioritising, cutting scope). |
| **When to update** | At every sprint planning; when stories arise from postmortems, reviews or load tests. |

**Conventions:**
- ID `STORY-EENN`: `EE` is the epic number, `NN` the sequence number within the epic.
- **Estimates** are in **ideal days** of 1 engineer, including the story's tests and documentation; they are converted to calendar time in [roadmap-and-milestones.md](./roadmap-and-milestones.md).
- **Priority:** M = Must, S = Should, C = Could (following the related FR; technical foundation stories are M).
- **Acceptance criteria (AC):** besides the points listed, every story MUST meet the DoD ([definition-of-ready-and-done.md](./definition-of-ready-and-done.md)), and **every Given/When/Then criterion of the linked FRs** must have a green `AT-FRxxx` acceptance test.
- **Importing into tools:** [backlog.csv](./backlog.csv) (generated from the table below) can be imported into Jira, Linear or GitHub Projects (columns: ID, Epic, Title, Acceptance, Estimate, Depends, Milestone, Trace, Priority).

## Epic list

| Epic | Name | Main milestone |
|---|---|---|
| EP-00 | Foundation and walking skeleton | M0 |
| EP-01 | Identity and sessions | M1 |
| EP-02 | Conversations | M1, M3 |
| EP-03 | Messaging core and web client | M1, M3 |
| EP-04 | Realtime and sync | M2 |
| EP-05 | Receipts and presence | M2, M3 |
| EP-06 | Web client quality | M3, M4 |
| EP-07 | Media | M3 |
| EP-08 | Notifications | M3 |
| EP-09 | Trust & Safety | M3 |
| EP-10 | Privacy | M3 |
| EP-11 | Search (Could) | After M4 |
| EP-12 | Production readiness | M2, M4 |

## Stories

<!-- backlog-table:start -->
| ID | Epic | Story | Acceptance criteria | Days | Depends on | MS | Trace | Priority |
|---|---|---|---|---|---|---|---|---|
| STORY-0001 | EP-00 | Initialise the repo: .NET 10 solution by module (each module has `Contracts`), React + Vite + TS web (React Compiler enabled), folder structure, README for running locally; code conventions ([coding-guidelines.md](../03-design/coding-guidelines.md)) and configuration enforcing them (`.editorconfig`, `Directory.Build.props`, BannedApiAnalyzers, strict `tsconfig`, ESLint) | `dotnet build` and `npm run build` green; structure follows ADR-0002 and coding-guidelines §2; the README instructions work on a clean machine; coding-guidelines approved by the EM/PO; analyzer/ESLint violations fail the build | 2 | — | M0 | ADR-0002, ADR-0003, coding-guidelines | M |
| STORY-0002 | EP-00 | Architecture tests for module boundaries | Tests fail when a module references another module's internals/schema, when domain/application references an infrastructure SDK, or when there is a public type outside Contracts other than the module composition class | 0.5 | STORY-0001 | M0 | NFR-040 | M |
| STORY-0003 | EP-00 | Docker Compose profiles `local`/`demo`: Traefik, PostgreSQL 18, Valkey 9.1 (AOF), Garage, Mailpit, otel-lgtm, 2 gateways | `docker compose --profile local up` runs all services healthy; the [ADR-0024](../04-decisions/ADR-0024-self-hosted-data-services.md) acceptance check on the object storage passes (presigned POST size limit, presigned GET, CORS) | 1.5 | STORY-0001 | M0 | ADR-0023, environments-and-config, ADR-0024 | M |
| STORY-0004 | EP-00 | CI pipeline for PRs | Build, format, unit, integration (Testcontainers), CodeQL, dependency scanning, NuGet and npm dependency licence check per the table in [CLAUDE.md](../../CLAUDE.md) §6 (licences not on the list are blocked; the only exception is `CycleDetection` 2.0.0 (test-only, through ArchUnitNET): MIT declared in its NuGet metadata but no LICENSE file, accepted by the EM/PO on 2026-12-25; the check allows exactly this package and version), gitleaks, `docs/` link check, JS bundle size check (PRs above 250 KB compressed are blocked); a sample suite of violations proves that the rules in coding-guidelines §8.2 are still reported; ≤ 15 minutes; workflows pass `actionlint` (syntax) and `zizmor` (security) | 1.5 | STORY-0001 | M0 | ci-cd §2, NFR-044, NFR-007, RISK-014 | M |
| STORY-0005 | EP-00 | `main` pipeline: multi-platform images, Trivy, CycloneDX SBOM, cosign keyless, GHCR | Image `sha-<commit>` has a signature and SBOM verifiable with `cosign verify` | 1 | STORY-0004 | M0 | NFR-026, ADR-0020 | M |
| STORY-0006 | EP-00 | Contract-first: OpenAPI/AsyncAPI lint, oasdiff, TypeScript type generation, JSON Schema validator in tests | PRs with breaking contract changes are blocked; the client uses the generated types | 1.5 | STORY-0004 | M0 | ADR-0016, api-guidelines §1 | M |
| STORY-0007 | EP-00 | Migration tool, DB roles, migration rule checks in CI, `platform` schema | Migrations run in the pipeline; migrations violating the rules (missing `CONCURRENTLY`, `lock_timeout`) are blocked | 1.5 | STORY-0003 | M0 | data-model §2.4, §7 | M |
| STORY-0008 | EP-00 | Common platform: 12-Factor configuration, file-based secrets, feature flags, health checks per role, Problem Details, OpenTelemetry (traces, metrics, JSON logs) | A request's trace is visible in Tempo; missing mandatory configuration → stops at startup; errors follow RFC 9457 with `trace_id` | 2 | STORY-0001 | M0 | ADR-0017, ADR-0021, environments-and-config | M |
| STORY-0009 | EP-00 | **Walking skeleton**: dev token → `POST …/messages` (allocates `seq` in the transaction, idempotent) → `XADD rt:gw:{id}` → WebSocket gateway (`hello`, `ping`) → client receives; sender and recipient on two different gateways | Demo: a message travels A → API → PostgreSQL → Valkey Streams → another gateway → B; minimal integration test `FLOW-F02` green; resending the same `client_msg_id` creates no duplicate; the gateway's blocking stream read uses a connection separate from other Valkey commands: while a read is blocked, an unrelated command on the same instance is not delayed; the client library choice (including any experimental API) is recorded in the PR | 3 | STORY-0003, STORY-0007, STORY-0008 | M0 | F02, FR-040, FR-041, ADR-0004, ADR-0005, ADR-0007, ADR-0008 | M |
| STORY-0010 | EP-00 | `scripts/demo up/down`, Cloudflare Tunnel, basic WAL-G | Start/stop repeatable 3 times, data kept between runs; public HTTPS access with `--public` | 1.5 | STORY-0003, STORY-0005 | M0 | ADR-0023, RB-13 | M |
| STORY-0011 | EP-00 | Standard repo files, PR/issue templates, branch protection | `main` and `dev` are protected; `dev` is the default branch; the PR template has a self-review + AI review checklist | 0.5 | STORY-0001 | M0 | ci-cd §1, ADR-0025 | M |
| STORY-0101 | EP-01 | Registration, email verification (Mailpit), Argon2id, breached password check | Uniform response when the email already exists; verification tokens stored hashed, single use | 2 | STORY-0007, STORY-0008, STORY-0302 | M1 | FR-001, FR-002, BR-002, BR-003, F14 | M |
| STORY-0102 | EP-01 | Sign-in, JWT access tokens (EdDSA/ES256, JWKS, `kid`), rotating refresh tokens with reuse detection, sign-out | Reusing a rotated refresh token → session revoked + audit (`QS-013`); cookie `HttpOnly; Secure; SameSite=Strict` | 2.5 | STORY-0101 | M1 | FR-003, FR-004, ADR-0013, F01 | M |
| STORY-0103 | EP-01 | Session list, remote sign-out, sign-out of all other devices; revocation set in Valkey | A revoked session receives `401` on REST in ≤ 5 s | 1.5 | STORY-0102 | M1 | FR-007, FR-008, F16 | M |
| STORY-0104 | EP-01 | Forgotten, reset and changed password | A reset revokes all sessions; notification email; 1-hour token | 1.5 | STORY-0102 | M1 | FR-005, FR-009, F15 | M |
| STORY-0105 | EP-01 | Profile, username (BR-001), language, settings | Usernames unique, case-insensitive; changed at most once every 30 days | 1 | STORY-0102 | M1 | FR-006, BR-001 | M |
| STORY-0106 | EP-01 | Realtime ticket; the gateway checks the ticket (`GETDEL`) and `Origin`; the `realtime-control` consumer closes connections with `4003` when a session is revoked | A ticket used twice is closed with `4001`; revoking a session closes the WebSocket in ≤ 5 s (`QS-014`) | 2 | STORY-0102, STORY-0009, STORY-0302 | M1 | ADR-0013, F01, F16, QS-014 | M |
| STORY-0107 | EP-01 | Distributed rate limiter (token bucket, Lua on Valkey) at the IP and user layers; `429` + `Retry-After`; fallback mode when Valkey fails | Sign-in and sending are limited per `BR-025`; Valkey off → local limits (`OQ-019`) | 1.5 | STORY-0008 | M1 | FR-092, BR-025, FM-13 | M |
| STORY-0108 | EP-01 | Audit log (append-only) for sign-in, password change, session revocation | The application role cannot `UPDATE`/`DELETE` `audit_logs`; contains no tokens or passwords | 1 | STORY-0007 | M1 | FR-095, SEC-130 | M |
| STORY-0201 | EP-02 | Find people by exact username; open a 1-1 conversation (unique `direct_key`) | Two people opening at the same time create only one conversation; partial searches return nothing; 30 times/minute | 1.5 | STORY-0105, STORY-0301 | M1 | FR-020, FR-021, INV-14, F18 | M |
| STORY-0202 | EP-02 | Create groups, system message `system.group_created`, `membership_version` | The creator is the owner; ≤ 500 members; the system message has `seq` 1 | 2 | STORY-0301 | M1 | FR-022, INV-16, INV-22 | M |
| STORY-0203 | EP-02 | Add, remove, leave groups; read window `joined_at_seq`/`left_at_seq`; `membership.changed` | New members cannot read messages from before they joined; removed people receive no new messages and can still read up to their removal; blocks are respected when adding | 2.5 | STORY-0202 | M1 | FR-023, FR-024, BR-007, BR-008, INV-13, F18 | M |
| STORY-0204 | EP-02 | Change roles, transfer ownership | The BR-006 permission matrix has a test for every cell | 1 | STORY-0203 | M1 | FR-025, BR-006 | M |
| STORY-0205 | EP-02 | `GET /v1/sync/inbox`: conversations by activity, pinned first, O(1) unread, conversation heads, `data_epoch`, 2 s cache | One query for the whole page (no N+1, FM-08); unread = `last_seq − last_read_seq` | 2 | STORY-0301 | M1 | FR-027, BR-013, ADR-0009 | M |
| STORY-0206 | EP-02 | Update group name and image | Owner/admin can edit; members receive `403`; a system message is created | 1 | STORY-0202, STORY-0704 | M3 | FR-026 | S |
| STORY-0207 | EP-02 | Mute, pin (≤ 10), archive; sync to other devices | `conversation.updated` reaches all my devices; archiving is undone automatically on a new message unless muted | 1.5 | STORY-0205, STORY-0402 | M3 | FR-028, FR-029, FR-030, BR-029, BR-030 | S |
| STORY-0208 | EP-02 | Message requests from strangers | The first message goes to the requests section; no push and no "read" receipt until accepted; at most 3 messages | 2 | STORY-0201, STORY-0802 | M3 | FR-031, BR-019 | S |
| STORY-0301 | EP-03 | Send `text` messages: type registry, hook pipeline (`before_persist`, `after_persist`, `before_deliver`), `seq` allocation in the transaction, `client_msg_id`, ACK after commit, `fallback` | 50 concurrent transactions into one conversation: `seq` contiguous, no duplicates (`INV-10`, `INV-19`); hooks run outside the transaction; concurrent requests with the same `client_msg_id`: check for duplicates after locking the conversation row (or catch the unique constraint violation), roll back so that `last_seq` does not increase, return `200` with the stored message; test with two concurrent requests → one `201`, one `200`, same `id` and `seq`, `last_seq` increases by exactly one ([chat-oss-research.md](../02-architecture/chat-oss-research.md) R1) | 3 | STORY-0009 | M1 | FR-040, ADR-0007, ADR-0008, ADR-0015, extensibility §2, chat-oss-research | M |
| STORY-0302 | EP-03 | Outbox relay (advisory lock, `LISTEN/NOTIFY`, `XADD` + `WAIT`) and consumer framework (groups, idempotent, retries, DLQ); replay of the outbox by time range | Killing the relay midway loses no events; failing events go to the DLQ after 10 attempts; `WAIT` is called only when a replica is configured; consumers recreate their group when the stream/group is gone; `CE-06` passes (kill -9 Valkey under load, replay the outbox → every consumer receives all events); without a replica, the relay calls `WAITAOF 1 0 <timeout>` on a dedicated connection after each `XADD` batch, and sets `published_at` only if the reply confirms the local fsync; the added delay per batch is measured | 3 | STORY-0007 | M1 | ADR-0014, events-catalog, CE-01, CE-02, CE-06, FM-23 | M |
| STORY-0303 | EP-03 | History: `after_seq`, `before_seq`, `around_seq`, within the read window | No duplicates or omissions when paginating; outside the window → not returned | 1.5 | STORY-0301 | M1 | FR-042, BR-008 | M |
| STORY-0304 | EP-03 | Web client: application shell, registration/sign-in screens, conversation list, chat pane, composer | Journeys UJ-01, UJ-02 work by hand on local; sketches of three screens (sign-in, conversation list, chat pane) exist in `docs/03-design/ui/` before starting; screenshots match the layout and content of the sketches; token refresh is serialised across tabs with the Web Locks API: 3 tabs refreshing at once keep the session signed in; before the story starts, `docs/03-design/ui/design.md` (about one page: principles, shared values for colour, type and spacing, main components, tone of voice in vi/en, things to avoid) is approved by the EM/PO | 4 | STORY-0006, STORY-0102 | M1 | UJ-01, UJ-02, ADR-0013 | M |
| STORY-0305 | EP-03 | Client-side sync engine: IndexedDB (Dexie), applying events by `seq`, filling gaps, durable send queue, retries with backoff | Property test (fast-check): random order, duplicates, gaps → same final state; reloading the page loses no pending messages; state convergence test for `message.new`: applying the event to the old local state gives the same state as reloading from REST | 4 | STORY-0304 | M1 | FR-041, FR-050, ADR-0018, realtime-protocol §7, test-strategy §2 | M |
| STORY-0306 | EP-03 | Safe rendering: text nodes, `http(s)` links, fallback for unknown message types/blocks | A message containing `<script>` is displayed literally; an unknown `poll` type displays its `fallback` | 0.5 | STORY-0304 | M1 | FR-049, TH-05 | M |
| STORY-0307 | EP-03 | Message reconciliation tool (k6 + script) | Detects lost/duplicated/out-of-order messages when faults are deliberately injected in tests | 2 | STORY-0301, STORY-0305 | M1 | KPI-13, KPI-18, KPI-19, RV-023, test-strategy §4 | M |
| STORY-0308 | EP-03 | Analytics consumer (WAC) following the "add a consumer" procedure exactly | No changes to Messaging; `KPI-01` computed correctly on test data | 1 | STORY-0302 | M1 | KPI-01, extensibility §4.4 | M |
| STORY-0309 | EP-03 | Add a new system message type following the "add a message type" procedure to prove `QS-015` | `git diff` does not touch the send/store/fan-out pipeline | 0.5 | STORY-0202 | M1 | QS-015, NFR-041 | M |
| STORY-0310 | EP-03 | Edit messages (15 minutes, `text` only, `mod_seq`) | Past the limit or not the sender → `422`/`403`; other devices see "edited" | 1.5 | STORY-0402 | M3 | FR-047, BR-010 | S |
| STORY-0311 | EP-03 | Recall messages (tombstone, file deletion, group admins recalling other people's messages) | `seq` is kept; files are deleted; `message.recalled` removes the index entry | 1.5 | STORY-0402, STORY-0703 | M3 | FR-048, BR-011, INV-20 | S |
| STORY-0312 | EP-03 | Reply to a message (`reply_to_seq`, preview, jump to message) | Replied-to message recalled → "message recalled" | 1 | STORY-0303 | M3 | FR-045 | S |
| STORY-0313 | EP-03 | Reactions (idempotent, ≤ 20 emoji/message, `mod_seq`) | Adding twice creates no duplicate; other devices update in realtime | 1.5 | STORY-0402 | M3 | FR-046, BR-028 | S |
| STORY-0401 | EP-04 | Complete gateway: `hello`/capabilities, heartbeat, close codes, route registry, liveness key, reading the stream from the last ID, frame and rate limits | Frame contract tests per `asyncapi.yaml`; restarting Valkey loses no stream entries | 3 | STORY-0009, STORY-0106 | M2 | ADR-0004, ADR-0005, realtime-protocol | M |
| STORY-0402 | EP-04 | Complete fan-out: member cache by `membership_version`, `before_deliver`, the sender's other devices, `message.updated`, `conversation.updated`, `membership.changed`; `mod_seq` and `GET …/changes` | A person just removed receives no new messages (`RV-006`); 2 `XADD` commands for a group across 2 gateways; every action that emits a client event has a recorded case for the state convergence test (state before, events, state after) | 2.5 | STORY-0401, STORY-0203 | M2 | FR-041, FR-070, ADR-0005, F03, test-strategy §2 | M |
| STORY-0403 | EP-04 | FanoutRepair, cleanup of dead gateway streams, `resync_required` when a stream is trimmed | Killing the API after the commit and before `XADD` → recipients still receive the message in ≤ 10 s; `CE-04` passes | 1.5 | STORY-0402, STORY-0302 | M2 | ADR-0005 §6 §8, FM-04 | M |
| STORY-0404 | EP-04 | Client: reconnection (backoff + full jitter), full sync (comparing conversation heads, catching up ≤ 1,000 messages, `changes`), `data_epoch`, 15 s REST polling when there is no WebSocket | Scaled-down `QS-004` passes; epoch change → local store cleared and resynced; the state convergence test passes for every recorded case, including after a reconnection | 3 | STORY-0305, STORY-0401, STORY-0205 | M2 | FR-072, ADR-0009, F05, F11, test-strategy §2 | M |
| STORY-0405 | EP-04 | Multi-tab client: elect the tab holding the connection (Web Locks), share through `BroadcastChannel` | 3 tabs have only 1 WebSocket connection; closing the leader tab → another tab takes over | 1.5 | STORY-0404 | M2 | ADR-0018 | M |
| STORY-0406 | EP-04 | Gateway draining and blue-green API through Traefik in the deploy script | Scaled-down `QS-009`: 0 failed messages when deploying under load | 2 | STORY-0401, STORY-0010 | M2 | ADR-0020, F12, QS-009 | M |
| STORY-0407 | EP-04 | Backpressure: bounded send queue, close `4008`, dropping typing/presence first | Scaled-down `QS-011` passes | 1 | STORY-0401 | M2 | FM-03, QS-011 | M |
| STORY-0501 | EP-05 | Receipts: `ack_delivered`/`mark_read` → `cmd:receipts` → batching worker → `read_marker`, `receipt`, `receipt.summary`; REST fallback | Pointers only increase (`INV-18`); `QS-019` p95 ≤ 2 s | 2.5 | STORY-0401 | M2 | FR-060, FR-071, ADR-0010, F06, F07 | M |
| STORY-0502 | EP-05 | Client: sent/delivered/read states; synced unread counts | Reading on device A → B updates | 1.5 | STORY-0501, STORY-0404 | M2 | FR-060, FR-071 | M |
| STORY-0503 | EP-05 | Who has read (groups ≤ 50) | Groups > 50 return counts only | 1 | STORY-0501 | M3 | FR-061, BR-015 | S |
| STORY-0504 | EP-05 | Presence: TTL, `presence_subscribe` with permission checks, `user:shares`, last seen, two-way status hiding, ≤ 1 change/10 s | FR-062 criteria (≤ 10 s and ≤ 75 s) met; people who hide their status are not exposed | 2.5 | STORY-0401 | M2 | FR-062, FR-063, BR-016, ADR-0011, F08 | M |
| STORY-0505 | EP-05 | `activity` frame and `presence:active` for push decisions | A tab hidden for > 30 s is considered inactive | 0.5 | STORY-0401 | M2 | BR-020, RV-003 | M |
| STORY-0506 | EP-05 | Typing indicator | ≤ once/3 s; expires after 6 s; off for groups > 100 | 1 | STORY-0504 | M3 | FR-064, BR-017 | S |
| STORY-0601 | EP-06 | vi/en i18n (UI, error codes, emails) | No hard-coded strings left (automated check) | 1.5 | STORY-0304 | M3 | FR-110, NFR-061 | S |
| STORY-0602 | EP-06 | WCAG 2.2 AA accessibility: axe in Playwright, fixes, `aria-live` for new messages, keyboard | `QS-017` passes | 2 | STORY-0304 | M4 | NFR-060, QS-017 | S |
| STORY-0603 | EP-06 | Responsive from 320 px, PWA manifest, installable Service Worker | Installable on iOS (needed for Web Push) | 1 | STORY-0304 | M3 | NFR-062, ADR-0018 | M |
| STORY-0604 | EP-06 | Playwright e2e for UJ-01…UJ-08 | Green on Chromium, Firefox, WebKit | 2.5 | STORY-0704, STORY-0803, STORY-0902, STORY-1002 | M4 | UJ-01…UJ-08, test-strategy | M |
| STORY-0701 | EP-07 | Request uploads (presigned POST, size limits), `complete` checks magic bytes, separate file domain | Files with a spoofed MIME type are rejected with `415`; files > 25 MB are rejected by the storage | 2 | STORY-0301 | M3 | FR-043, FR-044, ADR-0012, TH-06, F09 | M |
| STORY-0702 | EP-07 | Image processing worker (NetVips): pixel limits, EXIF/GPS removal, thumbnails; `attachment.ready/rejected` → `message.updated` | An image with GPS data → the stored copy has none; decompression bomb images are rejected | 2 | STORY-0701, STORY-0302 | M3 | FR-043, BR-012 | M |
| STORY-0703 | EP-07 | Attach files through the `media-binding` consumer, clean up unattached files, downloads with read window checks | `INV-30`, `INV-31` have tests; people outside the conversation receive `404` | 1.5 | STORY-0701 | M3 | RV-008, FR-044 | M |
| STORY-0704 | EP-07 | Client: file selection, progress, image/file display, profile pictures | UJ-05 works | 2 | STORY-0701 | M3 | UJ-05, FR-006 | M |
| STORY-0801 | EP-08 | VAPID, Web Push subscriptions with a host allowlist, Service Worker receiving pushes | Endpoints not on the list are rejected (`RV-017`) | 1.5 | STORY-0603 | M3 | FR-080, INV-40 | M |
| STORY-0802 | EP-08 | Notification consumer: push decisions (BR-020), 10 s coalescing, Topic/tag, deletion of expired subscriptions, circuit breaker | Scaled-down `QS-020` passes; muted conversations send no push | 2.5 | STORY-0801, STORY-0505, STORY-0302 | M3 | FR-081, FR-082, BR-020, F10 | M |
| STORY-0803 | EP-08 | Tapping a notification opens the right conversation; preview setting | Previews off → only "New message from X" | 0.5 | STORY-0802 | M3 | FR-081, FR-082 | M |
| STORY-0901 | EP-09 | Blocking: API; checks when sending 1-1, adding to a group, presence; the client collapses messages in groups | Blocked people do not know they are blocked; FR-090 criteria met | 1.5 | STORY-0301, STORY-0504 | M3 | FR-090, BR-018, F19 | M |
| STORY-0902 | EP-09 | Reports with a snapshot of ≤ 20 messages within the reporter's window; limit of 20/day | The snapshot contains no messages outside the read window | 1.5 | STORY-0301 | M3 | FR-091, BR-023, TH-09 | M |
| STORY-0903 | EP-09 | Rate limits per conversation (`settings.rate_limits`) and per frame | Per-conversation overrides take effect | 1 | STORY-0107 | M3 | FR-092, extensibility §5 | M |
| STORY-0904 | EP-09 | Administration: TOTP, report queue, report handling, re-authentication for write operations | No `otp` in `amr` → `403`; every operation is audited | 2.5 | STORY-0902, STORY-0108 | M3 | FR-093, BR-027, RV-019 | S |
| STORY-0905 | EP-09 | Administration: suspend and reinstate accounts | Suspended → all connections closed in ≤ 5 s, sign-in impossible | 1 | STORY-0904, STORY-0106 | M3 | FR-094, BR-024 | S |
| STORY-1001 | EP-10 | `IPersonalDataHandler` for every module; data export (zip, 7-day email link) | The package contains exactly the items in privacy-requests §2; contains no messages from other people | 2.5 | STORY-0302, STORY-0701 | M3 | FR-010, BR-022 | M |
| STORY-1002 | EP-10 | Account deletion: grace period, cancellation, per-module deletion job, `erasure_log` | e2e test: after deletion, every schema contains only permitted data (privacy-requests §3) | 3 | STORY-1001, STORY-0203 | M3 | FR-011, BR-021, ADR-0022 | M |
| STORY-1003 | EP-10 | Retention jobs for every table (data-model §6) | Expired sample data is deleted; unexpired data is untouched | 1.5 | STORY-0302 | M3 | NFR-032 | M |
| STORY-1101 | EP-11 | Search: indexing consumer (`unaccent`), endpoint, read window filter, removal on recall | Searching "hop" finds "họp"; messages outside the window are not returned | 3 | STORY-0302 | After M4 | FR-100 | C |
| STORY-1201 | EP-12 | Dashboards, alerts (Alertmanager), synthetic probe, `demo_window_active` | Every alert in observability §8 can be test-fired | 2.5 | STORY-0008 | M4 | observability-and-slos | M |
| STORY-1202 | EP-12 | k6 load test suite (QS-001, 002, 010, 011, 019, 020) and first report | The M2 report has measurements replacing the `ASSUMPTION` labels in capacity-and-cost | 3 | STORY-0307, STORY-0401 | M2 | performance-and-chaos-plan | M |
| STORY-1203 | EP-12 | Chaos test suite (QS-003, 004, 005, 007, 009, 018; CE-01…05) | M2 report; every bug found has a story | 3 | STORY-1202 | M2 | performance-and-chaos-plan, failure-modes | M |
| STORY-1204 | EP-12 | Complete backups (WAL-G, `pg_dump`, `rclone`), PITR drill (QS-008b), host rebuild | RTO ≤ 30 minutes, RPO ≤ 1 minute in the drill | 2 | STORY-0010 | M4 | backup-and-disaster-recovery, RB-07 | M |
| STORY-1205 | EP-12 | Data generator for 50 million rows and the `QS-021` test | The sample migration under load holds no lock > 1 s | 1.5 | STORY-0307 | M4 | QS-021, RV-024 | M |
| STORY-1206 | EP-12 | Security review: ASVS L2 mapped to each requirement, ZAP (baseline + API), 100% negative authorization, threat model update | No "fail" items left without an approved exception | 3 | STORY-1208 | M4 | NFR-020, security-requirements | M |
| STORY-1207 | EP-12 | Official load + chaos round, PRR report, G3 submission | `production-readiness-checklist` has all evidence | 2 | STORY-1202, STORY-1203, STORY-1204, STORY-1205, STORY-1206 | M4 | G3 | M |
| STORY-1208 | EP-12 | Negative authorization tests generated automatically from OpenAPI for every endpoint | 100% of endpoints have outsider/former member tests | 1.5 | STORY-0006, STORY-0203 | M2 | NFR-021, QS-012 | M |
| STORY-1209 | EP-12 | Operational CLI: DLQ replay, data export/deletion for requests arriving outside the application | Commands are audited with `actor_type = admin` | 1 | STORY-0302, STORY-1002 | M4 | RB-05, privacy-requests §4 | M |
| STORY-1210 | EP-12 | Spike: NATS JetStream adapter for `IEventBus` to prove that replacing the event bus does not change the core | The `IEventBus` contract test suite passes with the new adapter; 0 domain/application changes | 2 | STORY-0302 | After M4 | QS-016, NFR-042 | C |
<!-- backlog-table:end -->

## Order of scope cuts if late

Per PRD §5.1: Could (STORY-1101, STORY-1210) → Should in the Experience group (STORY-0601, STORY-0602) → the remaining Should stories (STORY-0206, 0207, 0208, 0310–0313, 0503, 0506, 0904, 0905). Do not cut Must stories or EP-12 stories.

## Recommendations & future extensions

- Phase 2 becomes epics EP-20 onwards (Agents, streaming, durable execution, action cards, AI pipeline), starting with an ADR on durable execution.
- Stories arising from the M2 load/chaos tests go to the start of M3 with a higher priority than Should features.

---
title: "chat-core documentation map"
status: approved
related:
  - ../README.md
---

# chat-core documentation map

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The entry point to the documentation: which files exist, in which order to read them, the status of each file and the current gate. Contains the shared glossary, ID conventions and open questions index. |
| **Who reads it** | Everyone who reads the documentation. The AI reads this file first when starting a new session to learn the status. |
| **When to update** | After every step of the process: when creating a file, changing a file's status, passing a gate, or adding/closing an `OQ`. |

## 1. Current status

| | |
|---|---|
| **Process step** | Steps 1–9 of the documentation phase done; milestone **M0 Foundation** in progress |
| **Gate** | **Passed G2 (Implementation Ready)**; next gate: G3 (after M4) |
| **Next step** | M0, sprint 1 ([backlog](./08-delivery/backlog.md)): STORY-0001 done (2026-12-25; the README was tried on a clean copy on the development machine, and CI repeats the build commands on a new machine). STORY-0002 done (2026-12-25; architecture tests in `tests/ChatCore.ArchitectureTests`). STORY-0003 done (2026-12-25; `compose.yaml` runs all services healthy and Garage passed the ADR-0024 check). STORY-0008 done (2026-12-25; `ChatCore.Platform`, a trace found in Tempo). STORY-0007 done (2026-12-25; its checks run in CI since STORY-0004). STORY-0009 done (2026-12-25; walking skeleton, `FLOW-F02`). STORY-0302 done (2026-12-25; outbox relay, consumer framework, `CE-06`). STORY-0301 done (2026-12-25; send pipeline, `INV-10` and `INV-19` under repeated concurrency). STORY-0303 done (2026-12-25; history by `seq` within the read window). STORY-0108 done (2026-12-25; audit log. Sign-in, password change and session revocation write their entries when STORY-0102 and later build these actions). STORY-0107 done (2026-12-25; sending is limited. Sign-in uses the limits when STORY-0102 builds it). STORY-0205 done (2026-12-25; conversation list with heads. `peer` stays null until accounts exist, STORY-0101). STORY-0004 done (2026-12-25; CI on PRs, required check `ci-ok`). STORY-0101 done (2026-12-25; registration and email verification over the API. The page behind the link comes with STORY-0304, the deletion of accounts unverified for 7 days with STORY-1003, and `peer` in the inbox is still null; STORY-0109 changed registration after `OQ-030`). STORY-0408 done (2026-12-25; the inbox is always read from PostgreSQL). STORY-0006 done (2026-12-25; CI job `contracts`: contract lint, breaking changes blocked, contract tests, generated TypeScript types; single breaking changes can be accepted until STORY-0010, ADR-0029). STORY-0314 done (2026-12-25; the relay replays the last 10 s when it takes over). STORY-0202 done (2026-12-25; groups with owner, system message and `Idempotency-Key`. Whether the added people exist is checked from STORY-0201 on, once accounts are complete with STORY-0109; blocks: STORY-0901). STORY-0109 done (2026-12-25; registration with email and language only, password and names after opening the link. The page itself comes with STORY-0304; one release later a migration deletes the passwords left from the earlier registration, data-model §7). STORY-0308 done (2026-12-25; module `Analytics`, `KPI-01` from events; the retention of 35 days comes with STORY-1003). STORY-0102 done (2026-12-25; sign-in, access tokens as JWT, rotating refresh tokens with a grace of 10 s (ADR-0030), sign-out, revoked sessions refused on REST. New secret `jwt_signing_keys`: run `node scripts/dev-secrets.mjs` again). STORY-0304 done (2026-12-25; web foundation, registration, sign-in, one session for all tabs, sign-out, the check of a link when it is opened (`OQ-034`); browser tests with Playwright in the CI job `browser`. The conversations come with STORY-0315). STORY-0105 done (2026-12-25; `GET` and `PATCH /v1/me`, `PUT /v1/me/username` with the hold of `BR-001`, one rule for display names; no screens. The settings are stored only, presence and push apply them; profile pictures come with STORY-0702). STORY-0203 done (2026-12-25; adding, removing and leaving, read window, system messages, `membership.changed`; former members keep the name and picture of the removal and get no `member_count`. Edits and recalls for former members come with STORY-0310 and STORY-0311; blocks: STORY-0901). STORY-0106 done (2026-12-25; tickets for the WebSocket, check of `Origin`, `4003` when a session ends, `QS-014`; suspended accounts follow with STORY-0905). STORY-0201 done (2026-12-25; `GET /v1/users/lookup`, `POST /v1/conversations/direct`, `IUserDirectory`; only active accounts come into a conversation, also in groups; `peer` is filled. API only: the screens come with STORY-0315, blocks with STORY-0901). STORY-0104 part 1 done (2026-12-25; the API and the emails for a forgotten, a reset and a changed password; part 2 follows below). STORY-0315 part 1 done (2026-12-25; every request with the token and one shared refresh, conversation list, finding somebody and opening the 1-1; REST only, loaded again every 15 s; the story is not done before part 2). STORY-0204 done (2026-12-25; `GET …/members` with names for current members, `PATCH …/members/{user_id}` for admins and the transfer of the ownership, an owner who is alone leaves and the group is archived. Open: names of people who have left, `OQ-035`; the cells of the `BR-006` matrix for recalling and for the name and picture come with STORY-0311 and STORY-0206). STORY-0315 done (2026-12-26; messages, composer and names in groups in the web client, REST only; automatic resending, the durable queue and the WebSocket come with STORY-0305). STORY-0306 done (2026-12-26; links, fallbacks, one boundary per message). STORY-0305 done (2026-12-26; local store, WebSocket, durable send queue and the state convergence test in the web client. Left for later: backoff, comparing the heads of all conversations, `…/changes` and `data_epoch` with STORY-0404, one connection for all tabs with STORY-0405). STORY-0104 done (2026-12-27; part 2: the web screens for a forgotten, a reset and a changed password after the approved sketches, and `POST /v1/auth/password/reset/check`, `OQ-037`). STORY-0103 done (2026-12-26; `GET /v1/me/sessions`, signing out one other device or all of them; API only, without a location, `OQ-036`). STORY-0309 done (2026-12-26; `QS-015` is proven by the types of STORY-0204, and the procedure in extensibility §4.1 is corrected; no code). STORY-0701 done (2026-12-26; API only: upload form, check by content, separate storage keys. Processing of images: STORY-0702; attaching, downloading and cleaning up: STORY-0703; the screens: STORY-0704). STORY-0401 done (2026-12-26; capabilities, `4009`, frame rate with `4029`, `resync_required` after an interruption of Valkey, connection limit. Missing fan-out and trimmed streams: STORY-0403; draining: STORY-0406; the rest of backpressure: STORY-0407). STORY-0402 done (2026-12-26; member cache by version, `GET …/changes`, `message.updated` and `conversation.updated` ready for the stories that send them, recorded cases for the state convergence test. Repair of missed deliveries and trimmed streams come with STORY-0403). STORY-1208 done (2026-12-26; negative authorization tests for every built endpoint; the 32 endpoints of the contract that are not built are listed in the suite, and each story that builds one adds its case). STORY-0403 done (2026-12-27; the worker delivers what the api could not, `resync_required` for a stream that was cut, `CE-04`; streams of dead gateways expire by themselves). STORY-0404 done (2026-12-27; the web client reconnects with backoff, compares the heads of all conversations, catches up messages and changes, and starts again after another `data_epoch`; its version is now 0.1.0. The `reconnect` frame comes with STORY-0406). STORY-0307 done (2026-12-27; `scripts/reconcile.mjs` finds lost, duplicated and unordered messages in a real run; the load tests follow with STORY-1202). STORY-0501 done (2026-12-28; receipts on the server: frames and `POST …/read`, batching worker, `read_marker`, `receipt`, `receipt.summary`). STORY-0502 part 1 done (2026-12-29; `GET …/receipts`, `OQ-038`). STORY-0502 done (2026-12-29; part 2: sent, delivered and seen, unread counts and the line for new messages in the web client). STORY-0503 done (2026-12-29; who has read so far under the last own message in a group, the details of any message with `GET …/messages/{id}/receipts`, and no state for former members). STORY-0507 done (2026-12-30; a conversation opens at the line of new messages when they are stored without a gap, and only what was on screen counts as read). STORY-0508 done (2026-12-30; the same when they are not stored: the messages around the line are loaded and join the newest ones while somebody scrolls). STORY-0407 done except for the memory limit of `QS-011` (2026-12-30; limit in bytes, transient frames left out first, metrics, `tests/Load/slow-clients.mjs`. With 50 slow clients that get different content the gateways use more than 20% additional memory. Decided by the EM/PO: the limit stays at 1 MiB, and STORY-1202 measures `QS-011` again under both loads). STORY-0409 done (2026-12-31; a page keeps up with about 1,000 live messages: frames that wait are stored as one change. The goal of 3 s is an `ASSUMPTION`). STORY-0504 done (2026-12-31; the server knows who is online, stores when people were last seen and who may see it; `presence_subscribe` and the `presence` frames; dot, last seen and the page `/status` in the web client. With two tabs in one browser, closing the newer one showed the person as offline until STORY-0405). STORY-0405 done (2026-12-31; the tabs of a browser share one connection, and another tab takes over when the one that has it closes, crashes or is frozen; a tab in the background stays online; [ADR-0031](./04-decisions/ADR-0031-tabs-share-one-connection.md)). STORY-0605 done (2027-01-01; the new look of the web client: a sheet on a ground, petrol as the only accent, times in a column of their own, one settings menu, account screens on a dark ground. The pictures in `docs/03-design/ui/` are real screenshots now, except the new group). STORY-0505 done (2027-01-01; the server knows on which devices the page was visible within the last 30 s, for the pushes of STORY-0802; `OQ-039` was decided the same day). STORY-0702 done (2027-01-01; pictures are written anew without metadata by a program of their own, with thumbnails; their size is known at `complete`; `PATCH /v1/me` takes a picture. Nobody can download anything before STORY-0703). STORY-0703 done (2027-01-01; messages with one file each, links for up to 50 files at once, `message.updated` when a file is ready, clean-up of what belongs to nothing; `INV-31` has an addition for profile pictures). STORY-0704 done (2027-01-01; the web client sends and shows pictures and files, with a viewer, and has the page `/picture`; a file waits in the durable queue like a text). STORY-1202 done (2027-01-01; load tests with one command each, and the [first report](./07-quality/reports/2027-01-01-m2-load.md): `QS-001`, `QS-010` and `QS-019` met with room, 1,000 connections held for 30 minutes; `QS-011` missed with different content by its goal of that time (20%; since the same day 2 MiB for each slow client), `NFR-006` missed with 106 to 122 KiB for each connection, and the stream of events needs more memory than planned. `QS-020` stays with M3). STORY-0316 done (2027-01-01; an event leaves its stream 24 hours after it was added if every consumer has confirmed it, and after 7 days in any case, which is logged and counted as a loss; `replay-outbox` takes at most 24 hours; Valkey stops at 512 MB. A full Valkey was tried: no message is lost and everything goes on by itself, but messages sent while it was full for more than 30 s are not delivered live afterwards, and sessions that end meanwhile stay usable over REST for up to 15 minutes and keep an open WebSocket until there is room: STORY-0412 and STORY-0110). STORY-0603 done (2027-01-01; the web client can be installed: manifest, icons, and a Service Worker that keeps nothing, so a new version is there with the next load; all screens were checked from 320 px. Not tried on a real iPhone, which needs HTTPS: STORY-0010). STORY-0801 done (2027-01-02; a browser can subscribe to notifications, and the web client has the question and the settings). STORY-0212 done (2027-01-02; a conversation can be muted for a time that the server counts, and only the own devices learn of it; the name of a conversation opens its details, where STORY-0210 adds the members). STORY-0802 done (2027-01-02; the worker sends notifications by `BR-020`, and the flag `notifications.push` is on); STORY-0803 follows with opening the conversation from one. Next: STORY-0011 (branch protection, which needs `ci-ok`) |

| Gate | Name | Status | Date |
|---|---|---|---|
| G0 | Discovery approved | **Approved** | 2026-11-17 |
| G1 | Design Review approved | **Approved** (with the decision on a near-zero budget, running only when needed → ADR-0023) | 2026-11-17 |
| G2 | Implementation Ready | **Approved** (with `OQ-022`: MIT licence) | 2026-11-22 |
| G3 | Production Readiness Review | Checklist ready: [production-readiness-checklist.md](./06-operations/production-readiness-checklist.md) | |
| G4 | Launch | Checklist ready: [launch-checklist.md](./06-operations/launch-checklist.md) | |

## 2. Input decisions and gate decisions

| Topic | Decision | Source |
|---|---|---|
| Nature of the project | Learning/portfolio, simulating a company process; production standards kept | EM/PO, 2026-11-17 |
| Backend | .NET 10 LTS (ASP.NET Core) | EM/PO; ADR-0003 |
| Folder structure | Numbered names per the prompt; Discovery in `00-product/` | G0 (`OQ-001`) |
| Budget and operating mode | Near zero, free options preferred; on only when needed for demos/learning | G1 (`OQ-003`, `OQ-004`, `OQ-013`); ADR-0023 |
| Other G1 questions | As proposed: plain WebSocket, MFA for administrators only, history kept when removed from a group, no sticky sessions, rate limiter fails open | G1 |
| Source code licence | MIT | G2 (`OQ-022`) |
| Capacity | 1 part-time engineer, 20 hours/week | EM/PO, 2026-11-22 (`OQ-025`, `OQ-026`) |
| Code conventions | Add coding-guidelines (principles, .NET, React/TS, performance, security checklist) to STORY-0001 (+0.5 days); JS bundle size check (`NFR-007`) in STORY-0004 | EM/PO, 2026-12-19 |
| Approval of the code conventions | coding-guidelines 1.3.0 moved to `approved` | EM/PO, 2026-12-24 |
| Web client architecture | Keep ADR-0018; add the `data/` layer, one-way imports, no cross-feature imports, pure `sync/core/` (coding-guidelines 1.4.0, `CG-42`–`CG-44`, `CG-61`); record the risk of the browser evicting the local store (`FM-24`). Prefer Base UI over Radix for dialogs and menus; check `LICENSE` and bundle size before installing | EM/PO, 2026-12-24 |
| Documentation upkeep | Front matter reduced to `title`, `status`, `related`; empty sections removed; one `runbooks.md` instead of 15 files; RFC-0001, design-review-log and chat-oss-research marked `historical` | EM/PO, 2026-12-25 |
| Branching model | `main` stays stable; work starts from `dev` and returns to it; `dev` → `main` at a release (replaces the trunk-based part of ADR-0020) | EM/PO, 2026-12-25; ADR-0025 |
| Self-hosted data services | Garage, PostgreSQL 18 and Valkey 9.1 for `local`, `demo` and CI; SeaweedFS if Garage fails the check in STORY-0003 | EM/PO, 2026-12-25; ADR-0024 |
| Unknown request fields | The server ignores them and counts a metric instead of returning `400`, per ADR-0016; strict checking moves to contract tests. Changes api-guidelines §1, security-requirements, `openapi.yaml`, `message.schema.json` | EM/PO, 2026-12-24 |
| Documentation language | All documents, contracts and code comments are in English; the application itself still supports vi/en (`FR-110`) | EM/PO, 2026-12-24 |
| Architecture review | Architecture unchanged. Fixed the event loss gap when Valkey loses data (`FM-23`, `CE-06`, RB-06; STORY-0302 adds outbox replay, 2.5 → 3 days); annotated the post-G1 context in RFC-0001 §6.3; enabled React Compiler (`CG-62`) | EM/PO, 2026-12-19 |
| Former members | See edits and recalls inside their read window; group name and picture stop at the removal; no member count. Built in STORY-0203, edits and recalls in STORY-0310 and STORY-0311 | EM/PO, 2026-12-25 (`OQ-029`); `BR-008` |
| Owner alone in a group | May leave; the group then becomes `archived`. People who left it earlier then lose access to their part of the history too. Built in STORY-0204 | EM/PO, 2026-12-25, for former members 2026-12-26; `FR-024`, `BR-007`, `BR-008` |
| List of members | `GET /v1/conversations/{id}/members`, built in STORY-0204: current members only, with paging. The story grows from 1 to 1.5 days | EM/PO, 2026-12-25; [backlog](./08-delivery/backlog.md) |
| 1-1 without messages | Hidden in the web client unless this user opened it in this browser. Built in STORY-0315 | EM/PO, 2026-12-25; `FR-027` |
| Reverse proxy | Traefik without the Docker socket, routes from files; before the demo is public (STORY-0010, needs a new ADR because ADR-0020 switches by label); blue-green is built and tested in STORY-0406 | EM/PO, 2026-12-25 |
| Inbox cache | Dropped; the rate limit and the jitter stay. Removed in STORY-0408 | EM/PO, 2026-12-25; ADR-0026 |
| Events after a host crash | Valkey keeps `everysec`; the relay replays the last 10 s when it takes over. Built in STORY-0314 | EM/PO, 2026-12-25; ADR-0027 |
| Event streams in Valkey | 24 hours once every consumer has confirmed an event, 7 days at most; Valkey has a memory limit of 512 MB. Built in STORY-0316 | EM/PO, 2027-01-01; ADR-0032 |
| A full Valkey | Two stories in M4, before the demo is public: sessions that end meanwhile lose their access (STORY-0110, 1.5 days), and clients fetch what they missed (STORY-0412, 0.5 days). Unchanged: RB-06 asks for a look at the memory before each part of a longer replay, and a consumer that is off for more than 7 days logs an error every 10 s while its events expire | EM/PO, 2027-01-01 |
| Slow clients | At most 2 MiB of gateway memory for each (`QS-011`, before 20% in all); the queue stays at 1 MiB. A limit for all queues of a gateway together is STORY-0410 (1 day, M4) | EM/PO, 2027-01-01 |
| After the load tests | Three stories in M4: consumers take several events in one transaction (STORY-0317), memory of idle connections (STORY-0411, Should), the image processor in a container of its own before the demo is public (STORY-0705, needs an ADR). `QS-006` moves to STORY-1203 | EM/PO, 2027-01-01 |
| Groups in the web client | The server could do everything for groups, but the client had no screen and no story for it: STORY-0209, 0210 and 0211 (Must), after the push notifications. STORY-0206 gets its part in the client. New and Should: pictures and files of a conversation (`FR-032`, STORY-0706 and 0707); links later, after edits and recalls. Look and steps approved from a sketch, [design.md](./03-design/ui/design.md) §3 | EM/PO, 2027-01-01 |
| Muting a conversation | Built together with the push notifications and not after them: STORY-0212 (Must), split from STORY-0207, because `FR-082` cannot be used without it. STORY-0207 keeps pinning and archiving. Look and steps of the notifications approved from a sketch, [design.md](./03-design/ui/design.md) §3 | EM/PO, 2027-01-01 |
| Actions on messages | Look and steps of replying, reacting, editing and recalling approved from a sketch, [design.md](./03-design/ui/design.md) §3. With it: who has reacted (`FR-065`, STORY-0318, Should); the owner and admins may recall their own messages after 24 hours too (`BR-011`); "Write again" after a recall, from the memory of the page only (`FR-048`); copying text (STORY-0310); `reply_to` names the writer (STORY-0312). The button "i" beside a message goes into the menu | EM/PO, 2027-01-01 |
| Strangers and safety | Look and steps of blocking, reporting and message requests approved from a sketch, [design.md](./03-design/ui/design.md) §3. One refusal for every reason, so that a block is not told, and the picture stays visible (`BR-018`); members of a shared group are strangers, and declining is final and not told (`BR-019`); a report without a message captures none (`BR-023`). Handling reports is Must (`FR-093`, STORY-0904), because somebody has to read them. New for the web client: STORY-0906 and 0907 (Must), STORY-0213 (Should). `OQ-002` is closed | EM/PO, 2027-01-01 |
| Administration | Look and steps of handling reports approved from a sketch, [design.md](./03-design/ui/design.md) §3: together for each person, without content in the list, people not involved without names, one input for the code. Administrators remove a message only through a report about it (`BR-011`); pictures are copied as evidence for 30 days (`BR-023`); administrators have an address and accounts of their own, created on the server with a single-use link, without recovery codes (`BR-027`; how: ADR-0033); an email about new reports, and nobody handles a report about themselves (`FR-093`). New: STORY-0908 and STORY-0909 (Must) | EM/PO, 2027-01-02 |
| Search | Look and steps of searching messages approved from a sketch, [design.md](./03-design/ui/design.md) §3. `FR-100` goes from Could to Should and is built before M4. A word without diacritics finds every form, newest first; one with diacritics only the same, and last the one typed without any. Requests are found only by the name of the sender (`BR-019`), messages of blocked people in a group are a closed row (`BR-018`). Names of conversations are found in the same field (`FR-101`). Stories: STORY-1101 (4.5 days) and, new, STORY-1102 (2.5) and STORY-1103 (1) | EM/PO, 2027-01-02 |
| Object storage keys | Separate keys for `api` and `worker` with least privilege (STORY-0701) | EM/PO, 2026-12-25; ADR-0021 |
| Replaced refresh token | Accepted for 10 seconds (`ASSUMPTION`); any other reuse ends the session | EM/PO, 2026-12-25; ADR-0030 |
| Sign-in on a new device during an attack | The risk that somebody with many networks keeps the owner out there is accepted; no separate story | EM/PO, 2026-12-25; threat-model `TH-10` |
| Breaking contract changes | Accepted one by one, with the approval of the EM/PO, until the demo is public | EM/PO, 2026-12-25; ADR-0029 |
| Trace sampling | 100% until STORY-1201, then the 10% rule of ADR-0017 | EM/PO, 2026-12-25 |
| Tabs of a browser | One tab has the connection for all; every tab keeps a sync engine for its own screen. Built in STORY-0405 | EM/PO, 2026-12-31; ADR-0031 |
| Size of a story | Split a story before starting when more than about 800 lines of code are expected, without tests and documentation | EM/PO, 2026-12-25; CONTRIBUTING.md |
| Look of the web client | Direction "A2": ink blue, Be Vietnam Pro, readers shown at the last message they read; rules in [design.md](./03-design/ui/design.md) | EM/PO, 2026-12-25; replaced by the next row where the two differ |
| New look of the web client | A sheet on a ground, petrol as the only accent, times in a column of their own, one settings menu; the rules are in the same file. Built in STORY-0605 (3 days, M3), in one PR | EM/PO, 2027-01-01 |
| Registration | Only email and language; password, display name and username are set after opening the verification link; an unverified account has no password and cannot sign in. Built in STORY-0109 | EM/PO, 2026-12-25 (`OQ-030`); `FR-001`, `FR-002`, `FR-006`, `BR-003` |
| Failed password change | A wrong current password writes an audit entry with the account as target and the session ID. Built in STORY-0104 | EM/PO, 2026-12-25; `FR-095`, F15 |
| Open source research | For complex parts (correctness core, security, concurrency, protocols), research reputable OSS projects, compare ≥ 2 options and check the licence in `LICENSE` before building in-house; record it in an ADR or the PR's "Research" section | EM/PO, 2026-12-19; CLAUDE.md §6 |

## 3. Reading order

1. [00-product/prd.md](./00-product/prd.md): what, for whom, why.
2. [02-architecture/architecture.md](./02-architecture/architecture.md): the current design; details of each decision are in the ADRs.
3. [04-decisions/ADR-0023](./04-decisions/ADR-0023-demo-on-demand-deployment.md): how the system actually runs in Phase 1.
4. [03-design/realtime-protocol.md](./03-design/realtime-protocol.md), [03-design/message-flows.md](./03-design/message-flows.md), [03-design/data-model.md](./03-design/data-model.md): details for implementation.
5. [08-delivery/roadmap-and-milestones.md](./08-delivery/roadmap-and-milestones.md), [08-delivery/backlog.md](./08-delivery/backlog.md): the work to do.

## 4. Diátaxis map

| Type | The reader needs | Files |
|---|---|---|
| **Explanation** (understand why) | Context, reasons, trade-offs | [prd](./00-product/prd.md), [personas-and-jtbd](./00-product/personas-and-jtbd.md), [architecture](./02-architecture/architecture.md), [failure-modes](./02-architecture/failure-modes.md), ADRs (section 5.1), [threat-model](./05-security-privacy/threat-model.md), [domain-model](./03-design/domain-model.md) |
| **Reference** (look up) | Exact facts | [success-metrics](./00-product/success-metrics.md), [srs](./01-requirements/srs.md), [quality-attributes](./01-requirements/quality-attributes.md), [traceability-matrix](./01-requirements/traceability-matrix.md), [data-model](./03-design/data-model.md), [design rules](./03-design/ui/design.md), [realtime-protocol](./03-design/realtime-protocol.md), [message-flows](./03-design/message-flows.md), [api-guidelines](./03-design/api-guidelines.md), [coding-guidelines](./03-design/coding-guidelines.md), [events-catalog](./03-design/events-catalog.md), contracts ([openapi.yaml](./03-design/contracts/openapi.yaml), [asyncapi.yaml](./03-design/contracts/asyncapi.yaml), [schemas/](./03-design/contracts/schemas/)), [security-requirements](./05-security-privacy/security-requirements.md), [data-inventory-and-retention](./05-security-privacy/data-inventory-and-retention.md), [environments-and-config](./06-operations/environments-and-config.md), [observability-and-slos](./06-operations/observability-and-slos.md), [capacity-and-cost](./06-operations/capacity-and-cost.md), glossary (section 7) |
| **How-to** (do a task) | Concrete steps | [extensibility](./02-architecture/extensibility.md) §4, [privacy-requests](./05-security-privacy/privacy-requests.md), [runbooks](./06-operations/runbooks.md), [ci-cd-and-release](./06-operations/ci-cd-and-release.md), [incident-response](./06-operations/incident-response.md), [backup-and-disaster-recovery](./06-operations/backup-and-disaster-recovery.md), [postmortem-template](./06-operations/postmortem-template.md), [production-readiness-checklist](./06-operations/production-readiness-checklist.md), [launch-checklist](./06-operations/launch-checklist.md), [test-strategy](./07-quality/test-strategy.md), [performance-and-chaos-plan](./07-quality/performance-and-chaos-plan.md) with its [report of 2027-01-01](./07-quality/reports/2027-01-01-m2-load.md), [adr-template](./04-decisions/adr-template.md) |
| **Tutorial** (learn for the first time) | From start to result | [README.md](../README.md) at the repo root (run locally), walking skeleton |
| **Delivery** | What to do next | [roadmap-and-milestones](./08-delivery/roadmap-and-milestones.md), [backlog](./08-delivery/backlog.md), [definition-of-ready-and-done](./08-delivery/definition-of-ready-and-done.md), [risks](./08-delivery/risks.md), [engineering-metrics](./08-delivery/engineering-metrics.md) |
| **Historical** (not updated) | How the design was reviewed | [rfc-0001-chat-core-design](./02-architecture/rfc-0001-chat-core-design.md), [design-review-log](./02-architecture/design-review-log.md), [chat-oss-research](./02-architecture/chat-oss-research.md) |

## 5. Documents not yet approved

The `status` field at the top of each file is the source of truth. This table lists only the files that are still `draft` or `review`.

| File | Status | What is missing |
|---|---|---|
| [Load test report, 2027-01-01](./07-quality/reports/2027-01-01-m2-load.md) | `review` | Approval of the EM/PO and the decisions of its §6 |

### 5.1. ADR list (`accepted`: 0001–0023 at G1, 0024–0029 on 2026-12-25; 0031 on 2026-12-31; 0032 on 2027-01-01; 0033 on 2027-01-02)

| ADR | Topic | ADR | Topic |
|---|---|---|---|
| [0001](./04-decisions/ADR-0001-record-architecture-decisions.md) | ADRs with MADR | [0013](./04-decisions/ADR-0013-authentication-sessions.md) | Authentication, sessions, WebSocket |
| [0002](./04-decisions/ADR-0002-modular-monolith.md) | Modular monolith, 3 roles | [0014](./04-decisions/ADR-0014-transactional-outbox.md) | Transactional outbox |
| [0003](./04-decisions/ADR-0003-backend-language-framework.md) | .NET 10 | [0015](./04-decisions/ADR-0015-message-content-model.md) | Message content model |
| [0004](./04-decisions/ADR-0004-realtime-protocol.md) | Plain WebSocket, writes over REST | [0016](./04-decisions/ADR-0016-protocol-api-versioning.md) | Versioning |
| [0005](./04-decisions/ADR-0005-gateway-pubsub.md) | Redis Streams fan-out per gateway | [0017](./04-decisions/ADR-0017-observability-stack.md) | Observability stack |
| [0006](./04-decisions/ADR-0006-message-storage.md) | PostgreSQL | [0018](./04-decisions/ADR-0018-client-state-sync.md) | Web client and sync |
| [0007](./04-decisions/ADR-0007-ids-and-ordering.md) | UUIDv7, contiguous `seq` | [0019](./04-decisions/ADR-0019-hosting-platform.md) | Reference topology |
| [0008](./04-decisions/ADR-0008-delivery-semantics.md) | At-least-once + idempotent | [0020](./04-decisions/ADR-0020-cicd-release-strategy.md) | CI/CD, release |
| [0009](./04-decisions/ADR-0009-reconnect-multidevice-sync.md) | Sync, multi-device | [0021](./04-decisions/ADR-0021-secrets-management.md) | Secret management |
| [0010](./04-decisions/ADR-0010-receipts-read-pointers.md) | Receipts with pointers | [0022](./04-decisions/ADR-0022-data-retention-deletion.md) | Data retention and deletion |
| [0011](./04-decisions/ADR-0011-presence.md) | Presence | [0023](./04-decisions/ADR-0023-demo-on-demand-deployment.md) | **~Zero-cost demo profile** |
| [0012](./04-decisions/ADR-0012-file-storage.md) | File storage | [0025](./04-decisions/ADR-0025-branching-model.md) | Branches: stable `main`, `dev` for integration |
| [0024](./04-decisions/ADR-0024-self-hosted-data-services.md) | Garage, PostgreSQL 18, Valkey 9.1 | [0026](./04-decisions/ADR-0026-no-inbox-cache.md) | No inbox cache |
| [0027](./04-decisions/ADR-0027-automatic-outbox-replay.md) | Automatic outbox replay | [0028](./04-decisions/ADR-0028-no-client-msg-id-for-system-messages.md) | No `client_msg_id` for system messages |
| [0029](./04-decisions/ADR-0029-accepted-breaking-changes.md) | Breaking contract changes accepted one by one; ends with STORY-0010 | [0030](./04-decisions/ADR-0030-refresh-token-grace.md) | Grace for a replaced refresh token; supplements ADR-0013 item 3 |
| [0031](./04-decisions/ADR-0031-tabs-share-one-connection.md) | One connection, an engine in every tab; supplements ADR-0018 | [0032](./04-decisions/ADR-0032-event-stream-retention.md) | Event streams for 24 hours once confirmed; supplements ADR-0014 item 8 |
| [0033](./04-decisions/ADR-0033-separate-administration.md) | Address and accounts of its own for the administration; supplements ADR-0013 item 9 | | |

## 6. Conventions

### 6.1. IDs

| Prefix | Meaning | Defined in |
|---|---|---|
| `FR-`, `BR-`, `CON-` | Functional requirements, business rules, constraints | srs.md |
| `NFR-`, `QS-`, `W-` | Non-functional requirements, quality scenarios, load parameters | quality-attributes.md |
| `ADR-` | Architecture decisions | 04-decisions/ |
| `RV-` | Design review comments | design-review-log.md |
| `FM-` | Failure modes | failure-modes.md |
| `INV-` | Domain invariants | domain-model.md |
| `EVT-` | Domain events | events-catalog.md |
| `F` + number (F01–F19) | Sequence flows | message-flows.md |
| `TH-` | Threats | threat-model.md |
| `SEC-` | Security requirements | security-requirements.md |
| `SLO-` | Service level objectives | observability-and-slos.md |
| `RB-` | Runbooks | runbooks.md |
| `CE-` | Chaos experiments | performance-and-chaos-plan.md |
| `AT-FRxxx`, `E2E-UJxx`, `PERF-`, `CHAOS-`, `SEC-QS`, `IT-`, `CHG-`, `A11Y-`, `DR-`, `OPS-` | Tests | test-strategy.md, traceability-matrix.md |
| `CK-` | Consistency check results | traceability-matrix.md §4 |
| `CG-` | Code convention rules | coding-guidelines.md |
| `STORY-EENN`, `EP-` | Stories, epics | backlog.md |
| `RISK-` | Risks | risks.md |
| `OQ-` | Open questions | The file where they arise; index in section 8 |
| `PER-`, `JTBD-`, `UJ-`, `KPI-` | Personas, jobs, journeys, metrics | 00-product/ |

### 6.2. Writing

- YAML front matter with `title`, `status`, `related` (ADRs also `adr_status`); git records versions and dates. "Purpose & audience" at the start; "Recommendations & future extensions" and "Open questions" only when they have content.
- Unsupported numbers are marked `ASSUMPTION` with a plan for measuring them; no "TBD" outside `OQ` items.
- Mermaid for diagrams; relative links; RFC 3339 UTC times.
- Changes made because of a review are marked "(changed after comment `RV-xxx`)"; changes from the consistency check are recorded in traceability-matrix §4.

## 7. Glossary

| Term | Meaning |
|---|---|
| Conversation | Holds messages between a set of members; `direct` (1-1) or `group` |
| Member | A participant in a conversation; `member_type` is `user`, `bot`, `agent` (the core uses only `user`) |
| Principal | A party with an identity (user, bot, agent); `users.kind` |
| Message | The unit of content in a conversation, with a `seq` |
| `seq` | Increasing, contiguous sequence number within a conversation, allocated in the transaction that stores the message |
| `mod_seq` | Sequence number of changes per conversation (edits, recalls, reactions) |
| `membership_version` | Version of the member set; used to check the cache during fan-out |
| `data_epoch` | System-wide data version; incremented when restoring from a backup so that clients resync |
| Head (conversation head) | The tuple `last_seq`, `last_mod_seq`, `membership_version` |
| `client_msg_id` | ID generated by the client for each message, for deduplicating resends |
| ACK | The HTTP response after the message has been committed |
| Receipt | Delivered/read state: `last_delivered_seq`, `last_read_seq` per member |
| Read window | The interval `joined_at_seq < seq ≤ left_at_seq` that a member may read |
| Catch-up | Fetching missed messages and changes by `seq`/`mod_seq` |
| Presence | Online status, last seen |
| Gateway | The role that holds WebSocket connections; does not access PostgreSQL |
| Role (process) | How the same image is run: `api`, `gateway`, `worker` |
| Gateway stream | Redis Stream `rt:gw:{gateway_id}` with the events to deliver to devices on that gateway |
| Ticket | Single-use code, valid for 30 s, for opening the WebSocket |
| Fan-out | Sending an event to every device of every member |
| Draining | A gateway stops accepting connections and spreads `reconnect` with jitter before shutting down |
| Tombstone | A recalled message: keeps its `seq`, has no content |
| Capability | A protocol feature the client declares in `hello` |
| Device / Session | A signed-in browser / the device's sign-in state, which can be revoked |
| Workspace | The tenancy unit; the core uses one default workspace |
| Outbox | Table that records domain events in the same transaction; the relay publishes them afterwards |
| Port / Adapter | Interface hiding an infrastructure dependency / its implementation |
| Hook | `before_persist`, `after_persist`, `before_deliver` in the send pipeline |
| Type registry | Catalogue of message types; each type has a handler, a schema and a way to generate `fallback` |
| `fallback` | Mandatory plain text of each message, displayed when the client does not understand the message type |
| Demo profile | How Phase 1 actually runs: one Compose host started on demand (ADR-0023) |
| Reference topology | The full production design (ADR-0019), used when there are real users |
| Active window | The period during which the demo environment is on; SLOs are computed within it |
| Reconciliation tool | Compares client ACKs with server history to prove 0 lost/duplicated/out-of-order messages |
| WAC | Weekly Active Conversations, the north-star metric (`KPI-01`) |
| Gate (G0–G4) | A stopping point waiting for EM/PO approval |

## 8. Open questions index

| ID | Summary | Defined in | Decided at | Status |
|---|---|---|---|---|
| `OQ-001` | Folder names | (G0 version of the README) | G0 | Closed: numbered names |
| `OQ-002` | Message requests from strangers: Must or Should? | [prd.md](./00-product/prd.md) | G0 | **Closed on 2027-01-01:** Should |
| `OQ-003` | Does PostgreSQL have a synchronous replica? | [ADR-0006](./04-decisions/ADR-0006-message-storage.md) | G1 | Closed: single-node demo profile (ADR-0023) |
| `OQ-004` | Run 24/7? | [ADR-0019](./04-decisions/ADR-0019-hosting-platform.md) | G1 | Closed: on only when needed |
| `OQ-005` | Will the closed beta have real users? | [prd.md](./00-product/prd.md) | Before M4 | **Open** |
| `OQ-006` | SignalR or plain WebSocket? | [ADR-0004](./04-decisions/ADR-0004-realtime-protocol.md) | G1 | Closed: plain WebSocket |
| `OQ-007` | How do E2EE and AI agents coexist? | [extensibility.md](./02-architecture/extensibility.md) | Before Phase 2 | **Open** |
| `OQ-008` | Business limits | [prd.md](./00-product/prd.md) | G0 | Interim value: `BR-009`–`BR-015` |
| `OQ-009` | Thresholds for `KPI-15`–`17` | [success-metrics.md](./00-product/success-metrics.md) | G0 | Interim value: `NFR-003`, `NFR-004` |
| `OQ-010` | Is there user research? | [personas-and-jtbd.md](./00-product/personas-and-jtbd.md) | Before M3 | **Open** |
| `OQ-011` | MFA for whom? | [srs.md](./01-requirements/srs.md) | G1 | Closed: administrators only |
| `OQ-012` | Keep history when removed from a group? | [srs.md](./01-requirements/srs.md) | G1 | Closed: keep |
| `OQ-013` | Infrastructure budget | [quality-attributes.md](./01-requirements/quality-attributes.md) | G1 | Closed: near zero |
| `OQ-014` | Drop sticky sessions? | [ADR-0004](./04-decisions/ADR-0004-realtime-protocol.md) | G1 | Closed: dropped |
| `OQ-015` | Real malware scanning before the beta? | [ADR-0012](./04-decisions/ADR-0012-file-storage.md) | G3 | **Open** |
| `OQ-016` | Cloud provider and region | [ADR-0019](./04-decisions/ADR-0019-hosting-platform.md) | — | Deferred: reference topology only |
| `OQ-017` | Is keeping message content (anonymised) after account deletion lawful? | [data-inventory-and-retention.md](./05-security-privacy/data-inventory-and-retention.md) | Before real users | **Open** (does not block the demo) |
| `OQ-018` | Bots/agents: `users.kind` or a principal table? | [domain-model.md](./03-design/domain-model.md) | Step 6 | Closed: `users.kind` |
| `OQ-019` | Rate limiter when Valkey is lost | [failure-modes.md](./02-architecture/failure-modes.md) | G1 | Closed: fail open with local limits |
| `OQ-020` | Self-hosted object storage software (MinIO or Garage) | [ADR-0023](./04-decisions/ADR-0023-demo-on-demand-deployment.md) | M0 (STORY-0003) | Closed (2026-12-25): Garage ([ADR-0024](./04-decisions/ADR-0024-self-hosted-data-services.md)) |
| `OQ-021` | Own domain or Quick Tunnel for the public demo | [ADR-0023](./04-decisions/ADR-0023-demo-on-demand-deployment.md) | Before M3 | **Open** |
| `OQ-022` | Source code licence | [api-guidelines.md](./03-design/api-guidelines.md) | G2 | Closed: MIT |
| `OQ-023` | Specific obligations under the guiding documents of Law 91/2025 | [data-inventory-and-retention.md](./05-security-privacy/data-inventory-and-retention.md) | Before real users | **Open** (does not block the demo) |
| `OQ-024` | Public demo schedule | [launch-checklist.md](./06-operations/launch-checklist.md) | Before G4 | **Open** |
| `OQ-025` | Actual time available per week (full-time/part-time) | [roadmap-and-milestones.md](./08-delivery/roadmap-and-milestones.md) | After G2 | Closed (2026-11-22): part-time |
| `OQ-027` | Valkey `appendfsync`: `WAITAOF` confirms too early with `everysec` | [environments-and-config.md](./06-operations/environments-and-config.md) | Before M2 | Closed (2026-12-25): `everysec` with an automatic replay ([ADR-0027](./04-decisions/ADR-0027-automatic-outbox-replay.md)), built in STORY-0314 |
| `OQ-028` | The inbox cache can be older than the WebSocket connection: how does a client not miss a message? | [realtime-protocol.md](./03-design/realtime-protocol.md) | Before STORY-0404 | Closed (2026-12-25): no cache ([ADR-0026](./04-decisions/ADR-0026-no-inbox-cache.md)), removed in STORY-0408 |
| `OQ-029` | What does a former member see of later edits and of the group's current title and size? | [srs.md](./01-requirements/srs.md) | Before STORY-0203 | Closed (2026-12-25): edits and recalls stay visible, name and picture stop at the removal, no member count (`BR-008`) |
| `OQ-030` | Somebody registers with an address that is not theirs and its owner opens the link: whose password counts? | [threat-model.md](./05-security-privacy/threat-model.md) | Before the public demo | Closed (2026-12-25): the owner sets the password after opening the link; built in STORY-0109 |
| `OQ-031` | Name and logo of the product | [design.md](./03-design/ui/design.md) | Before STORY-0010 is public | **Open**; interim: "chat-core" |
| `OQ-032` | May fonts under the SIL Open Font License 1.1 be used? | [design.md](./03-design/ui/design.md) | Before STORY-0304 | Closed (2026-12-25): yes, for fonts only |
| `OQ-033` | Contract or code: which one changes where they differ? | [realtime-protocol.md](./03-design/realtime-protocol.md) | Before STORY-0401 | Closed (2026-12-25): the code stays, the contract was corrected |
| `OQ-034` | How does the web client learn that a verification link is used or expired when it is opened? | [design.md](./03-design/ui/design.md) | STORY-0304 part 2 | Closed (2026-12-25): an endpoint that only checks the token; built in STORY-0304 part 2 |
| `OQ-035` | How does a client get the names of senders who have left, and a former member any names? | [message-flows.md](./03-design/message-flows.md) | End of M1 (STORY-0315 can work with the interim value) | **Open**; interim: a name the client knows, otherwise "Former member" |
| `OQ-036` | Where does the approximate location in the session list come from (`FR-007`)? | [srs.md](./01-requirements/srs.md) | Before the screen for the sessions | Closed (2026-12-26): no location until there are real users |
| `OQ-037` | How does the web client learn that a link for a new password is used or expired when it is opened? | [design.md](./03-design/ui/design.md) | STORY-0104 part 2 | Closed (2026-12-26): an endpoint that only checks the link, as for `OQ-034`; built in STORY-0104 part 2 |
| `OQ-038` | How does a client learn the read pointers of the other members when it loads a conversation? | [realtime-protocol.md](./03-design/realtime-protocol.md) | — | **Closed on 2026-12-28:** `GET /v1/conversations/{id}/receipts`; pointers of each member up to 50 people, only numbers for the caller's messages above |
| `OQ-039` | What happens with a message that arrives in the 30 s after somebody has left the page? `BR-020` gives it no push, and nothing sends it later | [message-flows.md](./03-design/message-flows.md) | — | **Closed on 2027-01-01:** whoever is active is checked once more 30 s after the message (`BR-020`); built in STORY-0802 |
| `OQ-026` | Actual hours available per week | [roadmap-and-milestones.md](./08-delivery/roadmap-and-milestones.md) | After G2 | Closed (2026-11-22): 20 hours/week |

## Recommendations & future extensions

1. Generate the traceability matrix in CI (the consistency check already runs there) so that this map does not drift from reality.
2. Split the glossary into `glossary.md` when it exceeds about 40 entries (currently 36).
3. The documents of steps 6–9 were `approved` at G2; all changes from now on go through PRs together with the code.

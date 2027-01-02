---
title: "PRD: chat-core, a realtime messaging platform (Phase 1, CORE messaging)"
status: approved
related:
  - ./personas-and-jtbd.md
  - ./success-metrics.md
  - ../README.md
---

# PRD: chat-core (Phase 1, CORE messaging)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Fixes the problem, users, scope, success metrics and launch plan of Phase 1. It is the input to gate **G0 (Discovery approved)** and the root of traceability for `FR-xxx` in the SRS. |
| **Who reads it** | Engineering Manager / Product Owner (approval); implementing engineers; portfolio reviewers who want to understand "what and why" before reading the architecture. |
| **When to update** | When the scope, MoSCoW priorities, success metrics or an open question (`OQ-xxx`) changes. Changes after G0 must be recorded in the history at the end of the file. |

## 1. Context

### 1.1. Nature of the project

`chat-core` is a **learning/portfolio project that simulates the process of a product company** (EM/PO decision, 2026-11-17). Consequences for this PRD:

| Aspect | Approach |
|---|---|
| Organisational context | Simulated: an early-stage product company building a realtime messaging platform for individuals and work groups. |
| Real users | No existing user base. Personas are hypotheses (proto-personas) that have not been researched. |
| Target scale | ~10,000 MAU and ~1,000 concurrent connections are a **design target**, demonstrated by load tests, not real traffic. |
| Quality bar | Production standards and all gates G0–G4 are kept. Reason: the value of the project lies in demonstrating production-grade engineering, so lowering the bar would defeat its purpose. |
| Legal compliance | Designed as if operated for real in Vietnam. No actual legal procedures (filings, registrations) are carried out. |

### 1.2. Fixed inputs

| Variable | Value | Source |
|---|---|---|
| `PROJECT_NAME` | `chat-core` | Default |
| `DOC_LANGUAGE` | English (Vietnamese until 2026-12-24) | EM/PO, 2026-12-24 |
| `TEAM` | 1 full-stack engineer, part-time (20 hours/week) | EM/PO, 2026-11-22 (`OQ-025`, `OQ-026`) |
| Backend | **.NET** (ASP.NET Core) | EM/PO decision; ADR-0003 records the rationale and rejected options |
| `TARGET_SCALE` | Launch with ~10,000 MAU and ~1,000 concurrent connections; a path to ~1,000,000 MAU | Default |
| `SLO_DEFAULTS` | Availability 99.9%/month; send-to-receive p95 < 300 ms in the same region; 0 messages lost after ACK | Default |
| Operating location | Vietnam; servers in Vietnam or Singapore | Default (question 2) |
| `CLIENTS` | Web app (SPA, responsive) | Default |
| Infrastructure budget | Minimal | Default (question 1) |

## 2. Problem

**Product problem (simulated).** Individuals and small work groups need instant, reliable communication that is seamless across devices. Three failures make users lose trust in a chat app:

1. **Unreliable messages:** messages are lost, duplicated or out of order on an unstable network.
2. **Inconsistent state:** read on one device but still unread on another; wrong unread counts.
3. **Annoying notifications:** active groups cause notification storms or, conversely, messages are missed while offline.

> `ASSUMPTION` These three points are hypotheses of the product team, with no survey data. See `OQ-010` in [personas-and-jtbd.md](./personas-and-jtbd.md).

**Technical problem (real).** Phase 2 brings AI agents into conversations as full members. If the messaging core lacks sufficiently open membership, message and event models, Phase 2 would force a rewrite of the core. Phase 1 must therefore solve the messaging problem *and* leave the extension points in place.

**Project goal (portfolio).** Demonstrate, through documentation and a running system, the ability to design and operate a multi-server realtime system to production standards.

## 3. Target users

Details in [personas-and-jtbd.md](./personas-and-jtbd.md).

| ID | Persona | Role in Phase 1 |
|---|---|---|
| `PER-01` | Personal user | Primary. 1-1 chat and small groups with people they know. |
| `PER-02` | Work group member | Primary. Discusses work in groups and uses several devices. |
| `PER-03` | Group coordinator (owner/admin) | Primary. Creates groups and manages members and roles. |
| `PER-04` | Platform administrator | Secondary. Handles reports and suspends accounts. |
| `PER-05` | Bot/agent integration developer | Future (Phase 2). Not served in Phase 1, but the path is kept open. |

**Stakeholders other than users:** EM/PO (approves gates); portfolio reviewers (read the documentation and source code, watch the demo).

## 4. Main Jobs-to-be-Done

| ID | Job | Persona |
|---|---|---|
| `JTBD-01` | When I need to tell someone something right away, I want to send a message and be certain it arrived, so that I do not have to ask again. | PER-01, PER-02 |
| `JTBD-02` | When I reopen the app after being offline or on another device, I want to see exactly what I missed, so that I can continue without missing messages. | PER-01, PER-02 |
| `JTBD-03` | When I need to coordinate several people, I want a shared group and control over who is in it, so that information reaches the right people. | PER-03 |
| `JTBD-04` | When I am away from the screen, I want to be told about important messages without being disturbed by the rest, so that I can stay focused. | PER-02 |
| `JTBD-05` | When I need to share an image or document, I want to send it right in the conversation, so that the recipient has the full context. | PER-01, PER-02 |
| `JTBD-06` | When I am bothered or harassed, I want to block and report, so that I stop receiving messages from that person. | PER-01 |
| `JTBD-07` | When I am worried about my account and data, I want to view and revoke sign-in sessions and export or delete my data, so that I stay in control. | PER-01, PER-02 |
| `JTBD-08` | When I receive an abuse report, I want to see the evidence and act quickly, so that I can protect other users. | PER-04 |

## 5. Scope

### 5.1. In scope for Phase 1

| Group | Feature | Priority | JTBD |
|---|---|---|---|
| Account | Open registration by email with verification; sign-in, sign-out, forgotten password, profile, username | Must | 07 |
| | Session management across devices, remote sign-out | Must | 07 |
| | Account deletion and personal data export | Must | 07 |
| Conversations | 1-1 chat; find people by exact username | Must | 01 |
| | Group chat with up to 500 members: create, add/remove members, owner/admin/member roles | Must | 03 |
| | Conversation list ordered by latest message, with unread counts | Must | 02 |
| | Message requests from strangers (accepted before the conversation enters the main list) | Should | 06 |
| | Mute, pin and archive conversations | Should | 04 |
| Messages | Text, history, pagination while scrolling | Must | 01, 02 |
| | Images and files | Must | 05 |
| | Finding the pictures and files of a conversation again (EM/PO, 2027-01-01) | Should | 05 |
| | Reply, reaction | Should | 01 |
| | Who has reacted (EM/PO, 2027-01-01) | Should | 01 |
| | Edit and recall messages | Should | 01 |
| Status | Sent / delivered / read | Must | 01 |
| | Online, last seen; can be hidden | Must | 01 |
| | Typing indicator | Should | 01 |
| Multi-device | Sign-in on several devices, synchronised read state | Must | 02 |
| Notifications | Web Push when offline, respecting mute settings, with grouping | Must | 04 |
| Trust & Safety | Block users, report messages/users, rate limiting against spam | Must | 06 |
| | Administration: view and handle reports (EM/PO, 2027-01-01) | Must | 08 |
| | Administration: suspend accounts | Should | 08 |
| Search | Message search, Vietnamese with/without diacritics (EM/PO, 2027-01-02) | Should | 02 |
| | Finding a conversation by its name (EM/PO, 2027-01-02) | Should | 02 |
| Experience | Multiple languages (vi, en); WCAG 2.2 level AA | Should | all |

**Product rules fixed by default** (to become `BR-xxx` in the SRS):

- Each pair of users has exactly one 1-1 conversation.
- Blocking applies to 1-1 conversations; it does not automatically remove the two people from shared groups.
- Messages are stored indefinitely. When an account is deleted, messages sent in shared conversations are kept with the sender anonymised, and that person's attachments are deleted.
- The server can read message content (no end-to-end encryption) to support search, moderation and Phase 2.

**Scope cuts if behind schedule**, in order: Could → Should items in the Experience group → remaining Should items. Must items and control gates are never cut.

### 5.2. Phase 1 non-goals

Not built in Phase 1, but the design must have an extension path (details in `extensibility.md`, step 4):

| Non-goal | Why not yet |
|---|---|
| AI agents as conversation members | This is Phase 2; it needs a stable core first. |
| End-to-end encryption (MLS) | Conflicts with server-side search, moderation and agents reading context (`OQ-007`). |
| Voice/video calls (WebRTC) | A separate product in terms of complexity; not needed to prove the messaging core. |
| Federation | No demand yet; greatly increases the security surface. |
| Native mobile | Web first; Web Push on iOS requires installing the PWA, and this limitation is accepted. |
| Multi-tenancy, enterprise SSO | The core uses one default workspace; `workspace` already exists in the model. |
| Semantic search | Depends on the Phase 2 AI pipeline. |
| Multi-region | One region is enough for the launch target. |
| One-way broadcast channels, groups above 500 people | Changes the fan-out and receipt problem; not part of the agreed defaults. |

## 6. Main user journeys

| ID | Journey | Outcome the user expects | Priority |
|---|---|---|---|
| `UJ-01` | Register → verify email → find a person → send the first message | Sends the first message in one session, without instructions | Must |
| `UJ-02` | Realtime 1-1 messaging | Messages appear immediately; sees sent → delivered → read | Must |
| `UJ-03` | Create a group, add people, change roles, remove members | A removed person can no longer read new messages | Must |
| `UJ-04` | Lose the network or switch devices → come back | Sees all missed messages in order, without duplicates; unread counts match across devices | Must |
| `UJ-05` | Send an image or file | Sees upload progress; the recipient sees a thumbnail and can download the file | Must |
| `UJ-06` | Offline → receive push → tap → the right conversation | No notification storm; muted conversations stay silent | Must |
| `UJ-07` | Block and report; an administrator handles it | A blocked person cannot send 1-1 messages; the report is recorded, and an administrator can handle it | Must |
| `UJ-08` | View sign-in sessions, sign out remotely, export data, delete the account | Revoked sessions lose access immediately; the data export is received | Must |

`UJ-01` is the activation journey and the path of the walking skeleton in M0:

```mermaid
flowchart LR
    A[Register by email] --> B[Verify email]
    B --> C[Set username]
    C --> D[Find a person by username]
    D --> E[Send the first message]
    E --> F{Recipient online?}
    F -- Yes --> G[Received in realtime]
    F -- No --> H[Web Push]
    G --> I[Reply: two-way conversation]
    H --> I
```

## 7. Success metrics

Details, definitions and measurement in [success-metrics.md](./success-metrics.md).

- **North star:** number of *weekly active two-way conversations* (`KPI-01`).
- **Experience quality** (from `SLO_DEFAULTS`): send-to-receive p95 < 300 ms; 0 messages lost after ACK; availability 99.9%/month.
- **Project outcome:** pass G0–G2 in this round; meet the SLOs above under a load of 1,000 concurrent connections before G3.

Because there are no real users at large scale, product metrics are **fully defined and instrumented** but have no target thresholds; quality metrics and project outcomes are the measures used at gates.

## 8. Assumptions

| ID | Assumption | If wrong |
|---|---|---|
| A-01 | The personas and JTBD reflect real needs, even without user research | Should/Could priorities may be wrong; Must items are less affected because they are the foundation of any chat app |
| A-02 | One part-time engineer is enough to deliver all Must items, on a longer schedule (see [roadmap](../08-delivery/roadmap-and-milestones.md)) | Cut scope as described in section 5.1 |
| A-03 | A minimal budget is still enough for a production-like environment | See `OQ-003`, `OQ-004` |
| A-04 | Web (including PWA) is enough for the early stage; native mobile is not needed yet | Bring the mobile extension path forward |
| A-05 | Groups of up to 500 people are enough for the target work groups | Redesign fan-out and receipts for large groups |
| A-06 | The absence of E2EE is acceptable to target users | See `OQ-007` |
| A-07 | The applicable law is Vietnam's Law on Personal Data Protection (Law No. 91/2025/QH15, effective 2026-01-01) and its guiding documents | Specific provisions will be checked in step 7; this document is not legal advice |

## 9. Product risks

The full risk register will be in `08-delivery/risks.md` (step 8); the IDs below are kept there.

| ID | Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|---|
| `RISK-001` | The scope is too large for 1 person and beta is never reached | High | High | Walking skeleton in M0; scope-cut order in 5.1; milestones estimated as ranges |
| `RISK-002` | Designing openly for Phase 2 makes the core too complex | Medium | High | Reserve space only at schema and interface level; every extension point must have a real use in the core or be rejected at design review |
| `RISK-003` | Without real users, product metrics are never validated | High | Medium | Separate product metrics from gate conditions; use load tests and a small test group (`OQ-005`) |
| `RISK-004` | Open registration leads to spam and abuse | Medium | High | Email verification, multi-tier rate limits, blocking/reporting, message requests (`OQ-002`) |
| `RISK-005` | The 99.9% and zero-loss targets exceed a minimal budget | Medium | Medium | Decided in ADR-0006 and ADR-0019 with a cost model; options in `OQ-003` |
| `RISK-006` | Web Push limitations on iOS break `UJ-06` | Medium | Low | Guide users to install the PWA; `PushProvider` is a port, so APNs/FCM can be added later |
| `RISK-007` | Personal data processing does not comply with the law (deletion, export, storage) | Low | High | Data inventory, lightweight DPIA, deletion/export procedures in step 7 |
| `RISK-008` | Blocking and reporting are abused for counter-harassment | Low | Medium | Rate-limited reports, audit log, included in the threat model |

## 10. Phased launch plan

No dates yet; range estimates are in `roadmap-and-milestones.md` (step 8).

| Phase | Milestone | Who uses it | Entry condition |
|---|---|---|---|
| Internal | M0 Foundation → M1 Core messaging | The engineer, test accounts | G2 passed |
| Alpha | M2 Reliability & scale-out → M3 Media, notifications, trust & safety | The engineer and synthetic load (k6) | All Must items work on staging |
| Closed beta | M4 Production readiness | A small invited group (`OQ-005`) | G3 passed: load test, chaos test, security review, runbooks |
| Public demo | After M4 | Portfolio reviewers | G4 passed: rollout, rollback, post-launch monitoring |
| Phase 2 | AI agent layer | — | Phase 2 readiness checklist demonstrated |

## Recommendations & future extensions

1. **Lower "message requests" to Should.** The default in question 4 included this feature, but it is not in the original scope table. Rate limiting, blocking and reporting (all Must) already cover the spam risk at launch scale. Recorded as Should; `OQ-002` was closed with this value on 2027-01-01.
2. **Recruit 10–30 testers for the closed beta.** Enough to validate the metrics pipeline and collect qualitative feedback, without extra infrastructure cost.
3. **Record a scripted demo** (sending through two gateways, killing one gateway, catch-up) as evidence for portfolio reviewers; the script comes straight from `UJ-02` and `UJ-04`.
4. **Direction after Phase 1:** the proposed order is AI agents (Phase 2), native mobile, then enterprise workspaces. Reason: Phase 2 is the product's differentiator; the other two expand the market but do not change the core.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-002` | Is "message requests from strangers" Must or Should? | M3 scope, conversation model (pending state) | **Closed on 2027-01-01:** Should | EM/PO |
| `OQ-003` | Managed Postgres (default in question 6) or self-hosted with a synchronous replica, given a minimal budget? | Cost, RPO, ADR-0006, ADR-0019 | **Closed at G1:** near-zero budget, demo profile (ADR-0023) | EM/PO |
| `OQ-004` | Does the production environment run 24/7 or only for demos and testing? | How the 99.9% availability is measured, cost | **Closed at G1:** started only when needed (ADR-0023) | EM/PO |
| `OQ-005` | Will the closed beta invite real users, and how many? | Ability to validate product metrics | Yes, 10–30 people (`ASSUMPTION`) | EM/PO, before M4 |
| `OQ-006` | With a .NET backend: SignalR or a custom WebSocket protocol? | Requirements for a versioned envelope and capability negotiation; non-.NET clients | **Closed at G1:** plain WebSocket, writes over REST (ADR-0004) | EM/PO |
| `OQ-007` | When E2EE is needed, how does an AI agent read conversation context? | E2EE extension path and Phase 2 | The core has no E2EE; E2EE is a per-conversation option that disables agents | EM/PO, before Phase 2 |
| `OQ-008` | Business limits: time limits for editing and recalling messages; maximum file size; per-person "read" display in groups | SRS (`BR-xxx`), data model, storage cost | Edit within 15 minutes; recall within 24 hours; files ≤ 25 MB; per-person "read" in groups ≤ 50 people, larger groups show only a count (all `ASSUMPTION`) | EM/PO. **G0: use the interim values**, included in the SRS (`BR-009` – `BR-015`) |

## Change history

| Version | Date | Change |
|---|---|---|
| 0.1.0 | 2026-11-17 | First version, submitted for G0 |
| 1.0.0 | 2026-11-17 | **G0 approved.** Moved from `docs/discovery/` to `docs/00-product/` (`OQ-001`); `OQ-002` and `OQ-008` use interim values |
| 1.0.1 | 2026-11-17 | Recorded the closure of `OQ-003`, `OQ-004`, `OQ-006` per the G1 decisions; scope unchanged |

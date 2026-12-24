---
title: "Design review log for RFC-0001 (gate G1)"
status: historical
related:
  - ./rfc-0001-chat-core-design.md
  - ./architecture.md
  - ../04-decisions/
---

# Design review log for RFC-0001 (gate G1)

> **Historical record.** Kept as written and no longer updated. Current design: [architecture.md](./architecture.md) and the [ADRs](../04-decisions/).

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Records the comments of the simulated design review of RFC-0001 by 5 roles (prompt section 2), their severity, their resolution and the documents updated. It is the evidence for the G1 condition "every review comment has a resolution". |
| **Who reads it** | EM/PO (approves G1); anyone who wants to know why a design detail is there. |
| **When to update** | Never; record later research and reviews in ADRs or PRs. |

**Review scope:** [RFC-0001](./rfc-0001-chat-core-design.md), [architecture.md](./architecture.md), [extensibility.md](./extensibility.md), [failure-modes.md](./failure-modes.md), ADR-0001–0022, [srs.md](../01-requirements/srs.md), [quality-attributes.md](../01-requirements/quality-attributes.md).

**Method:** the AI reread all documents from each role's point of view in turn, recorded every issue found, and then fixed the documents for blocking comments before submitting G1. Because the reviewer and the author are the same AI, the comments are a self-critique; the EM/PO should treat them as a starting point, not as a replacement for independent review.

**Severity:**
- **Blocking:** the design is wrong, cannot be implemented, or has a security/privacy hole; must be fixed before G1.
- **Non-blocking:** an improvement, an accepted risk, or work that belongs to a later step; has a resolution and a place where it is tracked.
- **Needs a decision:** only the EM/PO can decide; linked to an `OQ`.

## Summary

| Role | Total | Blocking | Non-blocking | Needs a decision |
|---|---|---|---|---|
| Product Manager | 5 | 1 | 4 | 0 |
| Staff Engineer | 6 | 3 | 3 | 0 |
| SRE | 5 | 1 | 3 | 1 |
| Security Engineer | 5 | 1 | 4 | 0 |
| QA Lead | 4 | 1 | 3 | 0 |
| **Total** | **25** | **7** | **17** | **1** |

**Status:** all 7 blocking comments have been fixed in the documents. The 17 non-blocking comments have a resolution and a tracking place. 1 comment needs an EM/PO decision at G1.

---

## 1. Product Manager

*Guiding question: does this meet user needs, and is the scope growing?*

| ID | Comment | Severity | Resolution | Documents updated |
|---|---|---|---|---|
| `RV-001` | "Message requests from strangers" (`FR-031`, `BR-019`) adds a conversation state, a separate inbox and separate receipt rules: considerable scope for its value at launch. | Non-blocking | Keep as Should; recorded as the first candidate to cut if M3 is late. | srs.md (Recommendations §2) |
| `RV-002` | The unread count includes system messages ("X added Y") and recalled messages: users see "1 unread" but find nothing worth reading. | Non-blocking | Accept the trade-off to keep the calculation O(1) (ADR-0010); collect feedback in beta; a fix path exists (a separate counter). | ADR-0010 (trade-off recorded) |
| `RV-003` | `BR-020` decides on push based on "the page is visible", but the realtime protocol gives the client no way to report visibility. Without this signal, `FR-081` (Must) cannot be implemented correctly: either pushes are sent while the user is looking, or none are sent when the tab is open but hidden. | **Blocking** | Add the upstream frame `activity {visible \| hidden}` (Page Visibility API); the gateway records "active device" in Presence; Notification reads it from there. | ADR-0004 (decision §3), srs.md (`BR-020`) |
| `RV-004` | The data export (`FR-010`) contains only messages the user sent; users may expect whole conversations. | Non-blocking | Keep the scope: messages sent by others are their personal data. Explain this clearly on the export screen and in `privacy-requests.md`. | Tracked in step 7 |
| `RV-005` | "Delivered" in a group requires every other member to have received the message: in large groups this state is almost never reached and is confusing. | Non-blocking | Groups > 50 people show only a count (`BR-015`); small groups stay as they are. Re-check the experience in beta. | srs.md (`BR-015` already exists) |

## 2. Staff Engineer

*Guiding question: is the design as simple as possible, and does it have scaling bottlenecks or correctness bugs?*

| ID | Comment | Severity | Resolution | Documents updated |
|---|---|---|---|---|
| `RV-006` | Fan-out uses a membership cache in Redis/Valkey. Between the commit of a member-removal transaction and the cache update, a new message can be fanned out to the person just removed: **messages exposed to someone who no longer has read access**, violating `BR-008`. | **Blocking** | Add `membership_version` to the conversation row, incremented in every membership-changing transaction and read together with the `seq` allocation. Fan-out uses the cache only when the version matches; otherwise it rereads from PostgreSQL. | ADR-0005 (§2), ADR-0007 (§2), architecture.md (§5.3) |
| `RV-007` | ADR-0014 promises "ordering by `id`" for events, but UUIDv7 is generated before commit, so the commit order can differ from the `id` order. Consumers relying on this promise would have subtle bugs. | **Blocking** | Correct the promise: nothing is skipped, but the order is only approximate. Consumers that need ordering MUST use `seq`/`mod_seq`/`version` in the payload. | ADR-0014 (§5) |
| `RV-008` | Sending a message with a file requires "attaching" the file to the message, but these belong to two modules and ADR-0002 forbids sharing a transaction. If the message commits and attaching fails, the 24-hour cleanup job would delete a valid message's file. | **Blocking** | Attach files through a consumer of `message.created` in Media (idempotent); the cleanup job deletes only after making sure no pending event references the file; if two messages share a file, the later one shows "file no longer available". | ADR-0012 (§5, §7) |
| `RV-009` | `fallback` is limited to 1,000 characters while text can have 4,000; if search used `fallback`, content would be missed. | Non-blocking | Clarified: Search indexes the `text` block; `fallback` is used only for displaying unknown types and for push. | ADR-0015 (structure table) |
| `RV-010` | `FR-021` requires that no duplicate 1-1 conversation is created when two people open it at the same time; this needs a DB constraint, not only a check in code. | Non-blocking | Add a unique constraint on the order-normalised user pair in `data-model.md`. | Tracked in step 6 |
| `RV-011` | Merging Conversation into Messaging makes this module large. | Non-blocking | Accepted, because the `seq` + membership invariant needs one transaction; namespaces are separated inside; architecture tests keep the boundary with other modules. | ADR-0002 (rationale recorded) |

## 3. SRE

*Guiding question: operations, monitoring, incident recovery, cost.*

| ID | Comment | Severity | Resolution | Documents updated |
|---|---|---|---|---|
| `RV-012` | ADR-0020 describes blue-green for the API as "switching the LB", but a managed load balancer points to VMs, not to individual containers; with Docker Compose there is no way to switch traffic between two containers on the same VM as written. The deploy strategy cannot be implemented. | **Blocking** | Add a local Traefik reverse proxy on each VM (discovers containers through labels, supports WebSocket); blue-green and draining happen inside the VM; the LB points only to Traefik. API rollback within 10 minutes is a label change. | ADR-0019 (topology), ADR-0020 (deploy, rollback), architecture.md (§7) |
| `RV-013` | A restarted gateway gets a new ID; the old gateway's `rt:gw:{id}` stream and registry entries are not cleaned up, so the API may keep running `XADD` to a stream nobody reads. | Non-blocking | A liveness key per gateway (TTL 30 s); fan-out skips dead gateways; a worker deletes a dead gateway's stream after 10 minutes. | ADR-0005 (§8) |
| `RV-014` | The interim budget of 150 USD/month is unlikely to cover PostgreSQL with a **synchronous** replica, managed Valkey with a replica, 3 VMs and a load balancer at many providers. A choice is needed: raise the budget or accept an RPO of a few seconds at failover. | **Needs a decision** → **Decided at G1** | The EM/PO chose a near-zero budget, started only when needed. Added ADR-0023 (single-host demo profile, RPO ≤ 1 minute if the host is lost); ADR-0019 remains the reference topology. | ADR-0023, quality-attributes (`NFR-010`, `011`, `013`, `070`) |
| `RV-015` | The observability stack runs on one VM: if it goes down together with an incident, observability is lost. | Non-blocking | An external synthetic probe is an independent alert channel; the remaining risk is accepted at launch level. | ADR-0017 (external probe already included) |
| `RV-016` | Read state synchronisation between devices (`QS-019`) depends on a worker processing `cmd:receipts`; if the worker falls behind, synchronisation slows down and nobody knows. | Non-blocking | Add a lag metric for the `cmd:receipts` consumer and an alert at > 10 s. | Tracked in step 7 (`observability-and-slos.md`) |

## 4. Security Engineer

*Guiding question: threats, access rights, sensitive data.*

| ID | Comment | Severity | Resolution | Documents updated |
|---|---|---|---|---|
| `RV-017` | A Web Push subscription lets the client submit an endpoint URL, and the server sends requests to it. An attacker registers an endpoint pointing to an internal address (cloud metadata service, Redis) → **SSRF** from the worker role. | **Blocking** | Accept only HTTPS endpoints whose host is on the list of allowed push services; add the principle "never call arbitrary URLs" to the crosscutting concepts. | srs.md (`FR-080`), architecture.md (§8) |
| `RV-018` | Finding people by exact username (`FR-020`) allows mass username enumeration without a dedicated rate limit. | Non-blocking | Add a limit of 30 searches/minute per user to `BR-025`. | srs.md (`BR-025`) |
| `RV-019` | The admin tools share the origin and session with the application: XSS in the application could escalate into administrative actions. | Non-blocking | Step 7: separate admin path, MFA re-authentication for admin operations, shorter admin sessions; analysed in the threat model. | Tracked in step 7 (`threat-model.md`) |
| `RV-020` | A report captures the 20 preceding messages (`BR-023`), so an administrator can read messages of other, uninvolved members. | Non-blocking | Keep (context is needed to handle harassment); record it in the DPIA and privacy policy; viewing reports is audit logged. | Tracked in step 7 (DPIA) |
| `RV-021` | IndexedDB stores message content on the device (ADR-0018); shared computers are a risk. | Non-blocking | Signing out clears the local store (`FR-004`); the remaining risk is recorded in the threat model. | ADR-0018 (recorded), tracked in step 7 |

## 5. QA Lead

*Guiding question: is it testable, and are the acceptance criteria consistent?*

| ID | Comment | Severity | Resolution | Documents updated |
|---|---|---|---|---|
| `RV-022` | `FR-062` requires status updates within ≤ 10 seconds, but ADR-0011 uses a 60 s TTL: when a connection drops abruptly, offline is detected only after up to 60 s. The acceptance criterion contradicts the design and the test would always fail. | **Blocking** | Split the criterion: normal connection close ≤ 10 s; abrupt loss ≤ 75 s. | srs.md (`FR-062`) |
| `RV-023` | The reconciliation tool (`KPI-13`, `18`, `19`) needs a way to get the list of messages acknowledged to simulated clients and to read server history at large scale. | Non-blocking | Design the reconciliation tool in `test-strategy.md`: k6 clients log ACKs, a script compares them with the history through the API. | Tracked in step 7 |
| `RV-024` | `QS-021` needs a `messages` table with 50 million rows on staging: this requires a data generator and temporary storage cost. | Non-blocking | Add a data generation story to the M4 backlog; create/delete the data per test round. | Tracked in steps 7, 8 |
| `RV-025` | Many thresholds are `ASSUMPTION`; if not measured early, G3 will find deviations too late. | Non-blocking | A measurement plan exists (quality-attributes §5); recommend running `QS-001` and `QS-004` at the end of M2. | quality-attributes.md (already there) |

---

## Intentional deviations from the prompt (for EM/PO confirmation)

These are not errors; the review records them so that the approver sees them clearly.

| The prompt asks for | Design | Reason | Document |
|---|---|---|---|
| Sticky load balancer (§7.1) | Not sticky, least-connections | A WebSocket connection is already tied to one gateway; stickiness only breaks rebalancing after a deploy | ADR-0004, `OQ-014` |
| Separate Conversation and Messaging bounded contexts (§8.1, suggestion) | Merged into Messaging | The `seq` + membership invariant needs one transaction | ADR-0002 |
| `UNIQUE(sender_id, client_msg_id)` (§13.3) | `UNIQUE(conversation_id, sender_id, client_msg_id)` | Every unique index must contain the partition key | ADR-0008 |
| Suggested stack NestJS or Go (§1) | .NET 10 | EM/PO decision | ADR-0003 |

## Recommendations & future extensions

1. **Independent review:** before writing M0 code, ask an outsider (colleague, community) to read RFC-0001 and ADR-0005, 0007, 0008. These are the three decisions that would be most expensive to correct if wrong.
2. **A second review round at the end of step 6**, focused on consistency between contracts, data model and flow diagrams.
3. **Phase 2:** add an "AI Safety/Responsible AI" role to the review.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-003` | PostgreSQL with a synchronous replica? (linked to `RV-014`) | Cost, RPO | **Closed at G1:** no; demo profile (ADR-0023) | EM/PO |
| `OQ-013` | Infrastructure budget (linked to `RV-014`) | Provider choice, HA configuration | **Closed at G1:** close to 0 | EM/PO |

## Review round in step 9 (consistency check)

The results of the consistency check between data model, protocol, contracts, flows and backlog (including the `data_epoch` gap found in step 7) are recorded in [traceability-matrix.md §4](../01-requirements/traceability-matrix.md#4-consistency-check-results).

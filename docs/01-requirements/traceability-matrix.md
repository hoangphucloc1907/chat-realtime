---
title: "Traceability matrix and consistency check results"
status: approved
related:
  - ./srs.md
  - ./quality-attributes.md
  - ../03-design/message-flows.md
  - ../08-delivery/backlog.md
  - ../07-quality/test-strategy.md
  - ../07-quality/performance-and-chaos-plan.md
---

# Traceability matrix and consistency check results

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Traces every functional requirement to a sequence diagram, story and test, and every quality scenario to a test and story; records the results of the step 9 consistency check (data model ↔ protocol ↔ AsyncAPI ↔ OpenAPI ↔ flows ↔ backlog). |
| **Who reads it** | EM/PO (gate G2); QA Lead; engineers changing requirements. |
| **When to update** | Regenerate with the script when the SRS, flows or backlog change; update section 4 at every consistency check. |

**How it is produced:** sections 1–3 are **generated automatically** by a script that reads `srs.md`, `message-flows.md`, `backlog.md` and `performance-and-chaos-plan.md`, so they reflect those files at generation time. The "Test" column uses the naming convention in [test-strategy.md §3](../07-quality/test-strategy.md#3-naming-and-traceability-conventions): each FR has an acceptance test suite `AT-FRxxx` implementing its Given/When/Then criteria; FRs tied to a user journey also have an e2e test `E2E-UJxx`. The tests do not exist yet (there is no code); the matrix is the mandatory test **plan**, enforced by CI once there is code.

## 1. FR → diagram → story → test

| FR | Name | Priority | Sequence diagram | Story | Test |
|---|---|---|---|---|---|
| FR-001 | Register by email | M | F14 | STORY-0101, STORY-0109 | AT-FR001, E2E-UJ01 |
| FR-002 | Verify email | M | F14 | STORY-0101, STORY-0109 | AT-FR002, E2E-UJ01 |
| FR-003 | Sign in | M | F01 | STORY-0102 | AT-FR003, E2E-UJ01 |
| FR-004 | Sign out | M | F16 | STORY-0102 | AT-FR004 |
| FR-005 | Forgotten password and reset | M | F15 | STORY-0104 | AT-FR005 |
| FR-006 | Profile | M | F14 | STORY-0105, STORY-0109, STORY-0702, STORY-0704 | AT-FR006, E2E-UJ01 |
| FR-007 | Session list | M | F16 | STORY-0103 | AT-FR007, E2E-UJ08 |
| FR-008 | Remote sign-out | M | F16 | STORY-0103 | AT-FR008, E2E-UJ08 |
| FR-009 | Change password | M | F15 | STORY-0104 | AT-FR009 |
| FR-010 | Export personal data | M | F17 | STORY-1001 | AT-FR010, E2E-UJ08 |
| FR-011 | Delete account | M | F17 | STORY-1002 | AT-FR011, E2E-UJ08 |
| FR-020 | Find users | M | F18 | STORY-0201, STORY-1206, STORY-0209 | AT-FR020, E2E-UJ01 |
| FR-021 | 1-1 conversation | M | F18 | STORY-0201, STORY-1208, STORY-0209 | AT-FR021, E2E-UJ01 |
| FR-022 | Create a group | M | F18 | STORY-0202, STORY-0209 | AT-FR022, E2E-UJ03 |
| FR-023 | Add members | M | F18 | STORY-0203, STORY-0901 (blocks), STORY-0210 | AT-FR023, E2E-UJ03 |
| FR-024 | Remove members and leave a group | M | F18 | STORY-0203, STORY-0204 (owner alone), STORY-0310 and STORY-0311 (edits and recalls for former members), STORY-0210, STORY-0211 | AT-FR024, E2E-UJ03 |
| FR-025 | Change roles | M | F18 | STORY-0204, STORY-0211 | AT-FR025, E2E-UJ03 |
| FR-026 | Edit group details | S | — | STORY-0005, STORY-0206 | AT-FR026 |
| FR-027 | Conversation list | M | F05 | STORY-0205, STORY-0315 | AT-FR027, E2E-UJ02, E2E-UJ04 |
| FR-028 | Mute a conversation | S | — | STORY-0212 | AT-FR028, E2E-UJ06 |
| FR-029 | Pin a conversation | S | — | STORY-0207 | AT-FR029 |
| FR-030 | Archive a conversation | S | — | STORY-0207 | AT-FR030 |
| FR-031 | Message requests from strangers | S | F18 | STORY-0208, STORY-0213 | AT-FR031 |
| FR-032 | Pictures and files of a conversation | S | — | STORY-0706, STORY-0707 | AT-FR032, E2E-UJ05 |
| FR-040 | Send a text message | M | F02, F13 | STORY-0002, STORY-0009, STORY-0301 | AT-FR040, E2E-UJ02 |
| FR-041 | Receive messages in realtime | M | F02, F03 | STORY-0009, STORY-0305, STORY-0309, STORY-0402, STORY-0409 | AT-FR041, E2E-UJ02 |
| FR-042 | History and pagination | M | F05 | STORY-0303, STORY-1210 | AT-FR042, E2E-UJ04 |
| FR-043 | Send an image | M | F09 | STORY-0701, STORY-0702 | AT-FR043, E2E-UJ05 |
| FR-044 | Send a file | M | F09 | STORY-0004, STORY-0701, STORY-0703 | AT-FR044, E2E-UJ05 |
| FR-045 | Reply to a message | S | — | STORY-0312 | AT-FR045 |
| FR-046 | Reaction | S | — | STORY-0313 | AT-FR046 |
| FR-047 | Edit a message | S | — | STORY-0310 | AT-FR047 |
| FR-048 | Recall a message | S | — | STORY-0311 | AT-FR048 |
| FR-049 | Display unsupported message types | M | F02 | STORY-0306 | AT-FR049 |
| FR-050 | Automatic resend and offline queue | M | F04 | STORY-0305 | AT-FR050, E2E-UJ04 |
| FR-060 | Sent / delivered / read | M | F02, F03, F07 | STORY-0501, STORY-0502, STORY-0602 | AT-FR060, E2E-UJ02 |
| FR-061 | Who has read in a group | S | F07 | STORY-0503, STORY-0601 | AT-FR061 |
| FR-062 | Online and last seen | M | F08 | STORY-0504, STORY-0603 | AT-FR062, `web/e2e/presence.e2e.ts` |
| FR-063 | Hide status | M | F08 | STORY-0504 | AT-FR063, `web/e2e/presence.e2e.ts` |
| FR-064 | Typing indicator | S | F08 | STORY-0506 | AT-FR064 |
| FR-065 | Who has reacted | S | — | STORY-0318 | AT-FR065 |
| FR-070 | Several devices at once | M | F01, F06 | STORY-0402 | AT-FR070, E2E-UJ04 |
| FR-071 | Synchronise read state | M | F06 | STORY-0501, STORY-0502, STORY-0507, STORY-0508 | AT-FR071, E2E-UJ04 |
| FR-072 | Catch-up after losing the connection | M | F05, F11, F12 | STORY-0404 | AT-FR072, E2E-UJ04 |
| FR-080 | Enable Web Push | M | F10 | STORY-0801 | AT-FR080, E2E-UJ06 |
| FR-081 | Push when offline, with grouping | M | F10 | STORY-0802, STORY-0803 | AT-FR081, E2E-UJ06 |
| FR-082 | Respect notification settings | M | F10 | STORY-0212, STORY-0802, STORY-0803 | AT-FR082, E2E-UJ06 |
| FR-090 | Block a user | M | F19 | STORY-0901, STORY-0906 | AT-FR090, E2E-UJ07 |
| FR-091 | Report | M | F19 | STORY-0902, STORY-0907 | AT-FR091, E2E-UJ07 |
| FR-092 | Prevent spam with rate limits | M | F19 | STORY-0107, STORY-0903 | AT-FR092 |
| FR-093 | Administration: handle reports | M | F19 | STORY-0904, STORY-0908, STORY-0909 | AT-FR093, E2E-UJ07 |
| FR-094 | Administration: suspend an account | S | — | STORY-0905 | AT-FR094 |
| FR-095 | Audit log | M | F19, F15 | STORY-0108, STORY-0104 | AT-FR095, AT-FR009 |
| FR-100 | Search messages | S | — | STORY-1101, STORY-1102 | AT-FR100 |
| FR-101 | Find a conversation by its name | S | — | STORY-1103 | AT-FR101 |
| FR-110 | Multiple languages | S | — | STORY-0601 | AT-FR110 |

## 2. QS → test → story

| QS | Scenario | Type | Test | Runs in | Story |
|---|---|---|---|---|---|
| QS-001 | Latency | Load | PERF-QS001 | M2, M4, nightly (5 minutes) | STORY-1202, STORY-1207 |
| QS-002 | Concurrent connections | Load | PERF-QS002 | M2, M4 | STORY-1202, STORY-1207 |
| QS-003 | Durability during failures | Chaos | CHAOS-QS003 | M2, M4 | STORY-1203, STORY-1207 |
| QS-004 | Gateway crash | Chaos | CHAOS-QS004 | M2, M4 | STORY-0404, STORY-1203, STORY-1207 |
| QS-005 | Reconnect storm | Chaos | CHAOS-QS005 | M2, M4 | STORY-1203, STORY-1207 |
| QS-006 | Add a gateway | Operation | OPS-QS006 | M2 | STORY-1203 |
| QS-007 | Redis/Valkey restart | Chaos | CHAOS-QS007 | M2, M4 | STORY-1203, STORY-1207, STORY-0412 |
| QS-008b | Restore from backup | DR drill | DR-QS008b | M4 | STORY-1204 |
| QS-009 | Deploy with draining | Chaos | CHAOS-QS009 | M2, M4 | STORY-0406, STORY-1203, STORY-1207 |
| QS-010 | Hot conversation | Load | PERF-QS010 | M2, M4 | STORY-1202, STORY-1207 |
| QS-011 | Slow client | Load, integration | PERF-QS011, IT-QS011 | M2, M4 | STORY-0407, STORY-1202, STORY-1207 |
| QS-012 | IDOR | Security | SEC-QS012 | Every PR; M4 | STORY-1206, STORY-1208 |
| QS-013 | Stolen token | Security | SEC-QS013 | Every PR | STORY-0102, STORY-1206, STORY-1208 |
| QS-014 | Session revocation | Integration | IT-QS014 | Every PR (realtime integration) | STORY-0106, STORY-0110 |
| QS-015 | Add a message type | Code change | CHG-QS015 | M1, M4 | STORY-0309 |
| QS-016 | Replace the event bus | Code change | CHG-QS016 | After M4 (optional spike, STORY-1210) | STORY-1210 |
| QS-017 | Screen reader | Accessibility | A11Y-QS017 | M3, M4 | STORY-0602 |
| QS-018 | Event bus interruption | Chaos | CHAOS-QS018 | M2, M4 | STORY-1203, STORY-1207 |
| QS-019 | Multi-device synchronisation | Small load | PERF-QS019 | M2, M4 | STORY-0501, STORY-1202 |
| QS-020 | Notification storm | Load | PERF-QS020 | M3, M4 | STORY-0802, STORY-1207 |
| QS-021 | Large-table migration | Load + migration | PERF-QS021 | M4 | STORY-1205 |
| QS-022 | Cost | Check | OPS-QS022 | Monthly | STORY-1201 |

`QS-008` (failover with a synchronous standby) applies only to the reference topology and has no Phase 1 test; `QS-008b` replaces it.

## 3. Coverage

| Priority | Number of FRs | With diagram | With story | With test (by convention) |
|---|---|---|---|---|
| M | 38 | 38 | 38 | 38 |
| S | 14 | 2 | 14 | 14 |
| C | 1 | 0 | 1 | 1 |

DoD condition of the documentation set (prompt §16): every **Must** FR has at least one sequence diagram, one story and one test.

## 4. Consistency check results

Checked by script (automatic comparison) and manual cross-reading. IDs `CK-xx`.

### 4.1. Automated checks

| Check | Scope | Result |
|---|---|---|
| Contract syntax | `openapi.yaml`, `asyncapi.yaml`, 5 JSON Schemas | Valid; 0 broken `$ref` |
| Endpoints | Every `/v1/...` path mentioned in any document ⊆ `openapi.yaml` | 0 mismatches |
| Frames | Frame table in `realtime-protocol.md` ↔ `asyncapi.yaml`; frames used in `message-flows.md` | 0 mismatches |
| Events | `type` in `events-catalog.md` ↔ `$defs` in `events.schema.json` | 0 mismatches |
| Data tables | `schema.table` names mentioned ↔ DDL in `data-model.md` | 0 mismatches (6 warnings are feature flag/transient signal names, not tables) |
| Must FR traceability | Diagram, story | See section 3 |
| QS | Every `QS` ↔ `performance-and-chaos-plan.md` | 22/22 (including `QS-008b`) |
| Referenced IDs | `STORY-xxxx`, `RB-xx` mentioned ↔ exist | 0 mismatches |
| Backlog dependencies | Dependencies exist and never point to a story in a later milestone | 1 mismatch (91 stories): STORY-0409 (M2, added on 2026-12-31) depends on STORY-0508 (M3), which was built before it |
| Internal links | Every relative link in `docs/` and the repo's root files | 0 broken |
| Mandatory sections | Front matter, "Purpose & audience", "Recommendations & future extensions", "Open questions" | Present in every file |

### 4.2. Conflicts found and fixed

| ID | Conflict | Where | Fix |
|---|---|---|---|
| `CK-01` | **Design gap:** after a PITR restore with data loss, clients keep messages in IndexedDB whose `seq` the server will reallocate to other messages → the client displays wrong data without detecting it (deduplication by `seq` treats the new message as a duplicate) | Found while writing RB-07 | Added `data_epoch` (`platform.system_settings`, key `system:data_epoch`, `hello_ok.data_epoch`, `/v1/sync/inbox`), a rule to clear the local store when the epoch changes (realtime-protocol §2), an epoch bump step in RB-07, `RISK-018`, STORY-0205/0404 |
| `CK-02` | The gateway needs `data_epoch` but does not access the DB | data-model ↔ ADR-0004 | Key `system:data_epoch` in Valkey, written by the api role |
| `CK-03` | `architecture.md` and the RFC did not reflect ADR-0023 (demo profile) after G1 | architecture §7, §9; RFC §4, §8 | Added a demo profile diagram, an ADR-0023 row and a "Decisions at G1" section |
| `CK-04` | The status of `OQ` items closed at G1 was not updated in their defining files | PRD, SRS, success-metrics, ADR-0004, ADR-0013, failure-modes, extensibility, design-review-log | Wrote "Closed at G1" in each file; index in `docs/README.md §8` |
| `CK-05` | `events-catalog` listed Search as a consumer of `user.locked` to hide users from people search, but people search is an Identity endpoint that reads `status` directly | events-catalog ↔ openapi `/v1/users/lookup` | Fixed the consumer |
| `CK-06` | The roadmap said "38 Must FRs" for M1 but the list has only 25 | roadmap §3 | Changed to 25 and listed them correctly |
| `CK-07` | The refresh cookie name `__Host-` conflicts with `Path=/v1/auth` (the `__Host-` prefix requires `Path=/`) | openapi ↔ ADR-0013 | Renamed to `__Secure-chatcore_refresh` |

### 4.3. Intentional differences (not conflicts)

| Point | Explanation | Document |
|---|---|---|
| Column `reply_to_seq` ↔ API field `reply_to {seq, id, preview}` | The API returns a richer object; the prompt calls the field `reply_to` | data-model §3 |
| `UNIQUE(conversation_id, sender_id, client_msg_id)` instead of `(sender_id, client_msg_id)` | Allows partitioning by `conversation_id` | ADR-0008 |
| `client_msg_id` is returned only to the sender | Does not reveal information about other people's devices | message.schema, SEC-021 |
| Receipts and presence are not domain events | High frequency, not important state changes | events-catalog §1 |

## Recommendations & future extensions

1. Run the matrix generation and consistency check script in CI (job `docs-consistency`) to detect mismatches right in the PR.
2. Once there is code: replace the "Test" column with links to the real test classes, with CI checking that every `AT-FRxxx` of a Must FR exists and is green.

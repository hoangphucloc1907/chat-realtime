---
title: "Roadmap and milestones"
status: approved
related:
  - ./backlog.md
  - ./risks.md
  - ../00-product/prd.md
  - ../02-architecture/rfc-0001-chat-core-design.md
---

# Roadmap and milestones

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Milestones M0–M4 according to the capacity of `TEAM`: scope, completion criteria, schedule estimates as ranges (best / likely / worst), and the path to Phase 2. |
| **Who reads it** | EM/PO; engineers when planning sprints. |
| **When to update** | At the end of every sprint (measure real velocity); when cutting or adding scope. |

## 1. Capacity assumptions

| Parameter | Best | Likely | Worst | Notes |
|---|---|---|---|---|
| People | 1 part-time engineer | 1 | 1 | EM/PO, 2026-11-22 (`OQ-025`) |
| Actual time available | 20 hours/week (50% of 40 hours) | 20 | 20 | EM/PO, 2026-11-22 (`OQ-026`); compare with recorded hours every sprint |
| Focus ratio | 80% | 70% | 60% | The rest: meetings with oneself, operations, learning, incidents (`ASSUMPTION`) |
| Ideal days per week | 2.0 | 1.75 | 1.5 | = 5 days × 50% × focus ratio |
| Estimation error factor | × 0.85 | × 1.0 | × 1.4 | Typical error of initial estimates (`ASSUMPTION`) |
| Sprint | 2 weeks | | | Likely velocity: 3.5 ideal days/sprint |

Formula: `weeks = total ideal days × error factor ÷ ideal days per week`. The total comes from [backlog.md](./backlog.md) (112 stories).

**Sensitivity to hours per week** (same formula, total 194 days; excludes the context-switching cost of short, widely spaced work sessions):

| Hours/week | M0 (likely) | Phase 1 best | Phase 1 likely | Phase 1 worst | Likely if all Should stories are cut |
|---|---|---|---|---|---|
| 10 | 19.4 weeks | 165 weeks | 222 weeks | 362 weeks | 178 weeks |
| 15 | 13.0 weeks | 110 weeks | 148 weeks | 241 weeks | 118 weeks |
| **20 (in use)** | **9.7 weeks** | **82 weeks** | **111 weeks** | **181 weeks** | **89 weeks** |
| 30 | 6.5 weeks | 55 weeks | 74 weeks | 121 weeks | 59 weeks |

## 2. Milestones

| Milestone | Goal | Ideal days | Best | Likely | Worst |
|---|---|---|---|---|---|
| **M0 Foundation** | Repo, CI/CD, environments, **walking skeleton** | 17 | 7.2 weeks | 9.7 weeks | 15.9 weeks |
| **M1 Core messaging** | Accounts, 1-1, groups, history, ACK, `seq`, outbox, basic web client, reconciliation tool | 44.5 | 18.9 weeks | 25.4 weeks | 41.5 weeks |
| **M2 Reliability & scale-out** | Complete gateway, fan-out, reconnect and sync, multi-device, receipts, presence, draining, backpressure, first load/chaos tests | 32.5 | 13.8 weeks | 18.6 weeks | 30.3 weeks |
| **M3 Media, notifications, trust & safety** | Files, Web Push, blocking, reports, administration, data export/deletion, retention, the web client for groups, Should features (35.5 days) | 75.5 | 32.1 weeks | 43.1 weeks | 70.5 weeks |
| **M4 Production readiness** | Complete observability, official load/chaos, backup/DR, security review, accessibility, e2e, PRR (G3) → closed beta | 24.5 | 10.4 weeks | 14.0 weeks | 22.9 weeks |
| **Phase 1 total** | | **194** | **~82 weeks (~19 months)** | **~111 weeks (~25 months)** | **~181 weeks (~42 months)** |

The only Could story (STORY-1210, event bus replacement spike, 2 days) is outside the total.

**If all Should stories are cut** (38.5 days: 35.5 in M3, 3 in M4) in the order given in the backlog: total 155.5 days → likely ~89 weeks.

On 2026-12-19, STORY-0001 grew from 1.5 to 2 ideal days to include writing the code conventions (agreed by the EM/PO); M0 grew from 16 to 16.5 days (about 2 more calendar days); the expected completion month of M4 did not change. On the same day, STORY-0302 grew from 2.5 to 3 days to add outbox replay after the architecture review (`FM-23`, agreed by the EM/PO); M1 grew from 41 to 41.5 days, again without changing the expected month.

On 2026-12-25 the EM/PO added 2.5 days: STORY-0010 grew from 1.5 to 2 days (M0: 17) and STORY-0203 from 2.5 to 3; STORY-0314 (1 day, M1: 43) and STORY-0408 (0.5 days, M2: 29.5) are new (ADR-0027, ADR-0026). The total grew from 144.5 to 147 days, and the calculated end of M4 moved by about 10 days. On the same day STORY-0304 (4 days) was split into STORY-0304 and STORY-0315 (2 days each); the totals did not change. Also on that day STORY-0109 (1 day, M1: 44) was added after `OQ-030` was closed; the total grew from 147 to 148 days, and the calculated end of M4 moved by 4 days, within the same month. After the review of STORY-0203 part 1, STORY-0204 grew from 1 to 1.5 days (M1: 44.5) for the list of members and an owner who leaves alone; the total grew from 148 to 148.5 days, and the calculated end of M4 moved by 2 days, within the same month.

On 2026-12-29 the EM/PO added STORY-0507 and STORY-0508 (1.5 days each, `ASSUMPTION`; M3: 44) so that a conversation opens at the line of new messages. The total grew from 148.5 to 151.5 days, and the calculated end of M4 moved by 12 days, within the same month for the likely case.

On 2026-12-31 the EM/PO added STORY-0409 (1.5 days, `ASSUMPTION`; M2: 31) so that a page keeps up with many live messages. The total grew from 151.5 to 153 days, and the calculated end of M4 moved by 6 days, within the same month.

On 2027-01-01 the EM/PO added STORY-0605 (3 days; M3: 47), the new look of the web client. The total grew from 153 to 156 days, and the calculated end of M4 moved by 12 days, from July to August 2028 in the likely case. On the same day STORY-0316 (1.5 days, `ASSUMPTION`; M2: 32.5) was added with ADR-0032. The total grew to 157.5 days, and the calculated end of M4 moved by 6 days, within the same month. STORY-0410 (1 day, `ASSUMPTION`; M4: 17.5) followed with the decision about `QS-011`: 158.5 days, 4 days later, still the same month. STORY-0317 (2 days), STORY-0411 (1 day) and STORY-0705 (2 days, all `ASSUMPTION`; M4: 22.5) close what the load tests and the review of the image processor left open: 163.5 days, and the calculated end of M4 moved by 20 days, to September 2028 in the likely case. That reaches the trigger of `RISK-019`. Later that day the web client for groups was added, which no story had covered (STORY-0209, STORY-0210 and STORY-0211: 5 days), and with it the pictures and files of a conversation (`FR-032`; STORY-0706 and STORY-0707: 2.5 days); STORY-0206 grew from 1 to 1.5 days for its part in the client (all `ASSUMPTION`; M3: 55). The total grew to 171.5 days, and the calculated end of M4 moved by 32 days, to October 2028 in the likely case. Then muting was split from STORY-0207 into STORY-0212 (1 day, Must, `ASSUMPTION`; 1 day stays for pinning and archiving; M3: 55.5), because `FR-082` cannot be used without it: 172 days, 2 days later, within the same month. STORY-0110 (1.5 days) and STORY-0412 (0.5 days, both `ASSUMPTION`; M4: 24.5) followed after STORY-0316 had tried a full Valkey: 174 days, and the calculated end of M4 moved by 8 days, within the same month in the likely case and to January 2030 in the worst. Last, the approved sketch for the actions on messages: STORY-0310 grew from 1.5 to 2 days for the menu that all of them share, and STORY-0318 (1 day) shows who has reacted (`FR-065`; both Should and `ASSUMPTION`; M3: 57): 175.5 days, 6 days later, still October 2028. With the approved sketch for strangers and safety came the parts of the web client that no story had: STORY-0906 (1.5 days) and STORY-0907 (1 day), both Must, and STORY-0213 (1.5 days, Should); STORY-0208 grew from 2 to 2.5 days (all `ASSUMPTION`; M3: 61.5), and STORY-0904 (2.5 days) went from Should to Must. The total grew to 180 days, and the calculated end of M4 moved by 18 days, to November 2028 in the likely case, the month in which .NET 10 goes out of support (`RISK-019`).

On 2027-01-02 the EM/PO approved the sketch of the administration. STORY-0908 (2 days, Must) is its part in the web client, which no story had; STORY-0902 grew from 1.5 to 2 days (pictures as evidence), STORY-0904 from 2.5 to 3 (setting up the codes safely, email), STORY-0905 from 1 to 1.5 (its part in the web client) and STORY-0311 from 1.5 to 2 (removing a reported message; all `ASSUMPTION`; M3: 65.5). The total grew to 184 days, and the calculated end of M4 moved by 16 days, within November 2028 in the likely case and to March 2030 in the worst. Later that day the administration got an address and accounts of its own (ADR-0033): STORY-0909 (1.5 days, Must) is new and STORY-0908 grew to 2.5 (both `ASSUMPTION`; M3: 67.5). The total grew to 186 days, and the calculated end of M4 moved by 8 days, to December 2028 in the likely case. That is after the end of support for .NET 10 (`RISK-019`). On the same day the EM/PO approved the sketch of the search and raised `FR-100` from Could to Should, to be built before M4: STORY-1101 grew from 3 to 4.5 days, and STORY-1102 (2.5 days) is its part in the web client, which no story had. STORY-1103 (1 day, `FR-101`) finds a conversation by its name in the same field (all Should and `ASSUMPTION`; M3: 75.5). The total grew to 194 days, and the calculated end of M4 moved by 32 days, to January 2029 in the likely case and to May 2030 in the worst.

```mermaid
gantt
    title Likely schedule (1 part-time engineer, 1.75 ideal days/week)
    dateFormat YYYY-MM-DD
    axisFormat %m/%Y
    section Phase 1
    M0 Foundation           :m0, 2026-11-23, 68d
    M1 Core messaging       :m1, after m0, 178d
    M2 Reliability & scale  :m2, after m1, 130d
    M3 Media, push, T&S     :m3, after m2, 302d
    M4 Production readiness :m4, after m3, 98d
    section Gates
    G3 PRR                  :milestone, after m4, 0d
```

The start date 2026-11-23 is the Monday after G2 was approved (2026-11-22). Under the assumptions above, M4 finishes around 2028-06 (best), 2029-01 (likely), 2030-05 (worst). .NET 10 goes out of support in November 2028 (ADR-0003); see `RISK-019`.

## 3. Completion criteria per milestone

| Milestone | Criteria (Definition of Done of the milestone) |
|---|---|
| M0 | A message travels from A to B through API → PostgreSQL → Valkey Streams → **another gateway** → B, in the demo environment started by script; images are signed; CI ≤ 15 minutes; architecture tests run |
| M1 | 25 Must FRs for accounts, conversations and messages have green acceptance tests: FR-001–011, 020–025, 027, 040–042, 049, 050, 092 (user layer), 095; the reconciliation tool works; `QS-015` proven with code |
| M2 | Flows F01–F08, F11–F13 have integration tests; first load/chaos report (QS-001, 002, 003, 004, 005, 007, 009, 010, 011, 018, 019) with measurements replacing `ASSUMPTION` labels |
| M3 | All remaining Must FRs have green tests; Should stories completed or cut by EM/PO decision; UJ-01…08 work by hand |
| M4 | `production-readiness-checklist.md` has all evidence; G3 approved; closed beta open to invited testers (`OQ-005`) |

## 4. Schedule control

- At the end of every sprint: measure real velocity (ideal days completed ÷ weeks) and update the "likely" column.
- > 25% deviation from likely at the end of M1 → the EM/PO decides whether to cut Should stories early or postpone G3.
- Schedule risk is in [risks.md](./risks.md) (`RISK-001`).

## 5. After Phase 1

| Stage | Contents | Start condition |
|---|---|---|
| Public demo (G4) | Launch checklist | G3 passed |
| **Phase 2: AI agents** | Agents as members, token streaming, durable execution, action approval cards, budgets and loop protection, AI pipeline | The Phase 2 readiness checklist is proven (`extensibility.md §5`); an ADR on durable execution; Phase 2 Discovery (a new G0) |
| Optional | Mobile, MFA for all users | By EM/PO priority |

## Recommendations & future extensions

1. Because M1 and M3 are both large (~25 and ~35 weeks), split each into two internal checkpoints with a demo (M1a: accounts + 1-1; M1b: groups + complete client) to get early feedback.
2. Record a demo video at the end of every milestone, to use in the portfolio even before Phase 1 is done.
3. Check for schedule deviation at the end of M0 (~week 10) in addition to the end of M1 (~week 34 at the part-time pace), because waiting until the end of M1 is too late to cut scope.
4. Consider cutting Should stories at the start of M3 rather than waiting to be late: saves ~17 weeks (103 → 86).
5. Split STORY-0305 (4 days) before it starts: it exceeds the DoR's 3-day threshold and the velocity of 3.5 days/sprint.
6. Branches ≤ 2 days (ci-cd §1) mean several small PRs per story: a 3-ideal-day story takes ~12 calendar days at this pace.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-025` | Actual time available per week for the project (full-time or part-time)? | The whole schedule | **Closed on 2026-11-22:** part-time | EM/PO |
| `OQ-026` | Actual hours available per week when working part-time? | The whole schedule (sensitivity table in section 1), whether Should stories need cutting | **Closed on 2026-11-22:** 20 hours/week | EM/PO |

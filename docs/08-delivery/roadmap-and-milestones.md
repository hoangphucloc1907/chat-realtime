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

Formula: `weeks = total ideal days × error factor ÷ ideal days per week`. The total comes from [backlog.md](./backlog.md) (83 stories).

**Sensitivity to hours per week** (same formula, total 144.5 days; excludes the context-switching cost of short, widely spaced work sessions):

| Hours/week | M0 (likely) | Phase 1 best | Phase 1 likely | Phase 1 worst | Likely if all Should stories are cut |
|---|---|---|---|---|---|
| 10 | 18.9 weeks | 123 weeks | 165 weeks | 270 weeks | 143 weeks |
| 15 | 12.6 weeks | 82 weeks | 110 weeks | 180 weeks | 96 weeks |
| **20 (in use)** | **9.4 weeks** | **61 weeks** | **83 weeks** | **135 weeks** | **72 weeks** |
| 30 | 6.3 weeks | 41 weeks | 55 weeks | 90 weeks | 48 weeks |

## 2. Milestones

| Milestone | Goal | Ideal days | Best | Likely | Worst |
|---|---|---|---|---|---|
| **M0 Foundation** | Repo, CI/CD, environments, **walking skeleton** | 16.5 | 7.0 weeks | 9.4 weeks | 15.4 weeks |
| **M1 Core messaging** | Accounts, 1-1, groups, history, ACK, `seq`, outbox, basic web client, reconciliation tool | 41.5 | 17.6 weeks | 23.7 weeks | 38.7 weeks |
| **M2 Reliability & scale-out** | Complete gateway, fan-out, reconnect and sync, multi-device, receipts, presence, draining, backpressure, first load/chaos tests | 29 | 12.3 weeks | 16.6 weeks | 27.1 weeks |
| **M3 Media, notifications, trust & safety** | Files, Web Push, blocking, reports, administration, data export/deletion, retention, Should features (17 days) | 41 | 17.4 weeks | 23.4 weeks | 38.3 weeks |
| **M4 Production readiness** | Complete observability, official load/chaos, backup/DR, security review, accessibility, e2e, PRR (G3) → closed beta | 16.5 | 7.0 weeks | 9.4 weeks | 15.4 weeks |
| **Phase 1 total** | | **144.5** | **~61 weeks (~14 months)** | **~83 weeks (~19 months)** | **~135 weeks (~31 months)** |

Could stories (STORY-1101 search, 3 days; STORY-1210 event bus replacement spike, 2 days) are outside the total.

**If all Should stories are cut** (19 days: 17 in M3, 2 in M4) in the order given in the backlog: total 125.5 days → likely ~72 weeks.

On 2026-12-19, STORY-0001 grew from 1.5 to 2 ideal days to include writing the code conventions (agreed by the EM/PO); M0 grew from 16 to 16.5 days (about 2 more calendar days); the expected completion month of M4 did not change. On the same day, STORY-0302 grew from 2.5 to 3 days to add outbox replay after the architecture review (`FM-23`, agreed by the EM/PO); M1 grew from 41 to 41.5 days, again without changing the expected month.

```mermaid
gantt
    title Likely schedule (1 part-time engineer, 1.75 ideal days/week)
    dateFormat YYYY-MM-DD
    axisFormat %m/%Y
    section Phase 1
    M0 Foundation           :m0, 2026-11-23, 66d
    M1 Core messaging       :m1, after m0, 166d
    M2 Reliability & scale  :m2, after m1, 116d
    M3 Media, push, T&S     :m3, after m2, 164d
    M4 Production readiness :m4, after m3, 66d
    section Gates
    G3 PRR                  :milestone, after m4, 0d
```

The start date 2026-11-23 is the Monday after G2 was approved (2026-11-22). Under the assumptions above, M4 finishes around 2028-01 (best), 2028-06 (likely), 2029-06 (worst). .NET 10 goes out of support in November 2028 (ADR-0003); see `RISK-019`.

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
| Optional | Search (STORY-1101), mobile, MFA for all users | By EM/PO priority |

## Recommendations & future extensions

1. Because M1 and M3 are both large (~23–24 weeks), split each into two internal checkpoints with a demo (M1a: accounts + 1-1; M1b: groups + complete client) to get early feedback.
2. Record a demo video at the end of every milestone, to use in the portfolio even before Phase 1 is done.
3. Check for schedule deviation at the end of M0 (~week 9) in addition to the end of M1 (~week 33 at the part-time pace), because waiting until the end of M1 is too late to cut scope.
4. Consider cutting Should stories at the start of M3 rather than waiting to be late: saves ~11 weeks (83 → 72).
5. Split STORY-0304 and STORY-0305 (4 days each) before M1: they exceed the DoR's 3-day threshold and the velocity of 3.5 days/sprint.
6. Branches ≤ 2 days (ci-cd §1) mean several small PRs per story: a 3-ideal-day story takes ~12 calendar days at this pace.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-025` | Actual time available per week for the project (full-time or part-time)? | The whole schedule | **Closed on 2026-11-22:** part-time | EM/PO |
| `OQ-026` | Actual hours available per week when working part-time? | The whole schedule (sensitivity table in section 1), whether Should stories need cutting | **Closed on 2026-11-22:** 20 hours/week | EM/PO |

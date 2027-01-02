---
title: "Risk register"
status: approved
related:
  - ../00-product/prd.md
  - ../02-architecture/architecture.md
  - ../02-architecture/failure-modes.md
  - ./roadmap-and-milestones.md
---

# Risk register

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The project's single risk register (product, technical, schedule, operational): likelihood, impact, mitigation, trigger signals, owner, status. Combines `RISK-001`–`008` (PRD) and `RISK-009`–`014` (architecture). |
| **Who reads it** | EM/PO; engineers. |
| **When to update** | At the end of every sprint; when a trigger signal appears. |

Scale: Likelihood (L) and Impact (I): Low = 1, Medium = 2, High = 3; Score = L × I. Owner: the engineer monitors every risk; the EM/PO decides when a risk materialises.

## 1. Risk register

| ID | Risk | Type | L | I | Score | Mitigation | Trigger signal | Status |
|---|---|---|---|---|---|---|---|---|
| `RISK-001` | Scope too large for 1 part-time person; likely schedule ~84 weeks (20 hours/week) | Schedule | 3 | 3 | **9** | Walking skeleton in M0; order of scope cuts; split M1/M3 into smaller checkpoints; measure velocity every sprint | > 25% deviation at the end of M1 | Open |
| `RISK-002` | Designing openly for Phase 2 makes the core complex | Technical | 2 | 3 | 6 | Only reserve schema/interfaces; every extension point has a real use in the core (`RV`), flag `members.non_user` off | An M1 story exceeds its estimate by > 50% because of "preparing for Phase 2" | Open |
| `RISK-003` | No real users; product metrics are not validated | Product | 3 | 2 | 6 | Separate product metrics from gate conditions; closed beta (`OQ-005`) | — | Accepted |
| `RISK-004` | Open registration leads to spam | Product | 2 | 3 | 6 | Email verification; rate limits; blocking, reports; registrations/day limit during a public demo | Spam reports > 5/day | Open |
| `RISK-005` | The 99.9% and zero message loss targets exceed what the budget allows | Operational | — | — | — | **Resolved at G1:** the demo profile (ADR-0023) measures SLOs within the active window, RPO ≤ 1 minute on host loss | — | Closed |
| `RISK-006` | Web Push limitations on iOS | Product | 2 | 1 | 2 | Installable PWA; port `PushProvider` | — | Accepted |
| `RISK-007` | Personal data processing not yet compliant with the law | Legal | 1 | 3 | 3 | DPIA; invited testers only; `OQ-017`, `OQ-023` before real users | Users outside the test group | Open |
| `RISK-008` | Abuse of blocking/reporting | Product | 1 | 2 | 2 | TH-09 | — | Open |
| `RISK-009` | Redis/Valkey is a critical dependency of realtime | Technical | 2 | 2 | 4 | REST keeps working; `seq` repairs losses; AOF; QS-007 | QS-007 not met | Open |
| `RISK-010` | Conversation row locks become a bottleneck in hot conversations | Technical | 1 | 2 | 2 | QS-010; batching/actor (ADR-0007) | Lock wait p95 > 50 ms | Open |
| `RISK-011` | Subtle bugs in the client-side sync engine | Technical | 2 | 3 | 6 | Property tests; reconciliation tool; "resync" button | Reconciliation finds duplicates/omissions | Open |
| `RISK-012` | In-house code for draining, heartbeat, outbox relay | Technical | 2 | 2 | 4 | Integration + chaos tests (QS-004, 009, 018; CE-01, CE-06) | M2 chaos tests fail | Open |
| `RISK-013` | The provider offers only asynchronous replicas | Operational | — | — | — | No longer applicable in Phase 1 (ADR-0023); kept for the reference topology | — | Closed |
| `RISK-014` | Licences of .NET/infrastructure dependencies change (MediatR, MassTransit, ImageSharp, MinIO, Redis) | Technical | 2 | 2 | 4 | Prefer Microsoft, MIT/Apache and BSD (Valkey) libraries; check licences in CI (job `licences`); ADR-0024 replaces MinIO | Announcement of a licence change | Open |
| `RISK-015` | The demo profile depends on the quotas/terms of free services (Tunnel, backup destination, free VM) | Operational | 2 | 2 | 4 | Every service is replaceable (ADR-0023); monthly quota checks; backup to an external drive as a fallback | Quota > 80% or terms change | Open |
| `RISK-016` | The demo host (personal computer) is not enough for a 1,000-connection load test + the whole stack | Technical | 2 | 2 | 4 | Measured on 2027-01-01 on a notebook: 1,000 connections and the whole stack took 4.4 cores and 5.5 GiB, and the latency goals were met; a smaller host is not measured yet. Run k6 on another machine; hourly VPS for the test round | QS-002 not met because of host resources | Open |
| `RISK-017` | No independent reviewer (the same person/AI writes and reviews) | Quality | 3 | 2 | 6 | AI review on every PR; ask an outsider to read ADR-0005, 0007, 0008 before M0 (design-review-log) | Design errors found late, at M2 | Open |
| `RISK-018` | Local data inconsistent after a backup restore (seq reallocated) | Technical | 1 | 3 | 3 | `data_epoch` (found in step 7, CK-01); QS-008b drill | — | Open |
| `RISK-019` | .NET 10 goes out of support (11/2028) before Phase 1 is done: at 20 hours/week the likely finish is 2028-12, worst case 2030-03; at 15 hours/week the likely finish is 2029-08 | Schedule | 2 | 2 | 4 | Apply .NET patches monthly; evaluate moving to the next LTS at the start of M3 per ADR-0003's conditions for revisiting; cut Should stories | Forecast M4 completion after 2028-08: **reached on 2027-01-01** by calculation (now 2028-12, after the month in which support ends); to be compared with the real speed at the end of M2 | Open |

## 2. Top 5 technical risks

| # | Risk | Why it is at the top | Specific mitigation plan |
|---|---|---|---|
| 1 | `RISK-011` Client sync engine | The "no duplicates, no omissions" promise depends on it | STORY-0305 has property tests from the start; the STORY-0307 reconciliation tool in M1; every load/chaos test runs with reconciliation |
| 2 | `RISK-002` Complexity from open design | Slows down M1, the biggest schedule risk | Hooks, registry and outbox must have real uses in the core; bots/agents behind a flag; review every M1 story that exceeds its estimate |
| 3 | `RISK-012` In-house code (draining, relay, heartbeat) | Bugs only show up during incidents | Chaos tests in M2 (STORY-1203) instead of waiting for M4; CE-01–05; CE-06 in STORY-0302's integration tests |
| 4 | `RISK-009` Redis/Valkey dependency | A common point of failure for realtime | AOF; graceful degradation by design; QS-007 in M2 |
| 5 | `RISK-016` Demo host capacity | QS-002 might not be provable | Measure early in M2 (STORY-1202); hourly VPS plan |

## Recommendations & future extensions

- Go through the register at every sprint review (5 minutes): which risks changed score, which signals appeared.

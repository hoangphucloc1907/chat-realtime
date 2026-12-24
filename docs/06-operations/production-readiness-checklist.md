---
title: "Production Readiness Review checklist (G3)"
status: approved
related:
  - ./launch-checklist.md
  - ./observability-and-slos.md
  - ../07-quality/performance-and-chaos-plan.md
  - ../05-security-privacy/security-requirements.md
---

# Production Readiness Review checklist (G3)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The conditions for passing G3 before the closed beta: SLOs, alerts, runbooks, backup/DR, load tests, chaos tests, security review. Each item needs **evidence** (a link). |
| **Who reads it** | Engineers (preparing evidence); EM/PO (G3 approval). |
| **When to update** | When the G3 conditions change; evidence is filled in at M4. |

Applies to the **demo profile** (ADR-0023). Items marked ⓡ apply only when moving to the reference topology.

## 1. Architecture and documentation

| # | Item | Evidence | Status |
|---|---|---|---|
| 1.1 | Every P0, P1 file in `docs/` is `approved` or has a reason | `docs/README.md` | ☐ |
| 1.2 | No open blocking review comments; `OQ` items blocking G3 are closed (`OQ-005`, `OQ-015`) | design-review-log, README §8 | ☐ |
| 1.3 | Documents match the actual code (contract tests green, architecture tests green) | CI run | ☐ |

## 2. Reliability and performance

| # | Item | Evidence | Status |
|---|---|---|---|
| 2.1 | `QS-001` (latency), `QS-002` (1,000 connections) met in the official load test | k6 report + dashboard | ☐ |
| 2.2 | `QS-003`, `QS-004`, `QS-005`, `QS-007`, `QS-009`, `QS-010`, `QS-011`, `QS-018`, `QS-021` met | Chaos report | ☐ |
| 2.3 | Reconciliation tool: 0 messages lost, 0 duplicated, 0 out of order across all the tests above | Reconciliation report | ☐ |
| 2.4 | Every failure mode with S ≥ 4 has an alert + runbook, rehearsed at least once | failure-modes, runbooks | ☐ |
| 2.5 | Actual measured limits recorded in `capacity-and-cost.md` | Document | ☐ |
| 2.6 ⓡ | DB failover (`QS-008`) rehearsed | — | — |

## 3. Observability

| # | Item | Evidence | Status |
|---|---|---|---|
| 3.1 | 8 SLOs have a dashboard and burn rate | Grafana | ☐ |
| 3.2 | Every alert in `observability-and-slos.md §8` has been test-fired and reached the right channel | Screenshots/notes | ☐ |
| 3.3 | Real traces across REST → DB → outbox → consumer and → gateway → client | Example trace | ☐ |
| 3.4 | Log sample check: no message content, tokens or emails (`NFR-030`) | Check script | ☐ |
| 3.5 | Synthetic probe running within the active window | Dashboard | ☐ |

## 4. Data

| # | Item | Evidence | Status |
|---|---|---|---|
| 4.1 | WAL-G archiving and base backups running; `BackupStale` not fired for 7 days | Metric | ☐ |
| 4.2 | PITR drill (`QS-008b`) meets RTO ≤ 30 minutes, RPO ≤ 1 minute, with `erasure_log` replayed and `data_epoch` incremented | Drill record | ☐ |
| 4.3 | Drill rebuilding the host from scratch ≤ 2 hours | Record | ☐ |
| 4.4 | Retention jobs work correctly (expired sample data was deleted) | Test | ☐ |
| 4.5 | Data export and account deletion pass e2e | e2e test | ☐ |

## 5. Security and privacy

| # | Item | Evidence | Status |
|---|---|---|---|
| 5.1 | Security review: ASVS L2 mapped to each requirement, no "fail" items left without an exception (`STORY-1206`) | Report | ☐ |
| 5.2 | ZAP (baseline + API scan with OpenAPI) has no High | ZAP report | ☐ |
| 5.3 | Negative authorization tests cover 100% of endpoints and frames | Test report | ☐ |
| 5.4 | No unpatched Critical/High vulnerabilities in dependencies and images | Trivy, Dependabot | ☐ |
| 5.5 | Secrets rotated once as a trial (RB-11) | Record | ☐ |
| 5.6 | Threat model updated to match the actual code | threat-model.md | ☐ |
| 5.7 | DPIA: conditions for the closed beta satisfied (invited testers, demo privacy policy) | data-inventory §4 | ☐ |
| 5.8 | Administrator accounts have TOTP | Check | ☐ |

## 6. Operations

| # | Item | Evidence | Status |
|---|---|---|---|
| 6.1 | `scripts/demo up/down` is repeatable (RB-13) | 3 times in a row | ☐ |
| 6.2 | A deploy with draining causes no user errors (`QS-009`) | Report | ☐ |
| 6.3 | API rollback and version rollback tested | Record | ☐ |
| 6.4 | Incident process and postmortem template ready; one game day run | Game day issue | ☐ |
| 6.5 | Cost: 0 USD, free quotas < 80% (`QS-022`) | Provider console | ☐ |

## 7. Product quality

| # | Item | Evidence | Status |
|---|---|---|---|
| 7.1 | 100% of Must FRs have passing tests (traceability) | traceability-matrix + CI | ☐ |
| 7.2 | Playwright e2e for `UJ-01`–`UJ-08` green | CI | ☐ |
| 7.3 | WCAG 2.2 AA: automated scan with 0 serious/critical errors, manual checklist for `UJ-01`, `UJ-02` (`QS-017`) | Report | ☐ |
| 7.4 | Complete vi/en i18n | Automated check | ☐ |

## G3 conclusion

| Decision | Decided by | Date | Notes |
|---|---|---|---|
| ☐ Pass · ☐ Conditional pass · ☐ Fail | EM/PO | | |

## Recommendations & future extensions

Store the G3 evidence in `docs/06-operations/evidence/` so that portfolio reviewers can see it.

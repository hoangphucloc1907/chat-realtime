---
title: "Launch checklist (G4)"
status: approved
related:
  - ./production-readiness-checklist.md
  - ../00-product/prd.md
  - ./ci-cd-and-release.md
---

# Launch checklist (G4)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The plan for turning the closed beta into a public demo: rollout, rollback, communication, post-launch monitoring. |
| **Who reads it** | Engineers; EM/PO (G4 approval). |
| **When to update** | Before each launch. |

"Launch" in this project is the **public demo** (PRD §10): the demo link can be shared, portfolio reviewers register themselves, and the environment is on according to a published schedule.

## 1. Before launch (T−7 → T−1)

| # | Item | Status |
|---|---|---|
| 1.1 | G3 passed; all "conditional pass" conditions resolved | ☐ |
| 1.2 | Release version chosen, having run on the demo for ≥ 3 days without SEV1/SEV2 incidents | ☐ |
| 1.3 | Stable domain/link (`OQ-021`), HTTPS, Web Push tested on Chrome, Firefox, Safari (macOS, iOS PWA) | ☐ |
| 1.4 | Landing page: the project is a demo, environment schedule, data may be deleted, not for sensitive information | ☐ |
| 1.5 | Privacy policy and terms, demo version (DPIA §4.4) | ☐ |
| 1.6 | Registration limit (e.g. at most N accounts/day by flag) to prevent abuse | ☐ |
| 1.7 | Sample accounts and conversations for a quick look by reviewers | ☐ |
| 1.8 | Scripted demo video (two gateways, killing one gateway, deploy with draining) | ☐ |
| 1.9 | Rollback plan tested (ci-cd §6) | ☐ |

## 2. Rollout (day T)

| Step | Action | Condition to continue |
|---|---|---|
| 1 | `scripts/demo up --version vX.Y.Z --public` (RB-13) | Smoke test passes |
| 2 | Enable registration for existing testers (flag), monitor for 30 minutes | SLOs met, no new errors |
| 3 | Publish the link (repo README, portfolio) | — |
| 4 | Closer monitoring for the first 2 hours: SLO dashboard, registrations, rate limits, reports | No SEV1/SEV2 |

## 3. Rollback

| Situation | Action |
|---|---|
| Functional bug after launch | Turn off the related flag; or roll back the version (ci-cd §6) |
| Abuse (spam, mass registration) | Turn off new registrations (flag); suspend accounts (RB-12) |
| Data incident | RB-07; notification banner |
| Out of control | `scripts/demo down`; update the landing page |

## 4. Communication

| Audience | Channel | Content |
|---|---|---|
| Beta testers | Email | Launch date, changes, thanks |
| Portfolio reviewers | README, landing page | Demo link, schedule, video, links to the architecture documents |
| Demo users during an incident | In-app banner | Status, expected time |

## 5. After launch (T+1 → T+14)

| # | Item | Status |
|---|---|---|
| 5.1 | Review SLOs and error budget daily within the active window | ☐ |
| 5.2 | Track product metrics (`KPI-01`–`KPI-11`) against the beta baseline | ☐ |
| 5.3 | Read all abuse reports and feedback | ☐ |
| 5.4 | Retro after 14 days; update the roadmap and Phase 2 | ☐ |

## G4 conclusion

| Decision | Decided by | Date |
|---|---|---|
| ☐ Launch · ☐ Postpone | EM/PO | |


## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-024` | Public demo schedule (fixed weekly hours, or on demand when someone books a viewing)? | Landing page, energy cost of the host | On demand + a demo video for when it is off | EM/PO, before G4 |

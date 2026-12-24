---
name: gate
description: Procedure for the approval gates G0-G4. Use when a milestone reaches a gate, when preparing a gate report or its evidence, or when the EM/PO approves a gate by name.
---

# Gate process G0-G4

| Gate | Condition for requesting approval | Evidence |
|---|---|---|
| G0 Discovery | PRD covers problem, users, scope and metrics | `docs/00-product/prd.md` |
| G1 Design Review | RFC, architecture and ADRs done; 0 unresolved blocking `RV-` comments | `docs/02-architecture/design-review-log.md` |
| G2 Implementation Ready | Contracts, data model, backlog, DoR/DoD and CI/CD are consistent | `docs/01-requirements/traceability-matrix.md` §4 |
| G3 Production Readiness | M4 done; every checklist row has evidence | `docs/06-operations/production-readiness-checklist.md` |
| G4 Launch | G3 approved; rollout, rollback, communication and monitoring ready | `docs/06-operations/launch-checklist.md` |

1. **STOP when you reach a gate**, even if you know the next step. Do not create or edit files that belong to steps after the gate.
2. A gate report has 4 parts: what was done; decisions that need approval (with a recommendation); open risks (`RISK-`); open questions (`OQ-`).
3. A gate is passed only when the EM/PO **explicitly names it** (e.g. "approve G3"). Silence, "ok" or "continue" is not approval; ask again.
4. After approval: record the date and accompanying decisions in `docs/README.md` §1–§2, set the related documents to `approved` and remove them from §5, and only then start the next step.
5. Do not skip gates because the team is one person. Do not tick ☑ a G3/G4 checklist row without a link to evidence (test results, dashboard, drill record).
6. Phase 2 starts with a new G0.

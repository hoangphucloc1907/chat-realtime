---
title: "Definition of Ready and Definition of Done"
status: approved
related:
  - ./backlog.md
  - ../07-quality/test-strategy.md
  - ../06-operations/ci-cd-and-release.md
---

# Definition of Ready and Definition of Done

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The conditions for a story to be started (DoR) and to be considered done (DoD), at story, milestone and release level; how to review when the team is one person. |
| **Who reads it** | Engineers; EM/PO. |
| **When to update** | At the end-of-milestone retro; after a postmortem with process-related actions. |

## 1. Definition of Ready (story)

A story is pulled into a sprint when:

- [ ] It has a clear description of its value (user story or technical goal) and links to `FR`/`QS`/`ADR`.
- [ ] The acceptance criteria are testable (the FR's Given/When/Then or measurable criteria).
- [ ] The related contracts (`openapi.yaml`, `asyncapi.yaml`, schemas) exist, or the contract change is part of the story.
- [ ] Dependencies are done or in the same sprint, ordered earlier.
- [ ] The estimate is ≤ 3 ideal days (split it if larger).
- [ ] Security/privacy risks have been considered (a row in the threat model, or "not applicable" recorded).
- [ ] It is known how to demo it (which operation or test proves it is done).

## 2. Definition of Done (story)

**Code and tests**
- [ ] Code merged into `dev` through a PR; all CI checks green.
- [ ] `AT-FRxxx` acceptance tests for every G/W/T criterion of the linked FRs; `INV-xx` invariant tests if the domain is touched.
- [ ] Negative authorization tests for new endpoints/frames.
- [ ] Contracts and code match (contract tests green); no breaking changes.
- [ ] Domain coverage does not fall below the threshold.

**Security, privacy, operations**
- [ ] No message content, tokens or emails in logs; new data has a row in `data-inventory-and-retention.md`.
- [ ] Sensitive actions have an audit log.
- [ ] Metrics/traces for new paths follow the conventions; an alert if the path is important.
- [ ] Migrations follow the expand → contract rules.
- [ ] New features are behind a feature flag.

**Review with a team of one**
- [ ] Self-review with the PR checklist after at least one break (not right after writing the code).
- [ ] AI review (e.g. `/code-review`) run on the PR; every finding is handled or the reason for skipping it is recorded in the PR.

**Documentation**
- [ ] Related documents updated in the same PR (contracts, data model, runbooks, an ADR if there is a new decision).
- [ ] `CHANGELOG.md` (through Conventional Commits).

**Demo**
- [ ] Works in the demo environment (when on) or the local `demo` profile.

## 3. Definition of Done (milestone)

- [ ] The milestone's conditions in [roadmap-and-milestones.md §3](./roadmap-and-milestones.md#3-completion-criteria-per-milestone) are met.
- [ ] No open SEV1/SEV2 bugs.
- [ ] `dev` merged into `main` (ADR-0025).
- [ ] The release is tagged, with an SBOM and signatures.
- [ ] Short demo video.
- [ ] Retro: update velocity, risks, and DoR/DoD if needed.

## 4. Definition of Done (release)

- [ ] e2e green on 3 browsers; no new High in ZAP.
- [ ] Nightly load test degraded by no more than 20% compared with the previous release.
- [ ] Release notes in `CHANGELOG.md`.
- [ ] It is known how to roll back (the previous version is still in GHCR).

## Recommendations & future extensions

- Automate part of the checklist in CI (a bot that checks that the PR updates `data-inventory` when a migration creates a new column).

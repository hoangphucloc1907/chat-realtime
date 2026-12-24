---
title: "ADR-0025: Branching model: stable main, dev for integration"
status: approved
adr_status: accepted
related:
  - ./ADR-0016-protocol-api-versioning.md
  - ./ADR-0020-cicd-release-strategy.md
  - ../06-operations/ci-cd-and-release.md
---

# ADR-0025: Branching model: stable main, dev for integration

> **Branch names changed on 2026-12-25 (EM/PO):** `<type>/<story number>-<slug>` and `hotfix/issue-<n>-<slug>` replace the name patterns in the table below; see [CONTRIBUTING.md](../../CONTRIBUTING.md). The branches and their roles are unchanged.

## Purpose & audience

Decides which branches exist, where work starts and when it reaches `main`. Audience: everyone who commits to the repo, including AI sessions. It replaces only the trunk-based part of ADR-0020; the pipeline, deploy, draining and rollback decisions there stay in force.

## Context

- ADR-0020 assumed trunk-based development: every story merges directly into `main`.
- The EM/PO wants `main` to stay stable and all work to go through `dev` (decided on 2026-12-25).
- One part-time engineer, working with one or more AI sessions. No release or automated deploy exists yet.

## Decision drivers

1. `main` always shows a version that works and can be demonstrated.
2. Little extra work for one person.
3. Images are built once per release commit and signed (ADR-0020).

## Options

**A. Trunk-based:** story branches merge into `main`.
**B. `main` + `dev`:** story branches merge into `dev`; `dev` merges into `main` for a release.
**C. Git flow:** `main`, `dev`, release branches and hotfix branches.

## Comparison

| Criterion | A. Trunk-based | B. main + dev | C. Git flow |
|---|---|---|---|
| Operational complexity | Lowest: one long-lived branch | Low: one extra merge per release | High: release branches to maintain |
| Performance (time to reach `main`) | Immediate | At each release | At each release, after stabilisation |
| Scalability (more contributors) | Good with strong CI | Good | Good for several supported versions |
| Cost | None | A second CI run for `dev` → `main` | More CI runs and merges |
| Risk | `main` can contain unfinished work behind flags | `dev` and `main` drift apart if releases are rare | Merge mistakes between many branches |
| Lock-in | None | None | None |
| Ecosystem maturity | High | High | High |
| Hiring difficulty | Easy | Easy | Medium |

## Decision

Choose **B**.

| Branch | Role | Receives |
|---|---|---|
| `main` | Stable, released code; tags `vX.Y.Z` are created here | PRs from `dev`; PRs from `hotfix/*` |
| `dev` | Integration; default branch on GitHub and the starting point of all work | PRs from story branches |
| `<phase>/<id>-<slug>` | One story or issue, ≤ 2 days | Commits |
| `hotfix/ISSUE-n-<slug>` | Urgent fix of a released version, created from `main` | Commits |

1. Nobody commits directly to `main` or `dev`. The only exception is the initial commit, after which `dev` is created from `main`.
2. **Story → `dev`:** PR, squash merge, CI green.
3. **`dev` → `main`:** PR with a **merge commit**, not squash, so that the two histories stay connected. It is made at the end of each milestone, or earlier when the EM/PO wants a demonstrable version. The EM/PO decides.
4. **Hotfix:** PR into `main`, then merge `main` back into `dev` immediately.
5. CI runs on PRs into both branches. Images are built and signed only from `main`, as in ADR-0020.
6. Breaking contract changes are still detected against `main` (ADR-0016), which now means against the last released contract.

## Consequences

- Positive: `main` is always demonstrable; the contract diff compares with what was actually released.
- Negative: work reaches signed images and the nightly tests only after `dev` → `main`, so problems specific to images are found later. Until then, `dev` relies on the PR checks.
- Follow-up: protect both branches and set `dev` as the default branch (STORY-0011).

## Conditions for revisiting

- `dev` is ahead of `main` for more than one milestone.
- Conflicts or forgotten back-merges between `dev` and `main` happen twice.
- Several released versions must be supported at once: consider C.

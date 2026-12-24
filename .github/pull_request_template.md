## Purpose

<!-- Related story/issue and what this change solves -->
Story: STORY-

## Main changes

-

## Traceability

- Related FR/QS/ADR:
- Contract change? ☐ No ☐ Yes (`docs/03-design/contracts/` updated, non-breaking)
- New ADR needed? ☐ No ☐ Yes:

## Research

<!-- Mandatory if the change falls into a group in CLAUDE.md §6 (correctness core, security, concurrency/distributed systems/protocols); otherwise write "Not applicable".
Projects reviewed (tag/commit links) · licence (LICENSE file read) · what was adopted · what was rejected · why this option. For decisions that are hard to reverse, link to the ADR. -->

## Checklist (Definition of Done)

**Tests**
- [ ] Acceptance test `AT-FRxxx` for the G/W/T criteria of the related FR
- [ ] Negative authorization test for each new endpoint/frame
- [ ] Invariant test `INV-xx` if the domain is affected

**Security and privacy**
- [ ] No message content, tokens or emails in logs
- [ ] New data is listed in `data-inventory-and-retention.md`
- [ ] Sensitive actions have an audit log entry

**Operations**
- [ ] Metrics/traces for new paths
- [ ] Migrations follow expand → contract, set `lock_timeout`, and create indexes `CONCURRENTLY`
- [ ] New features are behind a feature flag

**Review (one-person team)**
- [ ] Self-reviewed after a break, using the checklists in `docs/03-design/coding-guidelines.md` §6 (security) and §7 (code)
- [ ] AI review run; findings fixed, or the reason for skipping them recorded below

## AI review results

<!-- Summary of findings and how they were handled -->

## How to verify / demo

<!-- Commands or steps that show the change working -->

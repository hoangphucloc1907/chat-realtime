---
title: "ADR-0029: Breaking contract changes accepted one by one until the public demo"
status: approved
adr_status: accepted
related:
  - ./ADR-0016-protocol-api-versioning.md
  - ../03-design/api-guidelines.md
  - ../08-delivery/backlog.md
---

# ADR-0029: Breaking contract changes accepted one by one until the public demo

## Purpose & audience

Adds a temporary exception to the rule of [ADR-0016](./ADR-0016-protocol-api-versioning.md) that a breaking contract change blocks the merge unless the major version is increased. **Everything else in ADR-0016 stays in force.** Audience: engineers who change a contract, and the EM/PO, who approves each exception.

## Context

- The CI check of STORY-0006 enforces ADR-0016 without a way around it.
- No client is released yet: the web client starts with STORY-0304, and the demo is not public before STORY-0010. The reason for the rule, old clients that must keep working (`NFR-055`), does not exist yet.
- Contracts were written before the code, so building a story can show that a contract is wrong. `OQ-033` is such a case. A second major version of something nobody has used would only be a burden.

## Decision drivers

1. A breaking change is never merged unnoticed.
2. Mistakes in a contract can be corrected cheaply while nobody depends on it.
3. The exception ends before anybody does.

## Options

**A. No exception.** Correct a mistake only with a new major version, or by merging against a failing check.
**B. A list of accepted changes** in the repo, each with a reason, compared exactly with what the check reports.
**C. Switch the check off** until the demo is public, or let a label on the PR switch it off.

## Comparison

| Criterion | A. No exception | B. List of accepted changes | C. Switched off |
|---|---|---|---|
| Operational complexity | Two versions at the same time, for no user | One file; one entry per reported line | None |
| Performance | No effect | No effect | No effect |
| Scalability | Good | Tedious for a change that touches many messages, which is intended | Good |
| Cost | High per correction | Low | None at first; mistakes are found late |
| Risk | Merging against a failing check becomes a habit | An entry is approved without care | Breaking changes are merged unnoticed |
| Lock-in | None | The text of the lines comes from oasdiff; old entries are never compared again | None |
| Ecosystem maturity | Common | Common: oasdiff and other tools have files of ignored findings | Common |
| Hiring difficulty | Easy | Easy | Easy |

## Decision

Choose **B** (approved by the EM/PO on 2026-12-25), **only until the demo is public**.

1. The file is [accepted-breaking-changes.json](../03-design/contracts/accepted-breaking-changes.json). An entry has `change` (the line that `scripts/check-contract-changes.mjs` reports, without `error: `), `story`, `reason` and `approved` (who and when).
2. An entry accepts exactly one line. There are no patterns or wildcards.
3. Only entries that the target branch does not have yet count. Older ones are history: they do not let the same change through again. A repeated change needs an entry of its own.
4. A new entry that matches no change fails the check, and so does one that is there twice or lacks a field.
5. **The EM/PO approves every entry** before it is merged. The check can only see that `approved` is filled in; the approval itself is part of the review of the PR.
6. STORY-0010 removes the mechanism before the demo is public. From then on ADR-0016 applies without exception.

The ignore files of oasdiff (`--err-ignore`) were not used: they accept a finding for as long as the line is in the file, and they do not report a line that matches nothing.

## Consequences

- Positive: every accepted break is visible in the diff of its PR, with a reason; corrections such as those of `OQ-033` do not need a second version.
- Negative: a change of a shared schema needs one entry per message that uses it.
- Negative: the PR from `dev` to `main` is a comparison of its own. Several changes of the same field since the last release can be reported as another line there, and an entry for something that `main` has never had matches nothing. The release PR then has to correct the entries, with the approval of the EM/PO.
- Follow-up in STORY-0010: remove the file, its use in the script and its tests, and point out the end in this ADR's row of `docs/README.md` §5.1.

## Conditions for revisiting

- Somebody uses the API or the WebSocket protocol before the demo is public, for example a tester with a client of their own: end the exception at once.

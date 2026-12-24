---
title: "ADR-0001: Record architecture decisions as ADRs"
status: approved
adr_status: accepted
related:
  - ./adr-template.md
  - ../02-architecture/rfc-0001-chat-core-design.md
---

# ADR-0001: Record architecture decisions as ADRs

## Purpose & audience

Fixes how the project records and manages architecture decisions. Audience: everyone involved in design. Revisit when the review process changes (e.g. more people join the team).

## Context

The project has one engineer, but it simulates a company process and will be read by others (portfolio reviewers, later contributors). If architecture decisions exist only in someone's head or in chat history, the "why" is lost and rejected options are reconsidered again and again.

## Decision drivers

1. Preserve the rationale and rejected options, even after many months.
2. Live next to the code and be reviewed through the same PR process (docs-as-code).
3. Low writing cost for a 1-person team.
4. A format familiar to outside readers.

## Options

**A. MADR in the repo**, extended with an 8-criteria comparison table and a "conditions for revisiting" section.
**B. Nygard's minimal template** (Context, Decision, Status, Consequences) in the repo.
**C. Wiki pages** (Confluence, Notion) outside the repo.
**D. No separate ADRs**, with decisions recorded in the design RFC.

## Comparison

| Criterion | A. MADR | B. Nygard | C. Wiki | D. RFC only |
|---|---|---|---|---|
| Operational complexity | Low | Low | Low | Low |
| Performance (writing/reading speed) | Medium; comparison tables take effort | Fast | Fast | Fast to write, hard to find again |
| Scalability (as decisions grow) | Good; one file per decision | Good | Medium; drifts easily | Poor; the RFC bloats |
| Cost | 0 | 0 | May cost money | 0 |
| Risk | Low | Rejected options missing | Diverges from the code, not reviewed | Superseded decisions lose their trail |
| Lock-in | None (Markdown) | None | Yes (wiki platform) | None |
| Ecosystem maturity | High (MADR 4, with tools) | High | High | — |
| Hiring difficulty | Easy; common format | Easy | Easy | Easy |

## Decision

Choose **A**. ADRs live in `docs/04-decisions/` and follow [adr-template.md](./adr-template.md). Each ADR has at least 2 options, the 8-criteria table and conditions for revisiting. An `accepted` ADR is immutable; it is changed by a new ADR, and the old one gets the status `superseded`.

RFC-0001 summarises and links to the ADRs without repeating the comparisons.

## Consequences

- Positive: the architectural rationale is traceable; reviewers read each decision independently.
- Negative: comparison tables cost effort even for small decisions. This is reduced by writing ADRs only for decisions that are hard to reverse or affect several modules.
- Follow-up: the PR template has a checkbox "Does this PR need an ADR?" (step 8).

## Conditions for revisiting

- 3 or more people make decisions together: add an approver role to the front matter.
- More than 50 ADRs: an index by topic is needed.

## Recommendations & future extensions

Add a CI check: every ADR has the mandatory sections and at least 2 options.

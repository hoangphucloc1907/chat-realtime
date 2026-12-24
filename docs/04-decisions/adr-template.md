---
title: "ADR template"
status: approved
related:
  - ./ADR-0001-record-architecture-decisions.md
---

# ADR template

## Purpose & audience

The template for every ADR in the project, based on MADR and extended with the project's mandatory comparison criteria. Audience: anyone writing or reviewing an ADR. Update when the ADR process changes (this needs a new ADR that supersedes ADR-0001).

## Rules

- Name files `ADR-NNNN-short-kebab-case-name.md`, numbered in increasing order, never reusing a number.
- `adr_status`: `proposed` → `accepted` | `rejected`; later possibly `deprecated` or `superseded by ADR-NNNN`.
- The decision in an `accepted` ADR **is not edited**. To change it, write a new ADR and mark the old one `superseded`. Only spelling, links and language may be corrected.
- Every ADR has **at least 2 options** and a comparison table with all 8 criteria below.
- Numbers without evidence are marked `ASSUMPTION`.

## Template

```markdown
---
title: "ADR-NNNN: <Decision title>"
status: draft | review | approved
adr_status: proposed | accepted | rejected | deprecated | superseded
related: [<relative path>]
---

# ADR-NNNN: <Decision title>

## Purpose & audience
What is decided, who needs to read it, when to revisit it.

## Context
Problem, forces, constraints. Link related FR/NFR/QS.

## Decision drivers
- Decision criteria, in order of importance.

## Options
### A. <name>
Short description.
### B. <name>
...

## Comparison
| Criterion | A | B | C |
|---|---|---|---|
| Operational complexity | | | |
| Performance | | | |
| Scalability | | | |
| Cost | | | |
| Risk | | | |
| Lock-in | | | |
| Ecosystem maturity | | | |
| Hiring difficulty | | | |

## Decision
Choose <X>, because <reason tied to the drivers>.

## Consequences
- Positive:
- Negative / cost:
- Follow-up work:

## Conditions for revisiting
Which measurable signals mean the decision must be reconsidered.

## Recommendations & future extensions
Omit when empty.

## Open questions
Omit when empty.
| ID | Question | Impact | Interim value | Decision maker |
```

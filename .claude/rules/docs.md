---
paths:
  - "docs/**"
---

# Documentation conventions for `docs/`

Supplements CLAUDE.md §4 (location, numbers, `accepted` ADRs).

**Language:** English, plain and precise, using the terms in the glossary in `docs/README.md` §7. Names in code and keys in contracts are also in English. Use MUST/SHOULD/MAY as defined in RFC 2119.

**Front matter** is mandatory for every `.md` file in `docs/`; git records versions, dates and authors:

```yaml
---
title: "..."
status: draft | review | approved | historical
related:
  - <relative path>
---
```

- ADRs also have `adr_status`; use `docs/04-decisions/adr-template.md`.
- List files that are `draft` or `review` in `docs/README.md` §5, and every new file in §4.
- `historical` files are not updated, except to fix links.

**File structure:** start with "Purpose & audience". Add "Recommendations & future extensions" and "Open questions" at the end only when they have content.

**New documents:** create one only when a story or decision needs it and no existing file fits. Write a runbook only when its alert exists.

**IDs:** prefixes and their defining files are in `docs/README.md` §6.1; add a row there for a new prefix. Do not reuse or renumber existing IDs; before assigning a new one, find the highest number with Grep over `docs/`.

**Backlog:** `backlog.md` is the source; whenever you change its story table, make the same change in `backlog.csv`.

**Diagrams:** Mermaid only, in ```` ```mermaid ```` blocks; no diagram images, no ASCII art.
**Internal links:** relative paths. **Time:** RFC 3339, UTC. **Data IDs:** UUIDv7.

**Numbers:** a number without a source, calculation or measurement MUST be marked `ASSUMPTION` next to it, with a way to measure it. Once a real measurement exists, replace the number and remove the label. Never fabricate benchmarks, prices, test results or citations.

**Undecided points:** do not write "TBD", "TODO" or "to be added later" in `docs/`. Create an `OQ-xxx` in the file where the question arises, with: question, impact, interim value, decision maker; add a row to `docs/README.md` §8. When closing it, write "**Closed at ...**" in the defining file **and** in §8.

**ADRs:** ≥ 2 options, a comparison table covering all 8 criteria in the template, and conditions for revisiting. The decision in an `accepted` ADR is not edited; write a new ADR and mark the old one `superseded by ADR-NNNN`.

**Changing scope or approved requirements** (`FR-`, `NFR-`, `BR-`): ask the EM/PO first; once approved, update the SRS, backlog and tests in the same PR.

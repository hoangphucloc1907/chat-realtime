---
title: "Blameless postmortem template"
status: approved
related:
  - ./incident-response.md
---

# Blameless postmortem template

## Purpose & audience

A template for writing postmortems following Google SRE practice: it focuses on systems and processes and does not blame individuals. Audience: postmortem authors; EM/PO. Update it when the incident process changes.

**Blameless principle:** everyone acted reasonably with the information they had at the time. The question is "which system allowed this failure to happen and did not detect it earlier", not "who was wrong".

## Template

```markdown
---
title: "Postmortem: <short title>"
status: draft | review | approved
incident: <issue link>
severity: SEV1 | SEV2 | SEV3
date: YYYY-MM-DD
author: <role>
---

# Postmortem: <title>

## Summary
2–3 sentences: what happened, the impact, how it was fixed.

## Impact
- Duration: from <UTC> to <UTC>
- Users affected: <number / %>
- Data: <messages lost? exposed? counts from the reconciliation tool>
- SLOs and error budget consumed: <SLO-xx, %>

## Timeline (UTC)
| Time | Event |
|---|---|
| | Triggering change / start of impact |
| | Detection (which alert? or reported by users?) |
| | Actions taken |
| | Recovery |

## Root cause and contributing factors
Use "5 whys" or a cause diagram. Distinguish the trigger from latent conditions.

## Detection
Did the alert fire correctly? How long did it take? What could have detected it earlier?

## What went well
## What did not go well
## Where we got lucky

## Corrective actions
| ID | Action | Type (prevent / detect / mitigate) | Story | Due |
|---|---|---|---|---|

## Documentation updates
- [ ] Related runbooks
- [ ] failure-modes.md (FM-xx)
- [ ] threat-model.md (if security-related)
- [ ] Regression test added

## Lessons learned
```

## Recommendations & future extensions

Store postmortems in `docs/06-operations/postmortems/YYYY-MM-DD-<slug>.md`; they can be made public with the portfolio repo after personal information is removed.

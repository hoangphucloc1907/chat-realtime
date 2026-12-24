---
title: "Incident response"
status: approved
related:
  - ./postmortem-template.md
  - ./runbooks.md
  - ./observability-and-slos.md
---

# Incident response

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The severity scale, the on-call process (even with only 1 person), communication channels, incident handling steps, and when to write a postmortem. |
| **Who reads it** | The on-call person; EM/PO. |
| **When to update** | After every postmortem with process-related actions. |

## 1. Severity levels

| Level | Definition | Examples | Response | Postmortem |
|---|---|---|---|---|
| **SEV1** | Loss of acknowledged data, data exposure, or the whole service unusable | PostgreSQL loses its volume; IDOR exposes messages; JWT signing key leaked | Immediately | Mandatory, ≤ 3 days |
| **SEV2** | Core functionality broken for many people | Messages cannot be sent; all realtime lost (Valkey down) | Immediately within the active window | Mandatory, ≤ 5 days |
| **SEV3** | Clear degradation with a workaround | High latency; push failures; self-stabilising reconnect storm | Within a few hours of the active window | If > 1 hour or recurring |
| **SEV4** | Minor impact | Slow receipts; a Should feature failing | Next sprint | Not mandatory |

## 2. On-call with one person

- **When on call:** only during the demo's active window (ADR-0023) and load/chaos test rounds. Outside the window there is no response commitment; the demo page says so.
- **The on-call person = the only engineer**, who is also the Incident Commander, the resolver and the communicator. To avoid missing things when one person plays several roles, always use the **checklist in section 4** and record the timeline while handling the incident.
- **Alert channel:** Alertmanager → email + personal chat channel. No SEV4 alerts outside working hours.
- **Escalation:** for a SEV1 data exposure, notify the EM/PO (and, once there are real users, the competent authority and the users) per [data-inventory-and-retention.md §5](../05-security-privacy/data-inventory-and-retention.md#5-personal-data-breach-notification).

## 3. Communication channels

| Channel | Used for |
|---|---|
| GitHub issue labelled `incident` (template `.github/ISSUE_TEMPLATE/incident.md`) | Timeline, decisions, dashboard links |
| In-app banner (feature flag `ops.banner`) | Notifying testers of SEV1/SEV2 |
| Email to testers | Incidents affecting their data |
| GitHub Security Advisory | Security vulnerabilities (`SECURITY.md`) |

## 4. Process

1. **Record:** open an `incident` issue, assign a preliminary level, note the time of detection.
2. **Stabilise first, find the cause later:** follow the runbook; prefer rolling back, turning off flags and containing. No hot fixes on the host when a rollback is possible.
3. **Communicate:** show the banner for SEV1/SEV2; update the issue every 30 minutes.
4. **Verify recovery:** SLIs back within thresholds, smoke test passes; for data incidents run the reconciliation tool.
5. **Close:** record the recovery time, impact (people, messages, duration) and final level.
6. **Postmortem** per section 1, using [postmortem-template.md](./postmortem-template.md); corrective actions become backlog stories labelled `postmortem`.

## 5. Measurement

- Time to detect and time to restore (also a DORA metric) for each incident.
- Number of incidents by level per milestone; reported in `engineering-metrics.md`.

## Recommendations & future extensions

- A game day every milestone from M2: pick a failure mode, trigger it deliberately, run this whole process.

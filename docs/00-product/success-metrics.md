---
title: "Success metrics"
status: approved
related:
  - ./prd.md
  - ./personas-and-jtbd.md
---

# Success metrics

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Defines the north-star metric, the KPIs and how they are measured, so that Phase 1 "success" is checked with data rather than impressions. |
| **Who reads it** | EM/PO (approves metrics and thresholds); engineers (instrumentation); authors of `observability-and-slos.md` and `performance-and-chaos-plan.md`. |
| **When to update** | When a metric definition changes, when a real baseline exists, or when an `ASSUMPTION` threshold has been measured and confirmed. |

## 1. Principles

1. **Three layers of metrics for three purposes.** Product metrics answer "do users get value?"; quality metrics answer "does the system keep its promises?"; project metrics answer "did this round of work reach its goal?".
2. **Only the quality and project layers are gate conditions.** This is a portfolio project without real users at large scale, so setting thresholds for product metrics would mean inventing numbers. Product metrics are still fully defined and instrumented so that the system is ready when users arrive.
3. **Message content is never measured.** All metrics are computed from event metadata (who, when, what type), not from content.
4. **Thresholds without evidence are marked `ASSUMPTION`** and have a matching row in the measurement plan (section 6).

## 2. North-star metric

**`KPI-01`: Weekly active two-way conversations (Weekly Active Conversations, WAC).**

| | |
|---|---|
| **Definition** | Number of conversations in which, over the last 7 days, **at least 2 different members** (`member_type = user`) each sent at least 1 message. |
| **Why this one** | The value of a chat app is in the back-and-forth. Registrations or messages sent can both grow without anyone replying; WAC cannot. |
| **Why filter `member_type = user`** | So that Phase 2 can add agents without inflating the metric. |
| **What counts as sent** | Messages a person has written. System messages (`system.*`) do not count, although their events name the person who caused them as the sender with `sender_type = user`. |
| **Source** | The "message created" event from the outbox, through an analytics consumer. Query: `SELECT analytics.weekly_active_conversations()`, also for an earlier time ([data-model](../03-design/data-model.md) §2.6). |
| **Threshold** | None (principle 2). The closed beta only checks that the pipeline produces the right number. |

## 3. Product metrics

Defined and instrumented; no thresholds.

| ID | Metric | Definition | JTBD / UJ |
|---|---|---|---|
| `KPI-02` | Activation rate | Share of new accounts that send their first message within 24 hours of verifying their email | UJ-01 |
| `KPI-03` | Time to first message | Median time from email verification to the first message | UJ-01 |
| `KPI-04` | D7 retention | Share of new accounts still sending or reading messages on day 7 | JTBD-01, 02 |
| `KPI-05` | Multi-device usage rate | Share of active users with 2 or more devices within 7 days | JTBD-02 |
| `KPI-06` | Push open rate | Notification taps divided by notifications sent | JTBD-04 |
| `KPI-07` | Share of messages with attachments | Messages with an image or file divided by all messages | JTBD-05 |

**Counter-metrics** (detect when optimising the metrics above causes harm):

| ID | Metric | What it warns about |
|---|---|---|
| `KPI-08` | Pushes per user per day (p95) | Notification storms |
| `KPI-09` | Share of muted conversations | Too many or irrelevant notifications |
| `KPI-10` | Blocks and reports per 1,000 active users | Spam, harassment |
| `KPI-11` | Notification permission denial rate | Asking for permission at the wrong time |

## 4. Experience quality metrics

Conditions for gate G3. The first three rows come directly from `SLO_DEFAULTS`; the exact SLIs (measurement point, window, exclusions) will be fixed in `observability-and-slos.md`.

| ID | Metric | Threshold | Basis |
|---|---|---|---|
| `KPI-12` | Send-to-receive latency: from when the server receives the sender's message to when it is written to the connection of an online recipient, same region | p95 < 300 ms | `SLO_DEFAULTS` |
| `KPI-13` | Messages lost after ACK: messages acknowledged to the sender that cannot be read back from history | 0 | `SLO_DEFAULTS` |
| `KPI-14` | Availability of the send-message and load-history journeys | 99.9%/month | `SLO_DEFAULTS` |
| `KPI-15` | Latency of loading one history page | p95 < 500 ms | `ASSUMPTION` |
| `KPI-16` | Catch-up time after reconnecting (until the client has all missed messages, with up to 1,000 missed) | p95 < 3 seconds | `ASSUMPTION` |
| `KPI-17` | Successful sign-in rate (excluding wrong passwords) | ≥ 99.9% | `ASSUMPTION`, set equal to availability |
| `KPI-18` | Duplicate messages displayed on the client | 0 | Consequence of at-least-once + idempotent |
| `KPI-19` | Ordering errors within a conversation | 0 | Consequence of server-allocated `seq` |

Note on `KPI-12`: it is measured on the server to get a stable number; the latency users perceive (including the client's network) is also measured on the client but is not used as a threshold, because users' networks are outside our control.

## 5. Project outcome metrics

| ID | Metric | Threshold | Checked by |
|---|---|---|---|
| `KPI-20` | Gates passed in the documentation round | G0, G1, G2 | EM/PO approval |
| `KPI-21` | Definition of Done of the documentation set (section 16 of the prompt) | 12/12 items | Consistency check in step 9 |
| `KPI-22` | Meet `KPI-12`, `KPI-13`, `KPI-18`, `KPI-19` under 1,000 concurrent connections on at least 2 gateways | Pass | k6 load test |
| `KPI-23` | No acknowledged message lost when a gateway is killed, Redis restarts or the event bus is interrupted | 0 messages lost | Chaos test |
| `KPI-24` | Phase 2 readiness checklist (section 8.8 of the prompt) | Every row demonstrated | `extensibility.md` |
| `KPI-25` | DORA (deployment frequency, lead time, change failure rate, time to restore) | Collected only, no threshold | `engineering-metrics.md` (P2) |

The load level of `KPI-22` comes from `TARGET_SCALE` (1,000 concurrent connections). The load profile (messages per second, group size distribution) has no evidence yet and will be set, marked `ASSUMPTION`, in `quality-attributes.md`.

## 6. Measurement plan

| Metric | Data source | Tool | Available from milestone | Notes |
|---|---|---|---|---|
| KPI-01 → 07, 10 | Domain events from the outbox | Analytics consumer, aggregate tables in PostgreSQL | M3; `KPI-01` since M1 (STORY-0308) | The consumer is the first example of "adding an event consumer without modifying the core" |
| KPI-06, 08, 11 | Notification events and client events | As above | M3 | |
| KPI-09 | `muted_until` state | Periodic query | M3 | |
| KPI-12, 14 → 17 | Metrics and traces | OpenTelemetry, Prometheus, Grafana | M2 (basic), M4 (complete) | Stack fixed in ADR-0017 |
| KPI-13, 18, 19, 23 | Reconciliation test tool: compares messages acknowledged on test clients with the history on the server | k6 and a reconciliation script | M2 | Cannot be measured with ordinary metrics; needs active reconciliation |
| KPI-14 (external) | Synthetic probe that sends and receives a message | Periodic probe | M4 | Depends on `OQ-004` |
| KPI-22 | Load test results | k6 | M2 (first), M4 (official) | |

**Confirming the `ASSUMPTION` thresholds:** `KPI-15`, `KPI-16`, `KPI-17` are first measured in M2 on staging. If the measurements are far from the thresholds, the EM/PO decides whether to change the threshold or the design before G3.

## Recommendations & future extensions

1. **Build the message reconciliation tool in M1.** `KPI-13`, `18`, `19` are the core promise, and no off-the-shelf metric measures them; with an early reconciliation tool, every later change is verified.
2. **Phase 2:** add metrics for agents (task completion rate, cost per conversation, share of approved actions). WAC keeps its definition thanks to the `member_type` filter.
3. **With real users:** set thresholds for `KPI-01` → `KPI-04` after 4 weeks of baseline data.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-004` | Does production run 24/7 or only for demos? (defined in [prd.md](./prd.md)) | `KPI-14` is meaningful only when running continuously | **Closed at G1:** started only when needed; `KPI-14` is measured within the active window (observability-and-slos §1) | EM/PO |
| `OQ-005` | Will the closed beta have real users? (defined in [prd.md](./prd.md)) | Whether the product metrics layer has data or only the pipeline is checked | Yes, 10–30 people | EM/PO, before M4 |
| `OQ-009` | Are the thresholds of `KPI-15`, `KPI-16`, `KPI-17` acceptable as starting values? | `quality-attributes.md`, SLOs | As in the table in section 4. **G0: use the interim values**, included in `NFR-003`, `NFR-004` | EM/PO |

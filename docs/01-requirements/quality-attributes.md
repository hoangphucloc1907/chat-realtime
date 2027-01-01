---
title: "Quality requirements and quality scenarios"
status: approved
related:
  - ./srs.md
  - ../00-product/success-metrics.md
  - ../02-architecture/architecture.md
  - ../02-architecture/failure-modes.md
---

# Quality requirements and quality scenarios

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Sets the non-functional requirements (`NFR-xxx`) according to ISO/IEC 25010 and turns them into measurable quality scenarios (`QS-xxx`). They are the yardstick for choosing options in ADRs and the input for load tests, chaos tests and SLOs. |
| **Who reads it** | Engineers; the SRE and QA Lead roles in design review; authors of `observability-and-slos.md` and `performance-and-chaos-plan.md`. |
| **When to update** | When an `ASSUMPTION` number has been measured and confirmed or rejected; when an SLO changes; when a scenario is added for a new failure mode. |

**How the standards are applied:**
- **ISO/IEC 25010:2023** is used as a catalogue of characteristics so that nothing is missed (performance, reliability, security, maintainability, flexibility, compatibility, interaction capability). Each `NFR` belongs to one characteristic.
- **Quality Attribute Scenarios** (the SEI template: source, stimulus, artifact, environment, response, measure) turn each important `NFR` into a concrete test.
- Numbers without evidence are marked `ASSUMPTION`; all will be measured for the first time in M2 on staging (measurement plan in section 5).

## 1. Load model

Every number below is an `ASSUMPTION`, derived from `TARGET_SCALE` to provide a basis for calculations. Parameters are named so that other documents can refer to them.

| Parameter | Launch value | Scale-out target value | Basis |
|---|---|---|---|
| `W-MAU` | 10,000 | 1,000,000 | `TARGET_SCALE` |
| `W-DAU` | 3,000 (30% of MAU) | 300,000 | `ASSUMPTION` |
| `W-CCU` (peak concurrent connections) | 1,000 | 100,000 | `TARGET_SCALE`; scale-out value `ASSUMPTION` |
| `W-DEV` (connected devices per online person) | 1.3 | 1.5 | `ASSUMPTION` |
| `W-MSG-DAY` (messages per DAU per day) | 40 | 40 | `ASSUMPTION` |
| Messages per day | 120,000 | 12,000,000 | Derived |
| `W-PEAK` (messages/second at peak, 15% of the daily volume in 1 hour, burst factor 10) | ~50 | ~5,000 | Derived |
| `W-LOAD` (load test target, 2 times `W-PEAK`) | **100 messages/second** | — | Safety factor |
| Conversation distribution by message volume | 70% 1-1; 25% groups ≤ 20 people; 5% groups of 21–500 people | same | `ASSUMPTION` |
| `W-FANOUT` (average number of online devices receiving each message) | ~4 | ~4 | Derived from the distribution above, 30% online rate |
| `W-MEDIA` (share of messages with a file; average size after processing) | 5%; 500 KB | same | `ASSUMPTION` |
| New file storage per day | ~3 GB | ~300 GB | Derived |
| Message storage (excluding files) per year | ~45 million rows, ~25 GB including indexes | ~4.5 billion rows | Derived, 500 bytes/message including indexes |

## 2. Non-functional requirements

### 2.1. Performance efficiency

| ID | Requirement | Threshold | Basis |
|---|---|---|---|
| `NFR-001` | Send-to-receive latency: from when the API receives the send request to when the gateway writes the frame to the socket of an online receiving device, same region | p95 < 300 ms, p99 < 800 ms | `SLO_DEFAULTS` (p95); p99 `ASSUMPTION` |
| `NFR-002` | ACK latency: from when the API receives the send request to when it responds after durable storage | p95 < 150 ms | `ASSUMPTION` |
| `NFR-003` | Load one history page (≤ 50 messages) | p95 < 500 ms | `KPI-15`, `ASSUMPTION` |
| `NFR-004` | Catch-up after reconnecting, ≤ 1,000 missed messages | p95 < 3 s | `KPI-16`, `ASSUMPTION` |
| `NFR-005` | Serving capacity at launch | `W-CCU` = 1,000 connections and `W-LOAD` = 100 messages/second for 30 minutes, meeting `NFR-001` | `TARGET_SCALE` |
| `NFR-006` | Resources per connection at the gateway | ≤ 64 KiB of memory when idle | `ASSUMPTION` |
| `NFR-007` | Web client first load | Largest Contentful Paint < 2.5 s on a simulated 4G network; initial JS bundle ≤ 250 KB compressed | `ASSUMPTION`, following Core Web Vitals thresholds |

### 2.2. Reliability

| ID | Requirement | Threshold | Basis |
|---|---|---|---|
| `NFR-010` | Availability of sending, receiving, loading history and sign-in | 99.9%; measured monthly for the reference topology, and **within the active window** for the demo profile (ADR-0023) | `SLO_DEFAULTS`; G1 decision (`OQ-004`) |
| `NFR-011` | No acknowledged message is lost | Demo profile: 0 messages when a process or container fails; when the whole host is lost, RPO ≤ 1 minute. Reference topology: 0 messages even when a DB node is lost | `SLO_DEFAULTS`; G1 decision (`OQ-003`) |
| `NFR-012` | The client shows no duplicates and no ordering errors within a conversation | 0 cases | Consequence of at-least-once + idempotent and `seq` |
| `NFR-013` | Recovery objectives | Demo profile: restore from backup with RTO ≤ 30 minutes, RPO ≤ 1 minute. Reference topology: one failed node RTO ≤ 5 minutes, RPO = 0; loss of the whole region RTO ≤ 4 hours, RPO ≤ 5 minutes | `ASSUMPTION` |
| `NFR-014` | Deploys cause no interruption | 0 user-visible errors during a deploy (client retries absorb transient errors) | Prompt, section 9.1 |
| `NFR-015` | Graceful degradation: when the pub/sub layer or event bus fails, sending and loading history over REST still work; only realtime delivery is delayed | Pass | Prompt, section 10 |

### 2.3. Security

| ID | Requirement | Threshold | Basis |
|---|---|---|---|
| `NFR-020` | Meet OWASP ASVS Level 2 for applicable requirements | 100% of applicable requirements are passed or have an approved exception | Prompt, section 9.3 |
| `NFR-021` | Server-side authorization for every operation on user resources (prevents IDOR) | 100% of endpoints and frames have a negative authorization test | OWASP API Security Top 10 (API1) |
| `NFR-022` | Encryption in transit | TLS 1.2+ (1.3 preferred), HSTS, WebSocket only over `wss` | ASVS |
| `NFR-023` | Session revocation takes effect on REST and WebSocket | ≤ 5 s | `ASSUMPTION` |
| `NFR-024` | No secrets in the repo; secrets can be rotated without code changes | Secret scanning in CI finds nothing; a rotation runbook exists | Prompt, section 9.3 |
| `NFR-025` | Vulnerability fix deadlines (from the time known) | Critical 7 days, High 30 days, Medium 90 days | `ASSUMPTION` |
| `NFR-026` | Supply chain | Every image has a CycloneDX SBOM, a signature and provenance; target SLSA Build Level 2 | Prompt, section 9.3 |
| `NFR-027` | Audit log for sensitive actions (`FR-095`) | Cannot be modified/deleted through the application; kept for 1 year (`ASSUMPTION`) | Prompt, section 9.3 |

### 2.4. Privacy

ISO 25010 places most of this under security (confidentiality); it is separated here for easier tracing to `05-security-privacy/`.

| ID | Requirement | Threshold |
|---|---|---|
| `NFR-030` | Logs, traces and metrics contain no message content, passwords or tokens; users are identified in logs by ID, not email | 0 violations in weekly log sampling |
| `NFR-031` | Account deletion reaches every primary data store within ≤ 24 hours after the grace period ends, and backups within ≤ 35 days | Pass (`ASSUMPTION`) |
| `NFR-032` | Every type of personal data has a documented retention period that is enforced automatically | 100% of types in the data inventory |

### 2.5. Maintainability

| ID | Requirement | Threshold |
|---|---|---|
| `NFR-040` | Module boundaries are checked automatically: a module does not reference another module's internals or tables | Architecture tests run in CI, 0 violations |
| `NFR-041` | Adding a new message type only requires **adding** files (handler, schema, renderer), without modifying the send pipeline | Verified in `QS-015` |
| `NFR-042` | Replacing an infrastructure adapter does not change domain or application code | Verified in `QS-016` |
| `NFR-043` | Forward-only migrations that can run while the system is serving | 100% of migrations follow expand → migrate → contract |
| `NFR-044` | Testability: domain and application layers can be tested without real infrastructure; integration tests use Testcontainers | All CI tests run in ≤ 15 minutes (`ASSUMPTION`) |
| `NFR-045` | Observability: every request and frame has a trace ID end to end, client → gateway/API → DB → event bus → consumer; structured logs | Pass |

### 2.6. Flexibility (scalability, adaptability)

| ID | Requirement | Threshold |
|---|---|---|
| `NFR-050` | API, gateway and worker scale horizontally by adding instances, without changing the configuration of other instances | Verified in `QS-006` |
| `NFR-051` | There is a path to `W-MAU` 1,000,000 without a rewrite; every bottleneck has a plan and a trigger threshold | Documented in `architecture.md` section 11 and `extensibility.md` |
| `NFR-052` | Runs on VMs with containers and on Kubernetes with the same image | Pass |

### 2.7. Compatibility

| ID | Requirement | Threshold |
|---|---|---|
| `NFR-055` | Protocol and API changes are additive only within a major version; an old major version is supported for ≥ 6 months after a new version is available (`ASSUMPTION`) | Contract tests block breaking changes |
| `NFR-056` | Supported browsers: the 2 latest stable versions of Chrome, Edge, Firefox and Safari (macOS, iOS) | `ASSUMPTION` |

### 2.8. Interaction capability

| ID | Requirement | Threshold |
|---|---|---|
| `NFR-060` | The web client meets WCAG 2.2 level AA | Automated scans with 0 serious/critical errors; manual screen reader checks on the Must journeys |
| `NFR-061` | Complete vi and en interfaces; no display strings hard-coded | Automated check in CI |
| `NFR-062` | Responsive from a width of 320 px | Pass |

### 2.9. Cost

| ID | Requirement | Threshold |
|---|---|---|
| `NFR-070` | Monthly infrastructure cost of the demo profile | 0 USD (optional: one domain); G1 decision (`OQ-013`) |
| `NFR-071` | Cost per 1,000 MAU is measured and reported monthly | Pass (model in `capacity-and-cost.md`) |

## 3. Quality scenarios

Template: **Source** · **Stimulus** · **Artifact** · **Environment** · **Response** · **Measure**. Every scenario will have a measurement method in `performance-and-chaos-plan.md` (step 7).

### Performance

**QS-001. Latency under normal load** · NFR-001, NFR-002
- Source: 1,000 simulated clients · Stimulus: send a total of 100 messages/second following the conversation distribution in section 1 · Artifact: the whole system · Environment: staging configured like production, 2 gateways, 30 minutes
- Response: every message is delivered to every online device
- Measure: send-to-receive p95 < 300 ms, p99 < 800 ms; ACK p95 < 150 ms; error rate < 0.1%

**QS-002. Concurrent connections** · NFR-005, NFR-006
- Source: simulated clients · Stimulus: open and hold connections, normal heartbeat · Artifact: gateway · Environment: 2 gateways
- Response: accept and maintain the connections
- Measure: 1,000 connections meeting `QS-001`, gateway CPU < 50%. Stretch level: 10,000 connections on 2 gateways without errors (`ASSUMPTION`, to demonstrate ×10 headroom)

**QS-010. Hot conversation** · NFR-001
- Source: 500 members of one group · Stimulus: 20 messages/second into the same group for 5 minutes, together with the `QS-001` background load · Artifact: `seq` allocation, fan-out · Environment: staging
- Response: the group's messages are delivered in order; other conversations are unaffected
- Measure: send-to-receive p95 in the hot group < 500 ms (`ASSUMPTION`); p95 of other conversations still < 300 ms; no timeouts when allocating `seq`

**QS-011. Slow client** · NFR-006, NFR-015
- Source: 50 clients reading the socket very slowly · Stimulus: `QS-001` load, also with different content for every slow client · Artifact: gateway · Environment: staging
- Response: the send queue of a slow client is bounded; a client exceeding the limit is disconnected with a dedicated close code, then reconnects by itself and catches up
- Measure: the gateways together use at most **2 MiB** more memory for each slow client than when the same clients read; the p95 of normal clients does not change. (Changed by the EM/PO on 2027-01-01, **after** it was measured: until then it was 20% of the gateway memory, which is less than the queues may take on purpose. 2 MiB are the limit of the queue, 1 MiB, and as much again for the buffers before it and as a margin, `ASSUMPTION`)

### Reliability

**QS-003. Message durability during failures** · NFR-011, NFR-012
- Source: chaos test · Stimulus: (a) kill the API process right after it returns the ACK; (b) database failover while sending · Artifact: message storage · Environment: `QS-001` load
- Response: the client resends unacknowledged messages; the server deduplicates
- Measure: the reconciliation tool (`KPI-13`) reports 0 acknowledged messages lost, 0 duplicates, 0 ordering errors

**QS-004. Gateway crash** · NFR-010, NFR-012
- Source: chaos test · Stimulus: kill -9 one of the two gateways · Artifact: realtime · Environment: `QS-001` load
- Response: that gateway's clients reconnect to the remaining gateway with jittered backoff and catch up
- Measure: ≥ 99% of clients reconnect within 30 s; 0 messages lost or duplicated; the remaining gateway does not exceed 80% CPU

**QS-005. Reconnect storm** · NFR-010
- Source: chaos test · Stimulus: cut all 1,000 connections at once (load balancer restart) · Artifact: gateway, API, DB · Environment: staging
- Response: clients reconnect spread out by jitter; the catch-up API is not overloaded
- Measure: 100% reconnect within 60 s; API 5xx error rate < 1% during that time; no manual intervention needed

**QS-007. Redis/Valkey restart** · NFR-013, NFR-015
- Source: chaos test · Stimulus: restart the Redis/Valkey node · Artifact: pub/sub, registry, event bus · Environment: `QS-001` load
- Response: sending over REST is still acknowledged; the gateway detects the lost stream and asks clients to resync
- Measure: realtime delivery recovers within ≤ 60 s after Redis/Valkey is back; 0 acknowledged messages lost

**QS-008. Database failover** · NFR-013
- Source: provider or chaos test · Stimulus: the primary fails · Artifact: PostgreSQL · Environment: production
- Response: switch to the standby; the application reconnects
- Measure: RTO ≤ 5 minutes; RPO = 0 for acknowledged messages (`ASSUMPTION`, applies only to the reference topology with a synchronous replica)
- **Demo profile variant (QS-008b):** delete the PostgreSQL volume and restore from WAL-G; measure RTO ≤ 30 minutes, RPO ≤ 1 minute, and the reconciliation tool identifies exactly the messages lost within the RPO window

**QS-009. Deploy with draining** · NFR-014
- Source: CD pipeline · Stimulus: deploy a new version of every role · Artifact: the whole system · Environment: `QS-001` load
- Response: the old gateway stops accepting new connections and tells clients to reconnect, spread evenly over the draining window
- Measure: 0 user-visible errors (measured by the "failed" message state on simulated clients); new connections per second do not exceed 3 times the baseline

**QS-018. Event bus interruption** · NFR-015
- Source: chaos test · Stimulus: the event bus accepts nothing for 15 minutes · Artifact: outbox, consumers · Environment: `QS-001` load
- Response: the outbox accumulates and sending still works; an outbox backlog alert fires
- Measure: alert within ≤ 5 minutes; 0 events lost; the backlog drains within ≤ 15 minutes after recovery

**QS-019. Multi-device synchronisation** · FR-071
- Source: a user with 2 online devices · Stimulus: reading on device A · Artifact: receipts · Environment: `QS-001` load
- Measure: device B updates its unread count within ≤ 2 s (p95)

**QS-020. Notification storm** · FR-081, BR-020
- Source: a group of 500 people, 400 of them offline · Stimulus: 20 messages/second for 5 minutes · Artifact: Notification
- Response: pushes are grouped by conversation
- Measure: each offline person receives ≤ 1 push every 10 s for this group; the push queue is never more than 60 s behind

**QS-021. Migration on a large table** · NFR-043
- Source: CD pipeline · Stimulus: a migration adding a column and an index to a `messages` table with 50 million rows · Environment: staging with generated data, `QS-001` load
- Measure: no lock is held for more than 1 s (`ASSUMPTION`); send-to-receive p95 stays < 300 ms while it runs

### Scalability

**QS-006. Add a gateway** · NFR-050
- Source: operator · Stimulus: add a gateway instance while running · Artifact: realtime · Environment: production
- Response: the load balancer sends new connections to the new instance; messages are delivered correctly between instances
- Measure: ≤ 5 minutes from the command to accepting connections; no configuration change on other instances

### Security

**QS-012. Unauthorized access attempt (IDOR)** · NFR-021
- Source: a signed-in user with bad intent · Stimulus: calls APIs and sends frames with other people's conversation, message and file IDs · Artifact: every endpoint · Environment: production
- Response: refused with `404`; a security log entry is written
- Measure: 0 data exposed in automated negative authorization tests; an alert when a user is refused > 20 times in 5 minutes (`ASSUMPTION`)

**QS-013. Stolen token** · NFR-020
- Source: an attacker holding the victim's refresh token · Stimulus: uses the token after the victim has refreshed · Artifact: Identity
- Response: reuse of a rotated token is detected, the whole session chain is revoked, and an audit entry is written
- Measure: 100% of reuse cases detected in tests

**QS-014. Session revocation** · NFR-023, FR-008
- Source: user · Stimulus: signs a device out remotely · Artifact: Identity, gateway
- Measure: that device receives `401` on REST and its WebSocket is closed within ≤ 5 s

### Modifiability

**QS-015. Add a message type** · NFR-041
- Source: engineer · Stimulus: add a "poll" message type · Artifact: source code · Environment: development time
- Response: add a handler, a JSON Schema and a client renderer; register in the type registry
- Measure: 0 lines changed in the send pipeline, storage and fan-out; old clients show the fallback (`FR-049`); ≤ 2 working days (`ASSUMPTION`)

**QS-016. Replace the event bus** · NFR-042
- Source: engineer · Stimulus: move the event bus to NATS JetStream · Artifact: source code, configuration
- Response: add a new adapter, change the configuration
- Measure: 0 changes in domain/application; the port's contract tests pass with the new adapter; ≤ 5 working days (`ASSUMPTION`)

### Interaction capability

**QS-017. Screen reader user** · NFR-060
- Source: a visually impaired user with NVDA or VoiceOver · Stimulus: opens a conversation, reads new messages and sends messages using only the keyboard · Artifact: web client
- Response: new messages are announced through a polite `aria-live` region without interrupting; every control works with the keyboard
- Measure: automated scans with 0 serious/critical errors; the manual checklist passes for `UJ-01`, `UJ-02`

### Cost

**QS-022. Cost at launch level** · NFR-070
- Source: invoices and the quota dashboards of the free services · Stimulus: a month with demo windows and load tests · Measure: infrastructure cost 0 USD; backup storage and traffic below 80% of the free quotas (checked monthly)

## 4. NFR ↔ QS mapping

| NFR | QS |
|---|---|
| NFR-001, 002 | QS-001, QS-010 |
| NFR-003, 004 | QS-004, QS-005 (measured alongside) |
| NFR-005, 006 | QS-002, QS-011 |
| NFR-010 | QS-004, QS-005 |
| NFR-011, 012 | QS-003, QS-004 |
| NFR-013 | QS-007, QS-008 |
| NFR-014 | QS-009 |
| NFR-015 | QS-007, QS-011, QS-018 |
| NFR-021 | QS-012 |
| NFR-020, 023 | QS-013, QS-014 |
| NFR-041, 042 | QS-015, QS-016 |
| NFR-043 | QS-021 |
| NFR-050 | QS-006 |
| NFR-060 | QS-017 |
| NFR-070 | QS-022 |

NFRs without their own QS (`NFR-007`, `022`, `024`–`027`, `030`–`032`, `040`, `044`, `045`, `051`, `052`, `055`, `056`, `061`, `062`, `071`) are verified by automated CI checks or checklists at G3; the detailed mapping is in `test-strategy.md`.

## 5. Plan for confirming the `ASSUMPTION` numbers

| Group | First measured | Method | If they deviate |
|---|---|---|---|
| Load model (section 1) | Closed beta (if any, `OQ-005`) | Analytics consumer | Update section 1, rerun the load test |
| NFR-002, 003, 004, 006 | M2, staging | k6, gateway metrics | The EM/PO chooses to change the threshold or the design before G3 |
| QS-002 stretch, QS-010 | M2 and M4 | k6 | Record the measured limit in `capacity-and-cost.md` |
| NFR-013, QS-008 | M4 | Failover and restore drill | Update `backup-and-disaster-recovery.md` |
| NFR-025, 027, 031 | G3 | Policy review | Adjust the policy |

## Recommendations & future extensions

1. **Run `QS-001` and `QS-004` as early as possible (end of M2)** instead of waiting for M4: these two scenarios verify most of the architecture decisions on fan-out and catch-up.
2. **Turn `QS-015` into a real test in M1:** add a small message type (e.g. `system.member_added`) by following the extension process exactly, to prove `NFR-041` with code and not only with documentation. Done in STORY-0309 with the types that were added anyway ([extensibility §4.1](../02-architecture/extensibility.md)).
3. **At larger scale:** add scenarios for multi-region (cross-region latency, region failover) and for groups > 500 members.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-003` | Managed Postgres with a synchronous replica or not? | Scope of `NFR-011`, `QS-008` | **Closed at G1:** single-node demo profile (ADR-0023) | EM/PO |
| `OQ-013` | Monthly infrastructure budget? | `NFR-070` | **Closed at G1:** close to 0, free options preferred | EM/PO |

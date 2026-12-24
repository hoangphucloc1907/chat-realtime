---
title: "ADR-0017: Observability stack: OpenTelemetry with self-hosted Prometheus, Loki, Tempo and Grafana"
status: approved
adr_status: accepted
related:
  - ../01-requirements/quality-attributes.md
  - ./ADR-0019-hosting-platform.md
---

# ADR-0017: Observability stack: OpenTelemetry with self-hosted Prometheus, Loki, Tempo and Grafana

## Purpose & audience

Fixes how metrics, logs and traces are collected and stored. Audience: engineers, SRE. SLI, dashboard and alert details are in `observability-and-slos.md` (step 7).

## Context

- `NFR-045`: traces across client → gateway/API → DB → event bus → consumer; structured logs with a correlation ID.
- `NFR-030`: no message content or tokens in telemetry.
- Minimal budget (`CON-004`); personal data and cross-border transfer (`CON-006`).

## Decision drivers

1. Vendor neutrality at the instrumentation layer.
2. Low and predictable cost.
3. Telemetry (containing user IDs) does not leave the region unnecessarily.
4. Operable by one engineer.

## Options

**A. OpenTelemetry + self-hosted Grafana stack** (Prometheus, Loki, Tempo, Grafana, Alertmanager) on a separate VM.
**B. OpenTelemetry + Grafana Cloud** (free tier or usage-based).
**C. An all-in-one commercial service** (Datadog, New Relic) with its own agent.
**D. Self-hosted Elastic stack.**

## Comparison

| Criterion | A. Self-hosted LGTM | B. Grafana Cloud | C. Datadog/New Relic | D. Elastic |
|---|---|---|---|---|
| Operational complexity | Medium (one VM, Docker Compose) | Low | Low | High (Elasticsearch needs a lot of memory) |
| Performance | Sufficient at launch scale | Good | Good | Good |
| Scalability | Limited by one VM; can move to B at once because both use OTel | Good | Good | Good |
| Cost | One small VM (`ASSUMPTION`) | Free within quotas, then by usage | High, per host and volume | High (memory) |
| Risk | The observability system goes down with an incident; needs external monitoring | Data leaves the country; quotas exceeded | Cost is hard to control | Heavy to operate |
| Lock-in | Low | Low (OTel, PromQL) | High (agent, dashboards) | Medium |
| Maturity | High | High | High | High |
| Hiring difficulty | Easy | Easy | Easy | Medium |

## Decision

Choose **A**, instrumented with OpenTelemetry .NET and OpenTelemetry JS (web).

- Application → **OpenTelemetry Collector** (OTLP) → Prometheus (metrics), Loki (logs), Tempo (traces); Grafana for viewing; Alertmanager for sending alerts (email, personal chat channel).
- **Trace propagation:** W3C Trace Context over HTTP; for WebSocket, `traceparent` is in the frame envelope; for events, in the CloudEvents `traceparent` extension (following the CloudEvents Distributed Tracing extension).
- **Logs:** structured JSON with the fields `trace_id`, `span_id`, `user_id` (ID, not email), `conversation_id`; the Collector filters forbidden fields (content, tokens, the `ticket` parameter) as a second line of defence.
- **Trace sampling:** 100% of errors and slow requests (tail sampling in the Collector), 10% of the rest (`ASSUMPTION`).
- **Retention:** metrics 30 days, logs 14 days, traces 7 days (`ASSUMPTION`; compare with `data-inventory-and-retention.md`).
- **External monitoring:** an external synthetic probe (a free or low-cost uptime service) checks sign-in and message send/receive, to detect when the observability VM itself is down.
- Local and demo profile (ADR-0023, G1 decision): the all-in-one image `grafana/otel-lgtm` in the same Docker Compose, with no separate VM. The `obs` VM belongs only to the reference topology.

## Consequences

- Positive: predictable cost; telemetry in the same region; moving to B only changes the Collector's destination.
- Negative: one more VM to operate and whose configuration must be backed up; limited capacity.
- Follow-up: dashboards and alerts as code (provisioning) in the repo.

## Conditions for revisiting

- Time spent operating the observability stack > 2 hours/week, or log volume > 50 GB/month (`ASSUMPTION`): move to B (after assessing cross-border data transfer).

## Recommendations & future extensions

- Add continuous profiling (Pyroscope) when optimising gateway performance.
- Phase 2: metrics for agent token cost and budgets per conversation.

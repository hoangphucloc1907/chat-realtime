---
title: "Observability and SLOs"
status: approved
related:
  - ../04-decisions/ADR-0017-observability-stack.md
  - ../01-requirements/quality-attributes.md
  - ./runbooks.md
  - ../00-product/success-metrics.md
---

# Observability and SLOs

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The SLIs/SLOs of each main journey, the error budget policy, the metric catalogue, structured logs, end-to-end traces WebSocket → service → DB → event bus, dashboards, and alerts tied to runbooks. |
| **Who reads it** | Engineers, demo operators; the person doing the PRR at G3. |
| **When to update** | When adding an SLI, metric or alert; after every postmortem. |

## 1. SLO measurement window

Per the G1 decision (ADR-0023), the environment does not run 24/7. SLOs are measured within the **active window**: from when `scripts/demo up` writes the `window_start` label until `scripts/demo down` (metric `demo_window_active = 1`). Every SLO query is multiplied by this condition. The reference topology uses the usual 30-day sliding window.

In addition, each load test round is a "verification window" with the same SLIs; its results go into the PRR report.

## 2. SLIs and SLOs by journey

| ID | Journey | SLI (exact definition) | SLO | Source |
|---|---|---|---|---|
| `SLO-01` | Sending messages | Share of `POST …/messages` returning `2xx` or a `4xx` other than `429`, out of all requests (excluding legitimately rate-limited requests) | 99.9% | Metric `http_server_request_duration` of the api role |
| `SLO-02` | Sending messages: ACK latency | Share of successful send requests taking < 150 ms | 95% (`NFR-002`) | As above |
| `SLO-03` | Receiving messages: send-to-receive latency | Share of `message.new` frames with (time the gateway writes to the socket − time the API receives the request) < 300 ms | 95% (`NFR-001`) | Histogram `chat_delivery_latency_seconds` (the gateway reads `received_at` from the stream entry) |
| `SLO-04` | Receiving messages: coverage | Share of messages successfully fanned out (with a `fanout:done` mark) within 5 s | 99.9% | Counters of api and fanout-repair |
| `SLO-05` | Loading history | Share of `GET …/messages` that succeed and take < 500 ms | 99% (`NFR-003`) | HTTP metrics |
| `SLO-06` | Sign-in | Share of `POST /v1/auth/login` without 5xx errors | 99.9% (`KPI-17`) | HTTP metrics |
| `SLO-07` | Realtime connection | Share of WebSocket openings (with a valid ticket) that receive `hello_ok` within 2 s | 99.5% | Gateway metrics |
| `SLO-08` | Durability | Number of acknowledged messages the reconciliation tool cannot find | 0 (`NFR-011`) | Reconciliation tool in load/chaos tests |

External measurement: a synthetic probe (k6 running periodically while the demo is on) signs in, sends and receives a message through two gateways every minute; its result is a supplementary SLI for `SLO-01`, `03`, `06`.

## 3. Error budget policy

| State (within the window considered) | Action |
|---|---|
| > 50% of the budget left | Normal development |
| 0–50% left | Prioritise reliability stories in the next sprint; do not enable new feature flags for everyone |
| Budget exhausted | Stop feature releases (fixes and reliability only) until the `SLO` is met again in a verification window; write a postmortem |
| `SLO-08` violated (messages lost) | Always SEV1; stop all releases until the root cause is known |

## 4. Metrics

Conventions: follow the OpenTelemetry semantic conventions; prefix `chat_` for own metrics; labels contain no high-cardinality IDs (no `user_id` or `conversation_id` in labels).

| Group | Metric | Type | Role |
|---|---|---|---|
| HTTP | `http.server.request.duration` (route, method, status) | histogram | api |
| Sending | `chat_send_total` (result), `chat_seq_lock_wait_seconds` | counter, histogram | api |
| Fan-out | `chat_fanout_xadd_total` (gateway count bucket), `chat_fanout_member_lists_total` (`source`: `cache` or `database`), `chat_fanout_duration_seconds`, `chat_after_persist_failed_total` (hook, reason), `chat_fanout_repair_total` (result: `not_needed`, `delivered`, `superseded`, `gone`) | counter, histogram | api, worker |
| Files | `chat_media_uploads_total` (`result`: `requested`, `refused`, `uploaded`, `rejected`) | counter | api |
| Files | `chat_media_processing_seconds` (`result`: `ready`, `decode_failed`, `too_many_pixels`, `infected`); many `decode_failed` can mean that the image processor cannot run | histogram | worker |
| Files | `chat_media_unattached_deleted_total` (files that belonged to nothing after 24 h) | counter | worker |
| Delivery | `chat_delivery_latency_seconds`, `chat_frames_sent_total` (type) | histogram, counter | gateway |
| Connections | `chat_ws_connections` (gauge), `chat_ws_connect_total` (result: `ok`, `invalid_ticket`, `session_ended`, `origin_not_allowed`, `unsupported_version`, `unavailable`), `chat_ws_close_total` (code), `chat_ws_frames_refused_total` (frames above the rate limit) | gauge, counter | gateway |
| Backpressure | `chat_ws_send_queue_depth` (frames that wait for one client, measured whenever one is added), `chat_ws_slow_consumer_total` (connections closed because the queue was full, also when the client could not see `4008`) | histogram, counter | gateway |
| Streams | `chat_gateway_stream_lag_seconds`, `chat_gateway_resync_total` (reason) | gauge, counter | gateway |
| Outbox | `chat_outbox_unpublished`, `chat_outbox_oldest_age_seconds`, `chat_outbox_published_total`, `chat_outbox_replayed_total` (published again after a takeover, ADR-0027), `chat_outbox_publish_duration_seconds`, `chat_outbox_confirm_duration_seconds` | gauge, counter, histogram | worker |
| Consumers | `chat_consumer_lag` (group; too high for a while after the relay has deleted a batch that did not fit into a full Valkey: `XINFO GROUPS` then shows an empty `lag`, and the length of the stream is reported until the group has read everything; never 0 while events wait), `chat_consumer_errors_total`, `chat_consumer_lost_total` (stream, group: events that were deleted after 7 days although the group had not confirmed them, ADR-0032; `chat_consumer_lag` falls when that happens), `chat_dlq_size` | gauge, counter | worker |
| Receipts | `chat_receipts_apply_lag_seconds` (from the report until it is stored and told), `chat_receipts_batch_size` | histogram | worker |
| Presence | `chat_presence_publishes_total` (somebody came online or went offline), `chat_presence_subscriptions` (people that somebody at this gateway has on screen), `chat_presence_frames_total` (compare with `chat_frames_sent_total`, which does not contain them: ADR-0011, conditions for revisiting) | counter, gauge | gateway |
| Push | `chat_push_sent_total` (requests to push services; result: `sent`, `gone`, `unauthorized`, `rate_limited`, `rejected`, `failed`, `not_allowed`), `chat_push_coalesced_total` (messages that share the notification of another one), `chat_push_queue_delay_seconds` (how long after its time somebody was looked at, without the waiting of `BR-020`; `QS-020`), `chat_push_circuit_open` (service: an entry of `Push__AllowedHosts`; 1 while nothing is sent there) | counter, histogram, gauge | worker |
| Auth | `chat_auth_register_total` (result: `created`, `existing`, `invalid`, `rate_limited`), `chat_auth_verify_email_total` (result: `completed`, `invalid`, `invalid_link`, `rate_limited`, `password_rejected`, `username_taken`, `unavailable`), `chat_auth_login_total` (result: `succeeded`, `failed`, `invalid`, `rate_limited`, `busy`), `chat_auth_password_total` (action: `forgot`, `reset`, `change`; result: `accepted` (only `forgot`), `completed`, `invalid`, `invalid_link`, `wrong_password`, `password_rejected`, `rate_limited`, `unavailable`), `chat_auth_refresh_reuse_total` (sessions ended because of a replaced refresh token), `chat_account_profile_total` (result: `accepted`, `invalid`, `rate_limited`), `chat_account_username_total` (result: `changed`, `unchanged`, `invalid`, `rate_limited`, `taken`, `too_early`), `chat_realtime_tickets_total` (result: `issued`, `session_ended`, `rate_limited`, `unavailable`), `chat_authz_denied_total` (resource) | counter | api |
| Emails | `chat_emails_sent_total` (kind: `verification`, `registration_repeated`, `password_reset`, `password_changed`) | counter | worker |
| Rate limits | `chat_ratelimit_rejected_total` (scope), `chat_ratelimit_fallback_total` (decided without Valkey) | counter | api, gateway |
| Unknown request fields (api-guidelines §1) | `chat_api_unknown_fields_total` (route) | counter | api |
| Runtime | .NET runtime metrics (GC, thread pool, memory), PostgreSQL exporter, Valkey exporter, node exporter | | everywhere |
| Demo | `demo_window_active` | gauge | script |

## 5. Structured logs

- JSON to stdout, and the same records over OTLP to the Collector, which stores them in Loki. OTLP records carry no `request_id`; use `trace_id`.
- Mandatory fields: `timestamp`, `level`, `message`, `service.name` (role), `service.version`, `trace_id`, `span_id`, `request_id`; when available: `user_id`, `session_id`, `conversation_id`, `gateway_id`, `connection_id`, `event_id`, `attachment_id`.
- **Forbidden** (`NFR-030`): message content, `fallback`, original file names, emails, passwords, tokens, tickets, cookies, presigned keys. Enforced in two layers: (1) `ChatCore.Platform` drops every structured value whose name is not on its allowlist (`LogFields`), on stdout and over OTLP, and leaves it as a placeholder in the message text of our own logs; (2) the Collector removes attributes matching the forbidden list.
- Levels: `Information` for important business events, `Warning` for self-recovering errors, `Error` for errors that need a person's attention; no per-frame logging.
- **Correlation ID:** the W3C `trace_id` is the only correlation ID; error responses contain `trace_id` (Problem Details).

## 6. End-to-end traces

```mermaid
flowchart LR
    C["Client (OTel JS)<br/>span: send_message"] -- "traceparent (HTTP header)" --> A["api span: POST /messages"]
    A --> DB["span: PostgreSQL tx"]
    A -- "traceparent in the stream entry" --> G["gateway span: deliver"]
    G -- "traceparent in the frame envelope" --> C2["Receiving client (optional span)"]
    A -- "traceparent in outbox → CloudEvents" --> W["worker span: consumer"]
    W --> P["span: Web Push"]
```

- HTTP: automatic W3C Trace Context (ASP.NET Core, HttpClient).
- Outbox: `traceparent` is stored in `outbox_events`; the relay puts it in the CloudEvents `traceparent` extension; consumers create a child span (a link rather than a direct parent when processing in batches).
- Gateway streams: the `XADD` entry carries `traceparent`; the gateway creates a `deliver` span and puts `traceparent` in the envelope.
- Sampling: tail sampling at the Collector: keep 100% of error and slow (> 300 ms) traces, 10% of the rest (ADR-0017). **From STORY-1201 on;** until then 100% of all traces is kept, because the traffic is small and the `otel-lgtm` image has no such rule configured.

## 7. Dashboards

Dashboards are code (provisioning JSON in the repo).

| Dashboard | Contents |
|---|---|
| **SLO overview** | 8 SLOs, burn rate, budget left in the window |
| **Sending and delivery** | Send rate, ACK p50/p95/p99, row lock waits, send-to-receive p95, fan-out, repair |
| **Gateway** | Connections, new connections/second, close codes, send queues, slow consumers, stream lag, resync |
| **Events and workers** | Outbox backlog, age, lag per consumer group, DLQ, receipt lag, push |
| **Data** | PostgreSQL (connections, slow queries, locks, table sizes), Valkey (memory, commands/second, stream lengths) |
| **Security** | Failed sign-ins, refresh token reuse, authorization denials, rate limits |
| **Load test** | k6 metrics overlaid on system metrics over time |

## 8. Alerts

Alerts are **symptom-based** (SLO burn rate), plus some cause-based alerts for failure modes with S ≥ 4. Every alert has a runbook. Channel: Alertmanager → email (and a personal chat channel if configured). Enabled only within the active window.

| Alert | Condition | Level | Runbook |
|---|---|---|---|
| `SendAvailabilityBurn` | `SLO-01` burn rate > 14.4× over 5 minutes and 1 hour (multi-window) | SEV2 | [RB-02](./runbooks.md#rb-02-send-errors) |
| `DeliveryLatencyBurn` | `SLO-03` burn rate > 6× over 30 minutes | SEV3 | [RB-01](./runbooks.md#rb-01-high-delivery-latency) |
| `ReconnectStorm` | New connections/second > 3× the 1-hour average for 2 minutes | SEV3 | [RB-03](./runbooks.md#rb-03-reconnect-storm) |
| `GatewaySaturation` | Connections > 90% of the limit or slow consumers > 10/minute | SEV3 | [RB-04](./runbooks.md#rb-04-gateway-saturation-slow-clients-connection-limits) |
| `OutboxBacklog` | Oldest event age > 60 s for 5 minutes | SEV3 | [RB-05](./runbooks.md#rb-05-outbox-backlog-consumer-errors) |
| `ConsumerBacklog` | `chat_consumer_lag` of a group > 1,000 for 15 minutes, or `chat_dlq_size` growing (measured on 2027-01-01 at 100 messages/second: `fanout-repair` about 500, because it waits 5 s on purpose, the others below 10 most of the time; `analytics` up to 329, and thousands when the host is busy with other work) | SEV4 | [RB-05](./runbooks.md#rb-05-outbox-backlog-consumer-errors) |
| `RedisUnavailable` | Redis/Valkey health check failing for 1 minute | SEV2 | [RB-06](./runbooks.md#rb-06-redisvalkey-unavailable) |
| `PostgresUnavailable` | DB health check failing for 1 minute | SEV1 | [RB-07](./runbooks.md#rb-07-postgresql-unavailable-and-restore-from-backup) |
| `ReceiptsLag` | `chat_receipts_apply_lag_seconds` > 10 s for 5 minutes (`RV-016`) | SEV4 | [RB-08](./runbooks.md#rb-08-receipts-and-read-sync-lag) |
| `PushFailures` | Push error rate excluding 404/410 > 20% for 15 minutes | SEV4 | [RB-09](./runbooks.md#rb-09-web-push-failures-or-notification-storms) |
| `HostResources` | Disk > 80%, memory > 90%, or Valkey above 70% of its `maxmemory` (`ASSUMPTION`, ADR-0032; the limit comes with STORY-0316) | SEV3 | [RB-10](./runbooks.md#rb-10-host-resources-disk-memory) |
| `RefreshTokenReuse` or `AuthzDeniedSpike` | Refresh token reuse; > 20 authorization denials/5 minutes from one user | SEV2 | [RB-12](./runbooks.md#rb-12-security-incident) |
| `MigrationLockWait` | Lock wait > 1 s on the `messages` table during a migration | SEV3 | [RB-14](./runbooks.md#rb-14-migration-waiting-for-a-lock-or-locking-a-table) |
| `BackupStale` | Latest base backup > 26 hours old or WAL archiving failing | SEV3 | [RB-07](./runbooks.md#rb-07-postgresql-unavailable-and-restore-from-backup) |

## Recommendations & future extensions

- RUM (client-side measurement) for user-perceived latency, sent to the Collector through a rate-limited OTLP/HTTP endpoint.
- Phase 2: SLOs for an agent's time to first token and cost per conversation.

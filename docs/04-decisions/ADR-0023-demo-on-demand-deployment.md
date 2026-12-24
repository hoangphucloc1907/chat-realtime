---
title: "ADR-0023: On-demand demo deployment profile at near-zero cost"
status: approved
adr_status: accepted
related:
  - ./ADR-0019-hosting-platform.md
  - ./ADR-0006-message-storage.md
  - ./ADR-0017-observability-stack.md
  - ./ADR-0020-cicd-release-strategy.md
  - ../06-operations/environments-and-config.md
---

# ADR-0023: On-demand demo deployment profile at near-zero cost

> **Partly superseded by [ADR-0024](./ADR-0024-self-hosted-data-services.md):** Garage, PostgreSQL 18 and Valkey 9.1 instead of MinIO, PostgreSQL 17 and Valkey 8. The rest stays in force.

## Purpose & audience

Records how the system **actually runs** in Phase 1 after the EM/PO's G1 decision: a near-zero budget, started only when needed for a demo or testing. Audience: engineers, SRE. Revisit when there are real users or 24/7 operation is needed.

## Context

- G1 decisions (2026-11-17): `OQ-003`, `OQ-013`: "there is not much budget; deploy as optimally as possible, the freer the better". `OQ-004`: "this is only a demo for learning; it is turned on when needed, not 24/7".
- ADR-0019 chose a topology of 2 VMs + managed data services. That topology remains the **reference design** for real production (demonstrating design ability), but it has a monthly cost and is unnecessary without real users.
- The difficult decisions must still be verifiable: multiple gateways, draining, reconnect storms, outbox, chaos tests (`QS-001`–`QS-021`).

## Decision drivers

1. Monthly infrastructure cost of 0 (optional: one domain).
2. The same image and the same 12-Factor configuration as the reference topology (parity), so that there are not "two architectures".
3. Starts and stops within minutes, without losing demo data between runs.
4. Can run several instances of each role to verify distributed behaviour.

## Options

**A. One machine with Docker (a personal machine or any other) + Docker Compose + Cloudflare Tunnel** for public HTTPS during demos.
**B. A cloud's always-free VM** (e.g. Oracle Cloud Always Free, ARM VM) + Docker Compose.
**C. A combination of managed free tiers** (serverless PostgreSQL, serverless Redis, object storage, container PaaS).
**D. An hourly billed VPS**, created for a demo and deleted afterwards.

## Comparison

| Criterion | A. Personal machine + Tunnel | B. Cloud free VM | C. Combined managed free tiers | D. Hourly VPS |
|---|---|---|---|---|
| Operational complexity | Low: `docker compose up` | Low–medium | High: many accounts, many different limits | Low |
| Performance | Depends on the machine; enough for 1,000 connections in local tests | Multi-core ARM, sufficient (`ASSUMPTION`) | Cold starts, services that sleep when idle; limits on WebSocket connections and Redis commands | Good |
| Scalability | One machine | One machine | By quota | Choose the machine size |
| Cost | 0 (domain optional) | 0; a card is needed to register | 0 within quotas, charged beyond them | A few USD for the hours used (`ASSUMPTION`) |
| Risk | Online only while the machine is on; TLS terminates at Cloudflare's edge | The provider may reclaim idle VMs; machines are hard to get in busy regions | Free tier quotas and terms change; the architecture is bent to fit the services (no parity) | Forgetting to delete the VPS costs money |
| Lock-in | Low (the Tunnel can be replaced by a reverse proxy with a public IP) | Low | High | Low |
| Maturity | High | High | Medium | High |
| Hiring difficulty | Easy | Easy | Medium | Easy |

## Decision

Choose **A as the default**, **B as an option** when an always-available demo address is needed, and **D as the paid fallback**. **C** is rejected because it breaks parity: the architecture would be bent to fit each service's limits, which goes against the goals of learning and demonstrating the architecture.

**Demo topology (one host, Docker Compose, profile `demo`):**

| Container | Instances | Role |
|---|---|---|
| `traefik` | 1 | Local reverse proxy, path-based routing, blue-green and draining as in ADR-0020 |
| `api` | 2 | Role `api` |
| `gateway` | 2 | Role `gateway`; always ≥ 2 to verify the cross-gateway path |
| `worker` | 1 (raised to 2 to test the standby relay) | Role `worker` |
| `postgres` | 1 | PostgreSQL 17, `fsync = on`, `synchronous_commit = on`, WAL archived with WAL-G |
| `valkey` | 1 | Valkey 8 with AOF (`appendfsync everysec`) to keep streams across restarts |
| `objectstore` | 1 | Self-hosted S3-compatible: MinIO or equivalent software (Garage, SeaweedFS). The distribution of MinIO's community edition changed in 2025 and must be checked again in M0 (`OQ-020`) |
| `mailpit` | 1 | Receives all emails (verification, password reset); no real emails are sent |
| `lgtm` | 1 | All-in-one `grafana/otel-lgtm` (ADR-0017) |
| `cloudflared` | 1 (public demos only) | Cloudflare Tunnel, provides public HTTPS without opening ports |

**Routing:** one hostname for the application, routed by path (`/` SPA, `/v1` API, `/rt/v1` WebSocket) to avoid CORS and cross-site cookies; a separate hostname for files (presigned URLs to object storage), keeping the ADR-0012 principle of "user content on a separate domain". Every public URL is configuration (`PUBLIC_*_URL`), so the reference topology uses subdomains without code changes.

**Not public:** Grafana, Mailpit, the MinIO console, PostgreSQL and Valkey only listen on the host's `localhost`.

**Durability and backup in the demo profile:**
- Process crash: no acknowledged messages are lost (`fsync`, `synchronous_commit`).
- Loss of the whole host: RPO ≤ 1 minute, because WAL-G pushes WAL (`archive_timeout = 60s`) and a daily base backup to object storage outside the host. Default target: a free bucket within its quota (e.g. Cloudflare R2; check the quota when deciding, `ASSUMPTION`), or an external drive when running on a personal machine.
- "0 messages lost when a DB node is lost" (`NFR-011`) is **only achieved in the reference topology**; the demo profile states its real RPO.

**SLO:** calculated only within the **active window** (from when the environment is declared "up" until it is shut down), see `observability-and-slos.md`.

**Load testing:** run k6 on the same local network as the host, **not through the Tunnel** (to avoid the edge service's limits and terms of use).

**Start/stop:** `scripts/demo up` (pull the signed image by version, migrate, start, smoke test) and `scripts/demo down` (stop with draining, keep the data volumes).

**Specific security point:** Cloudflare Tunnel terminates TLS at the edge, so Cloudflare handles the traffic in decrypted form. This is accepted for demos with test data and invited testers, and is recorded in the threat model and DPIA. The admin path `/v1/admin` can be further protected with Cloudflare Access (the free plan limits the number of users, `ASSUMPTION`).

## Consequences

- Positive: infrastructure cost of 0; still runs 2 APIs, 2 gateways, outbox, draining and chaos tests; the same image as the reference topology.
- Negative: no HA at the data tier; the demo is only reachable while the host is on; 99.9% availability has no meaning outside the active window.
- Follow-up: `compose.yaml` with the profiles `local` and `demo`; `demo up/down` scripts; start/stop runbook; check the quotas of the free services used for backups.

## Conditions for revisiting

- Real users outside the test group, or 24/7 operation is needed: move to the ADR-0019 topology.
- The local load test cannot reach `QS-002` because of the machine's limits: rent an hourly VPS (D) for the test round.
- The free quotas or terms of the services in use change.

## Recommendations & future extensions

- Record a scripted demo video (sending through two gateways, killing one gateway, deploying with draining) so that reviewers can watch it while the environment is off.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-020` | Which self-hosted object storage software (MinIO or Garage/SeaweedFS), after checking current distribution and licensing | `ObjectStorage` adapter, presigned POST | **Closed on 2026-12-25** by [ADR-0024](./ADR-0024-self-hosted-data-services.md): Garage, with SeaweedFS as the fallback | Principal Engineer, M0 |
| `OQ-021` | A custom domain (a few USD/year) or a free temporary Cloudflare Quick Tunnel hostname (changes on every start, no guarantees) for public demos? | Web Push (subscriptions are tied to the origin), sharing demo links | A custom domain if a stable link is wanted; Quick Tunnel for quick demos | EM/PO, before M3 |

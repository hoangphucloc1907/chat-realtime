---
title: "Capacity and cost"
status: approved
related:
  - ../01-requirements/quality-attributes.md
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
  - ../04-decisions/ADR-0019-hosting-platform.md
  - ../07-quality/performance-and-chaos-plan.md
---

# Capacity and cost

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Estimates the resources needed for the load model, the cost model per 1,000 MAU for the demo profile and the reference topology, budget alerts, and optimisation points as scale grows. |
| **Who reads it** | EM/PO (cost); engineers (machine sizes, limits). |
| **When to update** | After each load test round (replace `ASSUMPTION` with measurements); when providers or prices change. |

> Numbers marked "measured" come from the [load test of 2027-01-01](../07-quality/reports/2027-01-01-m2-load.md): one notebook with an AMD Ryzen 7 PRO 7840HS, everything on it, also the generator. Every other number in this document is an `ASSUMPTION` until measured at M2/M4. The prices in section 4 are **common reference levels**, not quotes; check them with the specific provider before use.

## 1. Demand from the load model

The model is in [quality-attributes.md §1](../01-requirements/quality-attributes.md#1-load-model).

| Quantity | Launch level (10,000 MAU) | Notes |
|---|---|---|
| Concurrent WebSocket connections | 1,000 | `W-CCU` |
| Peak messages/second (load test) | 100 | `W-LOAD` |
| Delivered frames/second | 471 (measured, only messages) | 100 × `W-FANOUT` would be 400; with the group of `QS-010` 4,460 |
| PostgreSQL transactions/second | 2,300 (measured; the estimate was 150) | Most of them from the consumers, each of which commits for every event |
| Redis/Valkey commands/second | 8,300 (measured; the estimate was 1,500) | Fan-out, registry, rate limits, heartbeat; 19,200 with the group of `QS-010` |
| DB growth/year | ~31 GB, calculated: 120,000 messages a day, 700 bytes each (measured, 120 characters, with indexes) | Messages + indexes. In addition 1,775 bytes for each message of the last days: outbox and what consumers have handled |
| Event stream in Valkey | ~145 MB, calculated: 24 hours, 1,212 bytes for each message (measured) | ADR-0032. Up to 7 days, ~1 GB (calculated), while a consumer stands still: the limit in section 2 is then reached after about 3 days |
| File growth/day | ~3 GB | `W-MEDIA` |

## 2. Demo profile: host size

Measured with 1,000 connections and 100 messages/second for 30 minutes. One core is one thread of that processor; those of a small server are slower.

| Service | CPU, mean (highest), in cores | Memory, highest | Memory limit (`ASSUMPTION`) |
|---|---|---|---|
| `postgres` | 0.63 (1.77) | 494 MiB | 1.5 GB |
| `valkey` | 0.35 (1.36) | 375 MiB, growing with the event stream | 512 MB (`maxmemory` in `deploy/valkey/valkey.conf`). It counts the data; while the append-only file is rewritten the process needs more, and there is no limit for the container. Load tests use 2 GB |
| `api` ×2 | 1.08 (1.54) | 2 × 137 MiB | 2 × 384 MB |
| `gateway` ×2 | 0.58 (2.14) | 427 MiB together; 106 to 122 KiB for each idle connection | 2 × 384 MB |
| `worker` | 1.10 (2.59) | 173 MiB | 384 MB |
| `traefik` | 0.29 (0.50) | 251 MiB | 600 MB with `objectstore` and `mailpit`, which were not measured |
| `lgtm` | 0.38 (3.73) | 3.6 GiB | 1.5 GB: it used more without a limit |
| **Total** | **4.4** | **5.5 GiB** | **~6 GB** |

Minimum host: **4 vCPU, 8 GB RAM, 60 GB SSD** (`ASSUMPTION`). The measurement needed 4.4 cores of a fast notebook at the full load of the test, which is twice the daily peak; so 4 vCPU are tight for the test itself. A modern personal computer or a free 4-core/24 GB ARM VM (if obtainable) both qualify. k6 with 1,000 connections runs on another machine in the same network, or on the same machine if CPU is to spare.

**Scaling limit of the demo profile:** one host; the stretch target of 10,000 connections (`QS-002`) may need an hourly VPS for that test round (ADR-0023 option D).

## 3. Demo profile cost

| Item | Cost/month | Notes |
|---|---|---|
| Host | 0 | Personal computer or free VM |
| Cloudflare Tunnel | 0 | |
| Backup destination | 0 within the free quota | Check the quota monthly |
| GitHub Actions, GHCR | 0 | Public repo; private repos have a free minutes quota |
| Domain (optional, `OQ-021`) | ~1 USD/month equivalent | `ASSUMPTION` |
| Hourly VPS for large load test rounds (optional) | A few USD per round | Delete right after the test |
| **Cost per 1,000 MAU** | **≈ 0** | Independent of the number of users within the demo's scope |

**Budget alerts:** the zero cost depends on free quotas, so what needs alerting is **quota usage**: backup size and traffic at the off-host destination > 80% → alert (`QS-022`); an hourly VPS still running after > 24 hours → reminder to delete it.

## 4. Reference topology cost model

Formula: `Monthly cost = Σ (component unit price) + file volume × storage unit price + outbound traffic × egress unit price`.

| Component (ADR-0019) | Quantity | Reference unit price/month (`ASSUMPTION`) |
|---|---|---|
| Application VM 2 vCPU/4 GB | 2 | 20–25 USD per VM |
| Observability VM 2 vCPU/4 GB | 1 | 20–25 USD |
| Managed PostgreSQL with a standby | 1 | 60–120 USD (more with a synchronous standby) |
| Managed Valkey/Redis with a replica | 1 | 30–60 USD |
| Managed load balancer | 1 | 10–15 USD |
| Object storage | ~90 GB in the first month, growing | 0.015–0.025 USD/GB |
| **Total at 10,000 MAU** | | **~170–275 USD/month** |
| **Per 1,000 MAU** | | **~17–28 USD** |

Fixed costs dominate at this scale; the cost per 1,000 MAU falls sharply as MAU grows because the same infrastructure can serve more (×10 headroom in connections).

## 5. Optimisation points as scale grows

| Threshold | Optimisation |
|---|---|
| Files > 1 TB | Lifecycle rules moving old files to a cheaper storage class; WebP/AVIF image compression; CDN in front of `media` |
| File egress growing | CDN; keep thumbnails small; load the original image only when the user opens it |
| DB > 200 GB | Partition `messages`; split off cold tables; read replica for history |
| Expensive telemetry | Lower the trace sampling ratio; shorten log retention |
| Many small VMs | Move to managed Kubernetes with autoscaling (ADR-0019) |

## Recommendations & future extensions

- Measure section 2 again on the host of the demo (M4), also with files.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-013` | Budget | Section 3 | **Closed at G1:** near zero | EM/PO |

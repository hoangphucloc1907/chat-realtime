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

> Every number in this document is an `ASSUMPTION` until measured at M2/M4. The prices in section 4 are **common reference levels**, not quotes; check them with the specific provider before use.

## 1. Demand from the load model

The model is in [quality-attributes.md §1](../01-requirements/quality-attributes.md#1-load-model).

| Quantity | Launch level (10,000 MAU) | Notes |
|---|---|---|
| Concurrent WebSocket connections | 1,000 | `W-CCU` |
| Peak messages/second (load test) | 100 | `W-LOAD` |
| Delivered frames/second | ~400 | 100 × `W-FANOUT` |
| PostgreSQL write transactions/second | ~150 | Messages + receipts (batched) + outbox |
| Redis/Valkey commands/second | ~1,500 | Fan-out, registry, rate limits, heartbeat |
| DB growth/year | ~25 GB | Messages + indexes |
| File growth/day | ~3 GB | `W-MEDIA` |

## 2. Demo profile: host size

| Service | CPU (estimated during a load test) | Memory limit |
|---|---|---|
| `postgres` | 1 vCPU | 1.5 GB |
| `valkey` | 0.3 vCPU | 512 MB |
| `api` ×2 | 0.8 vCPU | 2 × 384 MB |
| `gateway` ×2 | 0.5 vCPU | 2 × 384 MB (1,000 connections × 64 KiB ≈ 64 MB) |
| `worker` | 0.3 vCPU | 384 MB |
| `objectstore`, `traefik`, `mailpit` | 0.3 vCPU | 600 MB |
| `lgtm` | 0.5 vCPU | 1.5 GB |
| **Total** | **~4 vCPU** | **~6 GB** |

Minimum host: **4 vCPU, 8 GB RAM, 60 GB SSD** (`ASSUMPTION`). A modern personal computer or a free 4-core/24 GB ARM VM (if obtainable) both qualify. k6 with 1,000 connections runs on another machine in the same network, or on the same machine if CPU is to spare.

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

- After the M2 load test: replace section 2 with measurements (CPU/memory per 1,000 connections, per 100 messages/second).

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-013` | Budget | Section 3 | **Closed at G1:** near zero | EM/PO |

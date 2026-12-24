---
title: "ADR-0019: Hosting platform: container VMs with Docker Compose, managed data services"
status: approved
adr_status: accepted
related:
  - ./ADR-0002-modular-monolith.md
  - ./ADR-0006-message-storage.md
  - ./ADR-0020-cicd-release-strategy.md
  - ../02-architecture/architecture.md
---

# ADR-0019: Hosting platform: container VMs with Docker Compose, managed data services

> **G1 note (2026-11-17):** this ADR is accepted as the **reference topology for real production**. By the G1 decision on budget and on-demand operation (`OQ-003`, `OQ-004`, `OQ-013`), Phase 1 actually runs on the demo profile in [ADR-0023](./ADR-0023-demo-on-demand-deployment.md), with the same image and configuration. The conditions for moving to this topology are in ADR-0023.

## Purpose & audience

Fixes where and how the system runs on staging and production. Audience: engineers, SRE. Cost details are in `capacity-and-cost.md` (step 7).

## Context

- `HOSTING`: container VMs/VPS; designed to be ready for a move to Kubernetes (`NFR-052`).
- `CON-004` minimal budget; `CON-005` one region in Vietnam or Singapore; `CON-001` one engineer.
- Availability 99.9% (`NFR-010`): at least 2 application nodes are needed for uninterrupted deploys and maintenance.
- The gateway needs draining during deploys (ADR-0020).

## Decision drivers

1. Operable by one engineer.
2. Low cost.
3. No single point of failure at the application tier.
4. Moving to Kubernetes does not change the image or application configuration.

## Options

**A. VMs + Docker Compose** (2 application VMs), managed load balancer, managed PostgreSQL/Valkey/object storage.
**B. Self-hosted lightweight Kubernetes** (k3s on 3 VMs).
**C. Managed Kubernetes** (DOKS, EKS, GKE...).
**D. Container PaaS** (Fly.io, Render, Railway, Cloud Run).

## Comparison

| Criterion | A. VMs + Compose | B. Self-hosted k3s | C. Managed K8s | D. PaaS |
|---|---|---|---|---|
| Operational complexity | Low–medium; in-house deploy scripts per role | High | Medium | Low |
| Performance | Good | Good | Good | Good; some platforms limit WebSocket connection lifetime |
| Scalability | Adding VMs by hand | Good | Best | Good |
| Cost | Lowest | Low (VMs) but needs 3 nodes | Medium (control plane fee by provider, nodes) | Medium; hard to predict as it grows |
| Risk | In-house deploy scripts; not self-healing like K8s | Operating the control plane and etcd | Low | Limited control over draining, VN/SG region and internal network |
| Lock-in | Low | Low | Low | High |
| Maturity | High | High | High | High |
| Hiring difficulty | Easy | Medium | Medium | Easy |

## Decision

Choose **A**, with a structure ready for C.

**Production topology (launch level):**

| Component | Deployment |
|---|---|
| Static SPA | Object storage + CDN |
| Load balancer | Managed, terminates TLS, `api.<domain>` → role `api`, `rt.<domain>` → role `gateway` (least-connections), idle timeout ≥ 120 s, health checks per role |
| `app-1`, `app-2` | Each VM runs `api` ×1, `gateway` ×1, `worker` ×1 with Docker Compose (`ASSUMPTION`: 2 vCPU, 4 GB RAM per VM). In front of the containers is a **local Traefik reverse proxy** (Docker provider, discovers containers through labels, supports WebSocket); the managed load balancer only points to Traefik's port on each VM. This way, replacing containers during a deploy (blue-green, draining) happens inside the VM without changing the load balancer configuration (added after comment `RV-012`) |
| PostgreSQL | Managed, primary + standby (`OQ-003`), PITR |
| Redis/Valkey | Managed, with a replica and automatic failover |
| Object storage | The same provider's S3-compatible service, buckets `uploads`, `media`, `exports`, `backups` |
| Observability | VM `obs` (ADR-0017) |
| Image registry | GitHub Container Registry |

**Staging:** 1 VM running `api` ×1, `gateway` ×2 (so that the path across two gateways is always tested), `worker` ×1; single-node PostgreSQL and Valkey; configured like production through environment variables.

**Ready for Kubernetes:** stateless image, 12-Factor configuration, `/health/live` and `/health/ready` endpoints per role, `SIGTERM` handling with draining, logs to stdout. Each role maps to a Deployment when migrating.

**Provider:** not chosen yet (`OQ-016`). Criteria: a Singapore or Vietnam region; managed PostgreSQL with a standby (synchronous replica preferred), managed Valkey/Redis, object storage with POST policy support, a managed load balancer with WebSocket support; cost within `OQ-013`.

## Consequences

- Positive: cheap, simple, sufficient HA at the application tier; managed services take care of data backup and failover.
- Negative: in-house deploy and draining scripts per role; scaling is a manual operation.
- Follow-up: idempotent deploy scripts, infrastructure configuration as code (Terraform/OpenTofu if the provider supports it).

## Conditions for revisiting

- More than 4 application VMs are needed, or manual deploy/scaling work > 1 hour/week: move to C.
- Multi-region.

## Recommendations & future extensions

- .NET Aspire can be used for the local development environment (dashboard, starting dependencies), independently of how production is deployed.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-016` | Which cloud provider and region (Singapore or Vietnam)? | Cost, latency, cross-border data transfer, `OQ-003` | **Deferred at G1:** only needed when moving to the reference topology; the demo profile's host is chosen in M0 (STORY-0010) | EM/PO |
| `OQ-004` | Does production run 24/7 or only for demos? (defined in the PRD) | Cost, meaning of the SLO | **Closed at G1:** started only when needed, per ADR-0023 | EM/PO |

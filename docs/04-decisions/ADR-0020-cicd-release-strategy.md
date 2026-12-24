---
title: "ADR-0020: CI/CD and release strategy: build once, rolling with draining for the gateway, blue-green for the API"
status: approved
adr_status: accepted
related:
  - ./ADR-0019-hosting-platform.md
  - ./ADR-0021-secrets-management.md
  - ../02-architecture/failure-modes.md
---

# ADR-0020: CI/CD and release strategy

## Purpose & audience

Fixes the pipeline, the per-role deploy strategy, WebSocket draining and rollback. Audience: engineers, SRE. Stage details and quality gates are in `ci-cd-and-release.md` (step 7).

## Context

- Prompt section 9.1: trunk-based; build once and deploy to several environments; migrations in the pipeline; progressive delivery; WebSocket draining; code and migration rollback.
- `NFR-014`, `QS-009`: deploys cause no user-visible errors and no reconnect storm.
- `RELEASE_CADENCE`: continuously to staging, weekly to production.
- 2-VM topology (ADR-0019).

## Decision drivers

1. No reconnect storm when deploying the gateway.
2. Fast code rollback (≤ 5 minutes).
3. Migrations do not lock large tables and can be rolled back by deploying the old code.
4. Simple with Docker Compose on 2 VMs.

## Options

**A. Rolling by VM** for every role.
**B. Blue-green for every role.**
**C. Percentage canary** (part of the traffic goes to the new version).
**D. Combined by role:** blue-green for `api`, rolling with draining for `gateway`, rolling for `worker`; canary through feature flags for features.

## Comparison

| Criterion | A. Rolling | B. Blue-green | C. Traffic canary | D. Combined by role |
|---|---|---|---|---|
| Operational complexity | Low | Medium; a blue-green gateway still has to move connections | High; needs weighted traffic splitting | Medium |
| Performance (during a deploy) | Capacity drops by 50% during the deploy | No drop | No drop | No drop for the API; temporary drop for the gateway |
| Scalability | Good | Twice the resources during a deploy | Good | Good |
| Cost | Low | Temporarily double | Low | Low |
| Risk | Slow rollback | Moves all gateway connections at once → storm if not spread out | Complex with 2 nodes | Low |
| Lock-in | None | None | Depends on LB features | None |
| Maturity | High | High | High | High |
| Hiring difficulty | Easy | Easy | Medium | Easy |

## Decision

Choose **D**.

**Pipeline (GitHub Actions):**

| Stage | Contents | Blocks when |
|---|---|---|
| PR | Build, lint, unit + integration tests (Testcontainers), architecture tests, contract tests, breaking contract diff, SAST (CodeQL), dependency scan, secret scan (gitleaks), client tests | Any error |
| Merge to `main` | Build the image once, tagged by commit SHA; CycloneDX SBOM (syft); image scan (Trivy); image signature and provenance with keyless cosign (Sigstore) | Critical/High vulnerability without an exception |
| Staging | Migration → automatic deploy → smoke test → e2e (Playwright) → short nightly load test | Smoke/e2e failure |
| Production | Weekly, manual approval (GitHub Environments); the same image digest that passed staging; signature verified before deploying | No approval; invalid signature |

**Per-role deploy on production:**
- **Migrations** run first, following expand → migrate → contract: the expand step is compatible with the old code; the contract step only runs in a later release, once no old code remains. Indexes are created with `CREATE INDEX CONCURRENTLY`; a short `lock_timeout` (e.g. 2 s) makes a migration fail instead of blocking the system. Backfill in small batches.
- **`api`, blue-green within each VM** (through the local Traefik, ADR-0019; revised after comment `RV-012`): start the new `api` container (new colour) next to the old one and wait for `/health/ready`; Traefik starts routing to the new container; change the old container's label so that Traefik stops routing to it, but **keep the old container running for 10 minutes** so that it can be restored instantly by changing the label back. Do `app-1` and then `app-2`.
- **`gateway`, rolling with draining, one VM at a time:** start the new gateway on the VM, and Traefik starts sending new connections to it; send `SIGTERM` to the old gateway. The old gateway: (1) reports not ready on `/health/ready` and stops accepting connections; (2) sends a `reconnect` frame to each connection with a time spread randomly over a 60 s window (`ASSUMPTION`); (3) after the window, closes the remaining connections with code `1012` (Service Restart); (4) exits. On `reconnect`, the client opens the new connection **before** closing the old one, so no events are lost (ADR-0005: events are still in the stream; catch-up by `seq` if needed).
- **`worker`, rolling:** stop taking new work, finish the current work (≤ 30 s), exit; the consumer group redelivers unacknowledged entries.
- **New features:** turned on gradually with feature flags (port `FeatureFlags`), by user list or percentage: this is the canary at feature level.

**Rollback:**
- Code: redeploy the previous digest (within the first 10 minutes, API rollback is just a Traefik label change back to the old container; after that it is an ordinary deploy).
- Migrations: the schema is not rolled back; because every migration is a backward-compatible expand, deploying the old code is enough. The contract step only runs when going back is certainly not needed.

**Versions:** SemVer for production releases, Conventional Commits, a CHANGELOG in Keep a Changelog format generated automatically.

## Consequences

- Positive: no reconnect storm; instant API rollback; a supply chain with SBOM and signatures (`NFR-026`).
- Negative: in-house per-role deploy scripts for Docker Compose; a gateway deploy takes a few minutes per VM.
- Follow-up: the client handles the `reconnect` frame; `QS-009` tested on staging.

## Conditions for revisiting

- Moving to Kubernetes: draining uses `preStop` + `terminationGracePeriodSeconds`; blue-green through a Service selector or Argo Rollouts.
- Production deploys take > 30 minutes or fail > 15% of the time (DORA change failure rate).

## Recommendations & future extensions

- Automatic rollback when the SLO burn rate exceeds a threshold within 15 minutes of a deploy.

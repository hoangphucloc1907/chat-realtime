---
title: "Engineering metrics (DORA)"
status: approved
related:
  - ../06-operations/ci-cd-and-release.md
  - ../06-operations/incident-response.md
  - ../00-product/success-metrics.md
---

# Engineering metrics (DORA)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Defines the 4 DORA metrics plus a few secondary ones and how to collect them, to measure delivery performance (`KPI-25`). Collection only, no thresholds. |
| **Who reads it** | Engineers; the EM/PO in retros. |
| **When to update** | When the pipeline or the definition of a deploy changes. |

## 1. Definitions in the project's context

| Metric | Definition in this project | Data source |
|---|---|---|
| Deployment frequency | Number of successful deploys to the demo environment (by version) per week | GitHub Deployments API (environment `demo`) or the `scripts/demo up` log |
| Lead time for changes | Time from a PR's first commit until that commit runs on the demo | GitHub API: PR commits + deployment |
| Change failure rate | Share of deploys leading to a rollback, a hotfix or a SEV1–SEV3 incident | Deployments + issues labelled `incident`/`rollback` |
| Time to restore service | Time from detection to recovery of an incident | `incident` issues (time fields) |

Because the demo environment does not run continuously, deployment frequency reflects the release cadence rather than deployment capability; note this when presenting it.

## 2. Secondary metrics

| Metric | Why | Source |
|---|---|---|
| PR CI duration (p50, p95) | `NFR-044` ≤ 15 minutes | GitHub Actions API |
| Velocity (ideal days/sprint) | Updating the roadmap | Backlog |
| Share of stories exceeding their estimate by > 50% | `RISK-001`, `RISK-002` | Backlog |
| Number of quarantined flaky tests | Health of the test suite | Label `quarantine` |

## 3. Collection

A weekly GitHub Actions workflow (`metrics.yml`) calls the GitHub API, computes the metrics, writes `docs/08-delivery/metrics/YYYY-Www.json` and updates the summary table in this file. No external service is needed.

## Recommendations & future extensions

- Show trends on a Grafana dashboard with a plugin that reads JSON from the repo, when needed.

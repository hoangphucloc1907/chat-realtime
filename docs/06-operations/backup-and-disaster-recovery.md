---
title: "Backup and disaster recovery"
status: approved
related:
  - ./runbooks.md
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
  - ../04-decisions/ADR-0022-data-retention-deletion.md
  - ../01-requirements/quality-attributes.md
---

# Backup and disaster recovery

## Purpose & audience

| | |
|---|---|
| **What this document covers** | What is backed up, how, for how long, the RPO/RTO of each scenario, and the restore drill schedule. |
| **Who reads it** | Operators; the person doing the PRR. |
| **When to update** | When changing a data store or backup tool, or after each drill. |

## 1. Targets

| Profile | RPO | RTO | Basis |
|---|---|---|---|
| Demo (ADR-0023) | ≤ 1 minute (loss of the whole host) | ≤ 30 minutes | `NFR-013`, G1 decision |
| Reference (ADR-0019) | 0 on loss of one node; ≤ 5 minutes on loss of the region | ≤ 5 minutes; ≤ 4 hours | `NFR-013` |

## 2. What needs backing up

| Store | Backed up? | How | Reason |
|---|---|---|---|
| PostgreSQL | **Yes** | WAL-G: daily base backup + continuous WAL archiving (`archive_timeout = 60s`), client-side encryption (libsodium) before pushing | Source of truth |
| PostgreSQL (logical) | Yes | Weekly `pg_dump` to a compressed, encrypted file | Independent of WAL-G; selective restore |
| Object storage (user files) | Yes | Daily `rclone sync` to an off-host destination, keeping versions for 35 days | Cannot be rebuilt |
| Redis/Valkey | **No** | AOF only to survive restarts | Can be rebuilt from PostgreSQL (architecture §4) |
| Telemetry (LGTM) | No | — | Short-lived operational data |
| Configuration, dashboards, alerts | Yes (in Git) | Code | Infrastructure as code |
| Secrets | Yes (GitHub Environments) | The operator's encrypted offline copy | Recovery if GitHub access is lost |

**Off-host destination:** a free-tier bucket (e.g. Cloudflare R2) or an external drive when running on a personal computer. Free quotas must be checked monthly (`QS-022`); above 80%, shorten the retention or compress harder.

## 3. Retention

| Type | Kept |
|---|---|
| Base backups + WAL | 35 days (PITR within 35 days) |
| Weekly `pg_dump` | 5 copies |
| File copies | 35 days of versions |

After expiry → deleted data (accounts, recalled messages) disappears from the backups (`NFR-031`, ADR-0022).

## 4. DR scenarios

| Scenario | Detection | Recovery | RPO/RTO (demo) |
|---|---|---|---|
| PostgreSQL container dead, volume intact | Health check | Restart (RB-07 A) | 0 / minutes |
| PostgreSQL volume corrupted | Logs, health check | PITR from WAL-G (RB-07 B) + increment `data_epoch` + replay data deletions | ≤ 1 minute / ≤ 30 minutes |
| Operator error (data deleted by mistake) | Reports, checks | PITR to just before the error into a temporary DB; copy the needed data back | Varies / ≤ 2 hours |
| Whole host lost (personal computer broken, VM reclaimed) | — | New host: install Docker, restore secrets, `scripts/demo restore` (PITR + `rclone` files) | ≤ 1 minute / ≤ 2 hours (including building the host) |
| Valkey loses its data | Health check | Start empty; clients resync (RB-06) | 0 acknowledged messages |
| Backup destination lost | `BackupStale` | Choose a new destination, push a base backup immediately | — |

## 5. Drills

| Drill | Frequency | Successful when |
|---|---|---|
| PITR into a temporary environment (QS-008b) | Monthly while the project is under development; mandatory before G3 | The restore works, the reconciliation tool identifies exactly the messages in the RPO interval, RTO ≤ 30 minutes |
| Whole host lost (build from scratch) | Once before G3 | The demo runs again in ≤ 2 hours |
| Restore one user file | Once before G3 | The file can be downloaded |

Drill results are recorded in this document's appendix (date, actual time, issues).

## Recommendations & future extensions

- Reference topology: PITR of the managed service + a logical copy in another region; quarterly failover drills.

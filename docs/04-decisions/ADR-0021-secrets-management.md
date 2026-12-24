---
title: "ADR-0021: Secrets management: GitHub Environments for CI/CD, read-only secret files on the VM, rotation with kid"
status: approved
adr_status: accepted
related:
  - ./ADR-0013-authentication-sessions.md
  - ./ADR-0020-cicd-release-strategy.md
---

# ADR-0021: Secrets management

## Purpose & audience

Fixes where secrets are stored, how they reach the application and how they are rotated. Audience: engineers, Security Engineer.

## Context

- Prompt section 9.3: no secrets in the repo; key rotation; least privilege.
- Secrets include: DB and Redis/Valkey connection strings; object storage keys; JWT signing keys; Web Push VAPID keys; email service keys; cloud provider API keys.
- One engineer; minimal budget; VMs + Docker Compose.

## Decision drivers

1. No plaintext secrets in the repo or image.
2. Rotation without code changes.
3. Low cost and operations.
4. A record of who changed a secret and when.

## Options

**A. GitHub Environments secrets** → the pipeline writes secret files to the VM at deploy time (a directory readable only by root, mounted into containers as files).
**B. SOPS + age**, with encrypted secret files in the infrastructure repo.
**C. Self-hosted HashiCorp Vault / OpenBao.**
**D. The cloud provider's secret manager** (if available).

## Comparison

| Criterion | A. GitHub Environments | B. SOPS + age | C. Vault/OpenBao | D. Cloud secret manager |
|---|---|---|---|---|
| Operational complexity | Low | Low | High (unseal, HA, backup) | Low |
| Performance | No effect | No effect | Adds a startup dependency | Adds a startup dependency |
| Scalability | Enough for a few dozen secrets | Good | Very good, dynamic secrets | Good |
| Cost | 0 | 0 | VM + operations | Low, per secret |
| Risk | Secrets are on the VM's disk (reduced by file permissions) | A leaked age key exposes every secret; still secrets in the repo in encrypted form, against the spirit of the requirement | Operating mistakes can lock the whole system | Depends on a provider not yet chosen |
| Lock-in | Low (GitHub) | None | None | High |
| Maturity | High | High | High | High |
| Hiring difficulty | Easy | Easy | Medium | Easy |

## Decision

Choose **A**, with an interface for reading secrets in the application that is abstract enough to move to D or C.

1. Secrets are stored in the GitHub Environments `staging` and `production`; production requires an approver.
2. At deploy time, the pipeline writes secrets as files in `/etc/chat-core/secrets/` on the VM (mode `0400`, owned by the user running the containers), mounted read-only into the containers; the application reads them through a file-based configuration provider (key-per-file). Secrets are not passed through environment variables, to avoid exposure through `docker inspect` and process dumps.
3. Each environment and each role has its own least-privilege credentials (e.g. the `gateway` role has no DB credentials; the file processing worker can only read `uploads` and write `media`).
4. **Rotation:**

| Secret | Interval | How to rotate without interruption |
|---|---|---|
| JWT signing key | 90 days | Add the new key (new `kid`) to the verification set → switch signing to the new key → remove the old key after 1 token lifetime |
| DB and Redis/Valkey passwords | 180 days or when a leak is suspected | Create a second user/password → deploy → delete the old one |
| Object storage and email keys | 180 days | Create a new key → deploy → revoke the old key |
| VAPID key | Only when leaked | Changing the key invalidates every push subscription; clients resubscribe when the app is opened |

All intervals are `ASSUMPTION`; the rotation runbook comes in step 7.

5. Secret scanning (gitleaks) in pre-commit and CI; a detected secret is treated as leaked and rotated.

## Consequences

- Positive: no cost; GitHub's audit log for secret changes; least privilege per role.
- Negative: secrets are on the VM's disk; GitHub is a trusted party.
- Follow-up: rotation runbook; file permission checks in the deploy script.

## Conditions for revisiting

- Moving to Kubernetes: use the External Secrets Operator with the cloud's secret manager.
- Dynamic secrets are needed (per-session DB credentials): Vault/OpenBao.

## Recommendations & future extensions

- Phase 2: LLM provider API keys use the same mechanism, with budgets and usage alerts.

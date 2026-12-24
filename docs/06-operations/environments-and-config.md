---
title: "Environments and configuration"
status: approved
related:
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
  - ../04-decisions/ADR-0019-hosting-platform.md
  - ../04-decisions/ADR-0021-secrets-management.md
  - ./ci-cd-and-release.md
---

# Environments and configuration

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Defines the environments, the degree of parity between them, the configuration variable catalogue (12-Factor), secrets and feature flags. |
| **Who reads it** | Engineers; demo operators. |
| **When to update** | When adding a configuration variable, secret or flag, or changing an environment. Every new variable must have a row in section 3 in the same PR. |

## 1. Environments

Per the G1 decision (ADR-0023), there is no production running 24/7. "Demo" is both staging and the showcase; the reference topology (ADR-0019) is a design only.

| Environment | Purpose | Runs where | Data | Images | On when |
|---|---|---|---|---|---|
| `local` | Development | The engineer's machine, Docker Compose profile `local`; the .NET application can run outside the container for debugging | Fake seed | Built locally | While coding |
| `ci` | Automated tests | GitHub Actions; Testcontainers | Generated in tests | Built in the job | Every PR, every merge |
| `demo` | Staging + showcase + load/chaos tests | One host (personal computer or free VM), Compose profile `demo` | Invited testers; generated data for load tests | Signed images from GHCR, by digest | During demos and tests |
| `reference-production` | Reference design | Not run in Phase 1 | — | Same images | When there are real users (ADR-0023) |

**Parity:** `demo` uses the **same images** (digest) as the build that passed CI, the same Compose file as `local` (different profile), and the same PostgreSQL 17, Valkey 8 and Traefik; the only differences are environment variables and secrets. This is how 12-Factor "dev/prod parity" is applied within the budget.

## 2. Compose topology

| Service | `local` | `demo` | Notes |
|---|---|---|---|
| `traefik` | 1 | 1 | Port 8080 (local), 443 through the Tunnel (demo) |
| `api` | 1 | 2 (`api-blue`/`api-green` during a deploy) | |
| `gateway` | 2 | 2 | Always ≥ 2 |
| `worker` | 1 | 1 (2 when testing the standby relay) | |
| `postgres` | 1 | 1 + WAL-G | Durable volume |
| `valkey` | 1 | 1, AOF | Durable volume |
| `objectstore` | 1 | 1 | `OQ-020` |
| `mailpit` | 1 | 1 | UI on `localhost` only |
| `lgtm` | 1 | 1 | Grafana on `localhost` only |
| `toxiproxy` | optional | optional (chaos tests) | |
| `cloudflared` | — | during a public demo | |
| `k6` | — | runs outside Compose, same local network | Not through the Tunnel |

## 3. Configuration variables

Names follow the .NET convention (`Section__Key`). Secrets have no default values.

| Variable | Role | `local` example | `demo` example | Notes |
|---|---|---|---|---|
| `APP_ROLE` | all | `api` / `gateway` / `worker` | same as left | ADR-0002 |
| `ASPNETCORE_ENVIRONMENT` | all | `Development` | `Demo` | Detailed error pages only in `Development` |
| `Public__AppUrl` | api | `http://localhost:8080` | `https://{demo-host}` | Links in emails, CORS |
| `Public__RealtimeUrl` | api | `ws://localhost:8080/rt/v1` | `wss://{demo-host}/rt/v1` | Returned with the ticket |
| `Public__FilesUrl` | api | `http://localhost:9000` | `https://{files-host}` | Separate file domain (ADR-0012) |
| `Database__ConnectionString` | api, worker | secret file | secret file | The gateway does not have it |
| `Redis__Configuration` | all | `valkey:6379` + password from a secret | same as left | |
| `ObjectStorage__Endpoint`, `__Region`, `__Buckets__*` | api, worker | `http://objectstore:9000` | same as left | |
| `Auth__Issuer`, `Auth__Audience` | api, gateway | `chat-core-local` | `chat-core-demo` | |
| `Auth__AccessTokenMinutes` | api | `5` | `5` | ADR-0013 |
| `Gateway__Id` | gateway | generated at startup | same as left | ADR-0005 §8 |
| `Gateway__MaxConnections` | gateway | `5000` | `20000` | |
| `Gateway__SendQueueFrames`, `__SendQueueBytes` | gateway | `1000`, `1048576` | same as left | Backpressure |
| `Gateway__DrainSeconds` | gateway | `10` | `60` | ADR-0020 |
| `Gateway__AllowedOrigins` | gateway | `http://localhost:8080` | `https://{demo-host}` | TH-13 |
| `Push__AllowedHosts` | api, worker | default list | same as left | INV-40 |
| `Push__VapidSubject` | worker | the project's `mailto:` | same as left | |
| `Email__Provider` | api, worker | `smtp` (Mailpit) | `smtp` (Mailpit) | |
| `RateLimits__*` | api, gateway | relaxed | per `BR-025` | |
| `Otel__Endpoint` | all | `http://lgtm:4317` | same as left | ADR-0017 |
| `Otel__TraceSampleRatio` | all | `1.0` | `0.1` (errors and slow traces always kept) | |
| `Features__*` | all | see section 5 | see section 5 | |

## 4. Secrets

Per ADR-0021: GitHub Environment `demo` → files in `/etc/chat-core/secrets/` (mode `0400`) → mounted read-only into the containers (key-per-file). In `local`, fake secrets live in `.secrets/` (in `.gitignore`), generated by `scripts/dev-secrets`.

| Secret | Receiving role | Rotation |
|---|---|---|
| `db_app_password`, `db_migrator_password` | api, worker / migration pipeline | 180 days |
| `redis_password` | all roles | 180 days |
| `objectstore_access_key`, `objectstore_secret_key` | api, worker | 180 days |
| `jwt_signing_keys` (private JWKS, multiple `kid`) | api (signs), api + gateway (verify with the public key) | 90 days |
| `vapid_private_key` | worker | When leaked |
| `totp_encryption_key`, `cursor_hmac_key` | api | 180 days (the old key is kept for decryption) |
| `walg_libsodium_key`, `backup_bucket_credentials` | postgres (WAL-G) | 180 days |
| `cloudflared_token` | cloudflared | When leaked |

## 5. Feature flags

Port `FeatureFlags`, internal configuration adapter (Microsoft.FeatureManagement). Every new feature has a flag (prompt §8.7); flags are removed from the code after being stably enabled for 2 releases.

| Flag | `demo` default | Effect |
|---|---|---|
| `messages.edit`, `messages.recall`, `messages.reactions`, `messages.reply` | on when done | FR-045–048 |
| `conversations.message_requests` | off until M3 | FR-031 |
| `presence.typing` | on | FR-064 |
| `search.messages` | off | FR-100 (Could) |
| `members.non_user` | **off** (on in tests only) | Bots/agents (extensibility §2.5) |
| `media.malware_scan` | off | `OQ-015` |
| `push.preview_default` | on | BR-020 |

## Recommendations & future extensions

- Startup check: a missing mandatory variable → the process stops with a clear message (fail fast).
- Generate the section 3 table automatically from `Options` classes with description attributes, to avoid documentation drift.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-020` | Object storage software (defined in ADR-0023) | `objectstore` service | MinIO or Garage | Principal Engineer, M0 |
| `OQ-021` | Own domain or Quick Tunnel (defined in ADR-0023) | `Public__*Url` | Own domain if a stable link is wanted | EM/PO, before M3 |

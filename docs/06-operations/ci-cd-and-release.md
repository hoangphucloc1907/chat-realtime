---
title: "CI/CD and release"
status: approved
related:
  - ../04-decisions/ADR-0020-cicd-release-strategy.md
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
  - ../03-design/data-model.md
  - ./environments-and-config.md
---

# CI/CD and release

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Details of the pipeline, quality gates, branching strategy, versioning, release process, deployment by role (blue-green, draining), and code and migration rollback. |
| **Who reads it** | Engineers; demo operators. |
| **When to update** | When changing the CI workflow, release process or deployment strategy. |

## 1. Branching and commit strategy

- **Branches ([ADR-0025](../04-decisions/ADR-0025-branching-model.md)):** `main` is stable and always deployable; `dev` integrates finished stories. Short story branches (≤ 2 days) start from `dev` and return to it by PR (squash); `dev` goes into `main` by PR (merge commit) at a release; unfinished features stay behind a feature flag.
- **Branch protection** on `main` and `dev`: PR required, all checks green, no force push, signed commits (recommended).
- **Review with a team of one:** self-review with the PR checklist (`.github/pull_request_template.md`) **and** an AI review (e.g. `/code-review`) before merging; record the results in the PR.
- **Conventional Commits** (`feat:`, `fix:`, `docs:`, `refactor:`, `test:`, `chore:`, `perf:`, `BREAKING CHANGE:`) to generate the CHANGELOG and bump versions.

## 2. Pipeline

```mermaid
flowchart LR
    PR["Story PR"] --> CI["CI (every PR)"]
    CI --> DEV["Merge into dev"]
    DEV --> R["Release PR: dev into main + CI"]
    R --> M["Merge into main"]
    M --> B["Build + sign images (once)"]
    B --> N["Nightly: deploy demo, e2e, short load test<br/>(when the host is on)"]
    B --> T["Tag vX.Y.Z (release)"]
    T --> D["Deploy demo on demand<br/>(manual approval)"]
```

| Stage | Jobs | Blocking gate |
|---|---|---|
| **PR** | `dotnet build` (warnings as errors); `dotnet format --verify-no-changes`; unit tests; integration tests (Testcontainers: PostgreSQL, Valkey, object storage); architecture tests; contract tests (OpenAPI, AsyncAPI, JSON Schema); breaking contract diff (oasdiff + schema comparison); OpenAPI/AsyncAPI lint; web: typecheck, lint, unit tests, build, check that the initial JS bundle is ≤ 250 KB compressed (`NFR-007`, size-limit or equivalent); CodeQL (C#, TypeScript); dependency scanning (NuGet audit, `npm audit`, Dependabot); NuGet and npm dependency licence check per the table in the [oss-research skill](../../.claude/skills/oss-research/SKILL.md) (`RISK-014`); gitleaks; `actionlint` and `zizmor` on the workflows; `scripts/check-docs.mjs` for `docs/`; migration checks (section 5) | Any failure; High/Critical vulnerabilities without an exception; licences not on the list |
| **main** | Build multi-platform images (`linux/amd64`, `linux/arm64` for the free ARM VM); Trivy image scan; CycloneDX SBOM (syft) attached as an attestation; cosign keyless signing (GitHub OIDC) + provenance; push to GHCR with tag `sha-<commit>` | Critical vulnerabilities; signing failure |
| **Release** | Tag `vX.Y.Z` from a commit that already has images; generate the CHANGELOG (release-please or equivalent); GitHub Release with the SBOM attached | The commit's image has not passed the main stage |
| **Deploy demo** | `workflow_dispatch` or running `scripts/demo up --version vX.Y.Z` on the host: check the cosign signature → pull by digest → migration → deploy by role (section 4) → smoke test | Bad signature; migration failure; smoke test failure |
| **Nightly** (when the demo host is on) | Playwright e2e; short k6 load test (5 minutes, scaled-down `QS-001`); ZAP baseline | Reports, does not block; failures create an issue |

**What runs today** ([ci.yml](../../.github/workflows/ci.yml), STORY-0004 and STORY-0006; PRs into `dev` and `main`, pushes to `dev`): the jobs `backend`, `backend-accounts`, `format`, `web`, `browser` (Playwright with Chromium against a part of the Compose environment, STORY-0304), `migrations-docs`, `contracts` (lint, breaking changes compared with the target branch, generated types; api-guidelines §1), `licences`, `rule-samples`, `secrets` (gitleaks over the whole history), `workflow-lint` and `codeql` run in parallel. `ci-ok` is green only when all of them succeeded, and is the one check to require in the branch protection. The backend tests are divided by the trait `Process=accounts`: `backend-accounts` runs the tests with it, which run one after the other, and `backend` all others, so a new class always belongs to one of them; `scripts/tests/ci-workflow.test.mjs` checks that the two conditions complement each other. The job `browser` runs three times side by side, each on its own machine with 2 workers and one part of the files: `reading`, `tabs` and `rest` ([parts.ts](../../web/e2e/parts.ts)). `rest` has every file that no other part names, so a new one always runs, which the same test checks. One part that fails does not stop the others, and `ci-ok`, which sees the three as one job, is then red. The job needs nothing outside of its machine: a stand-in answers for Pwned Passwords. When a part fails it keeps the pictures of the pages for 7 days (`actions/upload-artifact`, MIT), and only these: the other files of a failed test contain tokens of test accounts. `backend` uses 8 threads on 4 processors, because most of these tests wait most of the time; with 12 a test that decodes pictures exceeded its limit of 10 seconds. The contract tests are part of the integration tests in `backend`. The job `web` includes the Vitest tests. Not there yet: object storage in the integration tests (STORY-0701). `codeql` only uploads its results: alerts block a merge only through a code scanning rule in the GitHub settings. Dependabot alerts are switched on in the settings as well.

**Weekly updates** ([dependabot.yml](../../.github/dependabot.yml)): Dependabot opens PRs into `dev` for actions, npm, NuGet, the `Dockerfile` and `compose.yaml`, with minor and patch versions of each in one PR and at most 2 open PRs for each. These PRs pass the same checks, and nothing merges them by itself. Updated by hand: Playwright, TypeScript from 6.1 and new major versions, except those of actions ([coding-guidelines](../03-design/coding-guidelines.md) §8.4); the images of PostgreSQL, Valkey, Garage, curl and Mailpit, because the integration tests name them as well; k6, and the tools that `ci.yml` downloads with a checksum.

**Before a commit** ([pre-commit](../../.githooks/pre-commit), ADR-0021 item 5): [check-secrets.mjs](../../scripts/check-secrets.mjs) scans what is staged with the version and the `.gitleaks.toml` of CI. It names the rule, the file and the line, never the value, and stops the commit also when it cannot run. A clone uses it after `node scripts/check-secrets.mjs --install`, which Claude Code runs at the start of a session. CI stays necessary. Not checked locally: a clone without it, a branch from before it (until `dev` is merged into it), `git commit --no-verify`, and commits that git makes without this hook, such as those of `git cherry-pick` and `git rebase`.

Target duration of the PR stage ≤ 15 minutes (`NFR-044`); measured on 2026-12-25: 171 seconds ([run](https://github.com/hoangphucloc1907/chat-realtime/actions/runs/51718484137)), the longest job is `codeql`. Third-party actions are pinned by SHA; minimal `permissions` for `GITHUB_TOKEN`.

## 3. Versioning and release

- **SemVer** for releases: `MAJOR` for a new API/protocol version (`/v2`, `chatcore.v2`), `MINOR` for features, `PATCH` for fixes.
- `web/package.json` has the version that the web client names in `hello`; a release raises it together with the tag, because `Gateway__MinClientVersion` compares it (STORY-0404).
- Contract versions (`openapi.yaml`, `asyncapi.yaml`) are separate from the application version: `info.version` increases when the contract changes.
- `CHANGELOG.md` follows Keep a Changelog, generated from Conventional Commits and then edited by hand.
- Cadence: release when a valuable group of stories is done (usually 1–2 weeks); the prompt asks for "weekly production releases after launch", which for the demo profile means "a weekly release if there are changes".

## 4. Deployment by role

Applies to the demo profile (one host, local Traefik) and the reference topology (one VM at a time).

| Step | Action | Check |
|---|---|---|
| 1 | Check image signatures (`cosign verify`) | Invalid → stop |
| 2 | Run migrations (role `app_migrator`) | Failure or `lock_timeout` exceeded → stop, the old code keeps running (migrations are expand) |
| 3 | **`worker`**: start the new version; the old one receives `SIGTERM`, stops taking work, finishes within ≤ 30 s, exits | The new relay holds the advisory lock |
| 4 | **`api` blue-green**: start the new colour, wait for `/health/ready`; Traefik routes to both; change the old colour's label to stop routing; keep the old colour for 10 minutes | 5xx errors rise → switch the label back to the old colour |
| 5 | **`gateway` rolling with draining**, one instance at a time: start a new instance; `SIGTERM` the old one → not ready → `reconnect` spread over 60 s → close with `1012` | New connections/second ≤ 3× baseline (`QS-009`) |
| 6 | Smoke test: sign in with a test account, send a message through two gateways, receive it | Failure → rollback |
| 7 | After 10 stable minutes: stop the old `api` colour; clean up old images | |

**Change planned in STORY-0010 and STORY-0406 (EM/PO, 2026-12-25):** Traefik loses the Docker socket, because access to it is equal to root on the host, and reads its routes from a configuration folder. Checked against ADR-0020:

- **`api` blue-green contradicts the wording of ADR-0020**, which switches colours by changing a container label. Without the Docker provider labels have no effect; besides, Docker cannot change the labels of an existing container (`docker container update` has no such option), so step 4 does not work as written today either. The file provider can switch by changing the list of servers, which Traefik reloads without a restart. STORY-0010 therefore needs a **new ADR** for these steps, the rollback in section 6 and the Docker provider in ADR-0019. STORY-0406 builds the blue-green switch according to that ADR and tests it.
- **Draining keeps its principle but loses its signal:** today Traefik stops routing to a gateway because Docker reports the container as unhealthy. With files, Traefik has to check `/health/ready` itself (`healthCheck`, with an interval well below its default of 30 s). STORY-0010 tests that Traefik sends no new connections to a gateway that is not ready, while its open WebSocket connections stay alive; the complete draining under load follows in STORY-0406 (`QS-009`).
- **`--scale gateway=3` is no longer picked up by itself** (RB-01, RB-04, `QS-006`): every instance has to be in the configuration.
- Mount the folder, not the single file: a replaced file is otherwise not noticed ([Traefik 3.8.3, file provider](https://github.com/traefik/traefik/blob/v3.8.3/docs/content/reference/install-configuration/providers/others/file.md)).

## 5. Migrations

- Tool: numbered SQL scripts run by `ChatCore.Migrator` (DbUp) in step 2, from the same image as the application. An advisory lock lets two deploys at the same time apply each script once. DbUp was chosen over Grate because it can run one script outside a transaction and all others each in their own; Grate sets this per folder.
- **Automated checks in the PR** (`node scripts/check-migrations.mjs`, with Squawk): forbid `CREATE INDEX` without `CONCURRENTLY`, `ALTER COLUMN TYPE`, `ADD CONSTRAINT` without `NOT VALID` on large tables, and `DROP COLUMN` in the same release as code that still uses it; require `SET lock_timeout`.
- The expand → migrate → contract process and rules are in [data-model.md §7](../03-design/data-model.md#7-uninterrupted-migrations).
- Migrations with long backfills run as a separate job in the worker, in batches, resumable after a stop.

## 6. Rollback

| What to roll back | How | Time |
|---|---|---|
| `api` within 10 minutes of the deploy | Switch the Traefik label back to the old colour | < 1 minute |
| Any role after that | `scripts/demo up --version <previous version>` (redeploys the old digest, still with draining) | ~5 minutes |
| Migrations | The schema is **not** reversed. Because every migration is a backward-compatible expand, the old code runs on the new schema. If a migration corrupts data: PITR restore (RB-07) | — |
| Features | Turn off the feature flag | As soon as the configuration is reloaded |

## 7. Progressive delivery

- New features are enabled by flag: first for the engineer's account, then testers, then everyone.
- Infrastructure-level "canary" does not apply to the single-host demo profile; the reference topology does canary by deploying `app-1` first, monitoring for 15 minutes, then `app-2`.

## Recommendations & future extensions

- Automatically roll back the API when the 5xx rate > 2% within 5 minutes of a deploy.
- Measure DORA from GitHub (`engineering-metrics.md`).

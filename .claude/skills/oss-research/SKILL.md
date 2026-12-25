---
name: oss-research
description: How to research open-source projects and compare options before building something in-house or choosing a library. Use when designing or writing the correctness core (seq, outbox, fan-out, sync, reconnect), security, concurrency, distributed systems or protocols, or when adding a new dependency or infrastructure.
---

# Researching open source before building in-house

When this is mandatory: CLAUDE.md §6.

Goal: do not reinvent something that already has a proven solution, but do not pull in a dependency that breaks an ADR, the licence policy or the budget either.

**Reputable sources** meet all four criteria.
- **Author:** a platform organisation (`dotnet`, `microsoft`, CNCF, Apache, PostgreSQL, `valkey-io`), a company running large-scale production, or an author with recognised influence (books, specifications, major talks).
- **Maintenance:** a release within the last 12 months; a `SECURITY.md` or a channel for reporting security issues; critical dependencies are not maintained by one person alone, or have a named replacement.
- **Quality:** tests, CI, documentation, changelog.
- **Adoption:** number of dependents, NuGet/npm downloads. GitHub stars are only a secondary signal.

**Read the code, not only the documentation:** for the mechanism you are researching, clone the project at a release tag into a temporary folder outside this repo, find the implementation and its tests, and cite files at that tag. Treat the clone as untrusted: read it, do not run its scripts.

**Try it when documents do not settle it:** if the choice depends on behaviour or speed you could not verify, build a small throwaway prototype outside the repo and report what you measured and how.

**Comparison:** at least 2 options; usually 2–3 projects plus the in-house option. Criteria:
- fit with ADRs, module boundaries, ports & adapters;
- meets the correctness requirements (e.g. at-least-once, ordering by `seq`) and related NFRs;
- licence; maturity;
- operating cost (ADR-0023: no new infrastructure without an ADR);
- complexity and lock-in; whether it can be replaced behind a port.

**Starting points** (not an approved list; re-check licence and status before use):

| Problem | Reference projects | How to use |
|---|---|---|
| Chat architecture: message ordering, read pointers, event queues | Zulip (`zulip/zulip`, Apache-2.0); Matrix Synapse (`element-hq/synapse`, AGPL-3.0 or commercial); Mattermost (`mattermost/mattermost`, source code AGPL-3.0 or commercial); Rocket.Chat (`RocketChat/Rocket.Chat`, MIT except the `ee/` folder) | Learn from the design; do not copy Synapse or Mattermost code. Comparison results: `docs/02-architecture/chat-oss-research.md` |
| Realtime: history, recovery by offset/epoch, backpressure | Centrifugo (`centrifugal/centrifugo`, OSS edition Apache-2.0); SignalR in `dotnet/aspnetcore` | Learn from the design for ADR-0004, 0005, 0009 |
| Outbox and event bus on .NET | CAP (`dotnetcore/CAP`, has a Redis Streams transport); Wolverine (`JasperFx/wolverine`). MassTransit v9 is commercial: read older versions only | Compare with the in-house relay (ADR-0014) |
| .NET modular monolith | `kgrzybek/modular-monolith-with-ddd`; `dotnet/eShop` | Learn from module structure and architecture tests |
| Local-first client | Dexie.js, TanStack Query (chosen, ADR-0018) | Use; read the documentation on sync and multiple tabs |
| Testing | Testcontainers for .NET; ArchUnitNET (`TNG/ArchUnitNET`, Apache-2.0; preferred, because NetArchTest had no code changes between 2024-07 and 2026-12); k6; Toxiproxy (`Shopify/toxiproxy`) | Dependency or tool |
| Observability | OpenTelemetry .NET; `grafana/otel-lgtm` (chosen, ADR-0017) | Use |
| Security | OWASP ASVS, OWASP Cheat Sheet Series | Reference standard (`security-requirements.md`) |

## Outcomes, licences and recording

**Valid outcomes, in order of preference:**
1. Use an existing library.
2. Build it following a proven design from a reference project, citing the source.
3. Build something new: only after showing why 1 and 2 do not fit.

Parts that an ADR has already decided to build in-house (dispatcher ADR-0002, protocol ADR-0004, relay ADR-0014, sync engine ADR-0018) are still researched under outcome 2; switching to a library requires a new ADR.

**Licensing** (MIT repo, `OQ-022`): read the `LICENSE` file of the exact version you intend to use. Do not trust the README or memory: MediatR, MassTransit, ImageSharp and MinIO have changed their licence or distribution model (`RISK-014`).

| Use | Allowed |
|---|---|
| Library linked into the code | MIT, Apache-2.0, BSD-2/3, ISC, PostgreSQL (keep the copyright notice; e.g. Npgsql); MPL-2.0 if its files are not modified; LGPL only when dynamically loading an unmodified native library (e.g. libvips). **Forbidden:** GPL, AGPL, SSPL, BSL, source-available, commercial or revenue-based licences |
| Fonts (approved by the EM/PO on 2026-12-25, `OQ-032`) | OFL-1.1, only for packages of `@fontsource` and `@fontsource-variable`; ship the licence file with the font. Not for code |
| Service/tool run separately (container, CLI) | GPL/AGPL also allowed if the code is not modified and not distributed with the product (e.g. k6). `@redocly/cli` belongs here (EM/PO, 2026-12-25): it is MIT, but contains `glob` (BlueOak-1.0.0) and `format` (licence not stated) |
| Reading to learn from the design | Any licence. Do not copy code from GPL/AGPL projects or repos without a licence. When copying a snippet from MIT/Apache-2.0, keep the copyright notice (plus `NOTICE` for Apache-2.0 if present) and cite the source in a comment |

**Exceptions accepted by the EM/PO on 2026-12-25** (`scripts/check-licences.mjs` allows exactly these; a new one needs the EM/PO):

| Package | Licence | Condition |
|---|---|---|
| `CycleDetection` 2.0.0 (NuGet, through ArchUnitNET) | MIT in the NuGet metadata, no `LICENSE` file | Exactly this version, only in `tests/` |
| `minimatch`, `@isaacs/nonrecursive-glob-match` (npm) | BlueOak-1.0.0 | Development dependency with exactly this licence, any version |
| `caniuse-lite` (npm) | CC-BY-4.0 | The same |
| `language-subtag-registry` (npm) | CC0-1.0, declared only in `package.json`; no `LICENSE` file | The same |

**Recording:**
- New infrastructure, a critical dependency or a decision that is hard to reverse → ADR (the template's 8-criteria table) with a "References" section.
- All other cases → the "Research" section of the PR description: projects reviewed (links to a specific tag/commit), what was adopted, what was rejected, and why.
- New dependencies still follow `.claude/rules/backend.md`: infrastructure needs a port, an adapter and contract tests; prefer Microsoft libraries (ADR-0003). CI (job `licences`) blocks licences outside the table, but it reads only what the package declares; always read `LICENSE` yourself and record the result in the PR.
- State only projects, licences and numbers verified at the time of writing; if something could not be verified, write "not verified".

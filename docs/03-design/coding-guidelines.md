---
title: "Software development conventions (coding guidelines)"
status: approved
related:
  - ../02-architecture/extensibility.md
  - ../04-decisions/ADR-0002-modular-monolith.md
  - ../04-decisions/ADR-0003-backend-language-framework.md
  - ../04-decisions/ADR-0018-client-state-sync.md
  - ./api-guidelines.md
  - ./data-model.md
  - ../05-security-privacy/security-requirements.md
  - ../06-operations/observability-and-slos.md
  - ../06-operations/ci-cd-and-release.md
  - ../07-quality/test-strategy.md
---

# Software development conventions (coding guidelines)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | General principles for writing code, repo and module layout, .NET and React/TypeScript conventions, performance habits when coding, and the security review and code review checklists. Every rule has a `CG-xx` ID to cite in reviews. |
| **Who reads it** | Engineers writing code and reviewers (including AI review). |
| **When to update** | When a review finding recurs ≥ 3 times (add a rule or, better, turn it into a lint/analyzer); when a new ADR changes the stack or boundaries. |

**Scope:** this document does not repeat rules that exist elsewhere but points to them: architecture and boundaries in [CLAUDE.md](../../CLAUDE.md) §5 and [extensibility.md](../02-architecture/extensibility.md); REST in [api-guidelines.md](./api-guidelines.md); migrations in [data-model.md](./data-model.md) §7; tests in [test-strategy.md](../07-quality/test-strategy.md); logs and metrics in [observability-and-slos.md](../06-operations/observability-and-slos.md) §4–§5. Rules that a tool can check are checked by the tool (section 8); the rest is for reviewers. MUST/SHOULD levels and how to request an exception are in section 8.1.

## 1. General principles

| ID | Principle | Application in this project |
|---|---|---|
| `CG-01` | **Correct first, fast second, convenient last** | Delivery invariants (ACK after commit, contiguous `seq`, `client_msg_id` deduplication) are never traded for performance. An optimisation is accepted only while the invariant tests (`INV-xx`) stay green. |
| `CG-02` | **Simplicity (KISS, YAGNI)** | One part-time engineer (`CON-001`): add an abstraction only when there are ≥ 2 real implementations or it is a port in [extensibility.md](../02-architecture/extensibility.md) §1. Do not create an interface for every class, or an internal "framework" before there are three uses. |
| `CG-03` | **Clarity over brevity** | Names in code use the exact terms in the [glossary](../README.md) §7 (ubiquitous language): `Conversation`, `Member`, `Seq`, `ModSeq`, `Head`; do not use a different name for the same concept. |
| `CG-04` | **Validate at the boundary, keep invariants in the domain** | Input is validated against the schema in the endpoint/frame handler (`SEC-002`); aggregates protect their own invariants, with no invalid state observable from outside. |
| `CG-05` | **Dependencies point inwards** | Domain and application do not reference infrastructure SDKs or ASP.NET Core; application knows only ports (ports & adapters) and the `Microsoft.Extensions.*.Abstractions` packages. From SOLID, the two rules used most often are dependency inversion (DIP) and a single reason to change (SRP); the others are not applied mechanically. |
| `CG-06` | **DRY in moderation** | Merge duplicated code only when it changes for the same reason; wait for the third repetition. A little duplication between two modules is better than a cross-module dependency. |
| `CG-07` | **Errors must surface early** | Missing mandatory configuration stops startup (`ValidateOnStart`); do not swallow exceptions; do not return default values to hide errors. |
| `CG-08` | **Design for failure** | Every network call has a timeout; only idempotent operations are retried, with backoff and jitter; every queue is bounded ([failure-modes.md](../02-architecture/failure-modes.md)). |
| `CG-09` | **Explicit over magic** | DI registration, endpoint mapping and DTO mapping are written explicitly in the module; avoid reflection-based assembly scanning and hidden conventions, which are hard to read and hard to make compatible with trimming/AOT (ADR-0003 §Recommendations). |
| `CG-10` | **If a tool can enforce it, let the tool enforce it** | Formatting, analyzers, module boundaries and JS bundle size run in CI (section 8). Human review focuses on design, correctness and security. |

## 2. Repo and module layout

### 2.1. Repo

| Path | Contents |
|---|---|
| `src/ChatCore.Host/` | The single entry point; selects the role `api`, `gateway`, `worker` by configuration (ADR-0002) |
| `src/Platform/` | Outbox, event bus, hook pipeline, audit, feature flags, rate limits, Problem Details, telemetry. One project, `ChatCore.Platform`, which references no module |
| `src/Modules/<Module>/` | Two projects per module: `ChatCore.<Module>.Contracts` and `ChatCore.<Module>` |
| `tests/` | `ChatCore.<Module>.Tests` (unit), `ChatCore.Host.Tests` (behaviour shared by all roles), `ChatCore.IntegrationTests`, `ChatCore.ArchitectureTests`, contract tests |
| `web/` | React + TypeScript + Vite web client |
| `scripts/` | `demo up/down` and operational scripts |
| `compose.yaml`, `Dockerfile`, `deploy/` | Local and demo environment, the application image, and the configuration of the services |

Migrations are in `migrations/` and applied by `src/ChatCore.Migrator/`; rules and naming: [data-model.md](./data-model.md) §7.

### 2.2. Inside a module

| ID | Rule |
|---|---|
| `CG-11` | Each module has exactly two projects. `Contracts` contains the interfaces, DTOs and events other modules may use. The main project contains everything else, layered by namespace: `Domain`, `Application`, `Application.Ports`, `Infrastructure`, `Endpoints`. Reason: 8 modules × 5 projects is 40 projects, too heavy for one engineer (`CG-02`); architecture tests can check boundaries by namespace. |
| `CG-12` | Every type outside `Contracts` is `internal`; tests access them through `InternalsVisibleTo`. The only exception: the composition class `<Module>Module` (`CG-34`) is `public` so that the Host can call it. |
| `CG-13` | Dependency directions follow the diagram below; STORY-0002 checks them with architecture tests. |

```mermaid
flowchart LR
    EP["Endpoints"] --> APP["Application"]
    INF["Infrastructure (adapter)"] --> PORTS["Application.Ports"]
    APP --> PORTS
    APP --> DOM["Domain"]
    INF --> DOM
    APP --> OC["Contracts of other modules"]
    DOM -. "forbidden" .-> X["Infrastructure SDKs: Npgsql, StackExchange.Redis, AWS SDK, ASP.NET Core"]
    APP -. "forbidden" .-> X
```

Port interfaces are named `I` + the name in extensibility §1, for example `IMessageStore`, `IEventBus`, `IOutboxWriter`.

## 3. .NET conventions

### 3.1. Naming and types

| ID | Rule |
|---|---|
| `CG-20` | Follow the .NET naming conventions: `PascalCase` for types and public members, `camelCase` for local variables and parameters, `_camelCase` for private fields. Asynchronous methods have the `Async` suffix. |
| `CG-21` | Event types have the same names as in [events-catalog.md](./events-catalog.md) (`MessageCreatedV1`); released event types are not renamed. |
| `CG-22` | JSON on the wire is `snake_case` (api-guidelines §8), configured once with `JsonNamingPolicy.SnakeCaseLower`, without `[JsonPropertyName]` scattered around. When reading input: `AllowDuplicateProperties = false` (.NET 10); **ignore unknown fields** per ADR-0016, so do not use the `JsonSerializerOptions.Strict` preset or `UnmappedMemberHandling.Disallow` at runtime (api-guidelines §1). |
| `CG-23` | DTOs, events and value objects use `record` or `readonly record struct` and are immutable. Domain entities have no public setters; state changes through methods with business names (`conversation.AddMember(...)`). |
| `CG-24` | Do not call `DateTime.Now`/`UtcNow` or `Guid.NewGuid()` directly in domain/application: time comes from `TimeProvider`, IDs from a UUIDv7 helper that takes a `TimeProvider` (calling `Guid.CreateVersion7(DateTimeOffset)`; the parameterless overload reads the system clock and is therefore banned), so that tests can control them. |

### 3.2. Error handling

| ID | Rule |
|---|---|
| `CG-25` | **Predictable business outcomes** (invalid, not found, conflict, limit exceeded) return a minimal in-house `Result` type in Platform (no external library, per `RISK-014`). Endpoints map it to Problem Details (RFC 9457) per api-guidelines §4. |
| `CG-26` | **Unexpected and infrastructure errors** use exceptions. The global handler turns them into Problem Details with a `trace_id`, without exposing stack traces or internal messages (`SEC-130`). |
| `CG-27` | `catch (Exception)` only at the boundary: endpoints (global handler), consumer loops, `BackgroundService`. There it must log, increment an error metric and decide whether to retry or move to the DLQ. Do not use exceptions for control flow. An `OperationCanceledException` caused by a client disconnect or application shutdown is not an error: do not log it at error level or count it in error metrics. |
| `CG-28` | If the caller has no right to **see** the resource, respond as if it does not exist (`404`, `SEC-020`); application returns the same `NotFound` result in both cases so that nothing leaks through processing time or messages. If the caller can see the resource but lacks the role, return `403` (api-guidelines §3). |

### 3.3. Asynchrony and concurrency

| ID | Rule |
|---|---|
| `CG-30` | `async` all the way. Forbidden: `.Result`, `.Wait()`, `GetAwaiter().GetResult()`, `Thread.Sleep` and `async void` (except framework event handlers). This applies to `Task`, `ValueTask` and the awaiters of `ConfigureAwait`. |
| `CG-31` | Every method with I/O takes a `CancellationToken` and passes it down to the driver. **The request token is used only until the commit.** Work that runs after the commit (`after_persist`, fan-out) uses the application lifetime token (`IHostApplicationLifetime.ApplicationStopping`) with a timeout, so that a client disconnecting right after the commit does not cancel message delivery. |
| `CG-32` | No fire-and-forget `Task.Run`. Background work runs in a `BackgroundService` reading from a bounded `Channel` (ADR-0003). |
| `CG-33` | State shared between requests must be thread-safe (`ConcurrentDictionary`, `Interlocked`, `Channel`); no `lock` around an `await` call. |

### 3.4. DI, configuration, data

| ID | Rule |
|---|---|
| `CG-34` | Each module has one registration point, `Add<Module>Module(IServiceCollection, IConfiguration)`, and `Map<Module>Endpoints(...)`. No service locator (`IServiceProvider.GetService` in business code). |
| `CG-35` | Configuration through the Options pattern, validated and with `ValidateOnStart` (`CG-07`); secrets are read only through `SecretSource` (ADR-0021). Adapters are selected by configuration at startup (extensibility §1). |
| `CG-36` | EF Core for most modules; handwritten SQL through Npgsql for the Messaging hot path (ADR-0003). Always parameterise (`SEC-001`). No lazy loading, no EF auto-generated migrations (data-model §7). |
| `CG-37` | A transaction touches the schema of one module only (`NFR-040`). Events are written through `IOutboxWriter` in the same transaction (ADR-0014). |

### 3.5. Logs and telemetry

| ID | Rule |
|---|---|
| `CG-38` | Log with the `LoggerMessage` source generator and structured templates, no string interpolation (`$"..."`). It is faster and gives control over which fields enter the logs. |
| `CG-39` | Use only the fields allowed in observability §5; items on the forbidden list (`NFR-030`) are never log parameters. Metrics have the `chat_` prefix and do not use IDs as labels. New I/O operations have a span. |

## 4. Web conventions (React + TypeScript)

| ID | Rule |
|---|---|
| `CG-40` | Every `tsconfig` enables `strict`, `noUncheckedIndexedAccess`, `noImplicitOverride`. `any` is forbidden (use `unknown` and narrow the type); `@ts-ignore` is forbidden (use `@ts-expect-error` with a reason). |
| `CG-41` | ESLint (flat config): `typescript-eslint` strict + stylistic type-checked, `react-hooks` (including the React Compiler rules), `jsx-a11y-x`, and the core rule `no-restricted-syntax` blocking every way of inserting raw HTML: `dangerouslySetInnerHTML` (including via spread), `innerHTML`, `outerHTML`, `insertAdjacentHTML` (`SEC-010`). Prettier handles formatting. Versions and reasons for the choices are in section 8.4. |
| `CG-42` | `web/src/` structure: `app/` (routing, providers), `features/<name>/` (UI per feature), `data/` (hooks through which the UI reads data and issues commands), `sync/` (sync engine), `api/` (REST client; `api/generated/` holds types generated from the contract, not edited by hand), `shared/`. Import only in the direction `app → features → data → sync → api → shared`; skipping layers is allowed. Features do not import other features: compose them in `app/`, or move the shared part down to `data/` or `shared/`. Import files directly; do not create an `index.ts` just to re-export (it hampers Vite's tree shaking). |
| `CG-43` | `sync/` is pure TypeScript: no React imports. Only the sync engine writes to the synced IndexedDB store (ADR-0018). `sync/core/` (applying events, finding gaps) consists of pure functions: no network, IndexedDB, clock or random numbers; it imports only within `sync/core/` and `api/generated/`. |
| `CG-44` | Components read messages and conversations from IndexedDB through hooks in `data/` (which use `useLiveQuery` internally); only `data/` and `sync/` import Dexie. Components and hooks do not call `fetch` or open a `WebSocket` directly but go through `api/` or `sync/`. Data outside the sync scope (profile, settings, sessions) uses TanStack Query. |
| `CG-45` | Order by `seq`, not by the client clock (ADR-0007). Ignore unknown frames, fields and enum values; unknown message types display `fallback` (ADR-0016). |
| `CG-46` | Function components and hooks; keep state closest to where it is used and lift it only when needed. Do not add a global state library beyond the choice in ADR-0018. |
| `CG-47` | Meet WCAG 2.2 level AA (`NFR-060`): semantic HTML, accessible labels on every control, keyboard operability, visible focus (`QS-017`). |
| `CG-48` | User-facing strings go through the i18n layer (`FR-110`) and are not hard-coded in components. Dates, times and numbers are formatted with `Intl` in the selected language. Server errors are translated by `code`; raw `detail` is not displayed. |
| `CG-49` | There is an Error Boundary at the application root and around each independent screen area (conversation list, message pane). If a message fails to render, use `fallback` for that message without breaking the whole list. |

## 5. Performance when writing code

Targets are in `NFR-001`…`NFR-007`; how to measure them is in [performance-and-chaos-plan.md](../07-quality/performance-and-chaos-plan.md). This section lists habits that avoid regressions between load tests. The **hot paths** are: sending messages, fan-out, gateway frame delivery, catch-up, conversation list (inbox). Outside the hot paths, prefer readable code (`CG-02`) and optimise only with measurements.

### 5.1. Backend

| ID | Rule |
|---|---|
| `CG-50` | No N+1: one page of data is one query in each module that has a part of it (`FM-08`). Cursor-based pagination, at most 100 items (api-guidelines §5). |
| `CG-51` | New hot path queries have `EXPLAIN (ANALYZE, BUFFERS)` output on sufficiently large data pasted in the PR, and use an index (e.g. `(conversation_id, seq)`), not a sequential scan. |
| `CG-52` | EF Core for read-only access: `AsNoTracking`, project directly to a DTO with `Select`; do not load whole entities and filter in memory; no chained `Include`. |
| `CG-53` | Short transactions: no network calls (Valkey, HTTP, email) inside a DB transaction. The `after_persist` hook and fan-out run after the commit. Monitor `chat_seq_lock_wait_seconds`. |
| `CG-54` | Reuse connections: the Npgsql pool, a singleton `IConnectionMultiplexer`, `IHttpClientFactory`. Do not create a new client per request. |
| `CG-55` | Gateway: serialise each frame **once** and send the same byte array to every receiving socket; `System.Text.Json` uses source generation; use `ArrayPool`/`IBufferWriter` on the frame read and write paths; no allocating LINQ in per-frame loops; no per-frame logging. |
| `CG-56` | Batch Valkey commands with pipelines/batches when writing to several gateway streams in one fan-out. |
| `CG-57` | Cache only with a TTL and a clear invalidation method (e.g. comparing `membership_version`); do not cache permission data without a revocation path. |
| `CG-58` | Significant changes on a hot path have before/after measurements: BenchmarkDotNet for a code fragment, or a reduced k6 run for a whole flow; paste the results in the PR. Do not state unmeasured numbers (`ASSUMPTION` per the documentation conventions). |

### 5.2. Web

| ID | Rule |
|---|---|
| `CG-60` | Initial JS bundle ≤ 250 KB compressed (`NFR-007`); CI blocks PRs that exceed the budget (section 8). Heavy routes and libraries (emoji picker, image viewer) are lazy-loaded with dynamic `import()`. |
| `CG-61` | The message list and conversation list use virtualization; do not render the whole history into the DOM. Wrap the virtualizer call in one small component, because React Compiler skips components that call TanStack Virtual's `useVirtualizer`; each row is a separate component receiving its data through props. |
| `CG-62` | React Compiler is enabled in the build and memoises automatically; do not write `memo`/`useMemo`/`useCallback` by hand, except in two cases, both with the reason recorded in the code: the value is an effect dependency and needs a stable reference, or React Profiler shows that the compiler cannot handle it. Keep `useLiveQuery` queries narrow (per conversation, per `seq` range) to avoid re-rendering everything. |
| `CG-63` | During catch-up, write to IndexedDB in batches within one transaction, not message by message. |
| `CG-64` | Images use thumbnails, `loading="lazy"` and declared dimensions to avoid layout shift. |

## 6. Security review checklist

This does not replace [security-requirements.md](../05-security-privacy/security-requirements.md): each question points to its source requirement. It applies to every PR that touches endpoints, frames, user data, authentication, files or dependencies.

| # | Review question | Source |
|---|---|---|
| 1 | Does the new endpoint/frame check object-level permission, return `404` when there is no right to see and `403` when the role is missing (`CG-28`), and have negative authorization tests? | `SEC-020`, `NFR-021` |
| 2 | Is input validated against the schema at the boundary, size-limited, and rejected on duplicate JSON keys; read into a DTO containing only writable fields; with unknown fields ignored and counted in a metric, never forwarded or stored? | `SEC-002`, ADR-0016 |
| 3 | Are SQL and Redis commands parameterised; are Redis keys built from IDs whose format has been checked? | `SEC-001` |
| 4 | Does the response use an explicit DTO, not return entities, and contain no sensitive fields of other people? | `SEC-021` |
| 5 | Is nothing on the forbidden list (message content, tokens, emails…) logged or returned? | `SEC-110`, `NFR-030` |
| 6 | Do sensitive actions have an audit log? | `SEC-130` |
| 7 | Are secrets read through `SecretSource`, with no secrets in code, sample configuration or tests? | `SEC-100` |
| 8 | Does cryptography use only standard libraries; are tokens compared with `CryptographicOperations.FixedTimeEquals`? | `SEC-080` |
| 9 | Are secret values (tokens, verification codes) generated with `RandomNumberGenerator`, not `Random` or UUIDs? | `SEC-041` |
| 10 | Do flows that can be abused have a rate limit? | `SEC-003` |
| 11 | Web: no `dangerouslySetInnerHTML` or `innerHTML`, no rendering of user HTML, and scheme checks on user-supplied URLs (blocking `javascript:`)? | `SEC-010` |
| 12 | Files: are magic bytes and size limits checked, and are files served from a separate domain? | `SEC-030` |
| 13 | Outbound calls: is the host on the allowlist, is there a timeout, and is the response validated? | `TH-17`, `FM-06` |
| 14 | New dependency: is the licence allowed by the table in the [oss-research skill](../../.claude/skills/oss-research/SKILL.md), is it still maintained, free of High/Critical vulnerabilities, with the lock file in the same PR and no unfamiliar install scripts run? | `RISK-014`, `SEC-120`, OWASP A03:2025 |
| 15 | When a dependency fails or times out, do permission and security checks deny (fail closed)? Approved exception: the rate limiter when Valkey is lost (`OQ-019`) | `CG-07`, OWASP A10:2025 |

## 7. Code review checklist

Reviewers (self-review after a break and AI review, per the DoD) go through the questions below and cite `CG-xx` IDs in comments. Approve a PR when it clearly makes the code better and breaks no MUST rule; do not hold a PR back because it is not perfect (per Google Engineering Practices). Prefix optional comments with `nit:`.

1. Do names match the glossary, and can the code be understood without the author's explanation (`CG-03`)?
2. Are module boundaries and dependency directions correct (`CG-11`–`CG-13`, `CG-37`)? Does it touch the core (CLAUDE.md §5)?
3. Is there excess abstraction, or duplication worth merging (`CG-02`, `CG-06`)?
4. Do predictable errors use `Result` and unexpected ones exceptions, with no swallowed errors (`CG-25`–`CG-28`)?
5. Is `async` used correctly, with a `CancellationToken` and no unbounded queues (`CG-08`, `CG-30`–`CG-33`)?
6. If the PR touches a hot path: does it satisfy section 5, with measurements where needed (`CG-58`)?
7. If the PR touches user data or a system boundary: has it gone through section 6?
8. Does every suppressed warning have a reason (`CG-14`)?
9. Are the tests sufficient per the DoD: acceptance, invariants, negative authorization; are tests named per test-strategy §3?

## 8. Enforcement

### 8.1. Obligation levels and exceptions

- **SHOULD** (may be done differently with a reason stated in the PR): `CG-02`, `CG-03`, `CG-06`, `CG-09`, `CG-46`, `CG-56`, `CG-61`, `CG-64`.
- **MUST:** all other rules. Exceptions need the EM/PO's agreement in the PR; if an exception recurs a second time, change the rule.

| ID | Rule |
|---|---|
| `CG-14` | Suppress warnings in the narrowest scope, stating the exact rule code and the reason: `#pragma warning disable <code> // reason` with a `restore`, or `eslint-disable-next-line <rule> -- reason`. Do not disable a rule for a whole file or project to avoid one spot. |

### 8.2. Rules enforced by tools

| Rule | Tool | Story |
|---|---|---|
| Formatting, naming conventions, C# style (`CG-20`) | `.editorconfig` + `dotnet format --verify-no-changes`; the `Async` suffix with `VSTHRD200` | STORY-0001, STORY-0004 |
| Nullable, analyzers, warnings as errors | `Directory.Build.props`: `Nullable=enable`, `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`; central package version management with `Directory.Packages.props` and lock files. Low/Moderate NuGet vulnerability warnings (`NU1901`, `NU1902`) do not fail the build; High/Critical ones do, matching the PR gate in ci-cd-and-release §2 | STORY-0001 |
| Banned APIs (`CG-24`, `CG-30`) | `Microsoft.CodeAnalysis.BannedApiAnalyzers` with [BannedSymbols.txt](../../BannedSymbols.txt): `DateTime`/`DateTimeOffset` `Now`/`UtcNow`, `Guid.NewGuid`, parameterless `Guid.CreateVersion7()`, all overloads of `Task.Wait`/`WaitAll`/`WaitAny`, `Result` and `GetAwaiter().GetResult()` of `Task`, `ValueTask` and their `ConfigureAwait` variants, `Thread.Sleep`. `System.Random` is not banned by the analyzer because backoff jitter uses it legitimately; its use for secret values is caught by section 6 question 9 | STORY-0001 |
| `async void`, unawaited tasks (`CG-30`, `CG-32`) | `Microsoft.VisualStudio.Threading.Analyzers` (`VSTHRD100`, `VSTHRD101`, `VSTHRD110`) | STORY-0001 |
| Passing on `CancellationToken` (`CG-31`), structured logging (`CG-38`) | .NET SDK analyzers: `CA2016`; `CA1848`, `CA2254` | STORY-0001 |
| Module boundaries; domain and application do not reference SDKs; the only `public` type outside `Contracts` is `<Module>Module` (`CG-05`, `CG-11`–`CG-13`); no access to another module's schema (`CG-37`, ADR-0002 rule 2) | [Architecture tests](../../tests/ChatCore.ArchitectureTests/ModuleBoundaries.cs) with ArchUnitNET. They also report types outside the layer namespaces. Schema names assembled or read from a field at run time and unqualified table names are not detected | STORY-0002 |
| TypeScript strict, ESLint (`CG-40`, `CG-41`) | `tsc --noEmit`, ESLint, Prettier `--check` | STORY-0001, STORY-0004 |
| Raw HTML insertion (`CG-41`), no React imports in `sync/` (`CG-43`), no direct network calls in components (`CG-44`) | ESLint `no-restricted-syntax`, `no-restricted-imports`, `no-restricted-globals` | STORY-0001 |
| Import direction, no cross-feature imports (`CG-42`); pure `sync/core/` (`CG-43`); only `data/` and `sync/` use Dexie (`CG-44`) | In-house rule `chatcore/import-boundaries` ([import-boundaries.js](../../web/eslint/import-boundaries.js), relative imports only), `no-restricted-imports`, `no-restricted-globals`, `no-restricted-properties` | STORY-0001 |
| Lint suppressions must state the rule and reason (`CG-14`, web side) | `@eslint-community/eslint-plugin-eslint-comments`; `reportUnusedDisableDirectives` | STORY-0001 |
| No literal colour outside `tokens.css` ([design.md](./ui/design.md) §2) | [literal-colours.test.ts](../../web/test/literal-colours.test.ts) with Vitest, for CSS and TSX; it contains the samples that must be reported | STORY-0304 |
| JS bundle budget (`CG-60`) | [check-bundle.mjs](../../scripts/check-bundle.mjs) on the production build | STORY-0004 |
| Automatic memoisation (`CG-62`) | React Compiler through `@rolldown/plugin-babel` + `babel-plugin-react-compiler` (the plugin's Rust version is still experimental); compiler rules in `eslint-plugin-react-hooks` | STORY-0001 |
| Migration rules (data-model §7) | [check-migrations.mjs](../../scripts/check-migrations.mjs) with Squawk; [its tests](../../scripts/tests/check-migrations.test.mjs) contain a violation of every rule | STORY-0007, STORY-0004 |
| Contract-first (api-guidelines §1) | Redocly CLI, [check-contract-changes.mjs](../../scripts/check-contract-changes.mjs) with oasdiff, [generate-api-types.mjs](../../scripts/generate-api-types.mjs) `--check`; [their](../../scripts/tests/check-contract-changes.test.mjs) [tests](../../scripts/tests/generate-api-types.test.mjs) contain the changes that must be blocked | STORY-0006 |
| SAST, secrets, dependencies | CodeQL, gitleaks (also before a commit: [check-secrets.mjs](../../scripts/check-secrets.mjs)), NuGet audit, `npm audit` | STORY-0004 |
| The rules in this table themselves | [check-rule-samples.mjs](../../scripts/check-rule-samples.mjs) with deliberate violations in `scripts/rule-samples/` and `web/rule-samples/`: CI fails if a sample is **not** reported, so that upgrading the SDK, analyzers or ESLint cannot silently drop a rule. A new rule gets a sample. Module boundaries and migration rules have theirs in their own tests; gitleaks in [check-gitleaks.sh](../../scripts/check-gitleaks.sh) and [check-secrets.test.mjs](../../scripts/tests/check-secrets.test.mjs); CodeQL and the React Compiler transform have none | STORY-0004 |

### 8.3. MUST rules that rely on review only

Tools cannot judge the semantics of these rules, so they are in the checklists in sections 6 and 7: `CG-01`, `CG-04`, `CG-07`, `CG-08`, `CG-21`–`CG-23`, `CG-25`–`CG-28`, the "after commit" part of `CG-31`, `_ = Task.Run(...)` in `CG-32` (the analyzer treats a discard assignment as intentional), `CG-33`–`CG-37`, `CG-39`, the no-`index.ts` part of `CG-42`, the "only the sync engine writes to the store" part of `CG-43`, `CG-45`, `CG-47`–`CG-49` (axe-core scans part of `CG-47`), `CG-50`–`CG-55`, `CG-57`, `CG-58`, `CG-62`, `CG-63`, and `CG-14` on the C# side.

### 8.4. Web tool versions

The exact version numbers are in `web/package.json`; this table records only the constraints, checked on 2026-12-24.

| Tool | Constraint | Revisit when |
|---|---|---|
| TypeScript 6.0 | `typescript-eslint` 8.77 requires `typescript` < 6.1 | `typescript-eslint` supports 7.x |
| ESLint 10 | ESLint 9 is out of support | A new major version is released |
| `eslint-plugin-jsx-a11y-x` | Replaces `eslint-plugin-jsx-a11y` (no ESLint 10 support yet) | The original supports ESLint 10 |
| `react-router` 8, only `BrowserRouter` and its components | Chosen on 2026-12-25 over TanStack Router (28 KB instead of 15 KB compressed; depends on `isbot`, Unlicense) and wouter (Unlicense) | Data loading in routes is needed |
| `use-intl` 4 | Chosen on 2026-12-25 over `react-intl` (15 KB instead of 12 KB compressed, keys not nested) and `i18next` (24 KB). Texts are in ICU syntax, so `react-intl` can replace it | Maintenance stops, or the languages must load separately |
| happy-dom 21 | Test only. Lacks `navigator.userActivation` and `navigator.locks`, set in `web/src/test/setup.ts` | A browser behaviour under test is missing: Playwright |
| Playwright 1.66 | Test only, pinned exactly because it belongs to one version of Chromium. Chosen on 2026-12-25 over the browser mode of Vitest, which runs a test inside one page and needs Playwright anyway: the tests here open several tabs with one cookie, reload them and follow a link from an email. WebKit does not accept `Secure` cookies from `http://localhost` (not verified here), so only Chromium runs | STORY-0604 adds Firefox and WebKit |
| `eslint-plugin-react` not used | No ESLint 10 support yet | A new version supports it |

## Recommendations & future extensions

1. After M1, go through the review comments: any rule that recurs ≥ 3 times becomes an analyzer, lint rule or architecture test, and the corresponding section here is shortened.
2. Once a second module is complete, extract a template module (`dotnet new` template) so that later modules follow `CG-11`–`CG-13` from the start.
3. When the gateway is split into its own service and Native AOT is considered (ADR-0003), add trimming/AOT compatibility analyzers to CI; `CG-09` already keeps this path open.

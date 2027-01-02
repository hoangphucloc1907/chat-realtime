# CLAUDE.md: working rules for the chat-core repo

A realtime 1-1 and group messaging platform (web first, multiple servers, production standards). Learning/portfolio project with a near-zero infrastructure budget (ADR-0023).

- **Precedence when sources conflict:** latest EM/PO request > `accepted` ADR > `approved` document > original project prompt (kept by the EM/PO outside this repo). Point out the conflict; do not silently pick a side.
- **Language:** code, comments, commits, PRs and documentation are in English. Reply to the EM/PO in the language they write in.
- **Independent judgement:** check claims from other agents or sessions against the repo before acting on them. Only the EM/PO approves.

## Commands

| Part | Command (from the repo root) |
|---|---|
| Backend | `dotnet build ChatCore.slnx` · `dotnet format ChatCore.slnx --verify-no-changes` |
| Backend tests (`ChatCore.IntegrationTests` needs Docker) | all: `dotnet test --solution ChatCore.slnx`, faster as two processes: the same with `--filter-not-trait Process=accounts`, beside `dotnet test --project tests/ChatCore.IntegrationTests --filter-trait Process=accounts` (build first, then `--no-build` for both) · one class: `dotnet test --project tests/ChatCore.ArchitectureTests --filter-class ChatCore.ArchitectureTests.LayerRuleTests` · one test: `--filter-method "*.Public_type_outside_contracts_is_reported"` |
| Web | `npm --prefix web run build` (typecheck, lint, build) · `npm --prefix web run format:check` |
| Web tests (Vitest) | all: `npm --prefix web test` · one file: `npm --prefix web test -- src/app/App.test.tsx` · one test: `npm --prefix web test -- -t "submitting twice"` |
| Browser tests (Playwright; the environment first, README.md) | all: `npm --prefix web run test:e2e` · hard mode: `CHATCORE_HARD=slow,reread,cpu` · before a push: up to 20 new or changed tests 10 times and once in the hard mode; more, or a shared helper: the whole suite 3 times and once in the hard mode (CONTRIBUTING.md) |
| Migrations | `node scripts/check-migrations.mjs` · its tests: `node --test "scripts/tests/*.test.mjs"` |
| Contracts | `npm --prefix web run lint:contracts` · `node scripts/check-contract-changes.mjs` (no breaking change since `dev`) · after changing a contract: `node scripts/generate-api-types.mjs` |
| Documentation | `node scripts/check-docs.mjs` (links, IDs, contracts, backlog.csv) |
| Only in CI, not in the hook | `node scripts/check-licences.mjs` · `node scripts/check-bundle.mjs` · `node scripts/check-rule-samples.mjs` (a new lint or analyzer rule gets a sample) |
| Web, new checkout | `npm --prefix web ci` |

A Stop hook (`.claude/hooks/check-changed.mjs`) runs these for the parts that changed whenever you finish a turn, and sends failures back to you. For the backend it runs only the tests of what changed since the last run that passed, chosen by the table in `.claude/hooks/backend-scope.mjs`; the message core, security, migrations, shared code and files it does not know run every test. Run one yourself only when you need its result before going on. For the final numbers of a story run `node .claude/hooks/check-changed.mjs --report` once, after the last commit, and wait for its result before you end the turn: it checks the changed parts, prints which tests ran and how many passed, and the hook then does not repeat them. Do not run the full suites by hand as well; `--full` instead of `--report` runs every test when the EM/PO asks or you have a reason to doubt the scope. CI (`.github/workflows/ci.yml`) runs them all on every PR; `ci-ok` sums it up, and nothing is merged before it is green. In a report say which tests ran here, never "all tests" for a part of them.

- Do not benchmark or compare old and new, except on hot paths (`CG-58`) or when asked.
- Message delivery core, security, migrations and hard-to-reproduce bugs: check until you are confident.
- Do what was asked. If you notice other work worth doing, list it at the end and leave it alone.

## 1. Status

`docs/README.md` is the source of truth: §1 status and next step, §5 documents not yet approved, §8 open questions. Read it when working on a story, a plan or a gate, not for questions or small edits. Work that changes the status updates it in the same PR.

## 2. Phase and stack

- **Phase 1 (in progress):** CORE messaging, milestones M0-M4. **Phase 2 (not started):** AI agents as members; do not write Phase 2 code, only keep the hooks in `docs/02-architecture/extensibility.md` §5.
- **Fixed stack:** .NET 10, React + TypeScript + Vite, PostgreSQL 18, Valkey 9.1, S3-compatible storage (Garage locally), Traefik, Docker Compose. Changing it requires a new ADR.
- The user is the Engineering Manager and Product Owner (EM/PO); you are the Principal Engineer.

## 3. Gates

Gates G0-G4 stop the work; the next one is G3, after M4. **Stop when you reach a gate** and follow the `gate` skill. A gate passes only when the EM/PO names it ("approve G3"); "ok" or "continue" is not approval. Changing approved scope or requirements (`FR-`, `NFR-`, `BR-`) also needs the EM/PO first.

## 4. Documentation

Project documents are Markdown files in `docs/`; do not create a Claude Doc unless asked. Conventions are in `.claude/rules/docs.md`; read it first if you edit `docs/` with shell commands. Everywhere:

- Mark numbers without a source, calculation or measurement as `ASSUMPTION`; never fabricate results or citations.
- Every ID mentioned (`FR-`, `ADR-`, `STORY-`, `OQ-`…) exists in its defining file; never reuse or renumber IDs.
- The decision in an `accepted` ADR is not edited; write a new ADR that supersedes it.

## 5. Architecture

Full rules load with the code: `.claude/rules/backend.md` and `.claude/rules/web.md`; read the one you need first if you edit with shell commands. **Add, do not modify the core** (send pipeline, `seq` allocation, message storage, fan-out, sync, authentication): if a change to the core is outside an approved story or contradicts an `accepted` ADR, stop, write a `proposed` ADR and wait for approval.

## 6. Open-source research and licences

Before designing or writing the correctness core, security, concurrency, distributed systems or protocols, and before adding any dependency or infrastructure, follow the `oss-research` skill: at least 2 options, licence read from the `LICENSE` file of the exact version. It also holds the table of allowed licences.

## 7. Git

- Commit, push or open a PR only when the EM/PO asks or has allowed it in the session. Exception: `/story` allows creating and committing to that story's branch. Never merge on your own.
- **Branches (ADR-0025):** `main` is stable and only receives `dev` at a release, or a hotfix; `dev` is the integration branch. Start every work branch from `dev` and open its PR into `dev`: `<type>/<story number>-<slug>`, e.g. `feat/0301-send-text` (details: CONTRIBUTING.md); live ≤ 2 days. No direct commits to `main` or `dev` (except the initial commit). `dev` → `main` only when the EM/PO asks.
- Conventional Commits in English. Commit messages have no `Co-Authored-By`, no Claude Code or other AI attribution and no `Story:` line; PR descriptions name the story but carry no attribution either. One purpose per PR, < 400 changed lines recommended, using the PR template.
- Update affected documents and `CHANGELOG.md` `[Unreleased]` in the same PR as the code.
- Parallel sessions each use their own worktree (`claude -w <name>`).

## 8. When reporting completion

State what was run and its result, and what was not run or failed.

# Contributing to chat-core

Thank you for your interest. The project is currently developed by one engineer; the process below applies to every change, including the maintainer's own.

## Before you start

1. Read [docs/README.md](docs/README.md) for the current status and the reading order.
2. Every change is linked to a story in the [backlog](docs/08-delivery/backlog.md) or to an issue.
3. The story must meet the Definition of Ready ([definition-of-ready-and-done.md](docs/08-delivery/definition-of-ready-and-done.md)).
4. Write code according to [coding-guidelines.md](docs/03-design/coding-guidelines.md): general principles, .NET and React/TypeScript conventions, performance, and the security review checklist.

## Branches and commits

- **Branches** ([ADR-0025](docs/04-decisions/ADR-0025-branching-model.md)): `main` is stable, `dev` is for integration. Create short-lived branches from `dev`, named `<type>/<story number>-<slug>` in lower case, where `type` is a Conventional Commits type: `feat/0301-send-text`, `test/0002-architecture-tests`. For a GitHub issue: `fix/issue-42-duplicate-message`; for small work without a story: `docs/fix-readme-links`, and merge them into `dev` by PR (squash) within ≤ 2 days; unfinished features stay behind a feature flag. `dev` goes into `main` by PR (merge commit) at a release. Urgent fixes: `hotfix/issue-<n>-<slug>` from `main`, then merge `main` back into `dev`.
- **Conventional Commits:** `feat:`, `fix:`, `docs:`, `refactor:`, `test:`, `perf:`, `chore:`, `ci:`; breaking changes use `BREAKING CHANGE:` (requires an ADR and a new major version). Do not add attribution trailers (`Co-Authored-By`, tool names) or a `Story:` line; the branch name and the PR already link to the story.
- One purpose per PR; keep PRs small (< 400 changed lines recommended, excluding generated code). A story that is expected to need more than about 800 lines of code, not counting tests and documentation, is split in the backlog **before** work on it starts.

## Working with Claude Code

- **Assigning a story:** type `/story STORY-0009`. The [story](.claude/skills/story/SKILL.md) skill passes on the goal and acceptance criteria and lets Claude choose the approach within the ADRs.
- **Automatic checks:** a Stop hook ([check-changed.mjs](.claude/hooks/check-changed.mjs)) builds, lints and checks the documentation for the parts that changed before Claude finishes a turn; `/hooks` shows it. It skips what has passed with the same files, and a clean checkout of `dev`, which CI has checked. With `--report` it can be run by hand and prints the numbers. For the backend it runs only the tests of what changed since the last run that passed: the classes of a changed test file and those that use it, or for a module its tests, security, the contract and the architecture. The table is in [backend-scope.mjs](.claude/hooks/backend-scope.mjs); what is not in it runs every test, and so does `--full`. This is a guess to save time, so CI runs every test on every PR and a PR is merged only when `ci-ok` is green. A new module or a renamed test class needs its row there. Its builds leave no idle MSBuild processes behind (about 1.6 GB per session), because several sessions share one computer; for a build by hand set `MSBUILDDISABLENODEREUSE=1`.
- **Parallel sessions:** give each its own worktree with `claude -w <name>`.
- **UI stories:** put the sketch or screenshot in the prompt instead of describing it in words.
- **Effort** (set with `/effort`; starting points, adjust to actual results):

| Work | Effort |
|---|---|
| Text edits and small tasks you can check immediately | `low` |
| Most stories | `medium` |
| `seq` allocation, outbox, sync, authentication | Try `high`; keep it if it does better than `medium` |

## Contract-first

When changing the API or the realtime protocol, edit `docs/03-design/contracts/` **first** (in the same PR as the code). CI blocks breaking changes ([api-guidelines.md](docs/03-design/api-guidelines.md)).

## Architecture decisions

Before building a complex part yourself (correctness core, security, concurrency, protocols), research reputable open-source projects and compare at least two options as described in [CLAUDE.md](CLAUDE.md) §6; record the outcome in an ADR or in the "Research" section of the PR.

Decisions that are hard to reverse or affect several modules need a new ADR based on [adr-template.md](docs/04-decisions/adr-template.md). Accepted ADRs are not edited; they are superseded by a new ADR.

## Review

- Every PR uses the [PR template](.github/pull_request_template.md) and meets the Definition of Done.
- With a one-person team: self-review against the checklist after a break, **and** run an AI review; record the results in the PR.
- All CI checks must be green and the EM/PO must agree before merging; the AI never merges.

## Running tests

Builds and checks available today: `dotnet build ChatCore.slnx` (warnings are errors), `dotnet test --solution ChatCore.slnx` (architecture, host and integration tests; the last need Docker; faster in two processes, see below), `npm run build` in `web/` (typecheck + lint + build) and `node scripts/check-docs.mjs` (links, IDs, contracts, `backlog.csv`; needs `npm ci` in `web/`); see [README.md](README.md#run-locally). Migrations: `node scripts/check-migrations.mjs`. Contracts: `npm --prefix web run lint:contracts`, `node scripts/check-contract-changes.mjs` (compares with the commit where the branch left `dev`) and, after every change of a contract, `node scripts/generate-api-types.mjs`. Tests of the scripts: `node --test "scripts/tests/*.test.mjs"`. `npm test` is added by a later story.

**Two processes for the backend tests.** The tests of the accounts (collection `AccountTests`) record the spans of their whole process, so they cannot run beside other tests in it. They carry the trait `Process=accounts` and run in a process of their own, all other tests in a second one. After `dotnet build ChatCore.slnx`, in two terminals:

```bash
dotnet test --project tests/ChatCore.IntegrationTests --no-build --filter-trait Process=accounts
dotnet test --solution ChatCore.slnx --no-build --filter-not-trait Process=accounts
```

The Stop hook does this when it runs every test, and CI in the jobs `backend-accounts` and `backend`. A new test class needs nothing: without the trait it belongs to the second command. Only a class with `[Collection(nameof(AccountTests))]` has the trait, through its collection; do not set it anywhere else. [ci-workflow.test.mjs](scripts/tests/ci-workflow.test.mjs) fails when CI, the hook and the trait no longer fit together.

**Browser tests** (`web/e2e/`; how to start them: [README.md](README.md#run-locally)).

- Import `test` from `./test`, not from `@playwright/test`: it closes the pages of each test and brings the hard mode.
- Open a conversation with `openConversation` or `openAs`. They wait until the first sync is over; what arrives before that counts as new, and the list moves once more. Open `/c/{id}` by hand only when the test holds back what the sync asks for.
- Wait for what the page shows, not for a time. A fixed time only proves that something does *not* happen.
- **Hard mode:** `CHATCORE_HARD=slow,reread,cpu npm --prefix web run test:e2e`. Answers of the API come 700 to 800 ms late, the list is read again every second, and the processor of the pages is 6 times slower. Each name also works alone. Use 4 workers at most, because a slow processor is imitated by keeping the real one busy, and run the tests with about 1,000 messages apart (`--workers=1 --grep "1,000"`).
- **Before a push**, by what has changed:
  - up to 20 browser tests, new or changed: only these, 10 times at normal speed and once in the hard mode (`npx playwright test <file> -g "<title>" --repeat-each=10`);
  - more than 20, or a helper that the tests share: the whole suite, 3 times at normal speed and once in the hard mode.

  Repeat in the hard mode only to hunt a test that fails once in a while: 10 rounds of the larger files take more than an hour.
- **Three parts in CI** ([parts.ts](web/e2e/parts.ts)): `reading`, `tabs` and `rest`, each on its own machine with 2 workers. A new file needs nothing: it belongs to `rest` until it is named in another part. `CHATCORE_PART=tabs npm --prefix web run test:e2e -- --workers=2` runs one part as CI does.
- **`page.clock`** moves the time of the page, never that of the server. Use it only when nothing that the server says about time can arrive after the jump, or change that answer with `page.route` as `mute.e2e.ts` does.

**A test that fails once in a while** is a fault until the cause is known, in the test or in the application: do not run it again until it is green, and do not raise its limit of time. The rules for setting one aside are in [test-strategy.md](docs/07-quality/test-strategy.md) §7. When the job `browser` fails, its run has the pictures of all pages of the failed tests (artifacts `browser-failures-<part>`, 7 days).

**Backend tests with a WebSocket:** `CreateGroupAsync` sends the event "group created", which can arrive late. Where a test counts every frame, use `CreateConversationAsync`, which sends none, or wait with `AllDeliveredAsync` before the client connects.

When an architecture test fails, the message names the rule, the type and the forbidden dependency. A new module must be referenced by `ChatCore.Host` and added with its schema to `_schemaByModule` in [ModuleBoundaries.cs](tests/ChatCore.ArchitectureTests/ModuleBoundaries.cs).

## Security

Do not open public issues for vulnerabilities; follow [SECURITY.md](SECURITY.md). Do not commit secrets: gitleaks looks for them before `git commit` and again in CI. Switch the local check on once per clone with `node scripts/check-secrets.mjs --install`; Claude Code does it at the start of a session. It downloads gitleaks at the first commit and stops the commit when it finds something or cannot run.

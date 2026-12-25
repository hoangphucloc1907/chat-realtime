---
name: story
description: Implement a backlog story according to its acceptance criteria.
argument-hint: STORY-EENN
disable-model-invocation: true
---

Implement story: $ARGUMENTS

If the line above has no valid story ID, ask for one before doing anything else.

- **Goal:** every acceptance criterion of the story in `docs/08-delivery/backlog.md` is met with evidence (test results, commands run, screenshots for UI stories), and the branch is ready for a PR. Stop there: the PR, CI, the EM/PO's own review and the merge come after.
- **Before starting:** read `docs/README.md` §1, §5 and §8, the story's row in the backlog and every document in its Trace column. Check the DoR in `docs/08-delivery/definition-of-ready-and-done.md` and the stories it depends on. If a condition is missing, name it and stop. If all are met, state the plan in one or two sentences and proceed.
- **Approach:** your choice, within the documents and ADRs in the Trace column. Point out documents that do not agree with each other.
- **Git:** invoking this skill allows you to create the story branch from an up-to-date `dev` (naming: CLAUDE.md §7) and commit to it without asking. Commit only your own changes for this story. Pushing and opening a PR still need the EM/PO's approval.
- **Tests:** if a test suite exists, run it before changing anything, so that you know the starting state. For behaviour that a test can cover, use red/green TDD: write the test from the acceptance criterion, run it and see it fail for the expected reason, then implement. Skip this for configuration, documentation and layout.
- **Try it for real:** once the tests are green, use the result the way a user or client would: `curl` for an API, Playwright with screenshots you look at for the UI, a message sent through two gateways for realtime. Turn every problem you find into a failing test before fixing it.
- **While working:** give a short update when you start a major new part, change the plan or launch something slow.
- **Documents:** contract, data model, flows and backlog agree in the part you changed. Update "Next step" in `docs/README.md` §1 so that the next session knows this story is done and what follows; update §4 if you created a file, §5 if a file awaits approval, and §8 if you opened or closed an `OQ-`.
- **Review:** run `/code-review medium` on the branch's changes compared with `dev`. Before acting on a finding, check it against the code: is it real, and does this branch cause it or make it worse? Fix real defects that someone would hit. For wording, extra checks for inputs that cannot occur, or refactoring ideas, change nothing and note why.
- **Explain the core:** if the story touches `seq`, the outbox, fan-out, sync or authentication, write a walkthrough for the EM/PO: follow one request through the code in execution order, with excerpts extracted from the files by command (not retyped), and say why each step is needed and what breaks without it. Put it in the PR description, or in an artifact when a diagram or animation explains it better; not in `docs/`.
- **At the end:** get the final numbers with `node .claude/hooks/check-changed.mjs --report` (CLAUDE.md, Commands), not by running the suites one by one. List each acceptance criterion with its evidence (including what you tried by hand and what happened), then the DoD items still open and who must do them. State remaining weak points, anything you could not verify, and other work worth doing. Ask whether to push and open the PR into `dev`.

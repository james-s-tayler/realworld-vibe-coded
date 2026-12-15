# Workflow

## R→P→I Workflow (MANDATORY)

This workflow has three phases: Research, Plan, Implement. Follow them in order.

### Phase 1 — Research

Read and analyze before doing anything:

1. Read `SPEC-REFERENCE.md` — understand every endpoint, entity, and validation rule
2. Scan the existing codebase — identify what's already built (run `./build.sh BuildServer` to confirm it compiles)
3. Run `./build.sh RunLocalDependencies` — verify infrastructure works before proceeding
4. Run existing test suites to establish a baseline — note which pass and which fail

**Gate:** Before proceeding to Plan, you must know: (a) what the spec requires, (b) what already exists, (c) what's missing, (d) infrastructure is healthy.

### Phase 2 — Plan

Generate your own execution plan from the spec analysis. The plan must be written to `PROGRESS.md` under "Plan Generated" in this exact format:

1. Identify all features/entities/endpoints that need to be built
2. Map dependencies between features (what must exist before what)
3. Write a **Dependency DAG** (ASCII or text) showing feature build order
4. Break the work into **checkbox stories** — each story is ONE commit (~8 endpoints max):
   ```
   - [ ] Story 1: <name> — gate: `./build.sh <target>`
     Deliverables: <entities, endpoints, migrations>
     Depends on: (none)
   - [ ] Story 2: <name> — gate: `./build.sh <target>`
     Deliverables: <entities, endpoints>
     Depends on: Story 1
   ```
5. Each story targets a specific set of test suite gates covering the full stack— when those tests pass, the story is done

**Gate:** Before proceeding to Implement, `PROGRESS.md` must contain: (a) a dependency DAG, (b) checkbox stories with deliverables and depends-on fields, (c) each story mapped to a `./build.sh` gate commands.

### Phase 3 — Implement (Story Loop) — Each story = one commit

Execute stories from your plan, one at a time:

1. Pick the next incomplete story from your plan
2. Implement the feature (backend first, then frontend). The Kiota API client regenerates automatically when `BuildClient` runs (chain: `BuildClient → BuildGenerateApiClient → BuildServer`). Always finish and build backend changes before writing frontend code that uses new/changed API types.
3. Run the **full gate** (commit hook enforces these — running them creates gate markers):
   a. `./build.sh LintAllVerify` — must lint cleanly
   b. `./build.sh BuildServer` — must compile cleanly
   c. `./build.sh TestServerPostman`: `TestServerPostmanAuth`, `TestServerPostmanProfiles`, `TestServerPostmanArticlesEmpty`, `TestServerPostmanArticle`, `TestServerPostmanFeedAndArticles` - confirm passing tests ratchet up, and no regressions
   d. `./build.sh TestServer` — the backend functional + unit suites (FastEndpoints functional tests against real SQL Server, xUnit unit tests). Confirm no regressions. Note: one functional test (`ListFeatureFlags_ReturnsV2FormatWithClientVisibleFlags`) is a documented low-probability flake — a parallel-class feature-flag override leak (see `Docs/benchmark-readiness.md`); it normally passes, and if it fails, investigate per CLAUDE.md rule 9 before dismissing it.
   e. `./build.sh TestE2e` — confirm passing tests ratchet up, and no regressions

   TIP: For faster feedback during development, run the tier matching your current work.

   The commit hook still requires full `TestE2e` to pass.
4. Compare results against your previous run:
   - **Regression** = a suite that previously passed now fails → fix before committing
   - **Expected progress** = this story's target suite now passes → good
   - **Expected failure** = a suite for a later story still fails → fine, move on
5. If no regressions and story target passes: commit with message `feat(story-N): <story-name> — tests passing`
6. If regressions or story target fails: fix and re-run the full gate
7. Update `PROGRESS.md` immediately: mark `- [x]` on the completed story and append a summary under "Completed Stories" with test counts. Do this BEFORE starting the next story.
8. **Do NOT start the next story until you have committed the current one.** Each story must be its own commit. Do not batch multiple stories into one commit.
9. Repeat from step 1

### Stop Condition

You are done when ALL Postman tests, all TestServer functional/unit tests, AND all E2E tests pass.

## Context Management

If you notice your context is getting large (many files read, long conversation):

1. Commit all current progress immediately
2. Update `PROGRESS.md` with current state and next steps
3. If context exceeds 60%, compact immediately
4. After compact, re-read `PROGRESS.md` and `Docs/workflow.md` to recover context

Commit-gate semantics ensure progress survives context resets. `PROGRESS.md` ensures knowledge survives.

## Progress Tracking

- Read `PROGRESS.md` at the start of every session to recover context from previous sessions.
- After each story: append what was done, which tests pass, any gotchas discovered.
- **NEVER delete or modify existing entries** — `PROGRESS.md` is append-only.
- This file survives context compression and is the primary cross-session memory.

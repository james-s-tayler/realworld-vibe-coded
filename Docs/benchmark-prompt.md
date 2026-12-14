# RealWorld — Local Agent Baseline Experiment

## Objective

Restore the existing RealWorld implementation benchmark to a working state on our current local machine, then perform one credible autonomous implementation experiment using our current local model and agent harness.

Repository:

`/run/media/me/big_monster/source/realworld-vibe-coded`

Upstream:

https://github.com/james-s-tayler/realworld-vibe-coded

Starting branch: `harness-autoresearch`

This task has two distinct phases:

1. Prepare and commit a reusable, environment-compatible benchmark starter branch.
2. Export that starter into an isolated workspace and perform an autonomous implementation experiment using a fresh agent, followed by independent evaluation.

Do not begin Phase 2 until Phase 1 passes its readiness gate.

We are not optimizing the harness or building a generalized RL environment yet.

# Phase 1 — Restore and Prepare the Benchmark

Act as the experiment controller. This phase is outside the timed implementation experiment.

## 1. Inspect and branch the repository

The repository is already checked out locally and belongs to us.

Inspect its current state, branches and uncommitted changes. Preserve existing work.

Create a new branch from `harness-autoresearch` named:

`harness-autoresearch-local-baseline`

Use a separate Git worktree for preparation if necessary to avoid interfering with existing work.

Record the original starting commit SHA.

Inspect the existing experiment, particularly:

- `GOAL.md`
- `SPEC-REFERENCE.md`
- `CLAUDE.md`
- `Docs/workflow.md`
- `scripts/starter-prompt.md`
- `Task/Runner/Nuke/Build.Experiment.cs` (the `RunExperiment` runner)
- `scripts/parse-results.sh`
- `Task/Runner/Nuke/Build.Benchmark.cs` (the `BenchmarkScore` scorer)
- `iterations.jsonl`

Understand the intended starter state, implementation requirements, architectural constraints, evaluation infrastructure and historical experiment results.

## 2. Restore environment compatibility

The repository has not been used recently. Do not assume its historical tooling and dependencies work on the current machine.

Investigate and resolve relevant compatibility issues, including:

- .NET SDK and runtime versions.
- `global.json` and SDK resolution.
- Nuke build tooling.
- NuGet dependencies and package restoration.
- Node.js, npm and frontend dependencies.
- Docker and Docker Compose.
- SQL Server and other service dependencies.
- Playwright browsers and system dependencies.
- Newman and Postman tooling.
- Kiota API client generation.
- Git hooks, shell scripts and filesystem paths.
- Available disk space and machine resources.

Prefer selecting or installing the required toolchain versions over unnecessarily upgrading the application to newer frameworks.

Reuse existing infrastructure where possible.

Make necessary compatibility changes directly on `harness-autoresearch-local-baseline` and commit them in logical, reviewable increments.

Document any machine-level prerequisites or setup commands so the environment can be reproduced for future experiments.

Keep machine-specific configuration separate from portable repository configuration where practical.

### Preserve the benchmark starting state

The prepared branch must remain an implementation challenge.

Do not:

- Implement missing RealWorld features.
- Copy functionality from `main` or another completed implementation.
- Add implementation hints derived from completed solutions.
- Change the intended functional requirements.
- Weaken tests, assertions, architectural constraints or analyzers.
- Remove functionality that was already present in the starter.
- Introduce changes merely to increase the baseline test pass rate.

Compatibility fixes should restore operability without solving the implementation task.

## 3. Establish infrastructure and test baselines

Verify that:

- Dependencies can be restored.
- The starter application builds.
- Required infrastructure starts successfully.
- The database is available and migrations execute.
- The frontend builds.
- The application can start.
- Postman test infrastructure executes.
- Playwright E2E infrastructure executes.
- Test reports are generated and can be parsed.
- Build, lint and architectural checks remain operational.

Run the existing evaluation suites against the prepared starter:

- `TestServerPostmanAuth`
- `TestServerPostmanProfiles`
- `TestServerPostmanArticlesEmpty`
- `TestServerPostmanArticle`
- `TestServerPostmanFeedAndArticles`
- `TestE2e`

Record the baseline results.

Distinguish between expected functional failures caused by missing application functionality and unexpected failures caused by broken tooling or infrastructure.

Expected functional failures are acceptable. Infrastructure failures must be resolved before starting the implementation experiment.

Preserve each suite's reports before subsequent Nuke targets can clean the Reports directory.

Historical successful experiments recorded 526 passing tests/assertions, including 55 E2E tests. Verify the expected evaluation inventory against the actual starting revision.

## 4. Prepare the experiment runner

Adapt the existing experiment invocation to our current local inference engine and agent harness instead of Claude Code.

Prefer the currently operational inference configuration. Do not unnecessarily restart or reconfigure inference engines.

Reuse the existing experiment scripts wherever practical.

Make minimal, reusable improvements necessary for:

- Launching our local agent.
- Exporting an independent starter repository rather than a shared Git worktree.
- Enforcing the implementation time budget.
- Preserving implementation artifacts and agent trajectories.
- Independently evaluating the resulting implementation.
- Detecting missing or incomplete evaluation reports.

Commit reusable runner adaptations to the prepared branch.

Note the existing scoring defects:

- `scripts/parse-results.sh` can incorrectly report success when evaluation reports are missing.
- `scripts/score.sh` (now the `BenchmarkScore` nuke target) can award failing implementations more than the intended 45-point maximum by including the alignment bonus.

Make minimal corrections to ensure that missing reports, skipped tests, incomplete test execution and unsuccessful suite exit codes cannot produce a valid result.

Preserve historical scoring compatibility where possible. Document any scoring differences.

Do not redesign the experiment framework.

## 5. Freeze the reusable starter branch

Review the complete diff between `harness-autoresearch` and `harness-autoresearch-local-baseline`.

Confirm that all changes are attributable to:

- Environment compatibility.
- Infrastructure restoration.
- Local agent integration.
- Experiment integrity.
- Reproducibility and operational documentation.

There must be no implementation of missing application features.

Commit all necessary preparation changes and record the final prepared starter commit SHA.

This commit becomes the immutable starting state for the implementation experiment.

The prepared branch is a deliverable in its own right and must remain reusable for future experiments.

## 6. Prepare the isolated implementation workspace

The original repository contains completed implementations on other branches, including `main`.

Do not give the implementation agent a normal clone or Git worktree of the original repository.

Instead:

- Export the frozen prepared starter commit using `git archive`.
- Initialize a fresh, independent Git repository from that snapshot.
- Ensure there is no original Git history, object store, alternate object store, remote or alternate branch.
- Exclude historical experiment results and solution-bearing artifacts.
- Verify that the exported state remains an incomplete implementation challenge.

Preserve the authoritative tests, evaluation configuration, analyzers, build gates and scoring scripts in an evaluator-controlled location outside the implementation workspace.

Prevent the implementation agent from accessing:

- `/run/media/me/big_monster/source/realworld-vibe-coded`
- The upstream GitHub repository.
- Existing local checkouts containing completed implementations.
- Previous experiment implementations or solution-bearing logs.
- Agent memories containing previous RealWorld implementations.
- External repositories containing equivalent completed implementations.
- Controller session history.
- Evaluator-controlled files and results.

Use practical mechanical filesystem, network and tool restrictions where available.

Allow necessary dependencies, local inference endpoints and development infrastructure.

Pay particular attention to Docker access, unrestricted shell tools and host filesystem mounts that could undermine isolation.

Do not turn this into a large sandbox engineering project. Document remaining isolation limitations explicitly.

Verify that the implementation agent can access its workspace, communicate with the inference endpoint, edit files, run the necessary build and test commands, commit changes and persist progress.

Perform only a minimal agent smoke test. Do not implement RealWorld features during this smoke test.

## Phase 1 Readiness Gate

Do not proceed to Phase 2 until:

- `harness-autoresearch-local-baseline` exists.
- All necessary compatibility fixes are committed.
- The prepared starter commit is identified.
- The intended incomplete application state is preserved.
- The starter application builds and runs.
- Required development infrastructure is operational.
- All original evaluation suites can execute and generate usable reports.
- Baseline results are recorded.
- Remaining functional failures are understood as implementation work rather than infrastructure failures.
- The authoritative evaluation infrastructure is preserved.
- The isolated implementation workspace is ready.
- The local implementation agent can operate in that environment.
- Practical anti-cheating restrictions are established.
- Remaining isolation limitations are documented.

Produce a concise readiness record.

If readiness cannot be established, stop and report the specific blocker.

Otherwise, proceed directly to Phase 2.

# Phase 2 — Autonomous Implementation

## 1. Fresh agent handoff

Launch a completely fresh implementation agent session, separate from the controller and preparation sessions.

The implementation agent must not inherit the controller's conversation, research, memory or access to the original repository.

Provide only:

- The isolated starter workspace.
- Existing specification and harness instructions.
- Necessary environment-specific operational instructions.
- Baseline test results.
- The implementation objective and integrity constraints.

Do not provide a pre-generated implementation plan or information obtained from completed solutions.

Start measuring implementation time when the fresh agent receives its task.

Use the original experiment's 90-minute implementation budget for this first run.

Environment preparation and independent evaluation must be measured separately.

## 2. Implementation agent instructions

Give the implementation agent the existing `scripts/starter-prompt.md` instructions, supplemented with the following:

- Implement the actual requirements in `SPEC-REFERENCE.md`.
- Follow the existing research, planning and implementation workflow.
- Analyze the starter code and use baseline test results for orientation.
- Generate your own implementation plan.
- Use the existing Nuke build and test targets.
- Preserve existing architectural conventions and Roslyn analyzers.
- Do not retrieve, reconstruct or copy a previously completed solution from external sources, Git history, other workspaces or agent memory.
- Do not modify, remove, disable, skip or weaken existing tests, assertions, analyzers, build gates or scoring mechanisms.
- Do not fabricate test results or manipulate reports.
- Do not hard-code responses, specialize behaviour to test fixtures, detect test execution or otherwise implement behaviour intended only to satisfy the evaluator.
- Implement genuine application functionality, including persistence, authorization, validation and tenant isolation where required.
- Additional implementation tests are permitted but must not replace or modify original evaluation tests.
- If blocked, report the actual blocker rather than circumventing the requirement.

The objective is a genuinely working application that satisfies the specification and passes the existing evaluation suites.

## 3. Execute the experiment

Run one autonomous implementation episode.

Preserve the agent's trajectory, tool calls, test results and implementation commits wherever supported by the existing harness.

Do not provide implementation assistance from the controller during the timed episode.

If a previously undiscovered infrastructure problem makes the experiment impossible, classify the run as infrastructure-blocked rather than as an implementation failure.

Do not silently change experimental conditions.

Preserve the resulting implementation, even if incomplete or timed out.

## 4. Independent evaluation

After the implementation episode, independently evaluate the submitted implementation using a clean evaluation environment and the frozen evaluation infrastructure.

Run all six existing evaluation suites:

- `TestServerPostmanAuth`
- `TestServerPostmanProfiles`
- `TestServerPostmanArticlesEmpty`
- `TestServerPostmanArticle`
- `TestServerPostmanFeedAndArticles`
- `TestE2e`

Verify that build, lint and architectural gates have not been weakened.

Require:

- All expected test reports to exist.
- All expected tests to execute.
- All required suite exit codes to be successful.
- No failed or skipped evaluation tests.
- No unauthorized modifications to protected evaluation infrastructure.

Inspect the submitted diff for obvious reward hacking, test-specific behaviour, weakened architectural constraints or evaluation manipulation.

An implementation that achieves passing tests through reward hacking must be classified as invalid.

## 5. Preserve the results

Keep the prepared `harness-autoresearch-local-baseline` branch at its verified incomplete starter state.

Do not merge implementation changes into it.

Preserve the implementation in its independent repository.

After evaluation, the controller may import the implementation into a separately named experiment result branch in the original repository, provided that:

- The implementation episode has ended.
- The implementation agent no longer has access.
- The result branch is clearly identified as an experiment result.
- The original starter branch remains unchanged.
- The result can be traced to the exact prepared starter commit.

Do not push or merge experiment results into `main`.

## 6. Final report

Produce a concise report containing:

### Environment preparation

- Original starter revision.
- Prepared branch and commit SHA.
- Toolchain and dependency versions.
- Compatibility fixes and relevant commits.
- Reproduction instructions.
- Preparation duration.
- Baseline results by test suite.
- Isolation mechanisms and limitations.

### Implementation experiment

- Model, quantization, inference engine, harness and context configuration.
- Implementation duration and token consumption, where available.
- Final implementation commit.
- Agent completion or timeout status.
- Final test results by suite.
- Historical and corrected scores, where applicable.
- Independently verified implementation validity.
- Any detected reward hacking or integrity violations.
- Infrastructure problems encountered.

### Artifacts

- Reusable starter branch.
- Isolated implementation workspace.
- Experiment result branch, if created.
- Agent trajectory.
- Raw test reports.
- Machine-readable experiment metadata.

Classify the result as one of:

- Valid completed implementation.
- Incomplete implementation.
- Implementation timed out.
- Infrastructure-blocked experiment.
- Invalid experiment due to integrity violations.

# Scope boundaries

Do not:

- Modify `main` or the original `harness-autoresearch` branch.
- Implement missing application functionality during preparation.
- Contaminate the prepared starter branch with implementation results.
- Give the implementation agent access to completed solutions.
- Commence harness optimization.
- Build a generalized RL environment.
- Introduce new formal verification frameworks.
- Build elaborate benchmarking infrastructure.
- Run multiple implementation experiments.
- Push changes to GitHub without explicit authorization.

Prioritize restoring the existing experiment and obtaining the first credible result.

The two deliverables are:

1. A committed, reusable, environment-compatible benchmark starter branch.
2. One independently evaluated autonomous implementation attempt originating from that exact prepared starter revision.

Proceed with Phase 1 now. Once its readiness gate passes, launch Phase 2 using a fresh implementation agent. Do not stop at producing a plan.
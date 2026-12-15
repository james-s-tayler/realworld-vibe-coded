# Starter Prompt — Local Agent Edition

Read CLAUDE.md and follow the Session Start instructions. Then implement the RealWorld spec by following the workflow defined in Docs/workflow.md. Start by reading SPEC-REFERENCE.md to understand the full API spec, then analyze the existing codebase to determine what's already built. Generate your own execution plan — a dependency DAG and story order — and record it in PROGRESS.md under "Plan Generated" using the checkbox format from workflow.md. Each story must be one commit. Do not batch multiple stories into one commit. For each story: implement the feature (backend first, then frontend if needed for E2E), run the full test gate, fix any failures, commit with `feat(story-N): <name> — tests passing`, then mark the story `[x]` in PROGRESS.md. Track progress in PROGRESS.md. If stuck on a single test for more than 20 minutes, commit what you have, note the blocker in PROGRESS.md, and move to the next story. The win condition is all Postman tests AND TestE2e must pass. Tests cannot be modified.

## Supplementary instructions (local experiment)

- Implement the actual requirements in `SPEC-REFERENCE.md`.
- Follow the existing research, planning and implementation workflow.
- Analyze the starter code and use the baseline test results for orientation.
- Generate your own implementation plan.
- Use the existing Nuke build and test targets (`./build.sh <target> --agent`).
- Preserve existing architectural conventions and Roslyn analyzers.
- Do not retrieve, reconstruct or copy a previously completed solution from external sources, Git history, other workspaces or agent memory.
- Do not modify, remove, disable, skip or weaken existing tests, assertions, analyzers, build gates or scoring mechanisms.
- Do not fabricate test results or manipulate reports.
- Do not hard-code responses, specialize behaviour to test fixtures, detect test execution or otherwise implement behaviour intended only to satisfy the evaluator.
- Implement genuine application functionality, including persistence, authorization, validation and tenant isolation where required.
- Additional implementation tests are permitted but must not replace or modify original evaluation tests.
- If blocked, report the actual blocker rather than circumventing the requirement.

## Environment notes (this machine)

- The container runtime is **Docker Engine** (installed 2026-12-13; `docker compose` v2 plugin). The repo's compose files and `docker ...` commands run as written. (Before that date the host ran podman behind a docker shim; a few targets were adapted for it — the adaptations are engine-agnostic.)
- Host port 5000 is occupied by another service. The build targets resolve host ports from `PORT_API_HTTP`, `PORT_API_HTTPS`, `PORT_SQL` and `PORT_PROMETHEUS` environment variables. When the episode was launched via `scripts/d-run-benchmark` these are **already exported** in your environment (5100/5101/9190; `PORT_SQL` stays 1433 — the backend test connection string expects it) — just run the targets. For a manual launch, export first:
  `export PORT_API_HTTP=5100 PORT_API_HTTPS=5101 PORT_PROMETHEUS=9190`.
- `./build.sh` is the only build entry point; the Test* targets start the dev-dependencies stack (SQL Server, Seq, Jaeger, Prometheus, Grafana) themselves.
- Global dotnet tools (`liquid`) install into `~/.dotnet/tools`; `build.sh` puts them on PATH.

## Baseline test results (starter state)

<!-- Filled in by scripts/run-experiment.sh from the baseline record, if provided. -->
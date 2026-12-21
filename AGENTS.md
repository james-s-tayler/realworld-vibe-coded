# Agent Instructions

The canonical instructions for any coding agent working in this repo live in
[CLAUDE.md](./CLAUDE.md). Read it in full before making changes — it covers
invariants, build commands (`./build.sh ...`, never `dotnet` directly), code
conventions, protected files, and the rules index under `.claude/rules/`.

This file exists so agents whose harness loads `AGENTS.md` (dsh, Codex,
Cursor, …) discover those instructions through the same convention. The
content is not duplicated — edit `CLAUDE.md`, and every agent picks up the
change.

## Running this repo as the RealWorld benchmark

When asked to 'run the benchmark', the current (outer) agent reads
[Docs/benchmark-runbook.md](./Docs/benchmark-runbook.md) before starting.

The outer agent runs `./build.sh Benchmark` directly and must not delegate
that command to another subagent. Ask which dsh profile to use and pass it with
`--experiment-agent-profile`; the runner launches the inner implementation
agent with [scripts/starter-prompt-local.md](./scripts/starter-prompt-local.md).

This branch (`harness-autoresearch-dsh`) is the benchmark starting point:
`harness-autoresearch` adapted for dsh on this machine. Everything needed to
run an episode is inside the repo:

- **Kick off:** `./build.sh Benchmark --experiment-agent-profile <profile>`
  (the profile is required; the baseline, prompt and scoring defaults all live
  here; it runs the experiment via `BenchmarkRun` then scores it via
  `BenchmarkScore`).
- **Runbook:** [Docs/benchmark-runbook.md](./Docs/benchmark-runbook.md) —
  prerequisites, live-watch one-liner, scoring, iteration history.
- **Governing spec:** [Docs/benchmark-prompt.md](./Docs/benchmark-prompt.md)
- **Readiness record:** [Docs/benchmark-readiness.md](./Docs/benchmark-readiness.md)
- **Baseline results:** [Docs/benchmark-baseline.md](./Docs/benchmark-baseline.md)
- **Score history:** `iterations.jsonl`

Prerequisites (surface them, don't work around them): Docker Engine running
with your user in the `docker` group, and an inference engine on `:8097`
(`d-where.sh 8097`). The headless dsh profile defaults to that engine and to
`danger-full-access`; `LLAMA_API_KEY=local` and the port-collision defaults
are baked into the runner.

The exported experiment workspace is a fresh repo whose root carries this
same `AGENTS.md`, so the implementing agent finds `CLAUDE.md` through either
convention.
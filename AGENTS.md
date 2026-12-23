# Agent Instructions

The canonical instructions for any coding agent working in this repo live in
[CLAUDE.md](./CLAUDE.md). Read it in full before making changes — it covers
invariants, build commands (`./build.sh ...`, never `dotnet` directly), code
conventions, protected files, and the rules index under `.claude/rules/`.

This file exists so non-Claude agents (Codex, Cursor, etc.) discover those
instructions via the [AGENTS.md](https://agents.md/) convention. The content
is not duplicated here — edit `CLAUDE.md`, and every agent picks up the change.

## RealWorld benchmark

The repeatable agent benchmark lives on branch **`harness-autoresearch-dsh`**,
checked out as a worktree at `../rw-baseline-worktree` (same repo). That
branch's own `AGENTS.md` and `Docs/benchmark-runbook.md` are the entry point:
prerequisites, one-command kickoff (`./scripts/run-experiment.sh`), scoring
and iteration history. Score history: `iterations.jsonl` on that branch.

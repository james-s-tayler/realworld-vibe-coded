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

When asked to 'run the benchmark', read
[Docs/benchmark-runbook.md](./Docs/benchmark-runbook.md) before starting.
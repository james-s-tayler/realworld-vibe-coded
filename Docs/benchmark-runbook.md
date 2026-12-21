# RealWorld Benchmark — Runbook

How to kick off, watch and score a benchmark run **from a fresh session**
with no prior context. The full governing spec is `Docs/benchmark-prompt.md`;
the Phase 1 readiness record is `Docs/benchmark-readiness.md`; the measured
starter baseline is `Docs/benchmark-baseline.md`.

## What the benchmark is

The Conduit starter (this repo, branch `harness-baseline`) implements part of
the Conduit API spec. One autonomous agent gets a fresh isolated export of the
starter, the spec, the harness instructions and the baseline results — and
implements the rest. Six evaluation suites score it (five Newman/Postman
collections + one Playwright E2E stack). Nothing is time-limited by default;
the agent runs until it finishes.

## Prerequisites (check before kicking off)

1. **Docker Engine** running and your user in the `docker` group
   (`docker ps` works). The runner re-execs under `newgrp docker` when the
   session predates the group membership, so a stale group list is handled.
2. **An inference engine for the headless profile.** The `headless` dsh
   profile defaults to the R9700 Radiance engine at `127.0.0.1:8097`
   (`qwen4-35b-a3b-uncensored-iq4r`). Check: `d-where.sh 8097` or
   `curl -s http://127.0.0.1:8097/health`. If it's down, start it per
   `AI_SETUP.md` / the `era` skill before launching.
3. **Disk on `/tmp`** — each run keeps its workspace plus trajectory/reports
   (a few GB). `df -h /tmp`.

Everything else is baked into the repo: `LLAMA_API_KEY=local`, port-collision
defaults (`PORT_API_HTTP=5100` etc. — mlflow owns 5000, engine-prometheus
9090), the no-time-limit default, and workspace preservation.

## Kick off a run

Create a branch off `harness-autoresearch-dsh`, then run the benchmark from that branch:

```bash
git switch -c <new-branch> harness-autoresearch-dsh
./build.sh Benchmark
```

`Benchmark` chains `BenchmarkRun` (the experiment) and `BenchmarkScore` (the
scoring). The experiment half: exports the frozen starter (`git archive` of
HEAD) into a fresh independent repo, writes the starter prompt + supplementary
instructions + `Docs/benchmark-baseline.md`, launches the headless dsh agent
(no time limit), then runs all six evaluation suites, saving each report
before `PathsCleanDirectories` wipes `Reports/`. After the scored suites it
also runs `TestServer` and records the merged code-coverage line-rate as
`code_coverage_percent` in the results (starter baseline: 23.81%). Results
land in `/tmp/harness-runs/<run-id>-results.json`, then `BenchmarkScore`
scores them (see *Score it* below). To run the experiment without scoring,
use `./build.sh RunExperiment` (= `BenchmarkRun`).

Useful flags: `--experiment-baseline-file F` (override the baseline),
`--experiment-timeout SECS` (re-impose a cap),
`--experiment-starter-sha SHA` (export a different starter),
`--experiment-delete` (clean the workspace up instead of preserving it),
`--experiment-workspace-base DIR`.

## Watch it live

```bash
tail -f /tmp/harness-runs/<run-id>-trajectory.jsonl | jq -r 'if .type=="tool_call" then "CMD   "+((.input.command // .input.file_path // (.input|tostring))[0:110]|gsub("\n";" ")) elif .type=="thinking" then "THINK "+((.text//"")[0:130]|gsub("\n";" ")) elif .type=="tool_result" then "RESULT" else .type end'
```

The agent's own session can also be attached:
`dsh --profile tui --session-id <id>` (id in
`~/.dsh/cream/sessions/--tmp-harness-runs-<run-id>-workspace--/`).

## Score it

`./build.sh Benchmark` already scores a fresh run. To re-score an existing
results JSON without re-running the experiment:

```bash
./build.sh BenchmarkScore --benchmark-results-file /tmp/harness-runs/<run-id>-results.json
```

Add `--benchmark-no-record` to print the score without appending to
`iterations.jsonl`. With no `--benchmark-results-file` it scores the newest
`*-results.json` under `/tmp/harness-runs`.

Score = 50 (all six suites green, complete, no skips) + alignment ≤ 30
(`scripts/alignment-audit.sh`) + time ≤ 20 (`max(0, floor(20*(90-min)/60))`;
0 at ≥ 90 min — operator decision 2026-12-14: keep as a speed incentive).
A failing run caps at 45; bonuses apply only to valid results. Each scored
run appends to `iterations.jsonl` — commit it.

## Iteration history

| Run | Date | Score | Tests | Alignment | Time | Duration | Notes |
|-----|------|-------|-------|-----------|------|----------|-------|
| run-20261213-192929 | 12-13 | (invalid) | — | — | — | 90 min cap | podman-shim era; agent burned ~60 min on sandbox/namespace wall |
| run-20261213-205611 | 12-13 | (invalid) | — | — | — | cancelled | superseded by real Docker install |
| run-20261213-222744 | 12-13 | 76 | 50 (552/552) | 26 | 0 | 150 min | first all-green run; workspace lost (pre-preservation fix) |
| run-20261214-010440 | 12-14 | **81** | 50 (552/552) | 26 | 5 | 75 min | workspace preserved; 10 stories; richest test inventory |

## Known quirks (documented, do not chase)

- **xUnit feature-flag leak**: `ListFeatureFlags_ReturnsV2FormatWithClientVisibleFlags`
  fails only in full-suite runs (parallel override leak via the assembly-scoped
  ApiFixture); passes in isolation. Pre-existing in the starter lineage,
  outside the six scored suites.
- **Baseline staleness**: `Docs/benchmark-baseline.md` was measured against
  the app code at the Docker-transition commit; harness-only commits after
  it don't invalidate it. If the *app* changes, re-measure
  (run the six suites on the starter and rewrite the file).
- **Run 3's implementation** exists only as SHAs + trajectory; its workspace
  predated the preservation default.
- The podman-era baseline (145/217, E2E 52/53) is superseded by the Docker
  measurement (146/217, E2E 53/53) recorded in `Docs/benchmark-baseline.md`.

## Where things live

- Runner + scorer: `BenchmarkRun`/`RunExperiment` and `BenchmarkScore` nuke
  targets (`Task/Runner/Nuke/Build.Experiment.cs`, `Build.Benchmark.cs`)
- Parser + audit: `scripts/parse-results.sh`, `scripts/alignment-audit.sh`
- Starter prompt (agent-facing): `scripts/starter-prompt-local.md`
- Governing spec: `Docs/benchmark-prompt.md`
- Readiness record: `Docs/benchmark-readiness.md`
- Baseline results: `Docs/benchmark-baseline.md`
- Run artifacts: `/tmp/harness-runs/<run-id>*` (workspace preserved by default)
- Score history: `iterations.jsonl`
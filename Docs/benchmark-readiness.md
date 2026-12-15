# RW Baseline Worktree — Readiness Record (Phase 1)

Date: 2026-12-13 · Machine: r9700/5060ti host · Repo: `rw-baseline-worktree`
(frozen starter `a5ca5c24` + harness restoration commits on branch
`harness-baseline`)

## 1. What was broken (evidence)

| # | Failure | Root cause | Evidence |
|---|---------|-----------|----------|
| 1 | `docker compose` targets fail: "looking up compose provider failed" | Nuke replaces (not merges) the child environment when `environmentVariables` is set → `podman-compose` (found via `~/.local/bin`) unfindable | `DbResetForce` log: `docker compose ... down` → provider lookup error; `env -i PATH=/usr/bin:/bin docker compose version` reproduces |
| 2 | sqlserver + sql-exporter containers never created | dev-deps compose used the `gelf` log driver; podman has no gelf driver | `Error: running container create option: invalid log driver: invalid argument` |
| 3 | Host port 5000 occupied by mlflow; 9090 by engine-prometheus | port collisions with always-on services | `d-where.sh` / `ss` |
| 4 | Backend test connection string hard-codes `localhost,1433` | only shifted cleanly via PORT_SQL=1433 default | `appsettings.json` |
| 5 | Newman reports lost between suites | `PathsCleanDirectories` wipes `Reports/` at every target start | known bug, fixed historically in d16830d0; runner now copies reports after each suite |
| 6 | `parse-results.sh` could report success with a missing report; skipped tests invisible | missing collection → total=0, still counted | script inspection |
| 7 | `score.sh` let a failing run exceed 45 (alignment+time bonuses added unconditionally) | contradicts GOAL.md "passing 50+ always beats failing max-45" | script inspection |

## 2. Fixes landed (all committed on `harness-baseline`)

- `a9586c98` — json-file log driver for sqlserver on podman hosts (gelf kept as a docker-only nicety, documented in the compose file).
- `d7d3334d` — runner + scoring: `run-experiment.sh` local-agent edition (git-archive export → fresh independent repo, dsh headless agent, NDJSON trajectory, PORT_* env); `starter-prompt-local.md`; `parse-results.sh` (missing/skipped/complete gates); `score.sh` (failing-run cap at 45, suite-exit gate, bonuses only on valid results); `Build.Worktree.cs` PATH/HOME passthrough.
- (follow-up) source-hygiene allow list for the starter snapshot (icon.png + oversized reference PDF) so the fresh repo's inherited pre-commit gate passes.
- Machine-level (outside the repo): `dsh --profile headless` default model switched to the live R9700 Radiance engine (`r9700-radiance-qwen4-triple-300k`, :8097, 300k ctx) via the staged-profile workflow (`dsh-cfg-apply.sh`, probe ok, rollback commit `1cad95aa`).

## 3. Baseline measurements (starter state, this machine)

Six evaluation suites, all executed green at the infra level (exit 0).
**Docker-era baseline (authoritative, 2026-12-13):**

| Suite | Assertions | Passing | Failing |
|-------|-----------|---------|---------|
| Postman Auth | 44 | 44 | 0 |
| Postman Profiles | 27 | 21 | 6 |
| Postman ArticlesEmpty | 3 | 3 | 0 |
| Postman Article | 44 | 13 | 31 |
| Postman FeedAndArticles | 46 | 12 | 34 |
| E2E (Playwright) | 53 | 53 | 0 |
| **Total** | **217** | **146** | **71** |

- The 71 failures are the expected starter-state gaps (article CRUD,
  comments, favorites, follows, feed, tags not implemented).
- Podman-era measurement for the record: 145/217 — E2E was 52/53 there
  (`NewTenantSignup_ShowsUsersNavItem` failed); under real Docker it passes.
- Non-evaluation xUnit note: `ListFeatureFlags_ReturnsV2FormatWithClientVisibleFlags`
  fails only in full-suite runs (parallel feature-flag override leak between
  test classes; passes in isolation). Pre-existing in the starter lineage.
  **Superseded 2026-12-15:** the per-story gate now includes `TestServer`
  (see `Docs/workflow.md` Phase 3 step 3d), so this test IS reached by the
  gate on every story — a low-probability scheduling flake can now surface
  in-run, and the agent investigates it per CLAUDE.md rule 9. One-attribute starter fix landed 2026-12-15 (commit `1cee6ad9`): `[Collection("FeatureFlags")]` on all four classes — RED 7/10 -> GREEN 5/5.
- Historical "526 tests" (March iterations) predate current collection/E2E
  revisions; the scored gate is relative to this baseline.

## 4. Agent harness readiness

- `dsh --profile headless` probes: connectivity OK (PONG), shell tool + file
  reads OK inside an exported workspace.
- Inference: live R9700 Radiance engine, 3 concurrent slots × 307k ctx —
  retuned today for the agent harness; no engine restart needed.
- Runner: isolated workspace (no original history/remotes), hard 90-min
  timeout, trajectory preserved as NDJSON, per-suite report saving.

## 5. Known limitations carried into Phase 2

- ~~podman (rootless) backs docker; GELF shipping to Seq is docker-only.~~
  **Superseded 2026-12-13 ~21:00**: real Docker Engine 29.10.1 + compose 5.8.1
  installed (docker.service active, user in docker group). The docker→podman
  shim was removed; the gelf log-driver workaround was reverted (Seq shipping
  restored). Long-running harness sessions predate the group addition, so
  `run-experiment.sh` re-execs under `newgrp docker` when the socket is
  unreachable by group. Baseline re-measured under Docker (see §6).
- One flaky xUnit test (above) — now reached by the per-story gate (TestServer
  is gate step 3d); it normally passes, and the agent investigates a failure
  per CLAUDE.md rule 9 rather than dismissing it.
- ComfyUI holds a lease on the 5060 Ti; the agent's engine lives on the R9700.

## 6. Docker transition addendum (2026-12-13)

Operator instruction: "Podman is podman. Docker is docker." — the shim was
removed, real Docker installed, and the benchmark re-based on it:

| Step | Outcome |
|------|---------|
| `docker version` | Docker 29.10.1, API 1.57, context default |
| `docker compose version` | Compose 5.8.1 |
| socket access | `root:docker` 660; user in docker group; stale harness sessions wrap via `newgrp docker` (guard in run-experiment.sh) |
| gelf log driver | restored (upstream state) |
| time limit | removed — agent runs until it finishes (operator instruction) |
| agent sandbox | headless profile defaults to `danger-full-access` (workspace-write's bwrap+userns broke crun; measured 60 min of namespace rebuilding) |

Baseline under Docker: see `/tmp/baseline-reports-docker/` and
`/tmp/harness-runs/baseline-results-docker.md`.
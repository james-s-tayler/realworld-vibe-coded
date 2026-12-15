# RealWorld Benchmark Campaign — Trace Analysis Report

**Status: DRAFT — campaign reset; ep6 cooking on the fully-fixed starter.**
Written 2026-12-15.
**Campaign target (operator):** 10 full, complete, **valid** runs. Invalid
runs are signal, not count. **Final ledger: 3/10 valid** (ep1 demoted to signal; ep6 76, ep7 77).
Campaign closed 2026-12-15 — see the closing analysis below. Operator
demoted ep1 (its run predated the framework fix AND the port-determinism
fix, so its starting point was never valid). Ep2/ep3 = framework-gap signal;
ep4 = killed to land the framework fix; ep5 = killed to land the port fix
(friction baseline for the A/B). Ep6 = first run on starter `2998b66d`
(full-suite overlay + deterministic ports); ep7+ chain via
`scripts/d-run-benchmark`.

---

## 1. Campaign statistics

| Ep | Run id | Starter | Score | Valid | Tests | Coverage | Commits | Agent time | Failure mode |
|----|--------|---------|-------|-------|-------|----------|---------|------------|--------------|
| 1 | run-20261214-164328-1694925 | de8ac2c6 | **76** | ✅ | 552/552 | 51.4% | 10 | 90.5 min | none — time bonus 0 (90.5 min > 90 min threshold) |
| 2 | run-20261214-182032-2299244 | de8ac2c6 | 45 | ❌ identity | 552/552 | 37.2% | 6 | 120 min | added `Test/e2e/docker-compose.Full.yml` → frozen-tree hash changed |
| 3 | run-20261214-202719-3079660 | de8ac2c6 | 45 | ❌ count | 473/473 | 38.3% | 8 | 199 min | runner's TestE2e collapsed to 2/81 (compose last-wins) |
| 4 | run-20261214-235326-4043088 | de8ac2c6 | — | killed | — | — | 0 (+2 in flight) | 47 min | operator kill to land framework fix |
| 5 | run-20261215-004738-193606 | f0c64adc | — | killed | — | — | ~2 (in flight) | ~45 min | operator kill to land port determinism; friction baseline (23 port-export + 27 newgrp tool calls) |
| 6 | run-20261215-013012-428957 | 2998b66d* | **76** | ✅ | 552/552 | 51.6% | 8 | 107.4 min | none — time bonus 0 (107 min > 90); all 7 suites exit 0 |
| 7 | run-20261215-032430-949822 | 7f48ba12 | **77** | ✅ | 552/552 | 52.0% | 8 | 85.0 min | none — **time bonus 1** (first run under 90 min); all suites exit 0 |
| 8 | run-20261215-045619-1434824 | 4511b5e2* | 45 | ❌ | 552/552* | 37.4% | 11 | 75.8 min | TestServer exit 255 — starter race (scorer-time flake; ep8's 6 in-run TestServer calls never tripped it — only ep7 observed+fixed it in-run) |
| 9 | run-20261215-061845-1807834 | d895dcb9 | 45 | ❌ | 552/552* | 37.4% | 11 | 100.6 min | IDENTITY gate — agent's `.editorconfig` encoding normalization rewrote 7 files inside the hash-gated Test/e2e tree (all suites exit 0) |
| 10 | run-20261215-080549-2342052 | b723292f | 45 | ❌ | 552/552* | 37.6% | 8 | 85.0 min | TestServer exit 255 — same race as ep8; operator verdict: ep10 followed the gate spec exactly and ran ZERO functional suites in-run (the spec omitted TestServer) — a gate-spec failure, fixed 2026-12-15 (TestServer added to workflow.md gate 3d + prompt) |

\* Ep9/ep10's 552/552 counts Postman+e2e; TestServer's functional run had 1
failure (77/78) which flips validity (ep9 via identity gate, ep10 via the race).

\* Ep8's 552/552 counts the five Postman suites + e2e; TestServer's own
functional run had 1 failure (77/78) which flips validity. The race is a
**starter defect** — and a *scorer-time* one: ep8 ran TestServer 6x in-run
and the race never fired (low-probability scheduling luck); it first appeared
when the scorer invoked the suite. Only ep7's agent observed it (in its own
gate) and fixed it in-run.

\* Starter 7f48ba12 is a docs-only delta on 2998b66d (report updates; the
Test/e2e tree and runner are byte-identical), so ep6/ep7 share one mechanism
baseline.

Scoring notes: invalid runs score `floor(passed/total × 45)` (test-score
only, no alignment/time bonuses) — hence the identical 45s. Valid ep1:
alignment 26 + time 0 + tests 50 → 76.

## 2. The framework defect (the campaign's biggest finding)

**Failure class:** evaluation-harness silent subset — the *scored* gate ran
2 of 81 E2e tests while every *in-session* gate was green.

**Root cause:** docker compose **replaces** sequence values across `-f`
files; the last `-f` file's `command` wins. The starter's `TestE2e` layered
five tier overlays (Auth→Articles→Feed→Mobile→Multitenancy) with a comment
claiming "the full set wins" — false. Multitenancy (last) won: 2 tests.

**Why it took two invalid runs to surface:** each agent *worked around it
differently*:
- **Ep1** invented the correct affordance in-workspace:
  `Infra/docker-compose.e2e-full-suite.yml` (12-namespace union) placed
  *outside* the frozen `Test/e2e/` identity tree, applied last. Its
  `Test/e2e` diff vs starter was empty → identity preserved → **valid, 76**.
  (Negative control: the fix is proven by the one run that found it.)
- **Ep2** solved E2e (81/81 in-session) but put its union overlay *inside*
  `Test/e2e/` → identity gate broke → invalid.
- **Ep3** fixed neither; its agent ran tiers individually (all green), the
  runner's re-invocation collapsed to 2/81 → invalid. 75 reasoning blocks
  spent wrestling gate scripts; slowest run (199 min, 1048 steps).

**The divergence that made both invalid:** agent-visible verification and
runner-visible verification were *different invocations of the same target*.
The gates did their job — they rejected greenness that was not reproducible
under the frozen contract.

**Fix (landed, starter `f0c64adc`):** port ep1's proven shape into the
starter — `Infra/docker-compose.e2e-full-suite.yml` applied last by
`TestE2e`; `ExperimentE2eTiers` layering removed. Prevention-ladder rung:
*make the invalid state unrepresentable* — the canonical invocation now
mechanically IS the full suite; a green-but-subset score is no longer
reachable. Doctrine ledger: `~/.config/opencode/doctrine/FACTORY.md`
(2026-12-15 entry, with negative control).

**Verification:** bucketed-port checkout — fixed invocation ran **81/81**
(53 pass on bare starter; 28 failures are exactly the stories' work).
Negative control: ep3's tier-stack invocation on the same tree ran **2**.

## 3. Failure-mode taxonomy (pre-fix, n=3 scored + 1 killed)

| Mode | Instances | Description | Mechanism that prevents it |
|------|-----------|-------------|---------------------------|
| Gated-tree edit | ep2 | Agent edits files inside the frozen `Test/e2e/` to solve a problem the frozen tree should have already solved | Full-suite overlay in `Infra/` (starter) — agent never needs to touch `Test/e2e` for the full run |
| Scored-vs-session divergence | ep2, ep3 | Agent's private gate green; runner's canonical re-run not | Same mechanism: runner and agent now share one invocation |
| Gate-script thrash | ep3 only | 75 reasoning blocks re-deriving overlay layering (ep2: 0 — it solved via one overlay file instead; ep3 never created the overlay and thrashed); 238 exit-137 mentions + 15 OOM mentions — a sqlserver OOM kill burned cycles | Affordance in starter removes the derivation task |
| Time-bonus cliff | ep1 | 90.5 min vs 90-min threshold → time bonus 0 (−6 pts) | Harness-side: none yet (candidate: raise threshold or measure differently) |

## 4. Harness/environment incidents (campaign infrastructure)

Not agent failures — operator-side boot gaps hit while launching ep5:

1. **Docker group staleness:** the opencode shell lacked group 955
   (`docker.sock` = root:docker); verification runs needed `newgrp docker`.
   The runbook already documents the runner's `newgrp` re-exec.
2. **systemd-run env stripping:** first ep5 launch died exit 127 (no PATH →
   `dsh` not found); second died exit 1 (no `DSH_HOME`/`DSH_PROFILE_DIR` →
   fresh empty `~/.dsh/profiles/headless` shadowed cream's r9700 route).
   Fixed by explicit env block on the service unit.
3. **Agent-side env friction (operator flag):** ep5 burned 23/390 tool calls
   re-exporting ports and 27 on `newgrp docker` wrappers — the starter prompt
   *instructs* the per-call export, so the friction was prompt-shaped.
   **Mechanism LANDED:** `scripts/d-run-benchmark` — engine-liveness
   fail-fast, DSH env block, `PORT_*` pre-exported at launch (runner passes
   env through; prompt's export demoted to a manual-launch pointer). Docker
   group turned out non-blocking: the agent's bash transport re-execs with
   group 955 itself (0 permission-denied results in ep5); systemd `Group=`
   on a user unit fails "Operation not permitted" — measured, not assumed.
   **A/B for the report:** ep5 = friction launch (baseline) vs ep6+ =
   mechanism launch.
4. **Scope-guard `nohup` rejection:** background jobs must use
   `systemd-run --user --unit=…` (own scope), not `nohup`/`&`.

## 5. Ranked opportunities (post-fix)

1. **~~Full-suite affordance~~ — LANDED** (f0c64adc). Test: ep5 validity.
2. **~~`d-run-benchmark` launcher~~ — LANDED** (`scripts/d-run-benchmark`,
   2026-12-15): engine-liveness check + DSH env block + PORT pre-export;
   prompt's port instruction demoted to pointer. Negative control: ep5
   (friction launch, 50 env-friction tool calls) vs ep6+ (mechanism launch).
3. **Time-bonus calibration — DATA ARRIVING:** ep1 lost the bonus at 90.5
   min (30-second overshoot), ep6 at 107 min; **ep7 landed it at 85 min
   (+1)**. The mechanism works; the question is only whether 90 min is the
   right threshold. Valid-run durations so far: 107.4 / 85.0 min — keep
   collecting (ep8+) before touching it.
4. **Identity-gate ergonomics** — ep2's mistake (edit inside `Test/e2e`) is
   now mostly unrepresentable for the full-suite case, but other
   `Test/e2e` edits (new test fixtures) still break identity silently at
   scoring time. Candidate: a cheap pre-score identity check the agent can
   run itself (the gate script ep3 invented — promote it into the starter).
5. **Coverage signal** — ep1 51.4% vs ep2/3 ~37–38%: valid full-suite runs
   more than double coverage. Coverage is not scored; worth reporting as a
   secondary metric in the campaign table (already done above).

## 6. Negative controls (mechanism inventory)

| Mechanism | Negative control | Status |
|-----------|------------------|--------|
| Full-suite Infra overlay | ep3's tier-stack invocation = 2/81 on same tree; fixed = 81/81 | ✅ proven |
| Identity gate (frozen `Test/e2e`) | ep2 added a file → invalid (gate fires) | ✅ proven |
| COUNT gate (81 baseline) | ep3 ran 473 total → invalid (gate fires) | ✅ proven |
| `newgrp docker` re-exec (runbook) | pre-fix shells hit `permission denied` on socket | ✅ documented + hit |
| d-run-benchmark env block | ep5 launches 1 & 2 died on stripped env | ⏳ candidate |

## 7. Pending sections (ep5–10)

- Per-run stats rows + validity outcomes.
- Does the framework fix hold? (ep5 = hypothesis test; expect valid.)
- New failure modes on the fixed starter (taxonomy growth).
- Final ranked opportunities with 10-run evidence.
- Time-bonus calibration data (durations of valid runs).

---
*Sources: `/tmp/harness-runs/campaign.log`, `iterations.jsonl`,
`run-*-results.json`, session traces under `~/.dsh/cream/sessions/`,
`ep[1-5]-benchmark.log`.*

---

## Closing analysis (campaign complete, 2026-12-15)

**The mechanism campaign is a clean result.** On the fully-fixed starter
(`2998b66d`: full-suite overlay + deterministic ports), five episodes ran:

| Ep | Score | Valid | Failure class |
|----|-------|-------|---------------|
| 6  | 76 | ✅ | — (107.4 min) |
| 7  | 77 | ✅ | — (85.0 min, first time bonus) |
| 8  | 45 | ❌ | starter xUnit race (FeatureFlags parallel classes) |
| 9  | 45 | ❌ | identity gate vs harness encoding churn |
| 10 | 45 | ❌ | starter xUnit race (same as ep8) |

**Zero agent-caused invalids.** All three invalids trace to *starter/harness*
defects — and none of them is a fair measure of agent behavior:

1. **xUnit feature-flag race (ep8, ep10) — a scorer-time flake.**
    `[assembly: AssemblyFixture(typeof(ApiFixture))]` makes ONE app instance
    for the whole assembly; its `FeatureFlagOverrideProvider` (Configuration-
    Provider over a mutable dict) is global config. `FeatureFlagOverrideTests`
    mutates it and clears in Dispose; with `parallelizeTestCollections=true`
    and no `[Collection]` attribute, xUnit runs the FeatureFlags classes in
    parallel and races `ListFeatureFlags`. The race is low-probability
    scheduling luck: **ep8 ran TestServer 6x in-run and it never fired** (it
    first appeared when the scorer invoked the suite); ep10 didn't run
    TestServer in-run at all. Only **ep7 observed it** (it fired in ep7's own
    gate) — ep7 quoted the readiness doc's "known flaky test" note,
    investigated per CLAUDE.md rule 9, A/B'd ep6's green run, diagnosed the
    mechanism, and fixed it with the collection attribute. One attribute makes
    the invalid state unrepresentable — **FIXED 2026-12-15** (commit
    `1cee6ad9`): `[Collection("FeatureFlags")]` on all four classes; negative
    control RED 7/10 pre-fix -> GREEN 5/5 post-fix + independent 14/14
    confirmation; full TestServer 78/78 + 155/155 green.
2. **Identity gate vs encoding churn (ep9) — FIXED 2026-12-15** (commits
   `f51c1f6a` + `5fa63e80`): the identity hash is now encoding-normalized
   (BOM stripped, CRLF→LF before hashing — negative control red→green, 17/17)
   and the starter's 12 violator files were aligned with `.editorconfig`
   (byte-identical to ep9's post-normalization tree). Ep9 re-scores
   **45 invalid → 76 valid**; campaign valid count on re-score: 4/10.

**Two candidate starter fixes, both operator decisions:**
- Add `[Collection("FeatureFlags")]` to the four FeatureFlags test classes
  (makes the race unrepresentable).
- Make the identity hash encoding-normalized (ignore line-ending/BOM-only
  diffs) or align starter encodings with `.editorconfig`.

**Time-bonus data (valid runs):** 107.4 min (ep6, no bonus), 85.0 min (ep7,
+1). The 90-min threshold splits the two; ep7 shows sub-90 is achievable.

---

## Inefficiency analysis — valid traces (2026-12-16)

Traces mined: ep1, ep6, ep7, ep9 (campaign valids; ep9 = valid-on-rescore)
plus two pre-campaign valids (run-20261213-222744 = 76 @ 150 min;
run-20261214-010440 = **81 @ 75.5 min, 10 commits — the efficiency + score
benchmark**). Event counts: 2,789–4,586 events / 623–1,007 tool calls.

**Healthy baseline first:** zero identical-cmd-same-result repeats in any
trace (no stuck loops — every repeat reflected evolving state), no sleep
blind-polling, no context compactions. The inefficiencies below are
*structural*, not thrash.

### 1. Ad-hoc data extraction is the top repeated pattern (mechanism gap)
Python heredocs parsing JSON/logs: **ep1 98, ep6 65, ep7 57, ep9 74, pre81
113** calls. Targets: Postman collection JSON (ep9: **25 re-parses of the
same files**), TRX/Report.md results, Serilog logs, i18n en.json.

**Corrected framing (operator pushback):** the published Report.md ALREADY
carries failed test name + full message + stack trace per failure — the
race-era report's line 3082 holds the exact campaign signature. The gap is
**surfacing, not generation**: `ExtractReportSummary` deliberately truncates
at the first `---` (by design — the PR comment shows counts, "the full report
won't scale"), and `PrintReportSummary --agent` prints only that summary, so
the agent digs the 3600-line report (or the TRX) for the failure lines.
**Candidate (shrunk):** extend the *agent-facing* path — `PrintReportSummary`
or an agent-only failures tier — to append failed test names + first message
lines; the data is already in the file the extractor reads. Leave
`ExtractReportSummary` alone (CI/PR design). The Postman-collection parsing
(endpoint discovery, ep9 x25) is a separate class this does not cover.

### 2. `newgrp docker` wrapper tax — 40/53 build.sh calls in ep9 (28–41 per
run). Confirmed necessary *today* (agent shells lack the docker gid; socket
perms changed Dec 13) but it is pure environmental friction: every gate call
pays a re-exec. **Candidate:** `build.sh` self-re-exec under the docker group
when the socket is unreachable (run-experiment.sh already does exactly this
for its own shell — the mechanism exists, it just hasn't been generalized to
the agent's shell path).

### 3. Lint-fix round-trips (ep7: LintServerFix ×7 + LintClientFix ×6).
The agent writes code that isn't format-clean, then pays fix→verify cycles.
**Candidate:** a pre-commit formatter hook (or documenting `LintFix` as the
first move after a batch of edits) would collapse these.

### 4. Migration-add churn (pre81 8, ep7 6, ep1 3 DbMigrationsAdd calls).
Incremental migration adds across stories; occasionally re-added. Low
severity — migrations legitimately grow per story — but batching guidance
("one migration per story, name it after the story") would cut re-adds.

### 5. PROGRESS.md re-reads (ep6 ×12, ep9 ×9) — near-necessary (context
recovery between stories is the design), but ep6's 12 suggests it re-reads
after its own writes; a "current story" pointer line at the top would let
one read serve.

### 6. Gate cost is the wall-time floor (by design, not waste).
Scoring phase: ~6.5 min (measured ep6/ep7). In-run: 46–97 build.sh calls per
episode, mostly the mandated per-story gate (LintAllVerify + BuildServer +
5×Postman + TestE2e ≈ 8 targets × ~9 stories). TestE2e ~70 s, each Postman
tier ~50–60 s. The ratchet is the point; the only lever is tier targets
("run the tier matching your current work" is already in workflow.md —
ep6/ep7/ep9 used them; ep1 leaned on full stacks).

### Correlates worth watching
- **pre81: 623 calls, 75.5 min, score 81** — the leanest AND the best. Its
  profile: 8 migration adds but only 10 job_output polls, 0 lint-fix loops.
- Campaign valids cluster at 839–958 calls / 76–77; ep9 (632 calls) is the
  leanest campaign run. Call-count ↔ score correlation is suggestive, not
  proven (n=6, and pre-campaign runs had different starters/gates).
- job_output polling varies wildly (ep1 34, ep7 20, ep6 13, ep9 0) — agents
  that background gates poll more; ep9's zero suggests it waited inline.
  Neither pattern dominates; not actionable yet.

### Proposed mechanisms (ranked by expected payoff)
1. `TestSummary` target (retires ~60–100 heredoc calls/run).
2. build.sh docker self-re-exec (retires 28–41 newgrp wrappers/run).
3. Pre-commit format hook or LintFix-first guidance (retires ~13 fix loops
   on lint-churny runs).
4. PROGRESS.md current-story pointer (small).

# Formal verification initiative — closure, operator acceptance, and integration (rev. 2)

> Revision 2 (2026-12-17): adversarial self-review corrected three material
> points — the recording **order** (the review decisions fingerprint the
> report, so acceptance must be recorded last), the **rejection semantics**
> (a rejected review forces rework and keeps the strict gate red; it is not a
> softened pass), and the **integration prerequisite** (main carries a
> backport commit the branch lacks). The optional preflight check was
> downgraded to an honestly-scoped candidate.

## Context

Five rounds of formal verification and correctness work have landed on
`tla-plus-integration` (round-5 commit `a9f66385`). The independent review of
2026-12-17 established, on the current bytes:

- `./build.sh TestTlaPlus` green (all four scenarios; smoke ACCEPTED;
  transaction/pipeline/audit satisfied at every model, control, witness and
  trace stage, held only by the WF015 pending-review allowance).
- `./build.sh TestServer` 409/409 (233 unit + 7 integration + 169 functional).
- `./build.sh TestTlaPlusAcceptance` blocked, not failed: the three
  correspondence reviews are `pending` at `origin: human` — the strict gate's
  honest state until the operator decides.
- The obligation ledger (`formal/verification/obligations.json`, schema 2,
  19 entries) validates mechanically: 12 corrected-and-enforced (every cited
  artifact exists; enforcement targets participate in real Nuke targets),
  3 conditional-future-hazards, 1 authorized-deferrals, 1
  unenforced-assumption, 1 partially-corrected, 1 outstanding-operator-decision.
- The branch is 42 commits ahead of `main` and 1 behind: `main` carries
  `b615885f` (backport: FeatureFlags collection fix, TestServer --Filter,
  port determinism) that the branch lacks.

The subsystem has reached diminishing returns: the remaining ledger entries
are operator decisions, dormant hazards under today's configuration, and
recorded observations — not engineering gaps. This prompt closes the
initiative rather than starting round 6.

**Execution order matters.** The review decisions fingerprint their inputs —
including `Docs/System/FormalVerification/verification-report.md` and
`spec-review-notes.md`. Any edit to a fingerprinted surface after a decision
is recorded stales it (WF015). Therefore: reconcile and write first, record
the operator decisions **last**, run the strict gate lastest.

Load our house skills and doctrine:

- `formal-verification-engineering`
- `harness-engineering`
- Factory doctrine

## Objective

Close the TLA+/TlaLink formal-verification initiative: absorb main's
divergent commit, reconcile the obligation ledger to a final state in which
every entry carries an accurate status and recorded decision, decide the
recorded observations, write the closure addendum, convert the pending
human-authority decision into a recorded outcome, and integrate the branch —
preserving every established guarantee and the mechanisms that keep them
alive.

The deliverable is a **completed, accepted subsystem** whose regression
protection outlives the initiative: `TestTlaPlus` in the pre-commit hook
(its formal surface is derived from the component declarations, so bound
sources outside `formal/` cannot evade it), the obligations-ledger validator,
the pinned cfg diagnostics and the review freshness discipline all keep
working after closure.

## Working environment

- Repository: `/run/media/me/big_monster/source/realworld-vibe-coded`
- Branch: `tla-plus-integration` (verify before beginning; preserve unrelated
  changes)
- Read first: `Docs/System/FormalVerification/verification-report.md` (§20
  especially, and the round-4 process note on recording order),
  `formal-verification.md`, `correspondence-review-material.md`,
  `formal/verification/obligations.json`, and this prompt's parent review.
- Do not modify the reference repositories (`tlalink-container`,
  `resource-aware-execution`). No system-wide upgrades.

## 1. Sync with main (authorized)

`main` carries `b615885f` (FeatureFlags collection fix, TestServer --Filter,
port determinism) that the branch lacks. Merge (or rebase onto) main into
`tla-plus-integration` before anything else, resolving conflicts with the
branch's test-infrastructure changes; the port-determinism commit touches the
same test surface the formal trace stages compile against. Re-run
`./build.sh TestServer` after the sync — the result must stay green with
per-assembly counts reconciled. If the sync surfaces a conflict in a
fingerprinted formal surface (bound sources, spec, scope, workload), note it:
it re-opens the correspondence reviews, which is expected and handled by
step 5's ordering.

## 2. Final ledger reconciliation (authorized)

Reconcile `formal/verification/obligations.json` so no entry is ambiguous at
closure:

- Re-verify every `corrected-and-enforced` entry's evidence, criteria and
  enforcement artifacts against the current bytes (the validator already
  checks structure; re-check the *semantics* — does each cited test still
  fail without the mechanism? Where a reintroduction check is cheap, run it;
  where a round-4/5 battery already pinned it, cite that evidence).
- Confirm the 3 `conditional-future-hazards` entries' conditions are recorded
  precisely enough that a future agent knows what activates them.
- Confirm `audit-attempt-identity`'s deferral precondition stands (it is
  dormant while automatic retries stay disabled).
- The ledger must end with every entry in one of the seven statuses and no
  entry whose status overstates its evidence.

If reconciliation finds a misclassification, correct it with evidence —
promotion and demotion both require executable grounds, never review opinion
alone.

## 3. Recorded observations — dispositions (agent prepares, operator decides)

Four observations were recorded-not-corrected in round 5 (§20.9) and the
round-4 review (F5/F6). Present each to the operator with its consequence
and the smallest change it would imply; record the decision (correct /
accept / defer) in the ledger or the report addendum:

1. **SqlException command timeouts classify CriticalError (500), not the
   timeout family (503)** — operator-visible mapping change.
2. **`LoggingBehavior` maps `Canceled` to Error severity** — cosmetic.
3. **Audit.NET's disposal persistence is token-unbounded** — containment
   already makes the hazard observable rather than outcome-replacing; a
   provider-level policy is the only fix.
4. **The audit record's `Exception` field is message-only** (type lost) —
   changes the persisted record's shape.

Do not correct any of them without the operator's decision; each touches
operator surface (HTTP mapping, log volume, record shape).

## 4. Closure addendum §21 (authorized — before the decisions are recorded)

Write the closure addendum in `verification-report.md` **before** recording
the operator decisions (ordering rule above). It restates the claim at the
strength the evidence supports: what is verified, what is assumed, what the
mechanisms keep true after this branch lands, and what is explicitly NOT
established (bounded domains, single-request models, Audit.NET internals,
cross-request contention, query read-only). Carry the per-assembly test
counts inline — the E2E/Postman artifact directories are cleaned on every
build (`PathsCleanDirectories`), so the report itself is the durable carrier
of the sweep's numbers.

## 5. Operator acceptance of the three correspondence reviews (operator decision — recorded LAST)

The three substantive obligations (`transaction-correspondence`,
`pipeline-correspondence`, `audit-correspondence`) are `pending` at
`origin: human`. The review material is
`Docs/System/FormalVerification/correspondence-review-material.md` (nine
review items per obligation; the exact operator-only approval commands are
at its end).

Procedure:

1. Present the review material to the operator (concise summary + pointer;
   the operator reads the document itself).
2. For each obligation, record the operator's genuine decision — `accepted`
   or `rejected` with rationale — through the operator-only path. Do not
   record approval on the operator's behalf; do not re-record an agent
   decision as human.
3. **Semantics of a rejection:** the dev-gate classifier treats
   stale/origin-mismatch/rejected as unexpected — only `pending` is the
   honest blocked state. A rejected obligation falsifies the correspondence
   claim: the scenario needs rework, and the strict gate stays red until an
   accepted review exists. Do not soften the gate to make a rejection pass.
4. Recording a decision edits no fingerprinted surface other than the
   decision file itself — verify that no step-1..4 edit lands afterwards
   (if one must, re-record).

Authorized: running the suite, recording the decisions the operator gave,
reporting. Operator decisions: the three dispositions themselves.

## 6. Integration (operator decision, with a defined sequence)

1. With the sync (step 1) done and the decisions recorded (step 5), run the
   full local test surface per §10 of the report (per-assembly accounting;
   no aggregate without the breakdown). Note: the E2E/Postman artifact dirs
   are cleaned per build — capture counts in the addendum, not in the
   artifacts.
2. Present the branch summary (what landed across five rounds:
   infrastructure, correspondence hardening, defect closures D-X/D-E/D-H,
   round-5 closure, obligation ledger) and the integration options
   (merge / squash / PR).
3. The operator decides the integration shape. If merging: the pre-commit
   hook's derived-surface `TestTlaPlus` gate and the `.husky` wiring must
   survive the merge unchanged — verify by committing through the hook on
   the target branch.

## 7. Optional candidate: bound-action structural preflight (operator approval)

Round 5's adversarial battery (E2) found one failure class: a model action
declared in the charter, the `@link` and the fairness set but **absent from
`Next`** — declared but never a model behaviour. Honest scope note: the class
was observed **once**, was caught within the round by the independent
battery, and is already carried mechanically by the trace stage (TL511) and
the witnesses stage — so this is detection-*earlier* (preflight instead of
run), not a missing guarantee. Per the promotion discipline (a mechanism is
earned after a second observation), build it only if the operator approves:
a doctor-stage structural check — every `@link`-bound model action (not
captures) appears in the model's `Next` — with a negative control (the
pre-fix round-5 state must fail the check). It joins the existing doctor
phase; no new Nuke target.

## Constraints

- **No new specifications, scenarios, invariants or controls** unless a
  defect found during closure demands one (name the defect first).
- No new obligation-management machinery; the ledger + validator is it.
- Keep automatic retries disabled; no outbox; no application redesign.
- Do not weaken or bypass verification requirements (WF004 pins, WF015
  freshness, pinned diagnostics).
- All verification stays local; no CI activation.
- No new `Test*` Nuke targets.
- Do not represent harness-level guards as authenticated security boundaries.
- Do not record human approvals on behalf of the operator.

## Acceptance criteria

1. The branch contains `main`'s `b615885f` (or an equivalent recorded
   resolution); post-sync `./build.sh TestServer` is green with per-assembly
   counts reconciled.
2. The three correspondence reviews carry recorded operator dispositions
   (recorded after every fingerprinted-surface edit — verify freshness), and
   `./build.sh TestTlaPlusAcceptance` is **ACCEPTED**. A rejected obligation
   instead carries a rework plan and the gate's red state is explained by
   the rejection (not softened).
3. `./build.sh TestTlaPlus` green; every prior control still rejects with its
   pinned diagnostic (the full sweep, no stage skipped).
4. `ObligationsLedgerTests` green; every ledger entry carries an accurate
   status; the printed outstanding list contains only entries with recorded
   decisions/conditions — no silent deferrals.
5. The four observations carry recorded operator dispositions.
6. §21 closure addendum exists and carries the per-assembly sweep counts
   inline (the artifact dirs are ephemeral).
7. The optional preflight check, if approved, ships with its negative
   control; if not approved, its candidate status is recorded in the
   addendum.
8. The integration decision is recorded and executed; the pre-commit
   `TestTlaPlus` gate is verified functional on the target branch.
9. Doctrine: the closure lands as durable capabilities (the ledger
   validator, the pre-commit gate, the review freshness discipline) — record
   the propagation decision for any lesson the closure round itself produced.

## Final report

A concise closure report: the final obligation ledger state, the operator
dispositions, the final test sweep (per assembly, inline), the integration
outcome, and the claim-chain summary — one paragraph per link of the chain
(specification → model → check result → negative controls → implementation
correspondence → acceptance gate → human authority), each naming the
mechanism that keeps it honest after closure.

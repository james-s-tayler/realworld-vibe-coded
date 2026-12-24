# Correspondence review material — operator approval

This document is the review material the operator reads to decide the three
substantive correspondence obligations, which were promoted to
`origin: "human"` in phase 8. Each obligation carries the nine items the
review requires; the exact approval commands are at the end.

The obligations are **not** approved by the agent. The agent recorded them
`disposition: "pending"` (origin `human`) so the development path's WF015
allowance stays honest while strict acceptance remains blocked. The operator's
genuine approval re-records each with `disposition: "accepted"`.

The agent-authored decisions that predate the promotion are preserved as
append-only evidence in `formal/verification/reviews/<obligation>/` and are
**not** rewritten as human approvals.

---

## 1. `transaction-correspondence`

**Intended contract.** The `TransactionProtocol` model: an attempt lifecycle
`begin → transaction creation → handler execution → outcome-agnostic completion
→ observed handler outcome → result branch → commit/rollback → settle`, plus
the failure executions (result-failure: rollback observed at the branch's
post-rollback log; commit-failure: commit fault honestly classified as an
unknown database outcome). Native TLC outcomes alone do not establish C#
correspondence.

**Actual implementation correspondence.** The real C# —
`TransactionBehavior.cs` + `UnitOfWork.cs` — is compiled by TlaLink and driven
by `TransactionTrace.cs`. The attempt lifecycle is observed at the bound
statements. The handler outcome is **independently observed**: the statement
after the operation declaration captures the actual returned `Result` status
(`string observedStatus = result.Status.ToString();`) into the `HandlerOutcome
Observed` binding, *before* the commit/rollback decision. The result branches
are hidden, but each now requires the mapped observed outcome to equal its own
— so neither the transaction decision nor a hidden branch can substitute an
outcome the observation contradicts (a commit-on-failure mutant is rejected
because the observed status contradicts the commit branch). The failure
executions are valid model executions.

**Independent observation boundaries.** The trace is prefix-validated (TLMatch):
steps after the last recorded event are not required. Events are recorded at
the bound statements, not inferred. The handler outcome is observed at its own
statement (`HandlerOutcomeObserved`), not reconstructed from the commit/rollback
path — the round-2 correction to the earlier infer-from-outcome description.

**Terminal-state evidence.** `evidence/tlaplus-dev/transaction/` — the healthy
trace, the commit-failure and result-failure traces, the control rejections, and
`CancellationSafety` (a cleanup-raced attempt settles with a recorded outcome).

**Hidden-step assumptions.** Result branches are hidden; they are constrained
by the independently observed handler outcome (each branch requires the mapped
`observedOutcome` to equal its own) and discriminated by the recorded
commit/rollback path and the branch guards. Documented capability limits:
lambda-carrying statements are not capture sites, `await using` declarations are
not completion points, `if` statements are not capturable; each binding deviation
lands on a semantically equivalent moment (scope.json `hidden_actions` + report
§5, §13.1).

**Environmental assumptions.** One request per workload execution. The
commit-failure workload closes the physical connection, so the catch branch's
rollback throws before `Discard` — the persisted record carries no
`TransactionStatus`; the workload asserts that actual behaviour, not the
intended discard.

**Actual implementation mutation results.** Commit-failure knob → rejected
(TL511, no witness); result-failure → passed; corrupt → rejected; the
cancellation controls pin `CancellationSafety`.

**Remaining limitations.** No cancellation trace mode — cancellation is
model-control-carried (`transaction-control-cancel` → `CancellationSafety`), not
implementation-traced. The commit-failure workload asserts actual behaviour
(record persists unfielded), not the intended discard.

**Exact decision requiring human approval.** Approve (or reject) the
transaction correspondence claim under human authority, and decide
**D-X** (should resource cleanup use a non-cancelled token so the original
failure is preserved?) and the handler cancellation status mapping (**D-H**).

---

## 2. `pipeline-correspondence`

**Intended contract.** The `RequestPipeline` model: the pipeline position
machine `Tracing → Logging → Transaction → ExceptionHandling → Handler → Ret*
unwind → PipelineDone → Responded`, the query pass-through (`return await
next(cancellationToken);` bypassing the transaction), and the registration
order derived from the real `MediatrConfigs`.

**Actual implementation correspondence.** The behaviours (`Tracing`, `Logging`,
`Transaction`, `ExceptionHandling`) are compiled and driven by
`PipelineTrace.cs` in both command and query modes. The registration order is
derived at runtime from the real `MediatrConfigs` (not a hand-built copy),
mapped onto the workload's type identities by `FullName`. The query path is
observed: `SendQueryRequest → EnterLogging → QueryTransactionEntry →
InvokeHandler → QueryHandlerResultCaptured → ExitLogging → QueryRequestCompleted`
— the transaction is bypassed, not entered.

**Independent observation boundaries.** Prefix-validated trace; events recorded
at the bound statements; distinct bound variables per existential so a
multiply-defined symbol cannot masquerade as a proof.

**Terminal-state evidence.** `evidence/tlaplus-dev/pipeline/` — the command
trace (9 events) and the query trace (`pipeline-trace-query`, 7 events), plus
the registration-mutation traces.

**Hidden-step assumptions.** Result branches hidden; `return`/`throw` are
invoke-only; an observed action cannot also be hidden (TL101); hidden endpoint
names are unprefixed while required bindings are prefixed.

**Environmental assumptions.** The derived registration must be mapped onto the
workload's own `typeof()` identities by `FullName` — scratch closed generics
resolve to different load-context identities, so registering them directly
silently produced a 4-event trace instead of 9. The generated project references
prebuilt server DLLs, so a `MediatrConfigs` change only reaches the derivation
after a `BuildServer` rebuild.

**Actual implementation mutation results.** Three distinguishable rejection
carriers: reorder (Transaction before Logging) → **TL511** behavioural rejection
(the trace genuinely nests differently); omit `TransactionBehavior` → workload
membership throw → **TL520** registration-test rejection; duplicate
`return await next()` token → **SP001** structural binding rejection.

**Remaining limitations.** The commit-branch-only exit is a narrowed claim
(commit-branch-only binding, not complete pipeline coverage). The
registration-test rejection is a membership throw, not a behavioural rejection —
the three carriers are reported distinctly, not collapsed.

**Exact decision requiring human approval.** Approve (or reject) the pipeline
correspondence claim under human authority, covering the command path, the query
pass-through, the runtime-derived registration, and the three rejection
carriers — accepting the narrowed commit-branch-only exit claim as stated.

---

## 3. `audit-correspondence`

**Intended contract.** The audit correspondence: the `DatabaseTransactionEvent`
audit record is written by `UnitOfWork` (the only writer), carrying the
transaction status, and the persistence-outcome and persistence-failure
executions are modelled.

**Actual implementation correspondence.** `UnitOfWork.cs` writes the
`DatabaseTransactionEvent` via `AuditScope.CreateAsync` (line 61) and stamps the
status (`Committed` / `RolledBack` + exception). The audit trace and the
persistence-failure trace are driven by `TransactionTrace.cs` and validated
against the model.

**Independent observation boundaries.** Prefix-validated trace; the audit record
is observed at the write site; `VerifyAuditOutcomeRecord` asserts the expected
status per mode (`NoRecord` for query — the query opens no transaction).

**Terminal-state evidence.** `evidence/tlaplus-dev/audit/` — the audit trace and
the persistence-failure trace, both passed.

**Hidden-step assumptions.** The result branch is hidden but discriminated by
the recorded path; the `Discard` on the failure-Result branch is mutation-proven
(adding `scope.Discard()` to that branch rejects 1 of 163 unit tests).

**Environmental assumptions.** The audit infrastructure is the environment's
`AuditScope`; whether the record is discarded when the cleanup rollback throws
is the environment's behaviour, not a protocol guarantee.

**Actual implementation mutation results.** The corrected assertion
(`DatabaseTransactionEvent`) + companion exception-path regression test; the
discard mutation proof above; the persistence-failure trace.

**Remaining limitations.** When the cleanup rollback throws (commit-failure's
closed connection), `Discard` is never reached and the record persists
unfielded — asserted actual behaviour, not the intended discard. Retried
attempts would share the correlation id (finding 4, deferred — attempt identity).

**Exact decision requiring human approval.** Approve (or reject) the audit
correspondence claim under human authority, and decide **D-E** (strengthen the
audit infrastructure — discard-before-rollback or nested scopes — so the outcome
record is discarded even when the cleanup rollback throws, or accept the
asserted actual behaviour?) and **D-R** (retry policy — production now enables
`EnableRetryOnFailure(maxRetryCount: 1)` with fresh attempt state and an
explicit cancellation-admission guard; the operator is asked to confirm that
bounded retry scope and to decide whether the remaining per-attempt entity-event
identity obligation is accepted as a separate architectural deferral).

---

## Approval commands

The operator records genuine approval with `--origin human` and
`--disposition accepted`. Run each through the pinned container:

```sh
# transaction-correspondence
scripts/run.sh --engine docker --workspace . --evidence evidence/tlaplus-dev \
  --network none --workspace-rw -- shell -c \
  "cd /workspace && tlalink record-review \
     --project formal/tlalink.project.json \
     --obligation transaction-correspondence \
     --reviewer <operator> --origin human --disposition accepted \
     --rationale '<why approved>' \
     --evidence ../Docs/System/FormalVerification/verification-report.md \
     --evidence ../Docs/System/FormalVerification/spec-review-notes.md \
     --evidence ../Docs/System/FormalVerification/correspondence-review-material.md \
     --evidence scope.json"
```

Repeat with `--obligation pipeline-correspondence` and
`--obligation audit-correspondence`. Then:

```sh
./build.sh TestTlaPlusAcceptance --agent   # strict acceptance must now be ACCEPTED
```

Until those three `accepted` records exist, `TestTlaPlusAcceptance` reports
`NOT ACCEPTED (pending)` — the honest blocked state — while `TestTlaPlus`
(normal development verification) passes via its WF015 pending-review allowance.
---

## Round-4 addendum (2026-12-16) — decisions landed; the material's history

The "exact decision requiring human approval" above (D-X, D-H) was decided
and landed in round 4 under the operator's authorisation, together with D-E:

- **D-X**: cleanup runs on an independent, bounded cancellation token;
  transaction creation is decoupled from the request token; a failed cleanup
  no longer masks the original failure.
- **D-E**: the exception path records a truthful outcome instead of
  discarding — `RolledBack` when the cleanup confirms; an unclassified record
  carrying the `Exception` field when the cleanup itself fails. The
  commit-failure workload's "record persists unfielded" assertion remains
  valid (the uncertain form); the pre-round-4 "intended discard" description
  is history, pinned by the `ExceptionPathRecordsOutcome=FALSE` control.
- **D-H**: `OperationCanceledException` classifies as `ResultStatus.Canceled`
  → HTTP 499, distinct from `CriticalError` → 500.

The claims above now have production enforcement: five DevOnly scenarios
(`test-framework`) run these behaviours through the real pipeline, observed
by raw SQL and audit-file read-back (report §19.4). The re-recorded pending
reviews (append-only history) carry rationales describing these changes; the
material's earlier sections are the round-2/3 state they reviewed.

---

## Round-5 addendum (2026-12-17) — re-recorded material

The three correspondence reviews were re-recorded against the round-5 bytes
(the 2026-12-16T14:11 receipts went stale — six fingerprinted surfaces
changed: TransactionBehavior.cs, UnitOfWork.cs, TransactionTrace.cs,
TransactionProtocol.tla, scope.json, Result.cs). What each review attests to
on the current bytes:

- **transaction-correspondence**: the admission guard (pre-cancelled token →
  Result.Canceled before the attempt log — no transaction acquired, no
  handler executed, no record) maps to `CancelBeforeEntry`; the pre-cancelled
  trace stage conforms (CancelBeforeEntry → CommandSettled NoRecord) and the
  defect-world control rejects with the pinned TLC2116 diagnostic. The
  unit-of-work lifecycle is finally-contained (scope-then-transaction;
  secondary failures logged, never propagated; the masking, misleading-
  outcome and failure-path-symmetry fixtures pin it). The result branches
  remain discriminated by the recorded commit/rollback path and the branch
  guards.
- **pipeline-correspondence**: cancellation classification is by attributed
  token — the shared classifier; ExceptionHandlingBehavior and the global
  handler agree (internal-token cancellations join the 503 timeout family,
  not the client-closed status); the request token reaches the handler; the
  query pass-through is unaffected; round-4's parity (commit-phase OCE →
  global handler) holds.
- **audit-correspondence**: the audit record's persistence failure is
  contained (logged, never propagated over the attempt's outcome); the
  record's absence is the honest forensic fact; `AuditPersistenceObserved`'s
  escape flag remains unconstrained (observed fact either way); the
  correlation enrichment is unchanged.

The operator decision (approve/reject, origin human) remains outstanding —
the strict gate stays blocked (honest rc=255, not failed) until it lands;
the dev gate reports the pending state.

## Round-6 addendum (2026-12-17) — re-recorded material (second pass)

The transaction-correspondence review was re-recorded again against the
round-6 final bytes (the first round-6 pass predated the ack-lost stage and
the docs; the prompt requires the fingerprinted material finalized BEFORE
the marker refresh). What the review attests to on the current bytes:

- **transaction-correspondence**: the commit statement is now the seam
  `CommitOwnedTransactionAsync` — the three commit captures (CommitIssued /
  CommitConfirmed / CommitFaultObserved) bind to it. An issued-but-
  unconfirmed commit claims NO classification (the CommitIssued fact + the
  Exception field); the new commit-ack-lost trace stage conforms
  (BeginAttempt1 -> ... -> CommitIssued -> CommitFaultObserved ->
  CommandSettled) with the workload independently observing the surviving
  committed effect. The fault-injection abstraction establishes the
  framework's reaction, not the provider's behaviour (the claim's new
  assumption). The fault capture's action was renamed
  `CommitFailsBeforeCommit` -> `CommitFaultObserved` post-review (name-only:
  the capture observes the statement's fault, not the database fact — the
  old name asserted the database fact, which the ack-lost emission
  contradicts). The admission boundary, the lifecycle containment and the
  result-branch discrimination are unchanged from the round-5 addendum.
- **pipeline-correspondence / audit-correspondence**: unchanged inputs —
  the round-5 addendum's readings still hold on the current bytes (no
  fingerprinted-surface change for those obligations beyond the shared
  sources; their markers were re-recorded only if their fingerprints moved).

The operator decision (approve/reject, origin human) remains outstanding —
the strict gate stays blocked (honest rc=255, not failed) until it lands.

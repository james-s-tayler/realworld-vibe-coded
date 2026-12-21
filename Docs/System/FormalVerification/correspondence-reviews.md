# Correspondence review material

The human-facing review material for the three recorded correspondence
obligations (`formal/component-{transaction,pipeline,audit}.json`
`obligations[]`; decisions in `formal/verification/reviews/`). For each
obligation: the intended behavioural contract, its relationship to the
implementation, the observation points used, the assumptions required, what
the model checker establishes, what TlaLink establishes, the known coverage
limitations, the relevant mutation evidence, and the decisions requiring
approval.

**Recorded authority.** All three obligations were promoted to
`origin: "human"` (round-2 phase 8). The agent-recorded `accepted` decisions
that predate the promotion are preserved as append-only evidence in
`formal/verification/reviews/<obligation>/`; the implementing agent then
re-recorded each as `disposition: "pending"` under `origin: "human"` so the
development path's WF015 allowance stays honest while strict acceptance remains
blocked. `TestTlaPlusAcceptance` reports `NOT ACCEPTED (pending)` until the
operator records genuine approval — the exact commands are in
[`correspondence-review-material.md`](./correspondence-review-material.md). The
mechanism enforces **origin consistency**: a review whose origin does not match
the obligation's declared origin reads as `origin-mismatch` (WF001). Pending,
accepted and rejected are distinct states; pending is an outstanding obligation,
not a satisfied requirement. (Whether the origin check is an enforced authority
boundary or a caller-supplied declaration is investigated under finding 2 —
report §18.)

**Round-7 update.** The correspondence inputs now include the production retry
helper and registrations, the SQL Server-backed trace workload, the dedicated
retry model inputs, and `TlaPlusVerification.cs`. The final aggregate run
completed all declared stages, and the current agent-recorded `pending`
decisions produce the development gate's expected WF015 classification while
its acceptance reports remain `not-accepted`. Strict acceptance still requires
genuine operator approval. The
review material also records the unresolved non-idempotent recovery, concurrent
deduplication, and command/tenant identity obligations rather than implying
that model checking proves them.

---

## 1. `transaction-correspondence`

**Intended behavioural contract.** The real C# transaction lifecycle
(`TransactionBehavior` → `IUnitOfWork`/`UnitOfWork` → EF Core transaction)
corresponds to the `TransactionProtocol.tla` model: an attempt begins at the
command-path entry, the transaction is created with the audit scope, the
handler executes, its completion is observed outcome-agnostically, the
result branch (success / failure / duplicate-key / thrown exceptions) is
selected, and the command settles only on the recorded commit or rollback.
A commit is issued only on a successful `Result`; a commit fault is
classified as an *unknown* database outcome (never a claimed rollback); the
transaction is disposed on every path.

**Relationship to the implementation.** The bound sources are the real
framework files — `App/Server/src/Server.SharedKernel/MediatR/TransactionBehavior.cs`
and `App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs` — referenced,
never modified. The workload (`formal/TransactionTrace.cs`) drives them
through the real MediatR DI registration (the four behaviors closed-generic
in `MediatrConfigs` order) against a real `AppDbContext` on file-backed SQLite,
with Audit.NET's file provider (`InsertOnEnd`).

**Observation points (ten bindings).** `BeginAttempt1` ← the command-path
entry log in `TransactionBehavior.Handle` (invoke); `TransactionCreated` ←
the `Transaction started` log (invoke); `HandlerRunning` ← the operation
invocation (invoke); `HandlerCompleted` ← the operation declaration
(complete — outcome-agnostic); `HandlerOutcomeObserved` ← the statement that
follows it in `UnitOfWork.ExecuteInTransactionAsync`, capturing the actual
returned `Result` status (`string observedStatus = result.Status.ToString();`)
*before* the commit/rollback decision; `CommitIssued`/`CommitConfirmed`/
`CommitFaultObserved` ← the `transaction.CommitAsync` statement
(invoke / commit / fault); `RollbackConfirmed` ← the failure branch's
post-rollback log (invoke); `CommandSettled` ← the persisted outcome record's
`TransactionStatus` read back after disposal. The result branches are hidden
actions (`scope.json`): each is constrained by the observed handler outcome —
the branch requires the mapped `observedOutcome` to equal its own — and
discriminated by the recorded commit/rollback path and the branch guards, so a
branch cannot substitute an outcome the observation contradicts (round-2
report §13.1).

**Assumptions.** One request per workload execution; the trace is
prefix-validated (TLMatch — steps after the last recorded event are not
required). Documented TlaLink capability limits: lambda-carrying statements
are not capture sites, `await using` declarations are not completion points,
`if` statements are not capturable — each binding deviation lands on a
semantically equivalent moment (recorded, not worked around). The
commit-failure workload's closed connection also defeats the catch branch's
rollback: the persisted record carries no `TransactionStatus` and the
workload asserts that actual behaviour, not the intended discard.

**What the model checker establishes.** Safety invariants (9) in the
positive world and in every defect world; liveness (settling + the pinned
witnesses) under fairness; the pinned controls' rejections (each names its
invariant's first diagnostic). 784 distinct states (99,805 generated at depth
20) — exhaustive; the realistic single-attempt world is 196 distinct states.

**What TlaLink establishes.** The recorded executions of the real C# are
witnesses of the model: `transaction-trace` (healthy),
`transaction-trace-result-failure` (rollback observed; failure Result
survives), `transaction-trace-commit-failure` (fault; honest unknown
classification) conform; `transaction-trace-corrupt` (pipeline entry
bypassed — a required observation removed) rejects with TL511. The
correspondence between the model's actions and the C# statements is the
binding set above, fingerprinted.

**Known coverage limitations.** Single-attempt execution is the configured
reality (retries are modelled, not exercised); SQLite stands in for SQL
Server (control-flow conformance, not provider-specific semantics); the
`ExitFromTransaction`-style asymmetries do not apply here but the pipeline
target's exit binding is commit-branch-only (see §2).

**Mutation evidence.** Model level: the commit-on-failure, premature-
success, cleanup, cancel, retry-state, no-unique and ambiguous controls all
reject with their pinned diagnostics (26 negative/defect worlds across the
suite). Implementation level, with the rejection carrier attributed:
- the **corrupt trace** (pipeline entry bypassed — a required observation
  removed) rejects with **TL511** (behavioural: no witness in the model);
- the round-2 **commit-on-failure** mutation is rejected **behaviourally** —
  the observed handler outcome contradicts the commit branch (report §13.1);
- the **6.1 discard mutation** — adding `scope.Discard()` to the
  failure-Result branch of `UnitOfWork` — is rejected by an **ordinary unit
  test** (`ExecuteInTransactionAsync_WithErrorResult_ShouldRecordRolledBackAuditEvent`,
  1 of 163 unit tests fail under the mutant) while the baseline passes;
- the **phase-5** production mutations (report §7): commit-despite-failure
  (`RollbackAsync`→`CommitAsync`) is rejected **structurally** (SP001 — the
  failure branch's commit duplicates the success branch's statement token, so
  the `CommitIssued` binding's single match is ambiguous); skip-explicit-
  rollback **escapes** for a recorded cause (the rollback call is not a binding
  site; EF disposal's implicit rollback preserves the durable effect; the
  model-level cleanup control covers the property).

**Decisions requiring approval.** Approve (or reject) the transaction
correspondence claim under human authority, and decide **D-X** (should resource
cleanup use an independent, bounded cancellation token so the original failure
is preserved?) and **D-H** (distinguish cancellation from internal application
failures in the handler status mapping?). The origin promotion that was
previously decision (a) is done (round-2 phase 8); the agent-recorded decisions
are preserved as append-only evidence, not rewritten as human approvals.

---

## 2. `pipeline-correspondence`

**Intended behavioural contract.** The MediatR composition
(`Tracing → Logging → Transaction → ExceptionHandling → Handler`,
first-registered outermost) corresponds to `RequestPipeline.tla`: every
command request crosses all four behaviors in order; queries bypass the
owned transaction and write nothing; handler exceptions map to the right
`Result` class; infrastructure exceptions escape the conversion; the
handler's `Result` reaches the response unchanged; no success response
precedes the settle.

**Relationship to the implementation.** Bound sources: `LoggingBehavior.cs`,
`TransactionBehavior.cs`, `ExceptionHandlingBehavior.cs`, `UnitOfWork.cs` —
the real framework files. Entry/exit anchors are each behavior's first/last
observable statement (e.g. `EnterLogging` at `Stopwatch.StartNew()`).

**Observation points (thirteen bindings).** Command path:
`SendCommandRequest` ← the `mediator.Send` call in the workload; behavior
entry/exit at the anchored statements (`EnterLogging`, `EnterTransaction`,
`ExitFromTransaction`, `ExitLogging`); `InvokeHandler` ← the handler
invocation; `HandlerCompleted` ← the operation declaration (outcome-agnostic);
`DecideTransaction` at the decision observable; `RequestCompleted` ← the
returned `Result` status captured after Send completed. Query path (round 2):
`SendQueryRequest`, `QueryTransactionEntry` (the pass-through binding that
shows the transaction is bypassed, not entered), `QueryHandlerResultCaptured`
and `QueryRequestCompleted`, interleaved with the shared `EnterLogging` /
`InvokeHandler` / `ExitLogging` observables.

**Assumptions.** Behavior lifecycles are represented by entry and exit
moments (intermediate statements are not capture sites). The pipeline
model's exit action covers both commit and rollback exits. `ExitFromTransaction`
is bound to the actual `return response;` statement, so the exit is observed
without inferring a database outcome from application-result telemetry.
One request per execution; prefix-validated trace.

**What the model checker establishes.** 11 safety invariants + progress +
4 witnesses; 8 pinned controls (order, skip, query-tx, query-write,
map-to-success, drift, premature, routing) each rejecting with their
diagnostics — with the skip control's first-diagnostic nuance documented
(PipelineOrdering reported before RBCB; the header and knob doc name it).

**What TlaLink establishes.** `pipeline-trace`: the recorded command-path
phase lifecycle of a real pipeline run conforms to the model. `pipeline-trace-
query` (round 2): the query pass-through conforms — `QueryTransactionEntry`
shows the owned transaction is bypassed, not entered, and the query completes
without one. The registration order is derived at runtime from the real
`MediatrConfigs` and mapped onto the workload's type identities by `FullName`
(not a hand-built copy). The pipeline witnesses are escape-shaped and pass on
query-free runs — the stage proves starvation-freedom, not reachability of the
committed path (recorded; the command- and query-conformance drives are the
real carriers for those claims).

**Known coverage limitations.** The commit-branch-only `ExitFromTransaction`
exit is a narrowed claim (commit-branch-only binding, not complete pipeline
coverage); the witness-escape-shape weakness above; `TracingBehavior`'s
internals are not bound (the send entry covers the pipeline invocation).

**Mutation evidence.** The eight controls (model level); the reorder mutant is
a true permutation. Implementation-level, with three distinguishable rejection
carriers (round-2 phase 6): a reordered registration (Transaction before
Logging) → **TL511** behavioural rejection (the trace genuinely nests
differently); omitting `TransactionBehavior` → workload membership throw →
**TL520** registration-test rejection; a duplicate `return await next()` token
→ **SP001** structural binding rejection. The carriers are reported distinctly,
not collapsed into one "mutation killed" number.

**Decisions requiring approval.** Approve (or reject) the pipeline
correspondence claim under human authority — covering the command path, the
query pass-through, the runtime-derived registration and the three rejection
carriers — accepting the narrowed commit-branch-only exit claim as stated. The
origin promotion that was previously decision (a) is done (phase 8).

---

## 3. `audit-correspondence`

**Intended behavioural contract.** The Audit.NET lifecycle corresponds to
`TransactionAudit.tla`: entity events are flushed inside the attempt, the
outcome record's status matches the database outcome, records correlate
with the attempt, one record per attempt — and the record's **persistence
is observed, not stamped**: the outcome record is verified as actually
persisted after the scope disposal.

**Relationship to the implementation.** Bound sources: `UnitOfWork.cs`
(the `AuditScope` lifecycle, the three status paths) +
`TransactionBehavior.cs`; the workload's handler performs one repository
mutation and auto-saves inside the open transaction (PV014-faithful), with
the real file provider (`InsertOnEnd`, one event per file).

**Observation points (seven bindings).** `BeginAttempt1`,
`FlushEntityEvents` (the save completion), `HandlerCompleted`
(outcome-agnostic), `StartCommit`, `CommitConfirmed`, `WriteOutcomeRecord` ←
the workload's **post-execution verification of the persisted record** (after
the pipeline returns and the scope is disposed, the workload reads every
`audit_*.json`, locates the `DatabaseTransactionEvent` and asserts the mode's
expected `TransactionStatus`: `Committed` healthy/corrupt, `RolledBack`
result-failure, present-without-status commit-failure — the catch branch's
cleanup failed before `Discard`), and `AuditPersistenceObserved` ← the
persisted outcome's read-back (`authorCount > 0 ? "Committed" : "Missing"`).
Audit.NET's serializer flattens custom fields to the event root (probe-verified
on 31.3.1); the verifier reads that shape with a wrapper fallback.

**Assumptions.** Audit.NET's internal scope machinery is abstracted to the
record's observable content. The scope's disposal is a `await using`
declaration — not a TlaLink completion point; the post-execution
verification observes its effect. One request per execution; prefix-
validated trace.

**What the model checker establishes.** 8 safety invariants + progress + 5
witnesses; 8 controls — including the two that replay the current
implementation's gaps (exception-path discard; untagged entity events),
each rejected by the invariant the gap should violate.

**What TlaLink establishes.** `audit-trace`: the recorded audit lifecycle
conforms, and the stage fails unless the persisted record matches the
mode's expected status — a stamp without persistence no longer passes as a
written record. Two honest findings came out of it: the flatten-to-root
serialisation, and the discard defeated by a failed cleanup rollback (the
record is written unfielded; the verifier asserts exactly that).

**Known coverage limitations.** The entity-level events' correlation identity
(6.5) is modelled; the current implementation's attempt-tagging gap is carried
by the controls. Whether the record is discarded when the cleanup rollback
throws is the environment's behaviour, not a protocol guarantee (the commit-
failure workload asserts that actual behaviour).

**Mutation evidence.** The duplicate-outcome, false-commit, false-rollback,
missing-record, misread and untagged controls (model level, including
`AuditControlPersistence` pinning `AuditPersistenceCanFail`); the
commit-failure trace exercises the failed-cleanup persistence path; and the
`audit-failure` trace mode (round-2 phase 5.1) exercises the audit-persistence
failure at the conformance layer — the provider's insert actually throws (a
root-proof seam, since a read-only directory would not block the file provider
as root), so `AuditPersistenceCanFail` is now exercised, not merely modelled.

**Decisions requiring approval.** Approve (or reject) the audit
correspondence claim under human authority, and decide **D-E** (prefer truthful
audit records, including an explicitly unknown database outcome, over
discarding potentially valuable forensic evidence — the current behaviour
asserts the record persists unfielded when the cleanup rollback throws) and
**D-R** (retain single-attempt semantics and reconcile the documentation, or
enable `EnableRetryOnFailure` + attempt identity?). The audit-persistence-failure
trace mode that was previously decision (b) is done (phase 5.1); the origin
promotion that was previously decision (a) is done (phase 8).

---

## What the review mechanism guarantees

- **Fingerprinted invalidation.** Each decision fingerprints the obligation
  inputs + evidence; any change re-opens the review (`stale`).
- **Origin enforcement.** `review.Origin != obligation.Origin` reads as
  `origin-mismatch` — an agent decision cannot satisfy a human obligation.
- **WF015 distinguishability.** A missing/pending review reports WF015
  (dev mode: reported, not failed; strict: acceptance refused with the
  cause named) — never confused with a behavioural verification failure.
- **No fabricated approval (so far).** The agent decisions disclose their
  origin, reviewer and rationale; the agent re-recorded each human obligation
  as `pending` rather than self-approving. The origin check enforces
  *consistency* (a review's origin must equal its obligation's declared
  origin), not authenticated authority: an unrestricted agent that knows the
  obligation says `human` can record an `origin: human` review for its own
  work. Whether that is a genuine authority boundary or a caller-supplied
  declaration — and the smallest credible improvement — is finding 2
  (report §18). Genuine approval arrives through the operator-only path in
  `correspondence-review-material.md`; pending is an outstanding obligation.
# Correspondence review material

The human-facing review material for the three recorded correspondence
obligations (`formal/component-{transaction,pipeline,audit}.json`
`obligations[]`; decisions in `formal/verification/reviews/`). For each
obligation: the intended behavioural contract, its relationship to the
implementation, the observation points used, the assumptions required, what
the model checker establishes, what TlaLink establishes, the known coverage
limitations, the relevant mutation evidence, and the decisions requiring
approval.

**Recorded authority.** All three decisions are recorded with
`origin: "agent"`, `disposition: "accepted"`, `reviewer: dsh-opencode-agent`
— recorded by the implementing agent on the strength of the adversarial spec
review ([`spec-review-notes.md`](./spec-review-notes.md)) and the trace
evidence. The mechanism supports human authority natively: an obligation
declares the required `origin`, and a review whose origin does not match
reads as `origin-mismatch`. **Promoting a review to human authority** is a
one-line change per obligation (`"origin": "human"`) — the recorded agent
decision then becomes inapplicable and WF015 re-opens the review for a human
decision, without re-recording anything. Until then,
`TestTlaPlusAcceptance` passes on the recorded agent authority; the
promotion is the operator's call.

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
in `MediatrConfigs` order) against a real `AppDbContext` on in-memory SQLite,
with Audit.NET's file provider (`InsertOnEnd`).

**Observation points (eight bindings).** `BeginAttempt1` ← the command-path
entry log in `TransactionBehavior.Handle` (invoke); `TransactionCreated` ←
the `Transaction started` log (invoke); `HandlerRunning` ← the operation
invocation (invoke); `HandlerCompleted` ← the operation declaration
(complete — outcome-agnostic); `CommitIssued`/`CommitConfirmed`/
`CommitFailsBeforeCommit` ← the `transaction.CommitAsync` statement
(invoke / commit / fault); `RollbackConfirmed` ← the failure branch's
post-rollback log (invoke). The result branches are hidden actions
(`scope.json`): the shared completion token cannot discriminate them — the
recorded commit/rollback path and the branch guards do.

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
positive world and in every defect world; liveness (`Settles` + 5 witnesses)
under fairness; the pinned controls' rejections (each names its invariant's
first diagnostic). 439 distinct states — exhaustive.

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
reject with their pinned diagnostics. Implementation level: the corrupt
trace is the removed-observation mutation; the mode switch carries the
failure paths; the 6.1 mutation demo — adding `scope.Discard()` to the
failure-Result branch of `UnitOfWork` — is rejected by the corrected unit
test (`ExecuteInTransactionAsync_WithErrorResult_ShouldRecordRolledBackAuditEvent`,
1 of 163 unit tests fail under the mutant) while the baseline passes again;
and the phase-5 production mutations are recorded in report §7 — commit-
despite-failure is rejected structurally (SP001 binding ambiguity), and
skip-explicit-rollback escapes for a recorded cause (the rollback call is
not a binding site; EF disposal's implicit rollback preserves the durable
effect; the model-level cleanup control covers the property).
Further phase-5 mutations (e.g. a commit-on-failure mutant rejected by the
trace's own semantics rather than the binding layer) remain a documented
next step.

**Decisions requiring approval.** (a) Promote the obligation to
`origin: "human"` (re-opens the review for a human decision)? (b) Accept
the agent-recorded decision as-is? (c) Any binding you want moved to a
stronger observation point once TlaLink's capture grammar grows (e.g.
statement-level branch selection)?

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

**Observation points (eight bindings).** `SendCommandRequest` ← the
`mediator.Send` call in the workload; behavior entry/exit at the anchored
statements; `InvokeHandler` ← the handler invocation; `HandlerCompleted` ←
the operation declaration (outcome-agnostic — the result branches are
hidden; the decision and response path discriminate the outcome);
`DecideTransaction`/`ExitFromTransaction`/`ExitLogging` at the decision and
exit observables.

**Assumptions.** Behavior lifecycles are represented by entry and exit
moments (intermediate statements are not capture sites). The pipeline
model's exit action covers both commit and rollback exits, but the
`ExitFromTransaction` binding is anchored at the commit branch's log — the
failure branch's exit is covered by the transaction target's
`RollbackConfirmed`, not here (recorded limitation, verification report §9).
One request per execution; prefix-validated trace.

**What the model checker establishes.** 11 safety invariants + progress +
4 witnesses; 8 pinned controls (order, skip, query-tx, query-write,
map-to-success, drift, premature, routing) each rejecting with their
diagnostics — with the skip control's first-diagnostic nuance documented
(PipelineOrdering reported before RBCB; the header and knob doc name it).

**What TlaLink establishes.** `pipeline-trace`: the recorded phase lifecycle
of a real pipeline run conforms to the model. The pipeline witnesses are
escape-shaped and pass on query-free runs — the stage proves
starvation-freedom, not reachability of the committed path (recorded; the
query-path conformance drive is the real carrier for that claim).

**Known coverage limitations.** Query-path conformance not bound; the
witness-escape-shape weakness above; `TracingBehavior`'s internals are not
bound (the send entry covers the pipeline invocation).

**Mutation evidence.** The eight controls (model level); the reorder
mutant is a true permutation since F2. Implementation-level pipeline
mutations (a reordered registration) are covered by `MediatrConfigs`
order being fixed in the workload — the phase-5 mutation set would exercise
a swapped registration.

**Decisions requiring approval.** (a) Origin promotion as above. (b) Is
the commit-branch-only `ExitFromTransaction` binding acceptable, or should
the rollback branch's log become a second binding when TlaLink's grammar
allows it?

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

**Observation points (six bindings).** `BeginAttempt1`,
`FlushEntityEvents` (the save completion), `HandlerCompleted`
(outcome-agnostic), `StartCommit`, `CommitConfirmed`, and — the rework's
core — `WriteOutcomeRecord` ← the workload's **post-execution verification
of the persisted record**: after the pipeline returns (the scope disposed,
`InsertOnEnd` written), the workload reads every `audit_*.json`, locates
the `DatabaseTransactionEvent` and asserts the mode's expected
`TransactionStatus`: `Committed` (healthy/corrupt), `RolledBack`
(result-failure), present-without-status (commit-failure — the catch
branch's cleanup failed before `Discard`). Audit.NET's serializer flattens
custom fields to the event root (probe-verified on 31.3.1); the verifier
reads that shape with a wrapper fallback.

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

**Known coverage limitations.** Audit persistence *failure* (the provider
itself failing) is modelled (`AuditPersistenceCanFail`) but not exercised
by a trace mode — the file provider's failures are not injectable without
a workload seam. The entity-level events' correlation identity (6.5) is
modelled; the current implementation's attempt-tagging gap is carried by
the controls.

**Mutation evidence.** The duplicate-outcome, false-commit, false-rollback,
missing-record, misread and untagged controls (model level); the
commit-failure trace exercises the failed-cleanup persistence path.

**Decisions requiring approval.** (a) Origin promotion as above. (b) Should
a trace mode inject an audit-persistence failure (a workload seam on the
provider) to exercise `AuditPersistenceCanFail` at the conformance layer?
(c) The exception-path discard decision (finding 2) — keep the discard, or
record the unknown outcome explicitly (the stronger audit infrastructure
the model's positive scenario carries)?

---

## What the review mechanism guarantees

- **Fingerprinted invalidation.** Each decision fingerprints the obligation
  inputs + evidence; any change re-opens the review (`stale`).
- **Origin enforcement.** `review.Origin != obligation.Origin` reads as
  `origin-mismatch` — an agent decision cannot satisfy a human obligation.
- **WF015 distinguishability.** A missing/pending review reports WF015
  (dev mode: reported, not failed; strict: acceptance refused with the
  cause named) — never confused with a behavioural verification failure.
- **No fabricated approval.** The agent decisions disclose their origin,
  reviewer and rationale; promotion to human authority is the operator's
  one-line decision, recorded without re-recording.
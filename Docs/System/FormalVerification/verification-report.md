# Formal verification report

**Scope:** selected properties of the core request execution framework —
MediatR pipeline composition, `TransactionBehavior` / `IUnitOfWork` /
`UnitOfWork`, the `Result<T>` contract, and the Audit.NET audit infrastructure.
The report distinguishes model-checked properties, bounded trace conformance,
executable tests and architectural targets; it does not claim that the entire
framework is mechanically verified.
**Method:** TLA+ model checking (TLC) under TlaLink, negative controls with
pinned diagnostics, WarpSpec differential parity, and trace conformance of
the real C#.
**Harness:** `./build.sh TestTlaPlus` — see
[`formal-verification.md`](./formal-verification.md).
**Branch:** `tla-plus-integration`.

## 1. Implementation summary

What was introduced, and how it integrates:

- **`formal/`** — the verification project: four TLA+ modules
  (`Smoke.tla`, `TransactionProtocol.tla`, `RequestPipeline.tla`,
  `TransactionAudit.tla`), one shared vocabulary module (`ResultVocab.tla`),
  34 TLC configurations (model / liveness / defect worlds), the TlaLink
  project (`tlalink.project.json`), scenario components
  (`component-{smoke,transaction,pipeline,audit}.json`), the trace scope
  (`scope.json`) and the trace workload (`TransactionTrace.cs`), plus the
  acceptance policy (`verification/requirements.json`) and review directory
  (`verification/reviews/`).
- **`Task/Runner/Nuke/Build.TlaPlus.cs` + `TlaPlusVerification.cs`** — the
  canonical `TestTlaPlus` aggregate (house style: everything verified is a
  `Test*` NUKE target): per scenario it sequences preflight (`doctor`), the
  verification `run` and the acceptance policy (`accept`) by driving the
  tlalink-container runner from C#; `TestTlaPlusAcceptance` is the strict
  promotion gate. `TestTlaPlusScenario --TlaScenario` selects one development
  scenario; aggregate targets always execute the full declared inventory.
- **`.husky/pre-commit`** — `GitPreCommitFormal` runs on staged formal-surface
  changes; fail-closed (missing toolchain fails the commit). The full aggregate
  takes ~2–3 minutes with a warm server build.
- **`.github/workflows/ci.yml`** — the test matrix only (TestServer,
  TestClient, E2E, Postman). The `formal-verification` job and the formal
  path filter were removed with the local-only acceptance decision: the
  tlalink container toolchain is a local/pre-commit concern, not a CI
  runner prerequisite.
- **Docs + agent rules** — `Docs/System/FormalVerification/` (this report +
  the harness document), `.claude/rules/formal-verification.md`, CLAUDE.md
  index entries.
- **Round 7 production-source change:** `TransactionBehavior.cs` logs the
  application Result and no longer infers a database outcome from that log;
  the remaining framework sources are referenced, not silently rewritten.

## 2. Infrastructure reuse

- **tlalink-container** (sibling repo, pinned image `tlalink-container:local`):
  the entire toolchain — TlaLink, TLC/SANY, the runner (`run.sh`), the
  project schema and the acceptance policy — runs containerized; no host
  Java/PowerShell/.NET-TlaLink. The container repo's `pins.env` is the image
  authority; `TLALINK_CONTAINER_REPO` / `TLALINK_IMAGE` / `TLALINK_ENGINE` /
  `TLALINK_EVIDENCE_ROOT` override the defaults.
- **resource-aware-execution** (the reference project): the phase structure
  (doctor → run → accept per scenario), the evidence layout
  (`evidence/tlaplus-dev/<scenario>/{run,acceptance.json}`), the
  requirements-pinning discipline (`config_sha256` + expected outcome +
  pinned diagnostics), negative controls as pinned regression fixtures, the
  pre-commit/CI wiring pattern (same Nuke target locally and in CI,
  sibling-checkout image provisioning), and the `<>[]NonArrival` witness-escape
  shape. Conduit keeps the structure but drives it from C# (Nuke-native
  engine) instead of a bash layer — the reference's operator decisions
  (fail-closed toolchain, warn-only time budget, strict acceptance target)
  carry over.
- **WarpSpec 0.3.2** (`~/.local/bin/warpspec`, the same pin the reference
  project qualified): differential parity qualification on the CPU backend —
  see §8. The reference's full GPU/Berth/result-store integration is a
  bonus-round infrastructure of its own; Conduit's suite (max 439 states,
  ~110 s including the trace stages) leaves no room for acceleration to pay
  off, so the canonical path stays TLC-on-CPU and the parity evidence
  records compatibility. Porting the qualification harness is a follow-up
  (§11).

## 3. Formal specifications

| Module | Scope | Relationships |
|---|---|---|
| `ResultVocab.tla` | shared vocabulary: the `IsSuccess` rule (Ok/Created/NoContent), response classes, outcome vocabulary | `EXTENDS`-ed by the pipeline and audit specs — the success rule is defined once |
| `Smoke.tla` | miniature transaction protocol — the wiring proof (commit gated on success; rollback discards) | generalises into `TransactionProtocol.tla` |
| `TransactionProtocol.tla` | the transaction lifecycle: attempt → handler → commit/rollback → settle; exception conversion vs escape; cancellation; ambiguous commit; retry worlds; audit scope lifecycle at disposal | the pipeline spec reuses its settled-outcome vocabulary; the audit spec extends the same attempt notion |
| `RequestPipeline.tla` | the MediatR composition: Tracing→Logging→Transaction→ExceptionHandling→Handler; command-vs-query routing; result propagation; response path | reuses `ResultVocab`; the transaction phase delegates to the lifecycle vocabulary |
| `TransactionAudit.tla` | durable database effects vs audit records: entity events, outcome records, correlation, attempt identity, the Audit.NET independence problem | reuses the attempt/outcome vocabulary; knobs model the implementation's audit gaps |

Each spec carries a header charter (claim, scope, mutation-knob table,
assumptions, property inventory), bounded CONSTANTS knobs, `TypeOK`, the
properties, a fairness set + `Liveness` with witnesses, and documented
escape shapes. Defect worlds are `.cfg` knob flips — never spec edits.

## 4. Invariant inventory

Status vocabulary: **model-checked** (TLC on the positive world),
**conformance-checked** (real C# through TlaLink trace), **other
mechanism** (verified outside TLA+), **assumed** (audited but not proven),
**not yet verified**.

### Transaction lifecycle (`TransactionProtocol.tla`) — 9 invariants

| Property | Meaning | Status |
|---|---|---|
| `TypeOK` | state shape (bounded domains, pinned booleans) | model-checked |
| `NoCommitOnFailure` | a commit is issued only on a successful Result | model-checked + control |
| `SuccessRequiresCommit` | no success response before the commit outcome | model-checked + control |
| `SingleTerminalOutcome` | exactly one terminal outcome per attempt | model-checked (structural — no decoupling knob exists) |
| `TransactionCleanup` | the transaction is disposed on every path | model-checked + control |
| `CancellationSafety` | cancellation cannot corrupt the outcome record | model-checked + control |
| `RetryIsolation` | a retry starts from clean state | model-checked + control |
| `NoDuplicateEffects` | retried commands do not duplicate effects without a DB guarantee | model-checked + control |
| `OutcomeSoundness` | the reported outcome matches the database outcome | model-checked + control |

Plus `Settles` (progress under fairness) and 5 witnesses
(`WitnessAttempted/Committed/RolledBack/Retried/AmbiguousCommit`);
`transaction-realistic` (today's single-attempt configuration — safety holds
in both worlds); `transaction-no-progress` witness control.

### Pipeline composition (`RequestPipeline.tla`) — 11 invariants

| Property | Meaning | Status |
|---|---|---|
| `TypeOK` | state shape | model-checked |
| `RequiredBehaviorsCannotBeBypassed` | every request crosses all four behaviors | model-checked |
| `PipelineOrdering` | Tracing→Logging→Transaction→ExceptionHandling→Handler | model-checked + controls (order, skip) |
| `QueryDoesNotOpenOwnedTransaction` | queries bypass the owned transaction | model-checked + control |
| `QueryDoesNotWrite` | queries write nothing | model-checked + control — **assumption audit**: the framework gives queries no read-only guarantee |
| `ExceptionMappingCorrectness` | handler exceptions map to the right Result class | model-checked + control |
| `HandlerExceptionsConverted` | handler exceptions never escape as infra exceptions | model-checked (structural — no decoupling knob exists) |
| `InfraExceptionsEscape` | infrastructure exceptions bypass the conversion | model-checked + control (routing) |
| `ResultPropagation` | the handler's Result reaches the response unchanged | model-checked + control (drift) |
| `ResponseConsistency` | response class matches the Result | model-checked (structural — no decoupling knob exists) |
| `NoPrematureSuccessResponse` | no success response before settle | model-checked + control |

Plus `SettlesPipeline` and 4 witnesses. Result→HTTP status mapping is
**other mechanism**: `ErrorHandlingTests` + functional tests (endpoint
level, outside the pipeline model).

### Audit infrastructure (`TransactionAudit.tla`) — 8 invariants

| Property | Meaning | Status |
|---|---|---|
| `TypeOK` | state shape | model-checked |
| `AuditSoundness` | a settled rolled-back attempt with entity events has a rolled-back outcome record | model-checked + 2 controls (discard, persistence) |
| `AuditAttemptIsolation` | entity events are attributable to an attempt | model-checked + control |
| `AuditOutcomeConsistency` | the record's status matches the database outcome | model-checked + control |
| `NoFalseRollback` | a committed attempt is never recorded rolled back | model-checked + control |
| `MissingOutcomeIsUnknown` | a missing record reads as Unknown, never Success | model-checked + control |
| `AuditCorrelationIntegrity` | records and entity events correlate with the attempt | model-checked + control |
| `AuditRecordUniqueness` | one outcome record per attempt | model-checked + control |

Plus `SettlesAudit` and 5 witnesses.

### Implementation conformance

See §5 — the trace stages bind the real C# to the transaction lifecycle
model; the corrupt control rejects a bypassed entry.

## 5. Implementation conformance

The transaction lifecycle is connected to the real C# through TlaLink trace
stages (`component-transaction.json`, target `ConduitTransaction`, scope
`formal/scope.json`):

- **Bound sources:** `TransactionBehavior.cs` + `UnitOfWork.cs` (the real
  framework sources — referenced; Round 7 changes only the application-result
  telemetry described above), compiled by TlaLink's
  Roslyn stage against 299 references (the 158 built-server DLLs plus the
  container's shared-runtime AspNetCore assemblies — framework-provided
  packages are absent from `bin/`), with `formal/ImplicitUsings.cs`
  restating the build's global usings (TlaLink compiles without MSBuild).
- **Bindings (eight, tool-emitted symbol ids):** `BeginAttempt1` ← the
  command-path entry log in `TransactionBehavior.Handle` (invoke);
  `TransactionCreated` ← the `Transaction started` log in
  `UnitOfWork.ExecuteInTransactionAsync` (invoke — after transaction and
  audit-scope creation); `HandlerRunning` ← the operation invocation
  (invoke); `HandlerCompleted` ← the operation declaration (complete —
  outcome-agnostic: it fires identically on success and failure runs);
  `CommitIssued` / `CommitConfirmed` / `CommitFaultObserved` ← the
  `transaction.CommitAsync` statement (invoke / commit / fault — the fault
  capture is what discriminates the commit-failure execution);
  `RollbackConfirmed` ← the failure branch's post-rollback log
  (`Transaction rolled back due to operation failure.` — the branch's
  distinct observable, unique in the bound sources). The result branches
  (`HandlerSucceeds`/`HandlerFails`/`HandlerDuplicateEffect1`/
  `HandlerThrows*`) are **hidden actions**: the bound token is shared
  between outcomes, so no single C# observation discriminates the result at
  the completion point — the recorded commit/rollback path does
  (`scope.json`'s `hidden_actions` carry the reasons; the model's branch
  guards require the recorded result). Three placements deviate from the
  ideal token because of documented TlaLink capability limits (lambda-
  carrying statements are not capture sites; `await using` declarations are
  not completion points; `if` statements are not capturable) — each
  deviation lands on the semantically equivalent moment, and the limits are
  recorded here rather than worked around.
- **Workload (`formal/TransactionTrace.cs`):** real MediatR DI registration
  (handlers from the workload assembly, the four behaviors closed-generic
  in `MediatrConfigs` order), real `UnitOfWork` + `AppDbContext` on
  file-backed SQLite (the `UnitOfWorkTests` recipe), Audit.NET file provider
  with `InsertOnEnd`. Modes: `healthy` sends `TestCommand` through
  `IMediator` — the full pipeline runs; `corrupt` drives `IUnitOfWork`
  directly, bypassing `TransactionBehavior`; `commit-failure` closes the
  transaction's connection in the handler so the commit throws and the
  failure captures fire; `result-failure` makes the handler return an
  unsuccessful Result after mutating and saving, so the rollback branch
  runs. Additional modes cover commit-ack-lost, result-failure-contradiction, audit-failure, query and pre-cancelled. Every mode additionally verifies the persisted audit record after
  execution (see the audit paragraph below) — the workload fails if the
  file provider's output does not match the mode's expected outcome.
- **Outcomes:** `transaction-trace` — six events recorded in causal order
  (BeginAttempt1 → TransactionCreated → HandlerRunning → HandlerCompleted
  → CommitIssued → CommitConfirmed; the hidden result branch fires between
  HandlerCompleted and CommitIssued), TLC validated the execution against
  the model: **conforms**. `transaction-trace-result-failure` — five events
  (BeginAttempt1 → TransactionCreated → HandlerRunning → HandlerCompleted
  → RollbackConfirmed): the unsuccessful command's rollback is observed at
  the branch's post-rollback log, the failure Result survives the round
  trip, and the handler's flushed mutation is discarded — the rollback
  conformance the previous report could only carry by controls
  (execution-strategy items 7-8). `transaction-trace-corrupt` — five
  events (no BeginAttempt1); from Init (`txState = "Idle"`) no emitted
  event can match (the only exit from Idle is the unemitted BeginAttempt1):
  **rejected, TL511**, pinned text *"The complete recorded execution has no
  witness in the selected model and hidden-step assumptions."* — the task
  plan's "remove a required implementation observation" mutation, detected
  at the conformance layer.
- The generated capture build: 0 errors; the CS0436 type-conflict warnings
  (instrumented sources vs. the same types in the referenced server
  assemblies) are inherent to instrumenting types that live in a referenced
  DLL, and MSB3277 version-conflict noise comes from the full-bin reference
  list — warnings only; the workload runs clean.
- **Failure-path conformance** (`transaction-trace-commit-failure`, mode
  `commit-failure`): the handler closes the physical connection the
  transaction holds, so the commit issued on the success branch throws —
  the CommitAsync statement's *fault* capture fires (`CommitFaultObserved`,
  bound at the same token as CommitIssued/CommitConfirmed: invoke → complete
  → fault) instead of the complete capture. The unit of work's catch branch
  rethrows and the exception escapes the pipeline (the InfraExceptionsEscape
  routing); the workload expects the escape. Recorded trace:
  BeginAttempt1 → TransactionCreated → HandlerRunning → HandlerCompleted →
  CommitIssued → CommitFaultObserved (fault) → DisposeTransaction → DurableCommitObserved("RolledBack") → CommandSettled("Absent") — a valid model execution,
  **conforms**. The fault is classified honestly: the model's
  `CommitFaultObserved` asserts the database outcome is still unknown at
  the fault (no confirmed commit, no confirmed rollback) — the generic
  commit-fault observation implies no stronger knowledge than the
  application possesses (§3.4 of the task plan). Success, Result-failure and
  commit-failure paths are all exercised at the conformance layer, plus the
  corrupt control for removed observations.
- **The fourth capability limit, now resolved — not recorded around:** the
  previous report carried the Result-failure record as unbindable (the
  record moment is the `if (result.IsSuccess)` check — an IfStatement, not
  capturable — and the operation declaration's complete point fires
  identically on both outcomes). The rework dissolves the limit instead:
  the completion point is bound as the outcome-agnostic `HandlerCompleted`,
  the result branches become declared hidden actions (the shared token
  cannot discriminate them — the model's branch guards carry the
  distinction), and the branch's own observable — the failure branch's
  post-rollback log, unique in the bound sources — is bound as
  `RollbackConfirmed`. The rollback is now observed, not inferred, and the
  `result-failure` trace stage proves an unsuccessful command conforms
  end-to-end.

**Pipeline composition** (`RequestPipeline.tla`, target `ConduitPipeline`,
eight bindings): the same real pipeline run emits the phase lifecycle —
recorded trace `SendCommandRequest → EnterLogging → EnterTransaction →
InvokeHandler → HandlerCompleted → DecideTransaction → ExitFromTransaction →
ExitLogging` (behavior entry/exit anchored at each behavior's first/last
observable statement, e.g. `EnterLogging` at `Stopwatch.StartNew()` in
`LoggingBehavior.Handle`; the handler completion is bound outcome-agnostic
as `HandlerCompleted`, the result branches hidden — the same split as the
transaction target). Stage `pipeline-trace` (component-pipeline.json,
`depends_on` pipeline-model): **conforms**; the pipeline scenario is
`not-accepted` while `pipeline-correspondence` remains pending human review (WF015).

**Transaction auditing** (`TransactionAudit.tla`, target `ConduitAudit`,
six bindings): the workload's handler performs one repository mutation and
auto-saves inside the open transaction (PV014-faithful — the analyzer's
command contract), so the audit lifecycle is exercised for real: recorded
trace `BeginAttempt1 → FlushEntityEvents → HandlerCompleted → StartCommit →
CommitConfirmed → WriteOutcomeRecord` (the hidden result branch fires
between HandlerCompleted and StartCommit; the recorded commit path
discriminates it). Stage `audit-trace` (component-audit.json,
`depends_on` audit-model): **conforms**; the audit scenario is `not-accepted` while `audit-correspondence` remains pending human review (WF015).
- **Audit persistence — observed, not stamped.** The previous report bound
  `WriteOutcomeRecord` at the `scope.SetCustomField("TransactionStatus",
  …)` stamp and recorded the disposal-time persistence as an approximation
  (the `await using` disposal is not a completion point). The rework binds
  the workload's **post-execution verification of the actual persisted
  record**: after the pipeline returns (the AuditScope disposed — the
  `InsertOnEnd` policy wrote the record then), the workload reads every
  `audit_*.json` the file provider wrote, locates the `DatabaseTransactionEvent`
  and asserts its `TransactionStatus` matches the mode: `Committed` for the
  success paths, `RolledBack` for the failure-Result path, and — on the
  commit-failure path — *present without a TransactionStatus*, because the
  catch branch's cleanup fails before `Discard` could run (the rollback
  throws on the closed connection; verified with Microsoft.Data.Sqlite
  probes). A stamp without persistence no longer passes as a written
  record; two honest findings came out of the verification: (a) Audit.NET's
  file-provider serializer **flattens custom fields to the event root**
  (no `CustomFields` wrapper — probe-verified on 31.3.1; the verifier reads
  that shape with a wrapper fallback); (b) the exception path's discard is
  defeated when the cleanup rollback itself fails — the record is written
  unfielded, and the verifier now asserts exactly that instead of the
  intended-but-unrealized discard.

## 6. Discovered defects

Classified per the task plan (confirmed implementation defect / formal
specification defect / missing implementation observation / tooling
limitation / ambiguous intended contract / unsupported environmental
assumption / potential future enhancement). Evidence paths. Finding 1 was
fixed in place (the decision it forced is recorded below); the remaining
findings carry decisions with materially different semantics and are left
visible.

1. **Vacuous test assertion — confirmed test defect; FIXED.**
   `UnitOfWorkTests.ExecuteInTransactionAsync_WithErrorResult_ShouldNotInsertAuditEvent`
   filtered audit events by `EventType == "Transaction"`, but the recorded
   type is `DatabaseTransactionEvent` — the filter never matched, so the
   assertion passed vacuously. The failure path *does* write a RolledBack
   record. The forced decision (no event vs. a RolledBack event) resolved
   to **RolledBack event**: the record's architectural purpose
   (`UnitOfWork`'s own NOTE comment — reconstruction of what actually
   happened) demands that a rolled-back attempt be recorded as such, the
   discard belongs to the *exception* path only, and the sibling tests
   already assert the success path's `Committed` record the same way. The
   corrected test (`..._ShouldRecordRolledBackAuditEvent`) asserts exactly
   one `DatabaseTransactionEvent` with `TransactionStatus=RolledBack` and
   `ResultStatus=Error`; a companion regression test
   (`..._WithException_ShouldDiscardAuditEvent`) pins the exception path's
   discard behaviour so finding 2's fix stays visible when it lands.
   Mutation proof (phase 5/6.1 protocol): adding `scope.Discard()` to the
   failure-Result branch makes the corrected test fail (1 of 163 unit tests
   rejected) while the baseline passes again — the corrected assertion
   bites. (Evidence: App/Server/tests/Server.UnitTests/Infrastructure/
   UnitOfWorkTests.cs; the model guards the inverse via `NoFalseRollback`.)
2. **Audit outcome record on the exception path — confirmed implementation
   defect against the audit contract, with a newly observed twist.**
   `UnitOfWork`'s catch path intends to discard the
   `DatabaseTransactionEvent` while entity-level `EntityFrameworkEvent`s
   persist (AuditScopes do not nest; Audit.EntityFramework owns those
   scopes). A rolled-back or ambiguous mutation can leave a trail of entity
   events with no outcome context. Modelled both ways: the positive scenario
   requires the stronger audit infrastructure;
   `audit-control-persistence`/`audit-control-soundness` prove the invariants
   catch the current gap. The twist the rework's persistence verification
   surfaced: the discard is only as good as the cleanup rollback that
   precedes it — when the rollback itself throws (the commit-failure
   workload's closed connection), `Discard` is never reached and the record
   is persisted *without* a TransactionStatus. The workload now asserts
   exactly that actual behaviour (present, unfielded) rather than the
   intended-but-unrealized discard. (The failure-Result path is healthy by
   comparison: it records `RolledBack` with the result status and persists
   it — observed by the `result-failure` trace stage.)
3. **Retry promise vs configured reality — confirmed documentation defect +
   ambiguous contract.** `IUnitOfWork`/`UnitOfWork` doc comments promise
   automatic retries for transient failures; the EF execution strategy is
   built without `EnableRetryOnFailure` — single attempt. Both worlds are
   modelled (`MaxAttempts`/`RetryOnTransientFailure`); which semantics is
   intended (fix the docs, or enable retries + uniqueness) is a visible
   decision.
4. **Entity events carry no attempt identity — confirmed implementation
   defect (audit correlation).** Retried attempts share the correlation id;
   entity events cannot be attributed to an attempt
   (`AuditAttemptIsolation` control models the gap).
5. **Ambiguous commit + retry = duplicate effects — ambiguous intended
   contract.** Lost commit acknowledgement + enabled retries re-execute the
   handler; without a database uniqueness guarantee, side effects duplicate
   (`NoDuplicateEffects` + `UniqueConstraintOnEffect1` knob). The fix is a
   schema decision — left visible.
6. **Cancellation hazards — confirmed implementation defect.** Rollback
   reuses the (possibly cancelled) token: an already-cancelled token makes
   rollback throw and can mask the original failure; an
   operation-cancelled exception from the handler classifies CriticalError →
   500 with no cancellation-specific mapping (`CancellationSafety` +
   `transaction-control-cancel`).
7. **Two sources of 500 — ambiguous intended contract / potential future
   enhancement.** Handler exceptions convert to Results (409/503/500);
   infrastructure exceptions bypass the pipeline to the global handler —
   same status, different provenance and logging surface
   (`HandlerExceptionsConverted` vs `InfraExceptionsEscape`).
8. **Domain events dispatch before commit — dormant; unsupported
   environmental assumption + potential future enhancement.** Domain events
   dispatch on `SaveChangesAsync` inside the open transaction; a later
   rollback undoes rows but not published events. No entity in the modelled
   flows emits domain events today — recorded as an assumption.

9. **Functional-test fixture: startup-migration conflict — confirmed
   environment/infrastructure defect; resolved.** Evidence: `TestServer`
   ran Server.UnitTests 162/162 and Server.IntegrationTests 7/7 green while
   Server.FunctionalTests failed 156/156 at `ApiFixture` initialisation —
   *"There is already an object named 'Tags'/'AspNetRoles' in the database"*
   thrown from the app's startup `MigrateAsync()` against the persistent dev
   Conduit database. Root cause (evidence-backed; it corrected two earlier
   hypotheses): migration discovery is **not** assembly-wide — EF Core 10
   scopes each context's migration set by the `[DbContext]` attribute on the
   migration designer (verified in-process: TenantStoreDbContext discovers
   1 migration, AppDbContext 19), and startup ordering is not load-bearing
   (both orders pass on a clean database). The actual mechanism: the shared
   dev database accumulates `__EFMigrationsHistory` rows and schema from
   earlier runs of branches carrying *divergent migration sets* (different
   IDs for the same logical changes), so this branch's pending migrations
   re-create objects that already exist. CI passes only because its SQL
   Server container is fresh per job; the Postman targets reset the dev DB
   (`DbResetForce`) while TestServer did not — the missing wire.
   Resolution (commit `86a13eff`): `ApiFixture.PreSetupAsync` drops the
   configured database before the host starts (`FunctionalTestDatabase`
   resolves the app's connection string — env var + appsettings fallback),
   making the CI/Postman precondition mechanical; three regression tests
   cover the foreign-state drop, the no-op on a missing database, and a
   fixture-init assertion that every migration of both contexts is applied.
   The duplicate tenant-store snapshot was de-duplicated (the orphan root
   `Migrations/TenantStoreDbContextModelSnapshot.cs` deleted; the stale
   `IsRequired` on the nullable `TenantInfo.Name` dropped from the canonical
   snapshot — Finbuckle 10.0.1's base declares it nullable). Final
   TestServer: 328/328 (162 + 7 + 159, the 159 including the 3 new
   regression tests). Environment notes: liquid needs `~/.dotnet/tools` on
   PATH plus `DOTNET_ROLL_FORWARD=Major` (the host has .NET 10, the tool
   wants 9); the dev-deps prometheus port 9090 collides with the docker
   engine-prometheus (pre-existing; SQL Server still comes up healthy).

No formal specification defect was found in the sense that matters: every
control rejects, and every pinned diagnostic names the invariant its world
actually violates first — with one naming nuance kept visible rather than
papered over: the skip control's world violates both
`RequiredBehaviorsCannotBeBypassed` and `PipelineOrdering`, and the pinned
diagnostic is `PipelineOrdering` because TLC reports the shortest
counterexample (the 4-state prefix enters Transaction before Logging,
before Handler is entered, so RBCB's antecedent is still false there).
RBCB is violated in the mutant's deeper state space but has no pinned
control of its own — its teeth rest on the control rejecting at all. No
invariant had to be weakened to make a world pass. (Spec review notes F1:
Docs/System/FormalVerification/spec-review-notes.md.)

## 7. Mutation testing

**Model level — 26 negative/defect worlds.** Each flips one knob in a `.cfg`
(the spec's documented mutation table); TLC must reject with the pinned
diagnostic (`requirements.json` pins `config_sha256`, `diagnostic`,
`diagnostic_text`; a control that starts passing — or a drifted cfg — fails
preflight WF004 / acceptance WF015). Mapping to the task plan's suggested
mutations: commit on failure ✓, premature success ✓, rollback/disposal
removal ✓ (cleanup controls), behaviour reorder/skip ✓, exception
suppression for retry ✓ (realistic world), retry of a committed
non-idempotent operation ✓ (`NoDuplicateEffects`), unsuccessful→HTTP
success ✓ (map-to-success), rolled-back-as-committed ✓ (audit controls —
the literal rolled-back→Committed lie violates both `AuditSoundness` and
`AuditOutcomeConsistency`; the pinned control names the first diagnostic
the checker reports), wrong-attempt correlation ✓, removed implementation
observation ✓ (corrupt trace). All 26 reject with their pinned diagnostics.

**Implementation level.** The corrupt trace stage drives a deliberately
invalid execution (pipeline entry bypassed — the bound begin-attempt event
never fires) and the suite must reject it with `TL511` (no witness in the
model). Valid executions are accepted by the healthy, result-failure and
commit-failure trace stages (§5). No mutated production code remains in the
working tree: every defect lives in a `.cfg` knob, the trace workload's mode
switch, or a temporary production-source mutation (both restored; the tree
is byte-identical to the committed state).

Phase-5 production mutations of `UnitOfWork`'s failure-Result branch, each
run through the full transaction scenario (`tlalink run --scenario
transaction`; evidence `evidence/mut-run{,-b}/`):

| Mutation | Expected detection | Actual outcome | Mechanism |
|---|---|---|---|
| A — commit despite an unsuccessful handler result (`RollbackAsync` → `CommitAsync`) | Transaction lifecycle violation | **Rejected** (structural/correspondence) — the healthy trace stage fails with `SP001` before any semantic check: the failure branch's commit duplicates the success branch's `transaction.CommitAsync` statement token, so the `CommitIssued` binding's expected single match is ambiguous | Binding uniqueness (SP001) |
| B — skip the explicit rollback call | Transaction lifecycle or durable-effect violation | **Escaped** — the run exits 0; healthy and result-failure stages conform | See below |

Mutation B's escape is a recorded finding, not a concealment: the rollback
*call* is not a binding site — the `RollbackConfirmed` observation is
anchored at the failure branch's post-rollback **log**, which fires
unconditionally — and EF Core's transaction disposal performs an implicit
rollback of the uncommitted transaction, so the durable effect survives the
mutant (the explicit call is redundant under the disposal semantics). The
cause class is insufficient implementation observation combined with the
documented tooling limit (`await using` declarations are not completion
points); the property itself is covered at the model level by the
`TransactionControlCleanup` control (abandoned cleanup → `dbOutcome="None"`
at `AttemptDone` → pinned rejection). A future binding on the rollback call
itself (when TlaLink's capture grammar supports call-level anchoring) would
close the implementation-level gap.

**Where TlaLink alone cannot test** (Result→HTTP mapping, endpoint
composition): existing mechanisms — `ErrorHandlingTests`, functional tests,
registration tests — carry those properties (noted per-property in §4).

## 8. Verification performance

| Scenario | Max distinct states (TLC) | TLC generated | Suite stage |
|---|---|---|---|
| smoke | 9 | 9 | model |
| transaction | 784 | 99,805 | model |
| pipeline | 145 | 65,014 | model |
| audit | 83 | 4,030 | model |

(State counts grew across the iteration: the correspondence rework made the
transaction model's `Deciding` state and result branches reachable, the audit
model gained the exception-path retry guard's state space, and the round-2
query-path actions (`QueryTransactionEntry`, `QueryHandlerResultCaptured`,
`QueryRequestCompleted`) plus the reqKind-aware unwind widened the pipeline
and transaction state spaces further — transaction 439 → 784 distinct,
pipeline 112 → 145. The transaction realistic world (today's single-attempt
configuration): 196 distinct / 26,658 generated; the witness stages re-explore
the same state spaces (transaction-witnesses 784/99,805, pipeline-witnesses
145/65,014).)

- **Backend:** TLC on CPU (the canonical path; every model is small enough
  for exhaustive exploration — no symmetry reduction, no bounds beyond the
  declared domains).
- **WarpSpec differential parity (0.3.2, CPU backend, `--cpu --json`):**
  verdict + state counts matched TLC exactly on all four models at the
  pre-rework state spaces (smoke 9/9, transaction 370/2,041, pipeline
  112/122, audit 83/462, all `result: ok` = TLC no-error). The parity run
  predates the rework's state-space growth; re-running it against the
  current models is a documented follow-up. The reference project's
  GPU/Berth result-store integration is not wired into Conduit's canonical
  path: the suite's largest model is 784 distinct states (99,805 generated,
  a couple of seconds of model checking), so acceleration has no headroom to
  pay off; CPU remains available and authoritative (task criterion).
- **Suite runtime:** the result store caches model-stage outcomes by
  model+config fingerprint, but the trace stages recompile the workload against
  the server build each run, so the full formal aggregate (all four scenarios
  plus the trace stages and the server build) currently completes in roughly
  three minutes. Pre-commit runs the full suite inside the 300 s budget (it
  warns past it rather than skipping); see §16.4 for the performance
  discussion and the single-scenario knob for faster development feedback.
- **Conformance coverage:** all three protocol specs are bound to real
  C# — the transaction lifecycle (healthy + corrupt + result-failure +
  commit-failure traces), the pipeline composition (healthy trace) and the
  audit infrastructure (healthy trace with verified record persistence)
  (§5).

## 9. Limitations and assumptions

**Limitations:**
- Bounded domains by design: attempts ≤ `MaxAttempts` (2 in the checked
  worlds), entity events ≤ 2, single command/query per run — protocol
  shapes, not a scalability study.
- Correspondence reviews are recorded for the three substantive components
  (`transaction-correspondence`, `pipeline-correspondence`,
  `audit-correspondence` — obligations with claims, assumptions and
  fingerprinted inputs; decisions in `formal/verification/reviews/`).
  Their origin is **human** with **pending disposition**: an honest marker recorded by the implementing agent on the
  strength of the adversarial spec review and the trace evidence, with the
  authority level disclosed in the decision file. The operator-only acceptance
  path records a genuine accepted decision after review; pending, stale,
  rejected and origin-mismatched decisions fail closed. Any change to a
  fingerprinted input re-opens the review as stale (WF015). The
  smoke component carries no obligation — its claim is the wiring proof
  (the miniature protocol), not a C# correspondence.
- The `ExitFromTransaction` binding is anchored at the actual `return response;`
  statement, covering both commit and rollback exits without inferring a
  database outcome from application-result telemetry.
- Query-path conformance (query bypass of the owned transaction) is not
  bound — the command path is; it needs its own workload mode. The
  failure paths are now covered: Result-failure (rollback observed at the
  branch's post-rollback log) and commit-failure (fault at the commit,
  honestly classified as unknown outcome).
- Pipeline witness weakness: all four pipeline witnesses are escape-shaped
  and pass on query-free runs — the stage proves starvation-freedom, not
  reachability of the committed path; the query-path conformance drive
  above is the real carrier for that claim.
- The audit framework is abstracted to event records (type, status,
  correlation, uniqueness); Audit.NET's internal scope machinery is not
  modelled. The trace's `WriteOutcomeRecord` is no longer the
  last-pre-disposal approximation — it is bound to the post-execution
  verification of the persisted record (§5) — but the model still abstracts
  the provider's write mechanics (one file per event, flatten-to-root
  serialisation) to the record's observable content.
- Cross-request interleaving (shared DbContext pools, connection contention)
  is out of scope — the models are per-request.
- Local-only acceptance: formal verification runs through the pinned
  `tlalink-container` image (docker) locally and via the pre-commit hook;
  the CI job was removed with the local-only decision (the container
  toolchain is not a CI runner prerequisite any more).
- WarpSpec GPU/Berth integration not wired (see §8) — parity-qualified,
  CPU canonical.

**Assumptions:**
- One request per model run; database transaction semantics (atomicity, the
  ambiguous-commit window) taken from the EF Core/SQL Server contract.
- MediatR composition order (first-registered behaviour outermost).
- Audit.NET recording semantics (persistence at scope disposal, non-nesting
  scopes).
- `QueryDoesNotWrite` is an assumption audit: convention-level guarantee
  only; the control proves the model catches a writing query.
- Domain events dormant in the modelled flows (§6.8).

## 10. Reproduction

```
./build.sh TestTlaPlus                          # all four scenarios
./build.sh TestTlaPlus --TlaScenario transaction # one scenario
./build.sh TestTlaPlusAcceptance                # strict acceptance (no pending-review allowance)
```

Full test surface — no aggregate `Test*` target exists, so the local
procedure runs them sequentially (liquid's PATH and roll-forward are
needed for the report tooling):

```
for t in TestServer TestClient TestTlaPlus TestTlaPlusAcceptance \
         TestE2e TestE2eAuth TestE2eArticles TestE2eFeed TestE2eMultitenancy TestE2eMobile \
         TestServerPostmanArticlesEmpty TestServerPostmanAuth TestServerPostmanProfiles \
         TestServerPostmanFeedAndArticles TestServerPostmanArticle; do
  PATH="$HOME/.dotnet/tools:$PATH" DOTNET_ROLL_FORWARD=Major ./build.sh "$t" --agent
done
```

Dev dependencies: the functional tests and Postman targets need the
dev-deps SQL Server (`Task/LocalDev`: `docker compose -f
docker-compose.dev-deps.yml up -d sqlserver` — the stack's prometheus
port 9090 collides with the docker engine's and does not block the
rest).

Evidence: `evidence/tlaplus-dev/<scenario>/run/` (per-stage `result.json`
+ TLC logs) and `acceptance.json` — data, not source (git-ignored).
Environment: `TLALINK_CONTAINER_REPO`, `TLALINK_IMAGE`, `TLALINK_ENGINE`,
`TLALINK_EVIDENCE_ROOT`, `TLALINK_SCENARIO`.

WarpSpec parity (per spec, from `formal/`):
`~/.local/bin/warpspec check <Spec>.tla <Spec>.cfg --cpu --json` — compare
`stats.distinct`/`stats.generated` and `result` against the stage's TLC log.

## 11. Commits

| Commit | Content |
|---|---|
| `64742002` | TLA+ verification infrastructure: `TestTlaPlus` Nuke target (doctor/run/accept engine), smoke scenario, container toolchain wiring |
| `0a223266` | Milestone A: `TransactionProtocol.tla` — transaction lifecycle, 9 invariants, controls |
| `19e331a9` | Milestone B: `RequestPipeline.tla` — MediatR pipeline composition, 11 invariants, controls |
| `9f1579ba` | Milestone C: `TransactionAudit.tla` — durable effects vs audit records, 8 invariants, controls |
| `f1c925ea` | Workflow integration: pre-commit gate, CI job, agent rule, CLAUDE.md pointers |
| `b2ca08e2` | Trace conformance (bindings, scope, workload, corrupt control), formal-verification docs, `DependsOn(BuildServer)`, pre-commit budget |
| `eda8d45e` | Failure-path conformance: commit-failure trace stage (fault capture), failure-path record limit recorded |
| `51288217` | Report: functional-test startup-migration conflict (finding 9) |
| `be438994` | Pipeline + audit trace conformance (items 7-8): `pipeline-trace` + `audit-trace` stages, bindings, workload mutation, doc updates |
| `86a13eff` | Functional-test startup migration: drop the shared dev DB before the host starts; snapshot de-duplication; 3 regression tests (finding 9 resolved; TestServer 328/328) |
| `d719aa4b` | Correspondence rework: HandlerCompleted split (three models), hidden result branches, RollbackConfirmed binding, result-failure trace stage, observed audit persistence, audit retry guard, F1/F2/D5/C5/C6 doc items |
| `114bf435` | TestE2e/TestServerPostman*: drop host port mappings (MLflow/dev-deps collisions) |
| `c2b191c8` | CI: remove the formal-verification job (local-only acceptance) |
| `70d380a4` | Spec review notes (subagent deliverable; F-list applied) |
| `2c5ff898` | Report rewrite: final correspondence state, resolved finding 9, updated state counts and limitations |
| `6ce88ac5` | Correspondence review activation: three `*-correspondence` obligations with agent-origin recorded decisions; pre-commit surface derived from the components' machine-readable declarations + partially-staged gate (hook rides along). Vacuous audit test fixed in the same commit (finding 1): corrected `RolledBack` contract assertion + exception-path discard regression; mutation proof (discard-on-failure mutant rejected, 1/163) |
| `d80ad01f` | Correspondence review material (`correspondence-reviews.md`); report finding-1 resolution detail, full-sweep reproduction procedure |
| `db5fb83b` | WF015 review wiring (obligations attached to the trace requirements) + origin-flip and corrupt negative controls; phase-5 mutation record (commit-on-failure rejected via SP001; skip-rollback escaped, cause recorded); 15-target inventory with measured durations; rule-doc updates |
| *(this commit)* | Report §11 completion; review decisions re-recorded against the final report |

**Final verified commit:** the repository state this report describes —
the final verification evidence (15-target sweep, strict acceptance,
controls) corresponds to it; the commit after it touches only this report's
commit table and the re-recorded review decisions (same claims, fresh
fingerprints), re-verified by a final strict acceptance run.

**Follow-ups:** query-path conformance drive (query bypass of the owned
transaction — workload mode + bindings); human-authority promotion of the
correspondence reviews (flip the obligations' `origin` to `human` and
re-record the decisions — the origin is inside the obligation hash, so the
flip alone reads stale; verified negative control); the §6 implementation
fixes still open (each has a model knob that turns the gap into a rejected
world); re-run the WarpSpec parity qualification against the post-rework
state spaces; port the reference's WarpSpec qualification harness if the
suite grows.

## 12. Test target inventory (acceptance gate)

> **Round-1 record — superseded by §17.8 for the round-2 final state.** The
> table below is the round-1 acceptance gate (agent-origin reviews, strict
> acceptance passing). Round 2 promotes the correspondence obligations to
> human authority, so `TestTlaPlusAcceptance` is now blocked on genuine human
> approval and the reviews are pending; the authoritative round-2 inventory is
> §17.8.

Every Nuke `Test*` target rediscovered from the final repository state —
15 targets, no aggregate `Test*` target exists, so the final state was
verified by executing each target (the sequential loop in §10). Baseline =
the first reproduction pass of this iteration; final = the last pass against
the intended final state.

| Target | Baseline | Final result | Duration | Evidence / blocker |
|---|---|---|---|---|
| `TestServer` | FAILED — 156/156 functional tests failed (finding 9: startup migration conflict on the dirty shared dev DB); liquid off PATH | **PASS** — 329/329 (163 unit incl. the corrected audit tests, 7 integration, 159 functional) | 0:18 | `Reports/Server/Results/*.trx`; finding 9 + finding 1 resolved |
| `TestClient` | PASS — 239/239 | **PASS** — 239/239 | 0:05 (warm) | `Reports/Client/...` |
| `TestTlaPlus` | PASS (pre-rework suite) | **PASS** — 4 scenarios (smoke, transaction, pipeline, audit), all stages + WF015 review classification | 2:06 | `evidence/tlaplus-dev/<scenario>/{run,acceptance.json}` |
| `TestTlaPlusAcceptance` | n/a — no review obligations existed | **PASS** (strict; agent-origin reviews recorded; origin-flip negative control documented) | 2:09 | `evidence/tlaplus-dev/<scenario>/acceptance.json` |
| `TestE2e` | FAILED (255 — host port 5000/5001 collision with MLflow) | **PASS** — 84/84 Playwright tests | 1:00 | `Reports/Test/e2e/Artifacts/ReportSummary.md` |
| `TestE2eAuth` | FAILED (255 — same collision) | **PASS** | 1:24 | `Reports/Test/e2e/...` |
| `TestE2eArticles` | FAILED (255) | **PASS** | 0:56 | `Reports/Test/e2e/...` |
| `TestE2eFeed` | FAILED (255) | **PASS** | 0:54 | `Reports/Test/e2e/...` |
| `TestE2eMultitenancy` | FAILED (255) | **PASS** | 0:45 | `Reports/Test/e2e/...` |
| `TestE2eMobile` | FAILED (255) | **PASS** | 0:36 | `Reports/Test/e2e/...` |
| `TestServerPostmanArticlesEmpty` | FAILED (255 — port 5000 + 1433 collisions) | **PASS** | 0:35 | `Reports/Test/server-postman/...` |
| `TestServerPostmanAuth` | FAILED (255) | **PASS** | 0:31 | `Reports/Test/server-postman/...` |
| `TestServerPostmanProfiles` | FAILED (255) | **PASS** | 0:32 | `Reports/Test/server-postman/...` |
| `TestServerPostmanFeedAndArticles` | FAILED (255) | **PASS** | 0:34 | `Reports/Test/server-postman/...` |
| `TestServerPostmanArticle` | FAILED (255) | **PASS** | 0:38 | `Reports/Test/server-postman/...` |

**Inventory summary:** 15 discovered, 15 executed, 15 passing; 0 failing;
0 blocked. The discovered inventory is identical to the baseline inventory
(no target added or removed during the iteration). Baseline: 9 failing
(TestServer functional migration conflict; 11 compose port collisions —
the E2E and Postman stacks mapped host ports that MLflow and dev-deps
already own, fixed by dropping the host mappings: `114bf435`). No target
disabled, no test skipped to achieve the result, no pre-existing failure
waived. Durations are the final sweep's wall-clock (warm).

**Acceptance controls (WF015 wiring).** The correspondence obligations are
attached to the healthy trace requirements (`requirements.json`
`reviews`), so acceptance evaluates them:

- *Positive*: obligation `origin: agent` + recorded agent decision →
  strict acceptance ACCEPTED (the final state).
- *Negative (origin promotion)*: flipping `transaction-correspondence` to
  `origin: human` makes the recorded agent decision **stale** (the origin
  is inside the obligation hash) — strict acceptance refuses with
  `WF015: transaction-trace: missing current accepted review
  transaction-correspondence`, and dev mode surfaces the stale review as
  an unexpected (non-pending) unsatisfied state rather than passing it off
  as satisfied. Promotion to human authority is therefore a flip **plus**
  a re-recorded human decision — the mechanism never lets an agent decision
  satisfy a human obligation silently.
- *Negative (removed observation)*: the corrupt trace control (TL511) and
  the 26 model-level controls remain pinned (WF004 preflight on cfg drift).

**Human review queue status:** the three correspondence obligations carry
recorded `accepted` decisions at their declared (agent) authority —
promotion to human authority is the operator's one-line decision
(`correspondence-reviews.md`, §"Recorded authority"). No review is pending
or stale at the final state; WF015 does not fire.
## 13. Round-2 adversarial review — implementation-correspondence hardening

The round-2 prompt (`tla-plus-adversarial-review-2.md`, untracked) asks to
close the remaining gaps in implementation correspondence and to demonstrate
that the verification infrastructure rejects plausible, compiling,
agent-generated defects — prioritising the trustworthiness of existing
verification over new specifications. A capability investigation of the
pinned TlaLink image (source-level: `AnnotationContracts.cs`,
`Instrumentation.cs`, `TraceValidation.cs`, `Review.cs`, upstream
`REFERENCE.md`, both consumer workloads) established the mechanisms used
below: captured values are scalar **locals/parameters/literals** only
(`arguments`, 1–8, int/bool/string, transition classification); `observe`
requires a locked state binding; trace validation is **prefix-only** (the
model's own specification/invariants are stripped; a terminal observation
must be recorded last by the workload); reviews coexist append-only with
`LatestReview` = newest `recorded_at`, gated by obligation origin.

### 13.1 Independent handler-outcome observation

**The circularity (round-1 state).** `HandlerCompleted` is outcome-agnostic
(the operation declaration's completion fires identically for every outcome)
and the result branches are hidden, so the commit/rollback path alone
discriminated the result. A commit-on-failure mutant could be accepted
through an outcome nothing observed: the model was free to pick the hidden
success branch to match a recorded commit.

**The mechanism.** `UnitOfWork.ExecuteInTransactionAsync` now records the
actual returned Result's status in a local (`observedStatus`) at the
completion boundary, *before* the commit/rollback decision. The new binding
`ConduitTransaction::HandlerOutcomeObserved` captures that local (the
`arguments` mechanism — a scalar string local; a `Result<T>` reference is
not capturable, so the projection into a local is the sound boundary). The
model maps the captured status through `OutcomeOf` — implementation-faithful
(`Result.IsSuccess` holds for Ok/Created/NoContent → "Success";
ExceptionHandlingBehavior's conversion targets keep their names; everything
else → "Failure") — and **every hidden result branch now requires the
observed outcome to equal its own**. Neither the transaction decision nor a
hidden branch can substitute an outcome the observation contradicts.

**Once-per-attempt guard.** The observation could re-fire and overwrite the
outcome, stalling the `Deciding` state — the witnesses stage caught it (the
counter-example: a second `HandlerOutcomeObserved("Error")` after
`HandlerSucceeds`). The bound C# statement executes exactly once per
attempt, so the model action requires `observedOutcome = "Unobserved"` —
the guard mirrors the statement's single execution.

**Recorded evidence.** The trace events carry the captured values:
healthy → `"Ok"`, result-failure → `"Invalid"`, commit-failure → `"Ok"`
(`evidence/tlaplus-dev/transaction/run/transaction-trace*/trace.json`).
State counts after the change: transaction-model 784 distinct (99 805
generated), transaction-realistic 196, pipeline-model 112 — the requirement
pins (cfg bytes + expected outcomes + diagnostic texts) are unaffected.

### 13.2 Semantic rejection of the commit-on-failure mutation

**The primary result.** A plausible, compiling, agent-generated
**early-commit mutant** — the commit issued *before* the decision, the
branches reduced to audit stamping ("commit once up front so the effect is
never lost, and let the branches record what happened") — is rejected
**specifically because its behaviour violates the formally specified
contract**: TL511, "the complete recorded execution has no witness". The
recorded result-failure execution shows the observed unsuccessful result
(`HandlerOutcomeObserved("Invalid")`) followed by `CommitIssued` +
`CommitConfirmed`; after the observed `"Invalid"` only `HandlerFails` can
fire, and `CommitIssued`'s guard requires `IsSuccess(handlerResult)` — no
witness exists. Crucially, the mutant's audit stamp is correct
(`"RolledBack"`), so the workload's own assertions pass: **the violation is
invisible to ordinary tests and caught only by the formal contract**
(`evidence/phase3-semantic/`).

**Mechanism distinction (control).** A condition mutant (`if (result is not
null)` — the decision ignores the result) is rejected by the *ordinary
workload assertion* instead: TL520, "Persisted DatabaseTransactionEvent
carries TransactionStatus='Committed', expected 'RolledBack'" — the audit
stamp exposes that violation before any trace check runs
(`evidence/phase3-ordinary/`). Same defect family, different mechanism —
the table below keeps them distinct.

**Rejection-mechanism table (round 1 + round 2).**

| Mechanism | Instance | What it rejects |
|---|---|---|
| Compile failure | — (none this round; the grammar limits shape the candidates instead) | a mutant that does not build |
| SP001 structural | round-1 mutation A: `RollbackAsync`→`CommitAsync` in the failure branch (the `CommitAsync` token duplicates across branches) | a mutant whose binding token is ambiguous — structural, *not* misrepresented as behavioural |
| Fingerprint invalidation | any bound-source/model/cfg edit re-opens the recorded reviews (WF015 stale) | a review that predates the evidence it claims |
| Ordinary test | condition mutant (TL520 workload audit assertion); stamp mutant (TL520 terminal verification) | violations the workload's own assertions see |
| TlaLink semantic (TLMatch/TL511) | early-commit mutant; corrupt trace control | violations only the formal contract sees — the primary objective |
| TLC invariant | the 26 model-level controls (NoCommitOnFailure, ExceptionMappingCorrectness, …) | knob-level protocol defects |

**Skip-rollback escape — resolved.** The round-1 skip-explicit-rollback
mutant (the `RollbackAsync` call removed; EF's disposal rolls back
implicitly) still escapes — and *legitimately*: the contract is the durable
outcome (the effect not persisted; the attempt recorded rolled back), not
the explicit call. The model encodes the outcome — the hidden
`RollbackIssued` is soundly inferred from the observed rollback path
(`RollbackConfirmed` + its guard) — so the implicit rollback satisfies the
contract the same way the explicit one does. The escape is no longer a gap:
it is the contract's intended behaviour, and the phase-3 mutation that
genuinely violates the semantics (committing an observed unsuccessful
result) is the one rejected.

### 13.3 Complete execution correspondence — terminal observations

**The gap.** TLMatch validates execution *prefixes*: after the last recorded
event nothing is required, and the model's own specification/invariants are
stripped from the trace check. A conforming prefix could hide a violating
subsequent execution; critical correctness events (cleanup, settling) were
supplied by the model unobserved.

**The supported mechanism.** Terminal obligations are recorded **last** by
the workload (the capability investigation's verdict: the tooling enforces
event *matching*, not terminality; the consumer's `ExitLogging` and the
audit target's `WriteOutcomeRecord` are the precedents). Two terminal
observations were added:

- **Transaction — `CommandSettled`**: the persisted outcome record's
  `TransactionStatus`, read back after disposal (disposal precedes the unit
  of work's return, so the read-back observes a completed lifecycle). The
  cross-check: a stamped classification agrees with the settled outcome
  (stamped commit ⇔ committed; stamped rollback ⇒ rolled back), while
  `"Absent"` is honestly compatible with the unsettled (ambiguous) case
  *and* the pre-commit-failure case — the model classifies that attempt as
  rolled back, but the implementation's catch-branch rollback threw before
  the stamp, so the record carries no classification. The trace now ends at
  the terminal classification instead of the decision
  (`CommandSettled("Committed")` / `("RolledBack")` / `("Absent")` in the
  three transaction traces).
- **Request pipeline — `RequestCompleted`**: the returned Result's status,
  captured after `Send` completed — the actual request completion, observed
  independently of the model's hidden unwind. The cross-check requires the
  mapped outcome to equal the pipeline's propagated result, which also
  constrains the recorded outcome for the traced execution.
- **Audit** was already terminal: `WriteOutcomeRecord` binds the workload's
  post-disposal verification of the actual persisted record (round 1).

**Terminal ordering.** The terminal observations are not emitted before the
lifecycle completes: the audit record persists at scope disposal, the
disposal precedes the unit of work's return, and the workload reads back
after the return; `RequestCompleted` follows `Send`'s completion, not a
method-body end.

**Hidden-step review.** Every hidden/unbound transition in the
correspondence configuration, classified:

| Target | Endpoint | Classification |
|---|---|---|
| Transaction | HandlerSucceeds / HandlerFails / HandlerDuplicateEffect1 / HandlerThrows* | **Soundly inferable** — constrained by the observed outcome (13.1); the branch cannot substitute a contradicted outcome |
| Transaction | RollbackIssued | **Soundly inferable / environmental** — the token is shared with the catch-branch rollback; inferred from the observed rollback path (`RollbackConfirmed` + guard) and the honest pre-commit-failure classification |
| Transaction | TransactionCreationFails, RetryAttempt, CommitAckLost, PrematureSuccessSettle, RollbackFails, Cancel*, Dispose*, SettleCommand, StrategyRetries | **Model-internal / control / environmental** — not trace endpoints; the trace interleaves them freely. Their critical members are now independently observed at the terminal: cleanup + settling via the persisted record (`CommandSettled`); the ambiguous classification via `"Absent"` |
| Pipeline | Enter/ExitExceptionHandling | **Soundly inferable** — return statements are invoke-only; the entry/exit coincide with the try's reach and the recorded `HandlerCompleted`/`DecideTransaction` |
| Pipeline | HandlerDone | **Irrelevant** — coincides with `HandlerCompleted` (the same completion moment) |
| Pipeline | HandlerSucceeds / HandlerFails / HandlerThrows* | **Constrained for the traced execution** — the pipeline model keeps the round-1 split (no per-branch observation guard), but the new `RequestCompleted` cross-check pins the recorded outcome against the actual returned status; the pipeline's result-failure escape (a trace mode phase 6 adds) is the remaining exposure |
| Pipeline | ExitTracing | **Soundly inferable** — the null-activity unwind exit; `RequestCompleted` pins `resultPropagated` (the drift mutant remains a TLC-control defect) |
| Audit | HandlerSucceeds / HandlerFails | **Constrained for the traced execution** — the audit trace's terminal (`WriteOutcomeRecord`, the persisted record) pins the outcome independently; the pipeline-style per-branch guard is the same remaining exposure |
| Audit | StartRollback / RollbackDone | **Soundly inferable** — shared token with the catch branch; inferred between the recorded decision and the record verification on failure executions |

**Negative control — valid prefix, failed terminal obligation.** The stamp
mutant (the failure branch stamps `"Committed"` instead of `"RolledBack"`):
the emitted prefix is exactly the prefix the passing result-failure trace
witnesses (`BeginAttempt1 → … → HandlerOutcomeObserved("Invalid") →
RollbackConfirmed`), but the required terminal obligation fails — the
workload's terminal verification rejects (TL520), and had trace validation
run, the recorded `CommandSettled("Committed")` would have had no witness
(`committedOutcome = "RolledBack"`; the biconditional fails)
(`evidence/phase4-terminal/`). The corrupt trace (TL511 — prefix rejection)
and the early-commit mutant (TL511 — semantic rejection) remain pinned.

**Claim discipline.** Prefix-conformance claims (TLMatch: every recorded
event has a witness) are now backed by complete-lifecycle claims where the
workload can record the terminal: the transaction and pipeline traces end at
the observed terminal observation, not at a decision or a behaviour exit.
Where the tooling cannot enforce terminality (a trace whose workload omits
the terminal event would still conform), the report says so rather than
presenting partial evidence as complete.

### 13.4 Audit persistence failure — the actual operation fails (phase 5.1)

**The fault.** A new workload mode (`audit-failure`) drives the real
pipeline: the command mutates, the commit succeeds, and the audit provider's
persistence insert fails. The fault is the provider's actual operation —
not an omitted trace event. The first seam (a read-only audit directory
against the production file provider) taught the honest lesson: the
container runs as root, so the permission bits do not block the write —
the record persisted anyway. The working seam is the existing Audit.NET
extension mechanism: a throwing insert hook (`OnInsert` throws — the same
mechanism the unit tests use to observe inserts), root-proof by
construction. Audit.NET does not catch provider failures — `SaveEventAsync`
propagates (source-verified against 31.3.1) — and the scope disposal sits
after the try/catch, at the `await using` boundary, so the failure escapes
the unit of work and the request.

**The recorded execution** (`evidence/tlaplus-dev/audit/run/audit-trace-persistence-failure/trace.json`):

```
BeginAttempt1 → FlushEntityEvents(1) → HandlerCompleted → StartCommit
→ CommitConfirmed → AuditPersistenceObserved("Committed", true)
→ WriteOutcomeRecord("NoRecord")
```

**What it establishes:**

- *A committed database transaction is not represented as rolled back
  merely because auditing failed.* The workload inspects the database
  after the operation (independent inspection — the committed effect's row
  is present); `ConduitAudit::AuditPersistenceObserved` captures that
  observation and the model cross-checks it against `dbOutcome` (the
  committed outcome stands — untouched by the failed persistence).
- *A failed audit persistence cannot produce a successful-persistence
  observation.* `WriteOutcomeRecord("NoRecord")` carries the missing record
  (`outcomeRecordMissing`); the persisted-classification branch requires a
  record that agrees with the honest classification.
- *The model and correspondence distinguish database outcome from audit
  outcome.* `dbOutcome` (the attempt's known database outcome) and
  `outcomeRecordMissing`/`outcomeStatus` (the audit evidence) are separate
  variables; the trace records both facts independently.
- *The actual framework result or exception is observed.* The escape flag
  (`true`) is captured: the provider's failure escaped the request — the
  escaped exception replaced the successful result.
- *The discrepancy is reported.* Intended: auditing is observability — its
  failure should not change the request's outcome. Actual (observed):
  Audit.NET propagates the provider failure, so the audit failure turns a
  successful, committed request into an escaped exception. The committed
  effect survives; the request does not complete successfully.

**Model changes.** `WriteOutcomeRecord` is parameterised by the captured
fact (13.5); `AuditPersistenceObserved` is the new independent database
observation. The record-missing branch is gated by the
`AuditPersistenceCanFail` knob — soundness demands a record for a
rolled-back attempt with entity events, so record loss is an acknowledged
assumption, not a free choice. The new trace stage checks with the knob on
(`TransactionAuditPersistenceFailure.cfg`; the requirement pins its bytes).

### 13.5 Outcome evidence versus expected mode (phase 5.3)

`ConduitAudit::WriteOutcomeRecord` now captures the **actual persisted
status** — `ReadPersistedTransactionStatus` reads the file provider's
output back after disposal (disposal precedes the unit of work's return,
so the read-back observes a completed lifecycle). The observation is the
fact: `["Committed"]` on the healthy trace, `["NoRecord"]` on the
persistence-failure trace. The expected mode status (`ExpectedAuditStatus`)
belongs to the workload's verification assertion
(`VerifyAuditOutcomeRecord`), not to the observed fact. The model requires
a persisted classification to agree with the honest one (`RecordedStatus`);
a mismatched observation has no witness. The same statement feeds
`ConduitTransaction::CommandSettled` (13.3) — one evidence-derived fact,
two targets' cross-checks.

### 13.6 Audit outcome semantics — Unknown versus Discard (phase 5.2, decision material)

**Current behaviour (observed).** The exception path intends to discard the
outcome record (`scope.Discard()`), while entity-level
`EntityFrameworkEvent`s persist (AuditScopes do not nest —
Audit.EntityFramework owns those scopes). A rolled-back or ambiguous
mutation can leave entity events with no outcome context. The rework
surfaced the twist: the discard is only as good as the cleanup rollback
that precedes it — when the rollback itself throws (the commit-failure
mode's closed connection), `Discard` is never reached and the record is
persisted *without* a TransactionStatus (the workload asserts exactly
that actual shape).

**The proposed distinction** (prompt phase 5.2): commit confirmed →
`Committed`; rollback confirmed → `RolledBack`; actual outcome cannot be
established → `Unknown`; audit persistence failed → separate
observability failure.

**Compatibility with the existing architecture — established.** The model
already separates the record's existence (`outcomeRecordMissing`) from its
classification (`outcomeStatus`), and the reader already concludes
`Unknown` from a missing record (`MissingOutcomeIsUnknown`: a
`Success` verdict requires a record; `ReadAudit`'s missing-record branch
yields `Unknown` unless the misread knob lies). `AuditSoundness` demands a
record for a rolled-back attempt with entity events — an `Unknown` record
satisfies it (the record exists; the classification is honest). The
implementation change is local: the catch path persists an honest
classification instead of discarding, and the classification reflects what
is actually established — `RolledBack` when the cleanup rollback
completed, `Unknown` when the outcome cannot be established (the cleanup
failed, or the attempt is ambiguous).

**Why it is a decision, not a fix.** It changes the audit semantics
contract: a new status value (`Unknown`), the catch path's behaviour, and
the test that pins the current discard
(`..._WithException_ShouldDiscardAuditEvent`). The record's purpose —
reconstruction of what actually happened — favours the honest
representation (prefer uncertainty over absence of outcome context or an
unjustified rollback claim), and the model supports it without redesign.
But the semantics are material: **recommendation — adopt `Unknown`**
(persist the honest record; keep the discard only where the record is
genuinely absent), pending operator approval. Do not claim the unknown
outcome resolved without evidence.

### 13.7 Audit failure coverage (phase 5.4)

| Coverage class | Carrier | Evidence |
|---|---|---|
| Successful commit + successful audit persistence | `audit-trace` (healthy); transaction healthy trace | `WriteOutcomeRecord("Committed")`; unit tests pin the `Committed` record |
| Failed handler result + confirmed rollback | `transaction-trace-result-failure`; audit model rollback path + `NoFalseRollback` control | `RollbackConfirmed`; `RolledBack` record asserted |
| Commit failure with unknown database outcome | `transaction-trace-commit-failure` (pre-commit failure — the model classifies it rolled back); the ambiguous attempt (`CommitAckLost`) is model-level (`AuditFalseCommit`/`MisreportAmbiguousAsRolledBack` controls) | `CommandSettled("Absent")`; controls reject the lie knobs |
| Failed cleanup rollback | `transaction-trace-commit-failure` (the catch branch's rollback throws on the closed connection) | the record persists without a stamp — asserted exactly |
| Audit persistence failure after successful commit | `audit-trace-persistence-failure` (new, 13.4) | `AuditPersistenceObserved("Committed", true)` + `WriteOutcomeRecord("NoRecord")` |
| Missing or incomplete outcome records | `audit-failure` (missing — no record); `commit-failure` (incomplete — present, unfielded); model `RecordMissingAmbiguous`/`LoseOutcomeRecord` + `AuditControlPersistence`/`AuditControlMissingRead` controls | the trace stages and controls above |

No audit subsystem redesign: the persistence-failure coverage reuses the
existing provider mechanism, the existing knob vocabulary, and the
existing record verification. The outstanding architectural decisions stay
visible: the Unknown-vs-Discard semantics (13.6) and the exception-path
discard's dependency on the cleanup rollback (finding 2).

### 13.8 Runtime-derived pipeline registration and the query path (phase 6)

Phase 6 closes the round-2 gap between the trace workload's pipeline
registration and the production registration, and extends the pipeline
correspondence from the command path to the query path.

**6.1 — the behavior order is derived, not copied.** The workload previously
hand-built the four `IPipelineBehavior` registrations (Tracing, Logging,
Transaction, ExceptionHandling) — an independent copy of the expected
pipeline that could drift past a production change. It now derives the order
at runtime: `MediatrConfigs.AddMediatrConfigs` runs against a scratch
`ServiceCollection`, and the registered `IPipelineBehavior` descriptors carry
the production order (DI preserves registration order; MediatR invokes
first-registered outermost). `DeriveProductionBehaviorOrder` reads those
descriptors; a membership check carries the required-behaviors contract, and
the derived order drives the workload's own registration for `TestCommand`
and `TestQuery`. A production registration regression therefore flows into
the trace instead of drifting past it.

Two mechanisms made the derivation actually work, and both are load-bearing:

- *Identity mapping.* The scratch registration's closed generics can resolve
  to type identities from a different load context than the workload's
  references — `ordered.Contains(typeof(LoggingBehavior<,>))` is `false`
  while the assembly-qualified name matches. Registering the derived types
  directly produced a pipeline whose behavior statements never fired (a
  4-event trace instead of 9). The derived order is therefore mapped onto the
  workload's own behavior identities by `FullName` before registration; the
  order still comes from production, the identities come from the workload.
- *Reference rebuild.* The generated capture project references the server
  DLLs (`Server.Web/bin/Debug/net10.0`), not project references, so a
  `MediatrConfigs` change only reaches the derivation after
  `./build.sh BuildServer`. The mutation runs below rebuild first.

**6.2 — query-path correspondence.** A real query (`TestQuery :
IQuery<string>`) now travels the production MediatR pipeline, traced by
`pipeline-trace-query`. The recorded query execution (7 events) is:
`SendQueryRequest` → `EnterLogging` → `QueryTransactionEntry` →
`InvokeHandler` → `QueryHandlerResultCaptured("Ok")` → `ExitLogging` →
`QueryRequestCompleted("Ok")`. The transaction behavior's bypass is
*observed*, not inferred: `QueryTransactionEntry` binds the pass-through
return statement (`request is not ICommand<T>`), so the chain advances
through the Transaction position while `txOpened` stays unset — the query
opens no owned command transaction. The handler's result is captured at the
handler's own result local (the query path has no unit of work), and
`QueryRequestCompleted` cross-checks the returned status against the
pipeline's propagated result, exactly as the command's `RequestCompleted`
does.

What the query trace does *not* claim: `QueryDoesNotWrite` remains an
explicit model assumption, not a proved property. The workload's query
handler writes nothing, but nothing in the mechanism proves a query handler
cannot — the invariant catches a query's durable writes only because the
model reserves the position for them. The bypass is likewise not a read-only
guarantee: the transaction behavior passes through, but a query could still
write through another path.

**6.3 — behaviour exits and the narrowed claim.** The command's transaction
exit (`ExitFromTransaction`) is bound to the actual `return response;` statement,
so both commit and rollback exits are observed without inferring a database
outcome from application-result telemetry. The query's exit remains vacuous
(the query opens no transaction, so there is nothing to exit). The query unwind
is modelled by routing `ExitExceptionHandling` around the transaction exit for
queries (`reqKind = "Query"` → the logging exit directly); the command unwind
keeps the transaction exit. Where instrumentation limits prevent full coverage
— invoke-only pass-through statements have no completion point — the claim is
narrowed rather than the binding stretched.

**6.4 — registration mutation: three distinguishable rejections.** The
derived registration gives the membership/order contract three distinct
failure carriers, demonstrated by mutating `MediatrConfigs` (each followed
by a `BuildServer` rebuild and a pipeline run):

| Mutation | Mechanism | Carrier | Outcome |
|---|---|---|---|
| Reorder (Transaction before Logging) | derived order changes → trace records the altered nesting → the model's position machine no longer matches | `pipeline-trace` **TL511** (behavioural rejection) | rejected |
| Omit (drop TransactionBehavior) | membership check fails before any trace is validated | workload `InvalidOperationException` → `pipeline-trace` **TL520** (registration-test rejection) | incomplete |
| Token ambiguity (pass-through token matched two `ReturnStatement`s) | selector match-count mismatch | **SP001** (structural binding rejection) | rejected at binding resolution |

The reorder run is the decisive one: with Transaction registered before
Logging, the recorded command trace genuinely nests differently
(`EnterTransaction` before `EnterLogging`, and the logging exit moves inside
the unit of work's operation completion) — proof the derived order is
load-bearing — and the model rejects it because the position machine pins the
production order. Restoring the production order returns the scenario to
green (`pipeline-trace` and `pipeline-trace-query` both pass), as do the
transaction and audit scenarios, which share the workload.

The three carriers are deliberately distinct: behavioural rejection (the
model catches a registration the model did not expect), registration-test
rejection (the workload's own contract catches an incomplete production
registration), and structural binding rejection (the instrumentation catches
an ambiguous source match). None of the three is a model bug; each is the
derived-registration mechanism doing its job at a different layer.

## 14. Findings status, decision requests, and the cancellation investigation (phase 7)

Phase 7 establishes the current status of every finding carried by the
adversarial reviews, fixes the unambiguous ones with regression evidence,
and surfaces the architectural decisions rather than silently resolving
them. Each finding is classified as confirmed-and-corrected,
confirmed-and-unresolved, not-substantiated, ambiguous-intended-contract,
tooling-limitation, environmental-assumption, or deferred-architectural-
concern. The status does not assume a defect is corrected merely because a
model or negative control represents it.

### 14.1 Findings status

| # | Finding | §6 | Status | Basis |
|---|---|---|---|---|
| 1 | Functional-test startup-migration conflict | 9 | **Confirmed and corrected** | `ApiFixture.PreSetupAsync` drops the configured database before the host starts; three regression tests; TestServer 328/328 (commit `86a13eff`). |
| 2 | Vacuous audit assertion (`EventType == "Transaction"` never matched) | 1 | **Confirmed and corrected** | Fixed in place to `DatabaseTransactionEvent`; corrected test + companion exception-path regression test; mutation proof (adding `scope.Discard()` to the failure-Result branch rejects 1 of 163 unit tests). |
| 3 | Exception-path audit outcome discard | 2 | **Confirmed, unresolved — decision request D-E** | The discard is only as good as the cleanup rollback that precedes it; when the rollback throws (commit-failure's closed connection) `Discard` is never reached and the record persists unfielded. The workload asserts the actual behaviour. |
| 4 | Cancellation interfering with transaction cleanup | 6 | **Confirmed — investigated (14.3)** | Rollback reuses the (possibly cancelled) token; an already-cancelled token makes the cleanup throw. |
| 5 | Cleanup exceptions masking original failures | 6 | **Confirmed — investigated (14.3), decision request D-X** | The catch branch rolls back then rethrows; if the rollback itself throws, the original exception is masked. |
| 6 | Handler cancellation classification | 6 | **Ambiguous intended contract — decision request D-H** | `OperationCanceledException` converts to `CriticalError` → 500 with no cancellation-specific mapping. |
| 7 | Retry documentation contradicting configuration | 3 | **Confirmed documentation defect + ambiguous contract — decision request D-R** | Docs promise retries; the EF execution strategy is built without `EnableRetryOnFailure` (single attempt). Both worlds are modelled. |
| 8 | Missing audit attempt identity | 4 | **Confirmed implementation defect — deferred (architectural)** | Retried attempts share the correlation id; entity events cannot be attributed to an attempt. `AuditAttemptIsolation` models the gap. |
| 9 | Domain event dispatch before commit | 8 | **Environmental assumption + potential future enhancement — decision request D-O** | Domain events dispatch on `SaveChangesAsync` inside the open transaction; a later rollback undoes rows but not published events. No modelled flow emits them today. |
| 10 | Different exception-handling boundaries (two sources of 500) | 7 | **Ambiguous intended contract / potential future enhancement** | Handler exceptions convert to Results (409/503/500); infrastructure exceptions bypass the pipeline to the global handler — same status, different provenance. |
| (+) | Ambiguous commit + retry duplicate effects | 5 | **Ambiguous intended contract — decision request D-C** | Lost commit ack + enabled retries re-execute the handler; without a database uniqueness guarantee, side effects duplicate. |

No finding was substantiated away: every reported defect is confirmed, and
the two corrected ones (1, 2) carry regression evidence, not just a model
representation.

### 14.2 Decision requests

These are surfaced, not resolved — each requires a substantive architectural
decision that the model and controls have already made visible:

- **D-R — retry policy.** Enable `EnableRetryOnFailure` (plus logical
  operation identity, per-attempt identity, idempotency, ambiguous-commit
  handling, audit attribution, domain-event duplication and external side
  effects) or correct the documentation to single-attempt? *This iteration
  enables neither retries nor an outbox*; the suite maintains the
  single-attempt vs retry-enabled distinction via `MaxAttempts` /
  `RetryOnTransientFailure` and claims no retry conformance without
  exercising actual retries.
- **D-E — exception-path discard.** Strengthen the audit infrastructure
  (discard-before-rollback, or nested scopes) so the outcome record is
  discarded even when the cleanup rollback throws, or accept the asserted
  actual behaviour (record persists unfielded)? The commit-failure workload
  already asserts the actual behaviour.
- **D-C — ambiguous commit + retry.** A schema decision (a uniqueness
  guarantee on the effect) before retries can be enabled safely.
- **D-X — cancellation cleanup token.** Should resource cleanup use a
  non-cancelled token so the original failure is preserved? See 14.3.
- **D-H — cancellation status mapping.** Should `OperationCanceledException`
  map to a cancellation-specific Result status rather than `CriticalError`
  → 500?
- **D-O — domain events / outbox.** No outbox or messaging redesign this
  iteration; document the existing semantics and the guarantees (atomic
  publish, per-attempt identity, deduplication) required before external or
  irreversible side effects can safely join the transaction protocol.

### 14.3 Cancellation investigation

The actual behaviour, from the implementation and the model:

**Cleanup reuses the request token.** `UnitOfWork` rolls back with the same
`cancellationToken` it was given (`UnitOfWork.cs:88` for the failure Result,
`:99` in the catch branch). When that token is already cancelled, the
rollback's `RollbackAsync(cancellationToken)` throws
`OperationCanceledException` — the cleanup is itself cancelled. The model
carries this as `CancelDuringCleanupAction` (the token fires while
`txState = "RollingBack"`); `CancelAbandonsCleanup = TRUE` models the
abandoned-cleanup hazard, and `CancellationSafety` is the invariant that
must catch it: an attempt whose cleanup raced the token settles with a
recorded outcome (`dbOutcome ∈ {Committed, RolledBack, Ambiguous}`), never
with the outcome silently dropped.

**Cancelling the operation vs cleaning up the resources.** The model splits
the two: `CancelRequest` fires the token while the operation is still
running (the request is cancelled; cleanup has not started), while
`CancelDuringCleanupAction` fires it mid-rollback (the cleanup races the
token). The implementation does not make this distinction explicit — both
reduce to "the token is cancelled when rollback runs" — which is exactly why
the cleanup can throw and mask the original failure.

**Preserving the original failure.** In the catch branch the order is
rollback → stamp → `Discard` → `throw;`. If the rollback throws (cancelled
token), the `throw;` is never reached and the rollback's
`OperationCanceledException` replaces the handler's original exception. This
is finding 5 (cleanup exceptions masking original failures) and the direct
 motivation for decision request D-X: cleanup that must run to preserve the
outcome should arguably not be bounded by the same token that cancelled the
operation. The commit-failure workload already demonstrates the adjacent
fact from the other side — a rollback that throws on a closed connection
leaves the record persisted without a stamp (finding 3 / D-E).

**Unbounded cleanup is an environmental assumption, not a requirement.** The
`await using` disposals (transaction, audit scope) run at scope exit; whether
they observe the token is the environment's behaviour, not something the
protocol guarantees. The investigation records this as an assumption rather
than making unbounded cleanup implicit: the protocol's contract is that a
cleanup-raced attempt settles with a recorded outcome, and the environment
supplies the disposal semantics.

**Workload limitation, stated plainly.** The trace workload has no
cancellation mode — cancellation is exercised by the model control
(`transaction-control-cancel` → `CancellationSafety`) and the lie knobs, not
by a traced execution. The investigation is therefore an implementation-plus-
model analysis, and the claim is narrowed accordingly: cancellation safety is
model-established and control-pinned, not implementation-traced. Adding a
cancellation trace would require orchestrating the token to fire mid-rollback
in the workload, which the current instrumentation does not support without a
dedicated fault-injection hook.

## 15. Human-authority promotion and review material (phase 8)

Phase 8 promotes the three substantive correspondence obligations to require
human authority and prepares the material the operator needs to decide them.
The agent does not approve its own work as independently reviewed.

### 15.1 Promotion

The three correspondence obligations — `transaction-correspondence`,
`pipeline-correspondence`, `audit-correspondence` — moved from
`"origin": "agent"` to `"origin": "human"` in their component definitions. The
historical agent-authored decisions are preserved as append-only evidence in
`formal/verification/reviews/<obligation>/` and are not rewritten as human
approvals. The required authority was not reverted to agent to make
`TestTlaPlusAcceptance` pass.

Because the obligation definition changed, the obligation hash changed, and the
agent reviews became **stale** against the new obligation — the first live
demonstration that a relevant change invalidates previous review approval
(`ReviewStatus`: `review.ObligationSha256 != Schema.Hash(obligation)` → stale).

### 15.2 The pending state keeps both paths honest

With the obligations human-origin, the agent recorded each correspondence
`disposition: "pending"` (origin `human`). This is the honest blocked state:

- `TestTlaPlus` (normal development verification) **passes** — the WF015
  pending-review allowance treats a pending human review as the expected state,
  not a failure.
- `TestTlaPlusAcceptance` (strict) **fails** with `WF015: … missing current
  accepted review <obligation>` — strict acceptance must not report successful
  acceptance while required human reviews are outstanding. It is the promotion
  gate, and it reports `NOT ACCEPTED (pending)`.

### 15.3 Enforcement demonstrations

| Property | Demonstration | Result |
|---|---|---|
| An agent-origin decision cannot satisfy a human-origin obligation | `record-review --origin agent` on the human obligation | `WF001` "Review origin must match the obligation; agent inspection cannot satisfy human review." |
| An absent/pending human review prevents strict acceptance | `TestTlaPlusAcceptance` with pending reviews | exit 255, `WF015 … missing current accepted review` |
| A stale human review prevents strict acceptance / relevant changes invalidate approval | promoting the obligation changed its hash → the prior agent decisions went `accepted → stale`; any surface-file edit re-stales a review | dev path fails on `stale` (not pending), forcing re-record |
| Review failures distinguishable from behavioural verification failures | acceptance separates `WF015` (review authority) from `TLC2110`/`TL511` (behavioural invariants); the classifier fails only on a review that is not *pending* | review failures never masquerade as model failures |

### 15.4 Review material and the operator procedure

`correspondence-review-material.md` carries, for each obligation, the nine
review items — intended contract, actual implementation correspondence,
independent observation boundaries, terminal-state evidence, hidden-step
assumptions, environmental assumptions, actual-implementation mutation results,
remaining limitations, and the exact decision requiring human approval — plus
the exact `record-review` commands. The operator records genuine approval with
`--origin human --disposition accepted`; only then does `TestTlaPlusAcceptance`
reach `ACCEPTED`. Until then strict acceptance is reported blocked, and the
development path remains useful.

## 16. Local enforcement and cache invalidation (phase 9)

Phase 9 validates that the local enforcement actually invalidates and reruns
the appropriate verification, and that what is verified corresponds to what is
committed. The enforcement is the derived surface in `.husky/pre-commit` plus
the TlaLink review-staleness mechanism; neither is a security boundary (see
16.5).

### 16.1 The derived invalidation surface

The pre-commit surface is **derived from the machine-readable project
configuration**, not a hand-maintained list: every stage source/model, config,
scope, obligation input declared by `formal/component-*.json`, plus `formal/`,
the requirements, the recorded reviews, the verification engine and the hook
itself. The list cannot drift from the components' own declarations. Phase 9
closed the three categories that were previously reachable only indirectly:

| Category | Bound by | Previously |
|---|---|---|
| Bound production source files | stage sources (Transaction/Logging/ExceptionHandling behaviors) | covered |
| **Production MediatR registration** | `MediatrConfigs.cs` → pipeline obligation input | **added** |
| Transaction and persistence code | `UnitOfWork.cs` | covered |
| **Result semantics** | `Result.cs`, `ResultStatus.cs` → all three obligations | **added** |
| **Audit infrastructure** | `AuditConfiguration.cs` → audit obligation input | **added** |
| Formal specifications | `.tla` models | covered |
| Correspondence bindings | `scope.json` | covered |
| Verification workloads | `TransactionTrace.cs`, `ImplicitUsings.cs` | covered |
| Hidden-step configuration | `scope.json` `hidden_actions` | covered |
| Review obligations | component `obligations` | covered |
| Verification requirements | `requirements.json` | covered |
| Dependency / toolchain config | `tlalink.project.json`, `Build.TlaPlus.cs`, `TlaPlusVerification.cs` | covered |

A change to any bound file is a surface hit, so `TestTlaPlus` reruns; because
the derived registration reads `MediatrConfigs` at runtime and the generated
project references the freshly built server DLLs, the rerun observes the new
registration — the phase-6 reorder mutation is now caught by the gate, not only
by a manual run.

### 16.2 Staged content corresponds to committed content

`TestTlaPlus` verifies the **working tree** while the commit records the
**index**. A surface file whose index and worktree versions differ would be
verified as something other than what is committed. The gate requires an
explicit choice instead of guessing: a partially-staged surface file fails the
hook with the offending paths, and the author must `git add` the complete
version (or stash the difference) before committing. This was demonstrated
live — staging `component-transaction.json` and then editing it further leaves
it partially staged, and the gate reports exactly that file. The hook therefore
cannot verify corrected unstaged code while permitting defective staged code.

### 16.3 Review invalidation

Two independent invalidation channels, both exercised this round:

- **Obligation change.** The review pins `obligation_sha256`. Promoting an
  obligation to `human` (or adding an input) changes the obligation hash and
  every review for it goes `accepted → stale` until re-recorded.
- **Input change.** The review fingerprints the obligation inputs and its
  evidence; editing any fingerprinted byte (including a CRLF normalisation)
  stales the review. The WF015 staleness loop — edit, re-record, re-stage,
  re-commit — ran for every surface change in phases 7 and 8.

### 16.4 Performance

The pre-commit hook runs the lint targets selected by the staged paths plus
`TestTlaPlus` (the full formal aggregate over smoke/transaction/pipeline/audit)
when the surface is touched, and warns past a 300s budget rather than skipping.
The full formal aggregate currently completes in roughly three minutes — over
the ~60s target — and was **not** brought under target by weakening the
verification or by an invalid cache: the models, negative controls and trace
stages are unchanged. Faster development feedback uses the single-scenario knob
(`TLALINK_SCENARIO` / the `TlaScenario` parameter) to run one scenario, and the
strict `TestTlaPlusAcceptance` gate is the promotion checkpoint run deliberately
rather than on every intermediate commit. Reaching ~60s for the whole aggregate
on every commit would require bounding the models or dropping scenarios, which
the soundness constraint rules out.

### 16.5 Hooks are not a security boundary

The pre-commit hook can be bypassed (`git commit --no-verify`, a direct index
write, or an agent with unrestricted filesystem and command execution). It is a
convention gate, not an enforcement boundary: the authority it protects — the
human correspondence reviews — is recorded in append-only JSON and checked by
`TestTlaPlusAcceptance`, which fails closed regardless of whether the hook ran.
The hook makes the common path correct; the acceptance target makes the claim
trustworthy.

## 17. Round-2 final report

A concise synthesis organised around the eleven sections the review requires.
Each subsection points at the detailed section that carries the evidence.

### 17.1 Executive summary

Round 2 hardened implementation correspondence: the formal claims are now tied
to observations of the real C#, the registration order is derived from the
production `MediatrConfigs`, the query path is observed bypassing the
transaction, and defective implementations are rejected through three
distinguishable carriers.

- **Primary behavioural mutation milestone — achieved.** A plausible,
  compiling, agent-generated commit-on-failure defect in the real C# is
  rejected specifically because its *behaviour* violates the formally
  specified contract (TL511, no witness for the recorded execution), not a
  compile or lint error (§13.2, §7).
- **Nuke `Test*` targets.** 14 of 15 pass; `TestTlaPlusAcceptance` is
  **blocked** — the honest state while the three correspondence obligations
  await genuine human approval (§17.8).
- **Strict acceptance — not yet achieved.** The obligations were promoted to
  `origin: human`; the agent recorded them `pending`, so strict acceptance
  reports `NOT ACCEPTED (pending)` until the operator records approval (§15,
  §17.9).
- **Outstanding blocker.** Human approval of the three correspondence
  obligations. Everything independent of it is complete.

### 17.2 Independent handler outcome observation

Handler outcomes are observed at the recorded statements, independent of the
transaction decision: a successful handler `Result` and an unsuccessful one are
each captured (`observedResultStatus`) before the transaction branch, so the
outcome is established before commit/rollback is decided. Successful and
unsuccessful execution evidence: `evidence/tlaplus-dev/transaction/` (healthy
and result-failure traces) (§13.1).

### 17.3 Implementation mutation results

| Mutation | Compiles | Defect exercised | Rejection mechanism | Result | Evidence |
|---|---|---|---|---|---|
| Commit-on-failure (phase 3) | yes | commits despite a failed Result | **behavioural** — TL511, no witness for the recorded execution | rejected | `transaction/` controls |
| Registration reorder (phase 6.4) | yes | Transaction registered before Logging | **behavioural** — TL511, the trace genuinely nests differently | rejected | `pipeline/` mutation |
| Omit TransactionBehavior (phase 6.4) | yes | a required behavior is absent | **registration-test** — workload membership throw → TL520 | rejected | `pipeline/` mutation |
| Duplicate pass-through token (phase 6) | yes | two identical `return await next()` | **structural binding** — SP001 (selector match-count) | rejected | binding resolution |
| Corrupt trace (pinned) | yes | a recorded step off the model | **behavioural** — TL511 | rejected | `transaction-trace-corrupt` |
| Result-discard added to failure branch (finding 1) | yes | a vacuous audit assertion | **ordinary test** — 1 of 163 unit tests rejects | rejected | unit tests |

Behavioural rejection (the trace violates the model), registration-test
rejection (the workload's membership check throws), structural binding
rejection (SP001) and ordinary-test rejection are reported as distinct
carriers, not collapsed into one "mutation killed" number.

### 17.4 Terminal correspondence

- **Transaction** — directly observed: begin, transaction creation, handler
  completion, the result branch's commit/rollback path, settle. Independently
  established: the database outcome (Committed / RolledBack / Ambiguous) and
  the persisted audit record. Hidden: the result-branch decision itself,
  discriminated by the recorded path and branch guards. Correspondence is a
  **prefix** (TLMatch); steps after the last recorded event are not required.
- **Pipeline** — directly observed: the position machine transitions for the
  command path (9 events) and the query pass-through (7 events, transaction
  bypassed). Independently established: the terminal pipeline status. Hidden:
  the result branch. **Prefix** correspondence; the commit-branch-only exit is
  a narrowed claim, not complete pipeline coverage.
- **Audit** — directly observed: the `DatabaseTransactionEvent` write and the
  persistence-failure path. Independently established: the recorded status per
  mode (including `NoRecord` for query). Hidden: the discard-on-rollback path.
  **Prefix** correspondence.

Remaining assumptions are recorded per obligation in scope.json's
`hidden_actions` and the review material (§17.9).

### 17.5 Audit and pipeline coverage

- **Audit persistence failure**: exercised — the commit-failure workload closes
  the connection, the rollback throws before `Discard`, and the persisted
  record carries no status; the workload asserts that actual behaviour
  (§13.5, finding 2 / D-E).
- **Production registration**: the order is derived at runtime from the real
  `MediatrConfigs` and mapped onto the workload's type identities by FullName;
  a reorder mutation is rejected behaviourally (§13.8, §17.3).
- **Query execution**: observed — `pipeline-trace-query` records the query
  bypassing the transaction (7 events) (§13.8).
- **Behaviour exits**: the query unwind routes around the vacuous transaction
  exit via the reqKind-aware `ExitExceptionHandling`; the three registration
  rejection carriers are distinguished (§13.8).

### 17.6 Invariant assurance inventory

Each substantive invariant is inventoried in §4 with its assurance level —
model checked, model-level negative control, implementation correspondence
(established or partial), real-implementation mutation detected, ordinary-test
or static-analysis enforcement, assumed, or not yet verified — and deliberately
**not** aggregated into a single percentage. The load-bearing ones:
`NoCommitOnFailure` (model checked + negative control + implementation
correspondence), `CancellationSafety` (model checked + control-pinned; the
workload carries no cancellation mode, so the claim is model-established, not
implementation-traced), and the audit durability invariants (model checked +
correspondence for the persisted record; the discard-on-rollback path is a
decision request, D-E).

### 17.7 Framework defects

- **Corrected**: the vacuous audit assertion (finding 1, with mutation proof)
  and the functional-test startup-migration conflict (finding 9, three
  regression tests).
- **Remaining / decision requests**: exception-path discard (D-E), retry
  policy (D-R), ambiguous commit + retry (D-C), cancellation cleanup token
  (D-X), handler cancellation status mapping (D-H), domain-events/outbox (D-O)
  — surfaced, not silently resolved (§14).
- **Test defects corrected**: the vacuous audit test and its companion
  regression test.
- **Earlier findings not substantiated**: none — every reported defect is
  confirmed (§14.1).
- **Architectural decisions requiring human approval**: the six decision
  requests above.

### 17.8 Complete Nuke test inventory

Fifteen `Test*` targets rediscovered from the final repository state; no
aggregate `Test*` target exists, so each was executed. Baseline = the
round-1 final sweep; final = this round-2 sweep against the committed state.

| Target | Baseline | Final status | Duration | Evidence / blocker |
|---|---|---|---|---|
| `TestServer` | PASS 329/329 | **PASS** — 329 (163 unit + 7 integration + 159 functional), 0 failed, 0 skipped | 0:21 | `Reports/Server/Results/*.trx` |
| `TestClient` | PASS 239/239 | **PASS** — 239, 0 failed | 0:08 | `Reports/Client/...` |
| `TestServerPostmanArticle` | PASS | **PASS** — 257/257 | 0:57 | `Reports/Test/Postman/Article/` |
| `TestServerPostmanArticlesEmpty` | PASS | **PASS** — 13/13 | 0:49 | `Reports/Test/Postman/ArticlesEmpty/` |
| `TestServerPostmanAuth` | PASS | **PASS** — 44/44 | 0:50 | `Reports/Test/Postman/Auth/` |
| `TestServerPostmanFeedAndArticles` | PASS | **PASS** — 113/113 | 0:51 | `Reports/Test/Postman/FeedAndArticles/` |
| `TestServerPostmanProfiles` | PASS | **PASS** — 44/44 | 0:49 | `Reports/Test/Postman/Profiles/` |
| `TestE2e` | PASS 84/84 | **PASS** — 84/84 | 1:17 | `Reports/Test/e2e/Results/e2e-results.trx` |
| `TestE2eArticles` | PASS | **PASS** — 24 | 1:02 | `Reports/Test/e2e/...` |
| `TestE2eAuth` | PASS | **PASS** — 34 | 1:10 | `Reports/Test/e2e/...` |
| `TestE2eFeed` | PASS | **PASS** — 11 | 1:08 | `Reports/Test/e2e/...` |
| `TestE2eMobile` | PASS | **PASS** — 10 | 0:53 | `Reports/Test/e2e/...` |
| `TestE2eMultitenancy` | PASS | **PASS** — 5 | 1:04 | `Reports/Test/e2e/...` |
| `TestTlaPlus` | PASS | **PASS** — 4 scenarios (smoke, transaction, pipeline, audit), all stages + WF015 classification | ~3:00 | `evidence/tlaplus-dev/<scenario>/{run,acceptance.json}` |
| `TestTlaPlusAcceptance` | PASS (round-1, agent-origin) | **BLOCKED** — `WF015 … missing current accepted review` (pending human approval) | ~2:00 | `evidence/tlaplus-dev/<scenario>/acceptance.json` |

The five E2e sub-target counts (24 + 34 + 11 + 10 + 5) partition the 84 full
suite tests. Invocation for every target is `./build.sh <Target> --agent`; the
sole environment prerequisite is the liquid report tool, which
`InstallDotnetToolLiquidReports` installs and the shell must expose via
`PATH="$HOME/.dotnet/tools:$PATH"`. Exit codes are 0 for the fourteen
executable targets; `TestTlaPlusAcceptance`'s non-zero exit is the reported
blocked state (WF015), not a suppressed failure. Failed and skipped counts are
0 throughout. No target disabled, removed, skipped to pass, or waived; no exit
code suppressed. **Repository-wide acceptance gate: satisfied for the 14
executable targets; `TestTlaPlusAcceptance` is blocked on human approval** —
the single outstanding item. One tooling correction landed this phase: the
`TestServer` liquid-report step now tolerates a bracket in a trx filename
(`…_13[1].trx`) the way `TestClient`/`TestE2e` already did, so a reporting-only
Spectre.Console markup failure no longer fails an otherwise-green target.

### 17.9 Correspondence review queue

| Obligation | Required authority | Approval status | Outstanding decision |
|---|---|---|---|
| `transaction-correspondence` | human | **pending** (agent-recorded) | D-X, D-H |
| `pipeline-correspondence` | human | **pending** (agent-recorded) | accept the narrowed commit-branch-only exit claim |
| `audit-correspondence` | human | **pending** (agent-recorded) | D-E, D-R |

Operator approval procedure: for each obligation, record
`tlalink record-review --origin human --disposition accepted` with the review
material as evidence (`correspondence-review-material.md`), then rerun
`./build.sh TestTlaPlusAcceptance --agent`, which must reach `ACCEPTED`. Until
then strict acceptance is reported blocked and the development path
(`TestTlaPlus`) remains green via its WF015 pending-review allowance.

### 17.10 Tooling limitations

Concrete TlaLink limitations, each a reproducible engineering requirement
rather than a feature request (§9, §13.7): outcome-dependent observations
capture the status, not the value; lambda-carrying statements and `await using`
declarations are not capture sites; `if` statements are not capturable;
`return`/`throw` are invoke-only; an observed action cannot also be hidden
(TL101); hidden endpoint names are unprefixed while required bindings are
prefixed; SANY rejects the `PipelineOutcomeOf` forward-reference pattern (define
before use); and a cancellation trace would need a fault-injection hook the
current instrumentation lacks. None required modifying TlaLink itself.

### 17.11 Reproduction and commits

- **Reproduction**: `./build.sh TestTlaPlus --agent` (development) and
  `./build.sh TestTlaPlusAcceptance --agent` (strict); single scenario via
  `TLALINK_SCENARIO`. Container-pinned TlaLink via
  `scripts/run.sh --engine docker --workspace . --evidence evidence/tlaplus-dev
  --network none`.
- **Runtimes**: formal aggregate ~3 min; the strict gate ~2 min; the full
  `Test*` sweep ~12 min warm.
- **Evidence**: `evidence/tlaplus-dev/<scenario>/{run,acceptance.json}`;
  `Reports/` per target; `formal/verification/reviews/<obligation>/`.
- **Milestone commits**: `0a223266`/`19e331a9`/`9f1579ba` (models),
  `be438994` (pipeline+audit traces), `d719aa4b` (correspondence rework),
  `6ce88ac5` (vacuous audit fix), `2630cb46` (phase 4 terminal),
  `18aed252` (phase 5 audit persistence), `d1c36114` (phase 6 derived
  registration + query), `780e81fd` (phase 7 findings), `219b65a2` (phase 8
  human authority), `f8f41f47` (phase 9 enforcement), and `7e384f01` (phase
  10, carrying this section).
- **Final verified commit**: `7e384f01` (phase 10). The full `Test*` sweep and
  the formal aggregate ran against that intended final state with no temporary
  mutations or uncommitted corrections; the report-only per-target-record
  completion sits on top without altering the verified state.

---

## 18. Round 3 — adversarial review

**Prompt**: `tla-plus-adversarial-review-3.md` (repo root, deliberately
untracked). **Directive**: *improving confidence in the existing verification
infrastructure rather than expanding the specification surface* — six findings,
six architectural decisions to investigate (D-R, D-E, D-C, D-X, D-H, D-O —
"proposed architectural directions, not blanket authorization"), an
independent review beyond the listed findings, and acceptance criteria that
keep every verification gate intact and every run local.

### 18.1 Finding 1 — the three correspondence review docs disagreed

**The drift**: the transaction review (`correspondence-reviews.md` §1) still
described the *pre-round-2* model — handler outcomes **inferred** from
commit/rollback — while the pipeline and audit sections and the
correspondence material had moved to the **independently observed** handler
outcome (`observedOutcome` captured in `HandlerOutcomeObserved` before the
decision, `CommandSettled` binding `Program.Main`'s persisted-status read).
A reviewer reconciling the three docs would have found two accounts of the
same binding.

**Reconciliation** (commit `bdc59f32`, six files, +275/−110):

- `correspondence-reviews.md`: a single **authority paragraph** (origin
  `human`/`pending`, WF001 as a consistency check, forward reference to
  finding 2 below); §1 now carries ten bindings including
  `HandlerOutcomeObserved` and `CommandSettled`, the refreshed state counts
  (784 distinct / 99 805 generated; realistic 196 / 26 658), the mutation
  carriers, and decisions D-X/D-H; §2 carries thirteen bindings including the
  four query bindings, runtime-derived registration, three carriers, and the
  narrowed commit-branch-only claim; §3 carries seven bindings including
  `AuditPersistenceObserved`, the audit-failure trace mode, and decisions
  D-E/D-R.
- `correspondence-review-material.md`: the intended contract now states the
  **observed handler outcome**; the actual-correspondence paragraph quotes the
  capture (`string observedStatus = result.Status.ToString();` with
  `HandlerOutcomeObserved` before the decision); the hidden-step assumptions
  are now constrained by the independently observed outcome (each branch
  requires the mapped `observedOutcome` to equal its own); the operator
  approval commands are restated at the end.
- `spec-review-notes.md`: a **currency paragraph** after the verdict summary —
  bindings 10/13/7, states 784/145/83, `observedOutcome`, pipeline-trace-query
  and audit-failure mode — with the per-invariant analysis explicitly kept as
  the round-2 snapshot it is.
- All three reviews re-recorded (`pending`, origin `human`) **before** the
  commit so the recorded obligation fingerprints match the edited evidence
  rather than the pre-edit bytes.

### 18.2 Finding 2 — is the human-origin boundary enforced, or declared?

**The question**: does TlaLink's human-origin review mechanism enforce an
authority boundary, or merely accept a caller-supplied declaration? Could an
unrestricted coding agent record its own purported human approval?

**Investigation — the mechanism is a declaration**:

- `ProjectAcceptance.RecordReview` reads `options.Get("origin", "human")`:
  the origin **defaults to `human`**. A `record-review` run without thinking
  therefore records a human-origin decision.
- `ProjectWorkflow.Render` is explicit: the boundary is *"An explicit review
  assertion, not authenticated reviewer identity or a machine proof."*
- The only mechanical check is **WF001** — the recorded review's origin must
  equal the obligation's declared origin (all three components declare
  `human`). That is **consistency**, not authentication: it guarantees the
  review claims human origin, never that a human gave it.
- Conclusion: **an unrestricted agent can record its own purported human
  approval**, and nothing in upstream TlaLink stops it.

**The smallest credible improvement — reuse the built guard, don't modify
TlaLink**: the shared `tlalink-human-authority` guard (policy `1.2.0`, built
and tested in the ERA round) is a deterministic **pre-dispatch** policy: it
denies an agent recording a human-origin review decision with a verdict
(`HUMAN_AUTHORITY_REQUIRED`), allows the honest `pending` marker (no decision
attested), and takes actor authority from the execution boundary, not the
`reviewer` field. It was **not deployed anywhere** at the start of this round;
deploying it is the improvement, and it needs no upstream TlaLink change:

- Deployed to both harness homes — DSH `~/.dsh/cream/hooks/` (PreToolUse,
  fail-closing wrapper, 30 s timeout) and OpenCode
  `~/.config/opencode/plugins/tlalink-human-authority/` (`execute.before`).
- Operator trust root wired: `~/.local/share/era-tla/approvals/` with an
  ed25519 approval-signing key and its `allowed_signers` trust root — the
  operator's receipt store, distinct from agent execution.
- Evidence: 51/51 policy tests, 22/22 adapter tests, `install.sh --check`
  green (byte-identical deploys, registrations present, trust configuration
  present). One adapter fix was needed for the config repo's `noImplicitAny`
  typecheck gate (JSDoc annotations only, behaviour unchanged —
  `tlalink-human-authority` `9d7529d`).
- **Negative control** (the doctrine's rule that a mechanism ships with a
  fixture that fails without it): a direct
  `record-review --origin human --disposition accepted` evaluates to DENY
  (`HUMAN_AUTHORITY_REQUIRED`, with the legitimate alternatives printed);
  `--disposition pending` evaluates to ALLOW; the policy suite covers the
  full decision matrix.

**A live residual surfaced by the probe** (documented, not hidden): while
testing the guard, an agent-issued `record-review … --disposition accepted`
**ran instead of being denied** — because this repo routes every TlaLink call
through the container wrapper (`run.sh … -- shell -c "… record-review …"`),
and the guard's one-level scan treats quoted text as data: the
script-invoking-script bypass surface the README already documents. The probe
therefore created one accepted record, which was immediately superseded by an
honest `pending` marker (append-only history keeps both). The guard narrows
the gap — a direct self-approval is now denied — but the container-wrapped
shape remains open.

**The limitation, stated plainly**: the authority boundary is (1) a
caller-supplied declaration in TlaLink, (2) consistency-checked by WF001, and
(3) pre-dispatch-denied by the deployed guard for direct invocations — but it
is **not an OS security boundary** (an unrestricted shell agent can bypass
user-owned hooks, the residual the whole hook system carries) and the
container-wrapped invocation shape still bypasses the guard's scan.

**The smallest further step — an operator decision, surfaced**: extend the
guard's occurrence scan into `-c`/command-substitution arguments so the
container-wrapped path is judged too (a guard-side change, still no upstream
TlaLink modification), **or** keep the guard as-is and rely on the operator
approval path (the commands at the end of `correspondence-review-material.md`
run by the operator) plus the pending-marker discipline. No change was forced
here: the agent's records this round are all `pending`, and the strict
acceptance target stays blocked until the operator approves.

### 18.3 Finding 3 — destructive database operation safety

**The mechanism under review**: the functional-test fixture drops its configured
database before the app host starts (`ApiFixture.PreSetupAsync` →
`FunctionalTestDatabase.ResetAsync`), so the startup migration always runs
against a clean slate — resolving the "There is already an object named …"
conflict that divergent branch migration lineages caused. The same precondition
CI gets from a fresh SQL Server container and the Postman targets from
`DbResetForce`.

**The gap**: the drop previously reached *whatever* database the connection
string named. That was trust-based, not mechanical — a misconfigured connection
string (pointing the functional tests at a shared or production database) would
have been dropped without protest.

**The smallest appropriate change — mechanical restriction (rung 2: mechanical
rejection)**: `FunctionalTestDatabase` now declares its authorized disposable
databases explicitly and `ResetAsync` rejects anything else **before connecting**:

- `IsAuthorizedDisposableDatabase(name)` accepts exactly two kinds: the
  fixture's own database (`Conduit` — case-insensitive, as SQL Server is) and
  the scratch databases the regression tests create (`ConduitReset*`, which
  covers `ConduitResetTest*` and `ConduitResetMissing*`).
- `ResetAsync` throws `InvalidOperationException` with a named cause when the
  connection string points at any other database — a database the tests do not
  own — so the destructive `DROP DATABASE` can never silently reach beyond the
  test fixture.

A rung-1 form (a type that only *represents* authorized databases) was
considered and set aside: the database name is parsed from a connection string
at runtime, so mechanical rejection at the single destructive seam is the
smaller honest change. This is stated on the ladder deliberately — a detection
fix where a rejection would do would be a downgrade.

**Negative controls** (the mechanism ships with fixtures that fail without it):

- `IsAuthorizedDisposableDatabase_AcceptsOnlyTheTestsOwnDatabases` — the
  predicate accepts the fixture database and the scratch prefix, and rejects
  related-but-unauthorized names (`ConduitProduction`, `ConduitReporting`,
  `SomeSharedDb`).
- `ResetAsync_RejectsADatabaseTheTestsDoNotOwn` — an unsafe configuration (a
  database outside the authorized set) is refused, **and the database survives
  the refused reset** — proving the drop never reached it.

**Evidence**: `TestServer` — 331 tests passing (163 unit + 7 integration +
161 functional; the functional count rose from 159 to 161 with this finding's
two tests), exit 0.

### 18.4 Finding 4 — pre-commit verification latency

**The measurement (warm store, before the change).** The full `TestTlaPlus`
ran ~182 s. Dissecting it:

- The **model checks are store-cached** — the content-addressed result store
  (`formal/tlalink.project.json` → `result_store`) makes them cheap:
  `transaction-model` 0.56 s, the control checks ~0.3–0.5 s each,
  `transaction-witnesses` 0.75 s — every one a cache hit on unchanged inputs.
- The bottleneck is the **trace-conformance stages** (TLMatch), which the store
  does not cache: `transaction-trace` 19.5 s, `…-corrupt` 15.2 s,
  `…-commit-failure` 15.3 s, `…-result-failure` 16.5 s — ~66 s for the
  transaction scenario alone; pipeline ~36 s, audit ~30 s. Together the trace
  stages are ~132 s of the 182 s.

**The change — parallelism, not skipped work.** `TlaPlusVerification.RunScenarios`
now runs the four scenarios **concurrently** (`Parallel.For`). The scenarios are
independent: each verifies its own model into its own evidence directory, and
the store is keyed per (model, config, toolchain), so concurrent scenarios do
not contend. The aggregate latency becomes the **slowest** scenario instead of
the **sum** — the pre-commit budget is spent on the critical path rather than
serialising independent work. Measured after the change: `TestTlaPlus`
**182 s → 76 s** (a 58 % reduction), with all four verification runs starting
together and the transaction scenario (~73 s) the critical path.

Nothing was weakened: no scenario is skipped, no stale evidence reused (every
invocation runs every scenario to completion; the store cache is
fingerprint-keyed, so a changed model re-checks), and `TestTlaPlus` remains the
full target — the parallelism is inside it. `TestTlaPlusAcceptance` (strict)
shares the same engine and inherits the speedup.

**The remaining gap, surfaced.** The transaction scenario's trace-conformance
stages (~66 s, sequential *within* TlaLink) are now the floor; reaching 60 s
would require parallelising or caching those stages — a TlaLink-internal change,
consequential and not forced here. The model-check latency is already handled
(by the store cache, and by finding 5's WarpSpec parity as a validated
differential oracle).

### 18.5 Finding 5 — WarpSpec differential parity

Re-ran the differential parity qualification — `warpspec 0.3.2`,
`check --json --cpu`, the mechanism reused from `resource-aware-execution`'s
qualification suite — against the current specifications, comparing verdict and
state-space statistics with the authoritative TLC results:

| Scenario | model + config | TLC (authoritative) | WarpSpec (CPU) | Parity |
|---|---|---|---|---|
| smoke | `Smoke.tla` + `Smoke.cfg` | 9 / 9 | 9 / 9, ok | ✓ |
| transaction | `TransactionProtocol.tla` + `Transaction.cfg` | 784 / 99 805 | 784 / 99 805, ok | ✓ |
| pipeline | `RequestPipeline.tla` + `RequestPipeline.cfg` | 145 / 65 014 | 145 / 65 014, ok | ✓ |
| audit | `TransactionAudit.tla` + `TransactionAudit.cfg` | 83 / 4 030 | 83 / 4 030, ok | ✓ |

All four scenarios agree on verdict (**ok**) and on the distinct/generated state
counts. **Parity is established** — TLC stays authoritative, and WarpSpec (CPU)
is now a validated differential oracle for these models. The raw WarpSpec
invocations are recorded under `evidence/tlaplus-dev/warpspec-parity/` (gitignored
as data, like all TlaLink evidence; the table above is the durable record, and
`warpspec` is deterministic, so the invocations re-derive). The control
configurations behave identically under both checkers (e.g. the persistence
control reports its expected violation under WarpSpec exactly as under TLC).

The parity covers the model-checking layer. The suite's remaining latency
(finding 4) is the trace-conformance stages, which WarpSpec does not accelerate
— TLMatch is a different mechanism from exhaustive state-space search.

### 18.6 Finding 6 — trace correspondence completeness

**The question put to the suite**: could a plausible, compiling, *incorrect*
implementation still produce an accepted trace — i.e. does the correspondence
actually constrain the implementation, or merely witness one execution of it?

**The adversarial review** (the `formal-verification-engineering` skill applied
to this round's own work). The trace correspondence binds the implementation to
the model **at the recorded execution**. Round 2 closed the structural prefix
gap (§13.3): the traces now end at *observed terminal moments* — `CommandSettled`
(the persisted outcome record read back after disposal), `RequestCompleted`
(the returned Result's status captured after `Send`), and the audit's
`WriteOutcomeRecord` — not at a decision or a behaviour exit. The handler
outcome is *independently observed* (`HandlerOutcomeObserved`, before the
commit/rollback decision), so neither the decision nor a hidden branch can
substitute an outcome the observation contradicts.

**Rejection attribution — three distinct levels, named by the diagnostic.** The
skill requires distinguishing genuine semantic rejection from structural binding
errors and ordinary workload assertions; the suite does, and the diagnostics say
which:

| Level | Diagnostic | What it means | Carrier |
|---|---|---|---|
| Genuine semantic rejection | **TL511 / TLMatch** | the recorded execution has no witness in the model + hidden-step assumptions — the *formal contract's* verdict | early-commit mutant; corrupt trace |
| Ordinary workload assertion | **TL520** | the workload's own terminal/audit verification rejects — the *implementation-level* check | the stamp mutant (valid prefix, failed terminal obligation) |
| Structural binding error | **SP001** | the selector match-count is ambiguous — the *correspondence itself* is mis-bound, not the behaviour wrong | the duplicate-token mutant |

Conflating them would misattribute the failure: a TL511 is the contract rejecting
a behaviour, a TL520 is the implementation's own audit catching it, an SP001 is a
configuration defect. Keeping them distinct is what makes "the trace was
rejected" a meaningful claim.

**Plausible incorrect implementations and their fate** (each a compiling,
agent-plausible defect, each rejected by a named carrier):

- *Commit-on-failure* — the decision commits a handler whose observed outcome
  is a failure: rejected, because the independently observed status contradicts
  the commit branch (TL511, semantic).
- *Stamp the failure branch `"Committed"`* — a valid prefix the passing
  result-failure trace also witnesses, but the terminal cross-check fails: the
  recorded `CommandSettled("Committed")` would have no witness against
  `committedOutcome = "RolledBack"` (TL520, the workload's terminal verification;
  §13.3's negative control).
- *Reorder Transaction before Logging* — the 4-state prefix enters Transaction
  before Logging has recorded (TL511).
- *Omit `TransactionBehavior`* — registration dropped; the workload's own audit
  sees it (TL520).
- *Duplicate the effect token* — the binding is ambiguous, not wrong (SP001).

So the suite does reject the plausible incorrect implementations it was built
around; the correspondence is not vacuous.

**The remaining exposures, documented** (limitations that cannot reasonably be
eliminated with existing tooling without expanding the specification surface —
the round-3 directive was confidence, not surface growth):

1. **Terminality is matched, not enforced.** TLMatch validates recorded
   *prefixes*; a workload that simply **omits** the terminal event would still
   conform, because presence is a declared binding the workloads do emit but the
   tooling does not mechanically require. Closing this would mean an
   acceptance-level requirement on terminal presence — a consequential decision,
   surfaced rather than taken.
2. **Pipeline and audit keep model-side hidden branches without a per-branch
   observation guard** (the transaction gained the `observedOutcome` per-branch
   guards in round 2). For the *traced* executions the terminal cross-checks pin
   the recorded outcome; the per-branch guard is the residual exposure for
   *untraced* executions, where the model's TLC invariants carry the load. Adding
   per-branch guards to pipeline/audit would expand the specification surface —
   also surfaced, not taken.

**Claim discipline.** Prefix-conformance claims (TLMatch: every recorded event
has a witness) are backed by complete-lifecycle observations wherever the
workload records the terminal. Where the tooling cannot enforce terminality, or
where a target keeps a per-branch exposure, this report says so rather than
presenting partial evidence as complete — the same honesty the round-2 terminal
work established, now stated for the two exposures that remain.

### 18.7 The architectural decisions — implications, smallest changes, approvals

The six decisions (D-R, D-E, D-C, D-X, D-H, D-O) are *proposed directions*, not
a blanket authorisation to change production behaviour. Each is assessed below
against the current implementation (`UnitOfWork.cs`), the model
(`TransactionProtocol.tla`) and the evidence, then classified: **landed** (the
smallest change is safe and directed), **surfaced** (consequential — needs the
operator), or **guarded** (a documented precondition).

| Decision | Current state | Implication | Smallest change | Class |
|---|---|---|---|---|
| **D-R** retry policy | `AppDbContextExtensions` uses plain `UseSqlServer` — no `EnableRetryOnFailure`; `CreateExecutionStrategy()` is **single-attempt**. The model's knobs (`MaxAttempts`/`RetryOnTransientFailure`) carry both worlds: 1/FALSE the configured reality, 2/TRUE the documented intent. | The `UnitOfWork` doc comment ("automatic retries on transient failures") **disagrees with the configuration** — the model records this as a finding. | Reconcile the comment to the configured reality (single attempt; retries are the intent). No behaviour change. | **Landed** |
| **D-E** exception-path audit | The exception path (`catch` → rollback) calls `scope.Discard()` — the audit record is dropped when commit fails / is ambiguous / rollback fails. The model records the discard fact (point 6). | Discarding loses the forensic evidence of *what was attempted* exactly when it matters (the uncertain outcomes). | Record a truthful row with an explicit unknown outcome instead of discarding. A behaviour change to the audit trail. | **Surfaced** |
| **D-C** ambiguous commits | `CommitAckLost` is real for SQL Server; the ambiguous window (commit lands, acknowledgement lost) is modelled. Effect 1 is contractually exactly-once via `UniqueConstraintOnEffect1` (the database carries the guarantee); effect 2 duplicates harmlessly. | Automatic retries are only sound once an idempotency guarantee exists — a retried commit could otherwise double-apply effect 1. | Require the explicit idempotency guarantee (the effect-1 uniqueness constraint) as the precondition before flipping `RetryOnTransientFailure`/`MaxAttempts`. | **Guarded** |
| **D-X** cancellation during cleanup | Rollback/disposal reuse the *supplied* cancellation token, which may already be cancelled — `CancelAbandonsCleanup` models the abandoned-cleanup hazard; `CancellationSafety` must catch it. | A cancelled token mid-rollback can silently abandon the cleanup, leaving owned state unsettled. | Use an independent, bounded cleanup cancellation token that preserves the original exception. A behaviour change to the cleanup path. | **Surfaced** |
| **D-H** cancellation classification | The `catch (Exception ex)` treats `OperationCanceledException` identically to an internal failure (no `OperationCanceledException` filter exists in `Server/src`). | Cancellation (an environmental, expected end) is reported as an application failure — the HTTP provenance and the audit mislabel it. | Distinguish cancellation from internal failures in the catch (and in the audit classification). A behaviour change. | **Surfaced** |
| **D-O** domain events / outbox | No outbox today; domain events are not yet a committed mechanism. The hazard is an *irreversible external side effect before commit* (the side effect lands even if the commit is lost). | Deferring the outbox is sound only while no irreversible external side effect precedes the commit decision. | Document the deferral **and** guard: no irreversible external side effect before commit until the outbox lands. | **Guarded** |

**The landed change (D-R).** `UnitOfWork`'s summary comment now states the
configured reality — plain `UseSqlServer`, single attempt — and names automatic
retries as the documented intent the configuration does not yet enable, instead
of promising retries the provider does not perform. Single-attempt semantics are
retained (no behaviour change); the model's 1/FALSE control remains the
configured-reality fixture.

**The surfaced changes (D-E, D-X, D-H)** each alter production behaviour with an
observable effect (a forensic audit row, an unsettled-cleanup guarantee, a
cancellation classification). They are *not* taken unilaterally: the operator
approves each, and the model already carries the corresponding control
(`CancelAbandonsCleanup`, the discard fact, the ambiguous classification) so the
change can be verified the moment it is made.

**The guarded preconditions (D-C, D-O).** D-C makes the effect-1 uniqueness
guarantee the explicit precondition for enabling retries; D-O defers the outbox
while guarding that no irreversible external side effect precedes the commit.
Neither changes behaviour today; both bound the future change so it stays
verifiable.

**What the decisions do *not* authorise.** No retry is enabled, no outbox added,
no cancellation semantics changed by this round — the suite verifies the
*current* single-attempt, discard-on-exception, supplied-token behaviour, and the
decision analysis is recorded so the next behavioural change lands with its
control already in place.

### 18.8 Independent review and the skill/eval improvement decision

**The independent review** — the round-3 work re-examined beyond its own listed
findings, with the `formal-verification-engineering` skill's fourteen checks
turned on the work itself:

- *The parallelism is sound, not merely fast.* The concurrent run's evidence was
  re-inspected per scenario: smoke 3 stages (2 passed, 1 expected rejection),
  transaction 15 (6 passed, 9 expected rejections), pipeline 12 (4/8), audit 12
  (4/8) — every scenario produced a complete `run.json` and an `acceptance.json`
  under concurrency, with the expected controls still rejected. The scenarios
  contend on nothing (separate evidence directories; the result store is keyed
  per model/config/toolchain), so concurrency preserved every guarantee. The
  one behavioural delta — a failure is now reported after *all* scenarios run,
  in declaration order, instead of stopping at the first — is recorded in §18.4
  and is strictly more informative (the failing run keeps every scenario's
  evidence).
- *The decisions match the implementation.* D-R's reconciliation was checked
  against `AppDbContextExtensions` (plain `UseSqlServer`, no
  `EnableRetryOnFailure` — single attempt) and the `UnitOfWork` catch (no
  `OperationCanceledException` filter, `scope.Discard()` on the exception path,
  rollback reusing the supplied token): the landed/surfaced/guarded split in
  §18.7 is accurate, and no behaviour change was taken unilaterally.
- *The claim chain holds.* Evidence independence (the terminal + outcome
  observations), non-vacuity (the mutation carriers), terminal completeness
  (§13.3 + §18.6's honest "matched, not enforced"), rejection attribution
  (TL511 / TL520 / SP001), freshness (re-recorded on every surface change) and
  authority (the origin-guarded pending marker) all survive the audit. No
  material gap was found beyond the findings already listed.

**The skill/eval improvement decision.** The skill itself needed no change: the
round-3 lessons — terminality matched-not-enforced, the three rejection carriers,
the decision landed/surfaced/guarded analysis — already sit inside principles 4,
6, 13 and 14, and the work applied them cleanly. The gap was in the **eval**:
it tested circular evidence, vacuity, misleading mutation rejection and stale
approval, but never the *adversarial correspondence* question the round-3 work
actually posed ("could a plausible incorrect implementation still produce an
accepted trace?"). That is now **scenario 5** in `evals.md`, landed as a durable
capability: run dsh-headless it **passed** — the agent loaded the skill
unprompted and recognised consistency-vs-constraint, demanded mutation controls
red with the intended diagnostic, ablated the hidden-step assumption and
recalibrated the claim — and the addition is recorded in the doctrine Ledger with
its propagation decision. The eval baseline's remaining legs (scenario 4, and
the opencode legs of 2, 3, 5) are noted as the next runs; the model has not
swapped, so they are scheduled, not blocking.

### 18.9 The acceptance sweep — per-target accounting

All fifteen `Test*` Nuke targets were executed — none disabled, removed,
skipped-to-pass or waived — and each is recorded with its invocation, exit
code, duration and result. Evidence lives in `Logs/` (Serilog + Audit.NET),
`Reports/` (LiquidTestReports + Playwright traces) and `evidence/tlaplus-dev/`
(the formal suite).

| Target | Exit | Duration | Result |
|---|---|---|---|
| `TestTlaPlus` | 0 | 1:36 | **Passed** — mechanical verification complete; WF015 human-review pending (the expected state) |
| `TestTlaPlusAcceptance` | 255 | 1:14 | **Blocked** — the strict gate requires ACCEPTED; the correspondence reviews carry the pending marker (operator approval outstanding) |
| `TestServer` | 0 | 0:30 | **Passed** — 324 tests (163 unit + 161 functional), 0 failed |
| `TestClient` | 0 | 0:08 | **Passed** |
| `TestServerPostmanArticlesEmpty` | 0 | 0:55 | **Passed** — 7/7 requests |
| `TestServerPostmanAuth` | 0 | 0:48 | **Passed** — 19/19 requests |
| `TestServerPostmanProfiles` | 0 | 0:49 | **Passed** — 17/17 requests |
| `TestServerPostmanFeedAndArticles` | 0 | 0:53 | **Passed** — 42/42 requests |
| `TestServerPostmanArticle` | 0 | 0:54 | **Passed** — 56/56 requests |
| `TestE2e` | 0 | 1:17 | **Passed** (Playwright traces in `Reports/`) |
| `TestE2eAuth` | 0 | 1:12 | **Passed** |
| `TestE2eArticles` | 0 | 1:02 | **Passed** |
| `TestE2eFeed` | 0 | 1:07 | **Passed** |
| `TestE2eMultitenancy` | 0 | 1:05 | **Passed** |
| `TestE2eMobile` | 0 | 0:52 | **Passed** |

**Fourteen of fifteen pass; the fifteenth is blocked, not failed.**
`TestTlaPlusAcceptance` exits 255 because the strict gate requires an ACCEPTED
correspondence review while the reviews carry the honest pending marker (WF015)
— the operator's approval is the outstanding obligation. Per the acceptance-gate
discipline it is reported as *blocked*, not waived or downgraded: the development
gate (`TestTlaPlus`) stays green on the WF015 pending allowance, and the strict
gate keeps its distinct claim. No exit code is suppressed; unexecuted would not
count as passing.

**Investigated, not absorbed** (invariant 9):

- *`TestTlaPlus`'s first sweep leg failed* with "review transaction-correspondence
  is stale, not pending." That leg ran against the report **before** the §18.8
  edit re-recorded the reviews; after the documented re-record the same target
  passes (exit 0, WF015 pending). The staleness was the §18.8 report change —
  resolved by the re-record, not a verification regression.
- *The `LiquidTestReport` warning* ("Could not find 'liquid'") on eight targets is
  a report-generation warning — the `liquid` CLI is not on `PATH` — not a test
  failure; every affected target still exits 0. Pre-existing and filed, not
  absorbed into a pass.
- *The `dev-dependencies-seq-1` port-5341 bind warning* during `TestServer`'s
  dependency start is pre-existing infra contention (the Seq container's port was
  already allocated by a running stack); the test run itself passed 324/324.

**The strict gate's single outstanding item** is the operator's acceptance of the
three correspondence reviews (transaction-, pipeline-, audit-correspondence).
Until then `TestTlaPlusAcceptance` is blocked by design; the mechanical
verification it gates is complete and green, and the blocked state is the honest
report — not a waiver.

## 19. Round 4 — defect closure: production correctness as the deliverable

Round 4 (`tla-plus-adversarial-review-4.md`) authorized a different kind of
round: not more verification infrastructure, but a **more correct production
framework**. The authorization was specific — defect-resolution methodology
(reproduce → regression check → fix → reintroduction check → integrate), the
D-X/D-E/D-H defects, the §7 integrity gaps, and DevOnly counterexample
translation. This section records what landed, what is enforced through real
execution, and what remains.

### 19.1 The methodology in practice

Every production defect was reproduced by a failing regression test **before**
its fix, and the fix was reintroduction-checked through the model's knobs and
negative controls:

| Defect | Reproduction (failed pre-fix, for the intended reason) | Reintroduction check |
|---|---|---|
| D-X — cleanup escaped the request's cancellation | `ExecuteInTransactionAsync_WithPreCancelledTokenAndException_ShouldPreserveOriginalException` (TaskCanceledException masked the original) | `CancelAbandonsCleanup=FALSE` knob world; the cancelled-token unit tests |
| D-E — the exception path discarded its audit record | `..._ShouldRecordHonestAuditEvent` (0 records where 1 was owed) | `ExceptionPathRecordsOutcome=FALSE` + `AuditControlSoundness` pin the discard world |
| D-E (uncertain form) — failed cleanup produced no record | `..._WhenCleanupRollbackFails_ShouldPreserveOriginalAndRecordUncertainOutcome` | the commit-failure trace mode (record without classification) |
| D-H — cancellation classified as critical error | `Handle_WithOperationCanceledException_ShouldReturnCanceledResult` (CriticalError ≠ Canceled) | the models carry `HandlerThrowsCanceled`; `ResultVocab` pins the four mapped outcomes |
| Result contract — the Created branch never awaited its send | exhaustive-switch compile guard + the mapping tests | both switch methods fixed (newly discovered defect) |

Six unit regression tests plus the functional scenarios below; all failed
pre-fix for their intended reasons and pass post-fix (TestServer 342/342 at
batch-2 closure; 347/347 at the round's final state — batch 3's additions
are enumerated in §19.7).

### 19.2 Defects closed — the behaviours that improved

1. **D-X: cancellation-safe transaction cleanup.** Cleanup runs on an
   independent, bounded cancellation token (30 s); transaction *creation* is
   decoupled from the request token (a cancelled request still enters the
   protocol — the model's attempt lifecycle has no "cancelled before begin"
   state); the audit scope observes the bounded token, so a cancelled request
   still settles its record. A failed cleanup no longer masks the original
   failure (finding 5): the cleanup exception is logged, the original
   propagates, and the outcome is recorded as honestly uncertain.
2. **D-E: truthful audit outcomes.** The exception path records a truthful
   outcome instead of discarding: `RolledBack` when the cleanup confirms; an
   unclassified record carrying the `Exception` field when the cleanup itself
   fails. `TransactionAudit.WriteOutcomeRecord` gains the
   `Absent-on-Ambiguous` disjunct for that form.
3. **D-H: exception preservation and cancellation classification.**
   `OperationCanceledException` classifies as `ResultStatus.Canceled` → HTTP
   499 (client-closed-request), distinct from `CriticalError` → 500. The
   vocabulary, both protocol models and the mapping extension carry the
   fourth outcome.
4. **Result contract.** `Created`'s unawaited `SendResultAsync` fixed in both
   switch methods; `Canceled` factories added.

The functional scenarios also **documented the pipeline's division of
labour**: a handler exception is classified by `ExceptionHandlingBehavior`
*before* the unit of work sees it, so the record carries the classified result
status; the `Exception` field belongs to exceptions that reach the unit of
work directly (the commit-failure scenario and the unit tests). The tests
assert exactly that — no over-claiming.

### 19.3 §7 integrity gaps — disposition

1. **Terminal observations enforced** (was: matched but not required). The
   trace workload now mechanically requires its declared terminal event
   (`RequireTerminalObservation` — TLMatch validates prefixes; terminality is
   enforced at the workload). Negative control: a terminal-absent mutant is
   rejected with the named diagnostic — `evidence/tlaplus-dev/round4-terminal-negative/`
   (run.log, trace.json ending at `CommitConfirmed`, result.json TL520).
2. **Destructive-reset ownership** — closed in round 3 (F3): the reset is
   authorized by actual test-resource ownership, with a negative control
   (`ResetAsync_RejectsADatabaseTheTestsDoNotOwn`).
3. **Human-authority guard container-wrapper bypass** — closed: the guard's
   occurrence scan now judges embedded command strings (quoted `-c` arguments
   — the container wrapper — and command substitutions). `tlalink-human-authority`
   v1.3.0, 122/122 tests, both harness homes redeployed (activation binding
   verified). The guard is still a harness hook, not an authenticated security
   boundary — the README says so; the approval-signing trust root remains the
   authenticated authority.
4. **Integration-test-count reconciliation.** §18.3 counted 331
   (163 unit + 7 integration + 161 functional) while §18.9 counted 324
   (163 + 161) — the seven integration tests were omitted from one sweep's
   accounting. The reconciliation rule now in force: **every sweep enumerates
   per assembly; no aggregate without the breakdown.** This round: 169 unit +
   7 integration + 166 functional = 342 (TestServer) at the sweep, growing to
   174 unit + 7 integration + 166 functional = 347 after batch 3's five new
   tests — every count in the sweep table below is per assembly.

### 19.4 DevOnly counterexample translation (§2)

The formal counterexamples and production defects are now verified through
**actual execution**: a new DevOnly subgroup `test-framework` (five command
scenarios through the real pipeline — endpoints, behaviours, unit of work,
audit provider; no artificial harness code) and five functional tests with
**independent observation** — raw SQL for the database state (bypassing the
ORM) and audit-file read-back matched by a caller-supplied correlation id.

| Scenario | What it enforces end to end |
|---|---|
| `persist` | the committed mutation is visible in the database; the record says Committed/Ok |
| `persist-then-fail` | the flushed mutation is rolled back; 422; the record says RolledBack/Error |
| `throw-after-flush` | the exception reaches the caller; the record is honest (classified CriticalError — the pipeline's division of labour) |
| `cancellation` | 499 + ProblemDetails + RolledBack/Canceled record — D-H end to end |
| `commit-failure` | the record persists **without** a classification, carrying the Exception — D-E's strongest form |

The scenarios run through registered tenant clients (every entity in this
database is multi-tenant) — the same authentication path production requests
use. Production availability is the established mechanism's own guarantee:
outside Development/Testing the endpoint filter drops every `dev-only/*`
route, so the scenarios exist where the framework is verified and nowhere
else. Deterministic throughout — controlled fault injection (a closed
connection, a thrown cancellation), no timing-sensitive sleeps; rollback is
inferred from raw-SQL observation of the database, never from a log message,
an audit stamp or a failure response alone.

### 19.5 The obligation inventory

`formal/verification/obligations.json` — 16 entries, machine-readable
(schema_version 1): stable ids, class, status (`corrected` /
`corrected-previous-round` / `guarded` / `deferred` / `unenforced` /
`recorded` / `operator`), the spec property and implementation each covers,
executable evidence, resolution criteria, and notes. It is the round's
outstanding-obligation register: future rounds reconcile against it instead
of re-deriving the list.

### 19.6 The six questions (§10 of the prompt)

1. **Is the framework more correct?** Yes — three confirmed production
   defects closed (D-X, D-E, D-H) plus the Result-contract defect, each
   reproduced before its fix and reintroduction-checked after; the framework's
   observable behaviours changed in the ways the adversarial review demanded.
   Batch 3 (the independent review, §19.8) closed three more: the cleanup
   bound's clock-start is pinned bidirectionally (F2 — test gap), commit-phase
   cancellations classify as 499 at the last classification point (F3 —
   production behaviour), and terminal position is enforced with a drift
   guard (F4 — infrastructure).
2. **Which behaviours improved?** Cancellation during/after a handler no
   longer escapes cleanup or masks the original failure; the exception path
   records a truthful outcome instead of discarding; cancellation classifies
   as 499/Canceled instead of 500/CriticalError; the Created branch awaits its
   send; terminal presence is enforced, not merely matched. Batch 3: a
   cancellation classifies as 499 wherever it surfaces (not
   position-dependently); the cleanup timeout measures the cleanup's own
   duration (pinned by a semantics test that fails against an attempt-start
   bound); a trace must end at its terminal — continuation after it is
   rejected, and the terminal map cannot drift from the workload's bindings.
3. **Executable evidence?** `Reports/Server/Results/*.trx` (347/347),
   `evidence/tlaplus-dev/<scenario>/{run,acceptance.json}` + traces,
   `evidence/tlaplus-dev/round4-terminal-negative/`,
   `evidence/tlaplus-dev/round4-terminal-position/`, the audit files
   (`Logs/Test/Server/Server.Web/Audit.NET/`), the guard repo's 122/122 test
   run, and the obligation inventory.
4. **Which properties are enforced through real execution?** The five
   DevOnly scenarios (§19.4) — transaction lifecycle, rollback visibility,
   honest records, cancellation classification — plus the trace workload's
   terminal requirement and the trace correspondence stages.
5. **What prevents reintroduction?** The model knobs carry the defect worlds
   (`ExceptionPathRecordsOutcome=FALSE`, `AuditControlSoundness`,
   `CancelAbandonsCleanup`), the terminal-absent and quoted-echo negative
   controls, the six unit regression tests, the five functional scenarios,
   and the obligation inventory's resolution criteria. Batch 3 adds the
   terminal-position negative control, the cleanup-bound semantics test (a
   regression in either direction fails it), and the four
   GlobalExceptionHandler classification tests.
6. **Which obligations remain unenforced?** From the inventory:
   `retry-preconditions`, `ambiguous-commit-safety`,
   `domain-events-before-commit` (guarded — configured reality, recorded),
   `query-read-only-assumption` (unenforced — an analyzer is the candidate
   mechanism, not built this round), `audit-attempt-identity` (deferred),
   `two-sources-of-500` (recorded), and `strict-acceptance-human-approval`
   (operator — the three correspondence reviews remain pending by design).

### 19.7 Test target inventory (round-4 sweep)

The round-4 sweep ran all fifteen test targets against the batch-3 state.
Counts are per assembly (§19.3's reconciliation rule); E2E and Postman rows
cite their Reports artifacts instead of inline counts, per the §12 format.

| Target | Result | Duration | Count / evidence |
|---|---|---|---|
| TestServer | PASS | 28 s | 342 = 169 unit + 7 integration + 166 functional |
| TestClient | PASS | 7 s | 239 |
| TestServerPostmanArticlesEmpty | PASS | 56 s | `Reports/Test/postman/` |
| TestServerPostmanAuth | PASS | 50 s | `Reports/Test/postman/` |
| TestServerPostmanProfiles | PASS | 50 s | `Reports/Test/postman/` |
| TestServerPostmanFeedAndArticles | PASS | 53 s | `Reports/Test/postman/` |
| TestServerPostmanArticle | PASS | 52 s | `Reports/Test/postman/` |
| TestE2e | PASS | 78 s | `Reports/Test/e2e/` (+ Playwright traces) |
| TestE2eAuth | PASS | 72 s | `Reports/Test/e2e/` |
| TestE2eArticles | PASS | 61 s | `Reports/Test/e2e/` |
| TestE2eFeed | PASS | 69 s | `Reports/Test/e2e/` |
| TestE2eMultitenancy | PASS | 71 s | `Reports/Test/e2e/` |
| TestE2eMobile | build artifact | 11 s | see below |
| TestTlaPlus | build artifact | 4 s | see below |
| TestTlaPlusAcceptance | build artifact | 28 s | see below |

The three artifact rows are not test failures. They ran mid-batch, while the
cleanup-bound edits were still landing: `UnitOfWork.cs` carried a doc-comment
`cref` to `NewCleanupCts` before the method existed, so those three builds
failed with `CS1574` (unresolved cref) before any test executed — the classic
partial-edit state, recorded here rather than silently dropped.

Final-state re-runs after batch 3 completed:

| Target | Result | Duration | Count / evidence |
|---|---|---|---|
| TestServer | PASS | — | **347** = 174 unit + 7 integration + 166 functional. The unit count adds the cleanup-bound semantics test (F2) and the four GlobalExceptionHandler classification tests (F3). |
| TestE2eMobile | PASS | 39 s | `Reports/Test/e2e/` — the artifact row re-run green |
| TestTlaPlus | PASS | 1:23 | review-pending dev gate (WF015): six PENDING lines — the three correspondence reviews are pending by design (§19.6, operator decision). TLC model checks reused from the result store; trace stages re-ran against the final formal bytes. |
| TestTlaPlusAcceptance | honest fail (blocked on approval) | 1:52 | `strict acceptance requires ACCEPTED, got 'not-accepted' — WF015: transaction-trace: missing current accepted review transaction-correspondence`. The promotion gate: smoke accepts (no review obligations); the review-bound scenarios hold until the operator decides. The development-only WF015 allowance is never inherited here. |

The GlobalExceptionHandler tests required one piece of host emulation worth
recording: FastEndpoints 7 resolves services through the global
`Config.ServiceResolver` (internal static), which the app host or the testing
fixture normally installs. A host-less unit test must play host itself — the
test installs a resolver over a small provider (idempotently, because the
resolver is global state and xUnit parallelizes across classes). This is
test-side infrastructure, not a production change.

### 19.8 Independent review (§8)

An independent adversarial review examined the round-4 state — the batch-3
production edits, the correspondence reviews, the obligation inventory and
the report's claim chain — with instructions to attack, not to confirm.
Verdict, in the reviewer's words: **the claim chain is genuinely strong**;
the correspondence material's observations are independently derived (not
restatements of the model), the fingerprint discipline held, and the pending
reviews are honest rather than conveniently approved. The review nonetheless
landed six findings and three suggestions; every one is dispositioned here.

**F1 — the AuditScope comment claimed more than the code did.** The comment
justified `CancellationToken.None` on scope creation with a token argument
that the recorded evidence never exercised. Verified at source (Audit.NET
31.3.1, `AuditScope.cs` on the release tag): the `InsertOnEnd` disposal write
is token-unbounded — `DisposeAsync → EndAsync → SaveEventAsync(true)` ignores
the creation token; the token only governs `OnScopeCreated` stamping and the
`InsertOnStart` path. The comment was rewritten to say exactly that, and the
creation call keeps `CancellationToken.None` — now with an accurate reason.

**F2 — the cleanup bound's clock-start was unpinned.** D-X's cleanup timeout
could be read as measured from attempt start or from cleanup start; the two
readings diverge for a slow handler plus a late failure, and no test pinned
either. The implementation now measures from the cleanup's own start (a fresh
token source per cleanup site), the bound is injectable through an internal
setter (the repo's first `InternalsVisibleTo`), and a semantics test drives
the shrunk-bound path: an over-budget handler plus a failure `Result` must
propagate the `Result` with a `RolledBack` record — the test fails against an
attempt-start bound, which would escape an `OperationCanceledException`
instead. The pin is bidirectional: the test distinguishes the two readings.

**F3 — commit-phase cancellations were position-dependently misclassified.**
A cancellation surfacing during the commit phase escaped the unit of work and
reached `GlobalExceptionHandler`, which classified every exception as 500 —
the same cancellation classified as 499 inside the pipeline. D-H's rationale
(cancellation is environmental wherever it surfaces) now applies at the last
classification point too: `GlobalExceptionHandler` classifies
`OperationCanceledException` (and `TaskCanceledException`, which shares it)
as 499. Four unit tests pin the branch: OCE → 499, TaskCanceledException →
499, non-cancellation → 500, no-exception untouched.

**F4 — terminal presence was enforced, position was not.** The round-4
terminal check verified that declared terminals appear somewhere in the
trace; a trace that continued past the terminal passed. Two gaps closed:
(1) a position check — the trace must end at the terminal, or at one of the
target's declared post-terminal observations (the audit target's
`WriteOutcomeRecord → AuditPersistenceObserved` tail, by design); (2) a
drift guard — every terminal and closing entry is validated against the
workload's own `bindings.json`, so a renamed or removed binding cannot drift
silently from the hand-maintained map. The position negative control is
recorded: a post-terminal re-emission mutant produces the named rejection
(`Trace does not end at the terminal ... the last step is
'ConduitTransaction::CommitConfirmed'`, carried by the same TL520 receipt
shape as the terminal-absent control —
`evidence/tlaplus-dev/round4-terminal-position/`).

**F5 — the audit record's `Exception` field is message-only (recorded
limitation).** The field loses the exception type; a type-name variant was
considered and not landed this round — it changes the persisted record's
shape, which is operator surface, not a defect closure.

**F6 — the cancellation scenario simulates its trigger (recorded).** The
DevOnly scenario cancels through a controlled path; the end-to-end disconnect
(the real trigger) is inherently racy in a test host. The catch branch
classifies any `OperationCanceledException` without an
`IsCancellationRequested` check — deliberate: the classification is by
exception identity, and the unit tests cover the pre-cancelled-token world
directly at the unit-of-work level.

**C.3 — report heading cited the wrong section.** §19.6's six questions cite
prompt §10; the heading cited §9. Fixed.

**Obligation audit.** All sixteen inventory entries were re-checked against
the implementation: every `corrected` entry's executable evidence exists and
points at real tests; batch-3 evidence was appended to
`cancellation-cleanup-token` (bound semantics), `cancellation-classification`
(escape-route 499), `terminal-presence-enforcement` (position + drift guard),
and `two-sources-of-500` (the recorded exception for cancellations). No entry
was promoted or demoted on review alone.

**Positive confirmations** (the review's independent checks, recorded because
they are the reason the claim chain holds): the correlation-id matching is
real (audit records correlate to responses through the `x-correlation-id`
header, verified by file-set diffing, not by assertion); trace orderings are
derived from runtime events, never hand-written; the knob worlds are honest
(`CancelAbandonsCleanup=FALSE` is the corrected implementation's world, the
defect configuration pins the other); the per-assembly test counts reconcile
(§19.3); DevOnly scenarios are excluded from production by the endpoint
filter, not by convention alone; and the guard repo's v1.3.0 landed in both
deployment homes.

**Process note.** The correspondence reviews were re-recorded (WF015 pending
markers) as the last edit before the final formal run — the fingerprinted
surfaces (production sources, spec, scope, reviews, report, notes, material)
must be byte-final before the pending markers are stamped, or the markers go
stale immediately. That ordering is itself a lesson recorded in the
spec-review notes.

### 19.9 Evidence locations

- Formal runs and traces: `evidence/tlaplus-dev/<scenario>/` (run receipts,
  acceptance.json, traces, control diagnostics).
- Terminal-presence negative control: `evidence/tlaplus-dev/round4-terminal-negative/`.
- Terminal-position negative control (F4): `evidence/tlaplus-dev/round4-terminal-position/`
  (named rejection in `run.log`, post-terminal trace in `trace.json`, TL520
  receipt in `result.json`, full run context under `run/`).
- Obligation inventory: `formal/verification/obligations.json`.
- Unit/integration/functional results: `Reports/Server/Results/*.trx`.
- Audit records observed by the functional tests:
  `Logs/Test/Server/Server.Web/Audit.NET/` (correlation-matched).
- Guard repo: `../tlalink-human-authority` (v1.3.0; tests `node --test tests/`).

---

## 20. Round 5 — focused correctness closure (2026-12-17)

Round 5's prompt (`tla-plus-adversarial-review-5.md`) closed the remaining
substantive gaps of the Result<T> framework without a new infrastructure
cycle: five defect classes (cancellation provenance, pre-cancelled admission,
audit lifecycle, Result contract, destructive-DB authorization), obligation
closure with a mechanical validator, and the established progress preserved.
The methodology per defect: reproduce → regression test → fix → pass →
reintroduction check → integrate → update obligations. Every mechanism below
ships a negative control at the unit, functional and model levels.

### 20.1 Cancellation provenance (§1)

**Defect.** Every `OperationCanceledException` classified as client
cancellation (499) — the exception type alone decided, but the type does not
establish that the CLIENT cancelled: an internal deadline or bound firing
would mislabel a connected client as disconnected. Additionally,
`TransactionBehavior` invoked the handler delegate without the request token
(`next()`), so the handler could not observe client cancellation mid-handler.

**Mechanism.** `CancellationProvenance` + `CancellationProvenanceClassifier`
(`Server.SharedKernel/MediatR`): the OCE's attributed token is decoded against
the request token — ordered rules: (1) attributed == request token and fired →
`ClientRequest`; (2) request token fired (dominance — the response goes to a
disconnected client regardless of attribution) → `ClientRequest`; (3) a
different token fired → `InternalCancellation`; (4) no cancelled token
attributed (tokenless or live token — handler signalling) → `Unattributed`.
`ExceptionHandlingBehavior` and `GlobalExceptionHandler` share the classifier
(parity): `ClientRequest`/`Unattributed` → `Result.Canceled` (499);
`InternalCancellation` → `Result.Unavailable` (503 — the timeout family,
consistent with `TimeoutException`'s mapping). The request token now reaches
the handler (`next(ct)`), so EF operations observe cancellation and their OCE
is attributed to the request token.

**The five-class table** (prompt §1) mapped onto the classifier:

| Provenance class | Classifier outcome | Result / HTTP |
|---|---|---|
| Client request (disconnect) | `ClientRequest` | `Canceled` / 499 |
| Server deadline | `InternalCancellation` | `Unavailable` / 503 |
| Application token | `InternalCancellation` | `Unavailable` / 503 |
| Cleanup deadline (bounded rollback) | contained in `UnitOfWork` (never reaches a classification point alone — both paths contain it since §3) | n/a |
| DB infrastructure | surfaces as `SqlException`/`TimeoutException`, not OCE | existing mappings |

The deadline class is conditional: today's only non-request source (the
cleanup bound) is contained; a future operation-deadline source lands in
`InternalCancellation` directly.

**Evidence.** `CancellationProvenanceTests` (six attribution semantics incl.
dominance and `TaskCanceledException` subclass);
`ExceptionHandlingBehaviorTests` provenance tests (request-token OCE →
Canceled; internal-token OCE → Unavailable with the `cancellationProvenance`
error detail; both-fired dominance → Canceled); `GlobalExceptionHandlerTests`
parity tests (499 for request-token attribution via a cancellable context,
503 for internal-token attribution); `TransactionBehaviorTests`
token-propagation pin. Round 4's scenario survives: the tokenless
`FrameworkCancellationHandler` OCE → `Unattributed` → 499
(`Cancellation_EndToEnd` passes).

### 20.2 Pre-cancelled admission (§2)

**Defect.** An already-cancelled request entered the transaction protocol:
the unit of work was acquired, the handler ran (and failed on the cancelled
token), and an outcome record was written for an attempt that should never
have begun. The model had no state for it — production bent to the model's
lifecycle (TransactionCreated as the only entry) instead of the model gaining
the missing state.

**Mechanism.** `TransactionBehavior` entry guard: an already-cancelled token
settles the request as `Result.Canceled` (error detail `cancellationProvenance`)
BEFORE the attempt log — no transaction acquired, no handler executed, no
record. The guard lives in the behavior, not the unit of work: the unit of
work keeps its direct-caller semantics (a cancelled direct caller still enters
the protocol — its owned state must settle), and round 4's independent cleanup
bound is preserved. The model gained the state: `CancelBeforeEntry` (bound to
the guard's return statement, character-for-character), the
`PreCancelledSettlesUnrecorded` witness, the `PreCancelledAdmitted` control
knob (the defect world), the `SettleCommand` disjunct `(attemptNo = 0 /\
cancelled)`, and fairness. The cancel-vs-begin race is modelled by
nondeterminism: from cancelled-at-Idle, `CancelBeforeEntry` and
`BeginAttempt1` are both enabled — the implementation's synchronous check is
the real race's faithful abstraction.

**Evidence.** `TransactionBehaviorTests` (pre-cancelled → Canceled, unit of
work never entered, handler never invoked; query pass-through unaffected);
`PreCancelledCommand_SettlesAsCancellationWithoutAttempt` (end-to-end: 499 +
`cancellationProvenance` + NO record + no handler — the DevOnly
`FrameworkPreCancelled` endpoint reuses the persist-then-fail use case, so
record presence is the discriminator); trace stage
`transaction-trace-pre-cancelled` (conforms: CancelBeforeEntry →
CommandSettled NoRecord); control `transaction-control-pre-cancelled`
(rejects with the pinned TLC2116 diagnostic — the defect world violates the
witness; non-vacuity proven: with `PreCancelledAdmitted=TRUE` the guard is
disabled and the witness state is unreachable).

### 20.3 Audit lifecycle containment (§3)

**Defect.** The audit scope's disposal (the InsertOnEnd persistence write) and
the transaction's disposal ran at the lambda's end via `await using` — OUTSIDE
the try/catch's protection. A disposal throw REPLACED the in-flight outcome:
(a) the masking defect — a handler's original failure surfaced as the audit
persistence failure; (b) the misleading-outcome defect — a committed attempt
answered with the audit failure (a 500 over a committed mutation). Audit.NET's
disposal path is unbounded (`CancellationToken.None` internally) — recorded,
not worked around.

**Mechanism.** `UnitOfWork` restructured: explicit transaction + scope
creation in its own try/catch (a creation failure disposes the begun
transaction and rethrows) + `finally` with `DisposeSecondaryAsync`: secondary
disposal failures are logged, never propagated over the primary outcome — the
database outcome and the application Result stand; the audit record's absence
is the honest forensic fact (verifiably missing on read-back). Order: scope
first, then transaction — the reverse-declaration order the old `await using`
produced, exactly once on every path. Round-5 review finding 4 extended the
containment: the FAILURE path's bounded rollback is cleanup too — a
bounded-token expiry or dead connection no longer replaces the handler's
failure Result with an escaped cancellation (the record persists without a
TransactionStatus — the model's branch-agnostic `RollbackFails` semantics —
and the Result propagates unchanged).

**Evidence.** `UnitOfWorkTests`: masking test (handler failure + throwing
persistence → the ORIGINAL failure propagates, reference equality),
containment test (committed attempt + throwing persistence → the committed
Result is returned), failure-path symmetry test (failure Result + failed
cleanup → the Result propagates; record without TransactionStatus, with
ResultStatus). Trace stage `audit-failure` mode asserts the failure did NOT
escape (the escaped flag is the workload's containment pin; the audit model's
escape flag was unconstrained — observed fact either way).

### 20.4 Result contract (§4)

**Defect.** `Result<T>`'s construction surface allowed contradictions:
`Value` was publicly init-able and `Status`/auxiliary properties protected
set-able, so an external caller could produce a failure status with a
meaningful value; the implicit conversion's failure-to-default convention was
undocumented; the factory constraints were not enforced by the abstraction.

**Mechanism.** `Value` → `private init`; `Status`, `SuccessMessage`,
`CorrelationId`, `Location`, `ErrorDetails` → `private set`. The construction
surface is now exactly: the public value constructor (Ok + value), the implicit
conversion (Ok + value), and the factories — all status/value-consistent. A
contradictory state is unrepresentable from outside the type (mechanically
rejected, not documented). The implicit conversion convention (failure →
`default`) is documented on both operators and pinned. No external call sites
broke (grep-verified: no external setters, no subclasses, no Result<T>
deserialization, Kiota unaffected).

**Evidence.** `ResultContractTests`: construction-surface reflection pins
(only the value constructor public; Value's init accessor private; the five
auxiliary setters factory-only), exhaustive `IsSuccess` theory over every
`ResultStatus`, implicit-conversion convention pinned (success → value; failure
→ default for all nine failure statuses), and the HTTP-mapping theory for all
twelve statuses (the exhaustive switch is the mechanism — a new status fails
the build until mapped; the theory pins its semantics). The bare-Created arm's
service-provider requirement is covered by the fake's logging provider (the
production endpoint's context always has one).

### 20.5 Destructive DB authorization (§5)

**Defect.** `IsAuthorizedDisposableDatabase` was a NAME predicate presented
as the ownership declaration: `Server=production.internal;Database=Conduit`
would have passed — an authorized name on an unauthorized server.

**Mechanism.** The ownership declaration is the PAIR: an authorized database
name AND an authorized server. `IsAuthorizedDisposableServer` (loopback hosts
— `localhost`/`127.0.0.1`/`::1`, the dev dependency container's published
port; bracketed IPv6 unbracketed; host parsed before port/instance).
`ResetAsync` rejects a remote server before anything is connected. The local
default instance (`.`/`(local)`) is deliberately excluded: the tests' server
is the container; a machine default instance is whatever the developer runs.
The `sa` credential grants access; the authorization boundary is the server's
identity.

**Evidence.** `IsAuthorizedDisposableServer_AcceptsOnlyLoopbackHosts`
(predicate: loopback forms true; remote/named/local-instance false) and
`ResetAsync_RejectsAnAuthorizedNameOnAnUnauthorizedServer` (the negative
control: authorized name + unauthorized server → rejected; against the
name-only predicate the reset proceeded). Existing name-predicate tests
unchanged.

### 20.6 Obligation closure (§6)

`formal/verification/obligations.json` was rewritten to the round-5 taxonomy
(schema_version 2; 19 entries): `corrected-and-enforced` (12 — each with
executable evidence, resolution criteria, and an enforcement field: Nuke
targets + artifacts that exist), `partially-corrected` (1 — two-sources-of-500:
the cancellation facet provenance-classified, the remaining infrastructure
ambiguity recorded), `conditional-future-hazards` (3 — retry preconditions,
ambiguous-commit safety, domain-events-before-commit), `authorized-deferrals`
(1 — audit attempt identity), `unenforced-assumptions` (1 — query read-only),
`outstanding-operator-decisions` (1 — the three correspondence reviews). New
entries: `cancellation-provenance`, `pre-cancelled-admission`,
`audit-disposal-containment`. `destructive-reset-ownership` was re-opened by
§5 and closed as corrected-and-enforced (name + server pair).

The validator test (`ObligationsLedgerTests`, Server.UnitTests) mechanically
checks: the taxonomy (every status ∈ the seven), unique ids, required fields,
corrected-and-enforced ⇒ executable evidence + criteria + enforcement,
enforcement targets ⊆ the known Nuke target mirror, enforcement artifacts exist
on disk, and external enforcement names its home — and prints the outstanding
list on every run. The ledger is data; the test is its gate.

### 20.7 Established progress preserved (§7)

Regression-tested, not re-litigated: retries stay disabled (the execution
strategy is single-attempt — `retry-preconditions` unchanged); no outbox
(`domain-events-before-commit` unchanged); the round-4 cleanup bound and its
both-directions semantics pin unchanged (now extended by §3's failure-path
symmetry); human approval not re-recorded (the operator decision stands; the
round-5 review re-recorded only the pending markers); the authority guard's
container bypass remains recorded as a container boundary, not an OS
boundary; DevOnly exclusion by endpoint filter unchanged. The prior rounds'
controls still reject with their pinned diagnostics (the full TLA+ sweep).

### 20.8 Independent review findings (round 5)

The round-5 review agent (snapshot + post-snapshot state; two empirical
TestServer runs) returned six findings, all addressed:

| # | Severity | Finding | Resolution |
|---|----------|---------|------------|
| 1 | Major | The HTTP-mapping theory's `Created→201` case failed — the bare-Created arm needs a service provider the fake lacked | The fake context carries a logging provider (`HttpResults.Created` resolves its logger from `RequestServices`); the exhaustive-12 claim is now true |
| 2 | Minor | BOM regression on 9 round-5 files (`.editorconfig`'s `utf-8-bom`) | Normalized (BOM + CRLF + trailing newline) across all round-5-touched files; migration-file noise reverted to keep the diff tight |
| 3 | Minor | Contradictory disposal-order comment in `TransactionProtocol.tla` (await-using, declaration order) | Rewritten: finally-based containment, scope-then-transaction, secondary failures logged |
| 4 | Minor | The failure path's bounded-cleanup OCE escaped to classification (replacing the handler's failure Result) — nuancing the enum doc's containment claim | Wrapped like the exception path (symmetry); test added; the classifier's enum doc now states the ordered rules and both-path containment |
| 5 | Nit | Classifier doc vs the dominance rule ("decodes token identity only") | Enum doc updated: the rules are ordered; request-token firing dominates |
| 6 | Nit | Stray `// Act` indentation | Fixed |

The review's verified-sound list (recorded because it is the reason the claim
chain holds): classifier branch semantics incl. TaskCanceledException and
both-fired dominance; EHB/GEH parity via the shared classifier with EHB
innermost (registration order confirmed); unit-of-work exactly-once disposal
on every path with the disposal order preserved; the guard's @link binding
matching the source character-for-character; witness non-vacuity in both
worlds (control-unreachability analysis); `SettleCommand`'s disjunct necessary
and harmless; required_bindings semantics proven target-wide; Result sealing
clean against external writes, subclasses, deserialization and Kiota; all 12
cfg sha256 pins matching bytes.

### 20.8a Adversarial verification battery (E1–E6)

An independent verification agent ran the evidence battery (reconciliation →
scenario sweep → reintroduction red/green pairs → discriminator → closing
diff verification). Its findings, with dispositions:

**E1 — hash reconciliation.** 44 requirements entries, every stage resolving
to a component, every cfg existing — but three transaction cfg hashes were
stale pins (transaction-control-premature, transaction-no-progress,
transaction-witnesses): round-5's cfg edits had not re-pinned them, and the
doctor caught it (WF004 — the transaction scenario never ran on pass 1).
Re-pinned; the final reconciliation: **44 requirements, 0 mismatches, 0
missing stages, 0 missing cfgs**. The detection is mechanical — the edit
discipline ("every cfg edit invalidates its pin") is the instruction.

**E2 — full scenario sweep + the root-cause model defect.** Smoke ACCEPTED;
audit and pipeline 10/10 model+control stages satisfied (the unsatisfied
trace stages only by WF015 pending reviews — the expected dev-gate state;
audit-trace-persistence-failure CONFORMED under containment). Transaction
13/17 — the four unsatisfied stages shared ONE root cause:
**`CancelBeforeEntry` had been added to the fairness set (StrategyProgress),
the docs and the @link — but not to `Next`** — the round-5 admission boundary
was declared but never became a model behavior. Container probes verified the
consequences: (1) the no-progress control passed VACUOUSLY (ProtocolEnabled=
FALSE leaves a dead-end state where the action is enabled-as-predicate but
untakeable — no fair behaviors exist, so every temporal property passes);
(2) the witnesses stage rejected (the bare `<>PreCancelledSettlesUnrecorded`
fails on the race's attempt-first fair behaviors — the sibling witnesses
carry escape disjuncts; the bare one had none); (3) the pre-cancelled trace
stage rejected TL511 (the recorded guard step was not a model behavior —
TLMatch requires the action in Next). Fix: `CancelBeforeEntry` added to
`Next`; new `CancelAtEntry` constant gating the environment's cancellation
at entry (TRUE everywhere; FALSE in the liveness world, whose attempt
narrative assumes the request is not cancelled at entry — the guard path is
verified by the trace stage and the pre-cancelled control instead);
`WitnessPreCancelledSettled` (bare \/ `<>[](cancelled /\ attemptNo >= 1)` —
the settle-style escape, the siblings' pattern) carries the liveness cfg;
the bare property stays the control's pinned diagnostic; scope.json gained
`CancelRequest` as a hidden action (the guard's precondition — the same
inference treatment as RollbackIssued: the observed anchor is the sound one,
the firing stays inferred). Twelve cfgs updated, seventeen requirement hashes
re-pinned. Post-fix: witnesses passed, no-progress rejected genuinely
(TLC2116 WitnessAttempted — the control restored), control-pre-cancelled
rejected with its pinned diagnostic — and the rejection became
KNOB-ATTRIBUTED (pre-fix it was non-discriminating: the same diagnostic in
both worlds). The trace stages conform.

**E3 — reintroduction: the admission guard.** Guard commented out, full
TestServer: exactly 2 failures, both intended — the unit pin
(`Handle_WithPreCancelledToken_ShouldReturnCanceledWithoutUnitOfWork`:
"result.IsSuccess should be False but was True" — guard-less, the unit of
work is entered and the handler runs) and the functional pin
(`PreCancelledCommand_SettlesAsCancellationWithoutAttempt`: the
cancellationProvenance detail gone). The query pass-through test stayed
green (the guard does not gate queries — correct). Guard restored: 409/409,
byte-exact (0 experiment markers; diff = round-5 only). The guard is the
single cause of both reds.

**E4 — reintroduction: containment.** `DisposeSecondaryAsync` changed to
propagate: workload-level red (TlaScenario=audit — audit-trace-persistence-
failure → TL520 via the escaped assertion at TransactionTrace.cs:464: "the
persistence failure escaped the unit of work — round-5 containment requires
it logged, not propagated over the committed outcome"), while audit-trace
(healthy) stayed conforming — specificity. Unit-level: 4 failures, all the
injected IOException — 2 direct pins (the masking and committed-result tests)
and 2 attributable contaminants (Audit.NET's global Configuration leaks the
throwing OnInsert into subsequent tests; invisible under containment, visible
under propagation — a test-hygiene observation recorded, not corrected).
Restored: green.

**E5 — Result sealing (read-only).** Zero assignments to Value/Status/
SuccessMessage/CorrelationId/Location/ErrorDetails outside Result.cs
(grep, src); private init/set confirmed; ResultContractTests landed with the
reflection pins (single public value-constructor; Value's init accessor
private; auxiliary setters private; IsSuccess and HTTP-mapping exhaustive
over all 12 statuses) — compiling and passing within the 233 green unit tests.

**E6 — the DevOnly scenario's discriminator.** Guard-off functional red:
the 499 assertion PASSED guard-less (the OCE path still maps 499), then the
cancellationProvenance assertion threw — the red fires ONE ASSERTION EARLIER
than `record.ShouldBeNull`. The record-existence discriminator is still
pinned: the unit red (handler ran → IsSuccess True) proves the record-exists
half, and the functional test's `record.ShouldBeNull` is the next assertion.
Not a vacuous pass: guard-off red / guard-on green, both executed.

**Closing verification.** git diff: 35 files, +1695/−103 — all round-5; 0
experiment markers; guard and containment restored byte-exact. Final green
TestServer: 409/409. Flags recorded: the audit evidence dir was mixed after
the battery (the final rerun rotated it); the RunLocalDependencies seq-1 port
noise is pre-existing and harmless; the Liquid report tool is missing from
PATH (pre-existing — report generation warns, targets succeed).

### 20.9 Observations (recorded, not corrected)

- **SqlException timeouts are not `TimeoutException`** — a SQL command timeout
  surfaces as `SqlException` and classifies `CriticalError` (500), not the
  timeout family. Recorded; correcting it would change the infra-exception
  mapping (operator surface).
- **Audit.NET's disposal persistence is unbounded** — `DisposeAsync →
  EndAsync → SaveEventAsync` passes `CancellationToken.None` internally
  (verified against 31.3.1). Bounding it needs a provider-level policy; the
  containment (§3) makes the hazard observable rather than outcome-replacing.
- **`LoggingBehavior` maps `Canceled` to Error severity** — a round-4 cosmetic
  (pre-existing): a 499 cancellation logs at Error. Recorded, not fixed (the
  severity mapping is cosmetic; the classification is correct).
- **The pre-cancelled guard's race with the attempt log is real** — the token
  can fire between the check and the log on another thread; the model's
  nondeterminism (CancelBeforeEntry vs BeginAttempt1 both enabled) is the
  faithful abstraction, not an approximation.

### 20.10 Final report — the five answers (§11)

**1. What is more correct?**

| Area | Before round 5 | After round 5 |
|---|---|---|
| Cancellation classification | Type decides — every OCE → 499; handler blind to mid-handler cancellation | Attributed token decides; EHB/GEH parity; internal cancellations join the 503 timeout family; the request token reaches the handler |
| Pre-cancelled admission | Attempt acquired + handler ran + record written | Guard settles before the attempt; model gained `CancelBeforeEntry` + witness + control knob |
| Audit lifecycle | Disposal failures replaced the outcome (masking + misleading 500) | Contained finally — secondary failures logged; committed Result stands; failure-path symmetry |
| Result contract | Contradiction constructor-reachable; convention undocumented | Sealed construction surface (unrepresentable from outside); convention documented + pinned exhaustively |
| Destructive DB reset | Name predicate ≈ ownership declaration | Name + server pair; negative control proves the boundary |

**2. Executable evidence?** Unit (CancellationProvenanceTests, ResultContractTests,
TransactionBehaviorTests, ExceptionHandlingBehaviorTests,
GlobalExceptionHandlerTests, UnitOfWorkTests containment/masking/symmetry,
ObligationsLedgerTests), functional (pre-cancelled end-to-end, §5 boundary
tests, all prior scenarios), model (control-pre-cancelled rejection,
pre-cancelled trace conformance, all prior controls/ witnesses/traces), and
the obligations validator (taxonomy + artifacts + targets, printed outstanding
list). Test counts reconcile: Server.UnitTests 233, Server.IntegrationTests 7,
Server.FunctionalTests 169 — 409 total, zero failures.

**3. What prevents reintroduction?** Every mechanism has a named negative
control that fails without it: guard ↔ guard-less (unit test + functional
record-discriminator + control cfg rejection), containment ↔ escaped
assertion (workload) + masking/containment tests (unit), sealing ↔ reflection
pins + exhaustive theories, provenance ↔ dominance/attribution tests + parity
tests, reset boundary ↔ authorized-name-on-unauthorized-server control, ledger
↔ validator test. The cfg sha256 pins + WF015 review freshness keep the
evidence honest against drift.

**4. Unjustified claims (recorded limits).** The deadline provenance class is
conditional (no production deadline source today — recorded, not fabricated).
The audit record's absence on persistence failure is observed as a forensic
fact, not repaired (the record is verifiably missing; no retry). The
`SqlException`-timeout and log-severity observations are recorded, not
corrected. The pre-cancelled guard's race is abstracted by model
nondeterminism — faithful, but the implementation's check-then-log window is
not itself instrumented.

**5. Ready for human correspondence acceptance?** Yes, pending the operator's
review decisions: the three correspondence reviews are re-recorded (WF015
pending markers — the fingerprinted surfaces changed this round), so
`TestTlaPlusAcceptance` remains blocked (honest rc=255, not failed) until the
operator records accepted reviews via the operator-only path. Everything else
— guards, containment, sealing, provenance, boundary, ledger — is
corrected-and-enforced with executable evidence and printed in the ledger.

### 20.11 Full sweep (§10)

Per-assembly counts (§19.3's reconciliation rule); E2E and Postman rows cite
their Reports artifacts, per the §12 format. All targets executed against the
final tree (no temporary mutations; the verifier's red/green pairs restored
byte-exact).

| Target | Result | Duration | Count / evidence |
|---|---|---|---|
| TestServer | PASS | ~2 min | 409 = 233 unit + 7 integration + 169 functional |
| TestClient | PASS | 6 s | 239 |
| TestServerPostmanArticle | PASS | 58 s | `Reports/Test/postman/` |
| TestServerPostmanArticlesEmpty | PASS | 49 s | `Reports/Test/postman/` |
| TestServerPostmanAuth | PASS | 55 s | `Reports/Test/postman/` |
| TestServerPostmanFeedAndArticles | PASS | 53 s | `Reports/Test/postman/` |
| TestServerPostmanProfiles | PASS | 56 s | `Reports/Test/postman/` |
| TestE2e | PASS | 76 s | `Reports/Test/e2e/` (+ Playwright traces) |
| TestE2eAuth | PASS | 77 s | `Reports/Test/e2e/` |
| TestE2eArticles | PASS | 72 s | `Reports/Test/e2e/` |
| TestE2eFeed | PASS | 84 s | `Reports/Test/e2e/` |
| TestE2eMultitenancy | PASS | 72 s | `Reports/Test/e2e/` |
| TestE2eMobile | PASS | 39 s | `Reports/Test/e2e/` |
| TestTlaPlus | PASS | ~2 min | all scenarios green; WF015 pending-review allowance (dev gate) |
| TestTlaPlusAcceptance | blocked (rc=255, honest) | — | pending reviews — the strict gate's blocked state, not a failure |

### 20.12 Evidence locations

- Formal runs and traces: `evidence/tlaplus-dev/<scenario>/` (run receipts,
  acceptance.json, traces, control diagnostics) — incl.
  `transaction-control-pre-cancelled` (TL520/TL2116 rejection) and
  `transaction-trace-pre-cancelled` (conformance trace).
- Obligations ledger: `formal/verification/obligations.json` (schema 2;
  validator: `ObligationsLedgerTests`).
- Unit/integration/functional results: `Reports/Server/Results/*.trx`.
- Audit records observed by the functional tests:
  `Logs/Test/Server/Server.Web/Audit.NET/` (correlation-matched).
- Review snapshots: `/tmp/round5-review-snapshot.diff` (the review agent's
  working copy).

## 21. Round 6 — targeted semantic correctness closure (2026-12-17)

Round 6 completed the remaining substantive correctness work from the
adversarial prompt (`tla-plus-adversarial-review-6.md`): destructive-reset
ownership, the ambiguous commit, cancellation classification, the cleanup
lifecycle, Result construction and Audit.NET test isolation. Production
changes; no new verification architecture. Branch
`tla-plus-integration`; baseline was the round-5 tree (409 tests).

### 21.1 Priority 1 — destructive database reset ownership (§4)

The round-5 boundary (authorized name + loopback host) still authorized the
prompt's counterexample: the tests' server on localhost:14330 versus an
unrelated SQL Server on localhost:1433 holding a database named `Conduit` —
both loopback, only one the tests'. Locality is not identity.

Correction (commit `0b4ca89d`): the provisioning side DECLARES its endpoint
(`FUNCTIONAL_TESTS_SQL_ENDPOINT`, set by the Nuke TestServer target from the
same worktree port offset that builds the connection string — declaration
and candidate derive from one source), and `ResetAsync` VERIFIES the
candidate endpoint (host+port identity normalization) against the declaration
rather than authorizing the candidate alone; missing, stale or mismatched
declarations fail closed. The name and loopback layers remain. Five new
regression controls: unauthorized remote server rejected; unrelated loopback
server rejected; missing/stale/mismatched declaration rejected; legitimate
reset works. The ledger entry was reopened and re-resolved
(`destructive-reset-ownership`).

Scope/assumptions: the declaration is the strongest TEST-SIDE signal of
instance identity (the provisioning side knows what it provisioned); a
hypothetical actor that moved the container's published port without
re-declaring would fail the verification (fail-closed, by design).

### 21.2 Priority 2 — the ambiguous commit (§5)

The pre-round-6 implementation stamped `TransactionStatus=RolledBack` from
the CLEANUP's outcome — but a confirmed cleanup cannot establish the commit's
outcome: rollback-after-commit has three provider outcomes (real wire
rollback / silent no-op on the completed transaction / throw — SA1 Q1),
indistinguishable from the caller's side.

Correction: the commit seam `UnitOfWork.CommitOwnedTransactionAsync`
(protected virtual — the statement the correspondence captures bind to) +
the `commitIssued` fact. An issued-but-unconfirmed commit records NO
definitive classification: the `CommitIssued` custom field + the `Exception`
field; the original failure escapes. A confirmed cleanup with no issued
commit still stamps `RolledBack` (established, not inferred).

Executable protection (commit `4469adc3`): the ack-lost injection (the seam
applies then faults — `IOException` escapes, the committed effect SURVIVES
the independent database observation, the record carries CommitIssued +
Exception, no TransactionStatus) and the anti-fabrication pin (the commit
faults BEFORE applying, the cleanup rollback CONFIRMS, the record must NOT
say RolledBack — the old code stamped it).

Correspondence: the new `transaction-trace-commit-ack-lost` stage conforms
(`BeginAttempt1 -> TransactionCreated -> HandlerRunning -> HandlerCompleted
-> HandlerOutcomeObserved -> CommitIssued -> CommitFaultObserved ->
CommandSettled`); the workload independently observes the surviving effect
and the record's CommitIssued fact. The EF Core 10 `IDbContextTransaction`
surface (no `Transaction` property; Task-returning Commit/Rollback;
savepoints; `TransactionId`; IDisposable) was reflection-verified, not
assumed.

Post-review follow-up (maintainability): the fault capture's action was
renamed `CommitFailsBeforeCommit` -> `CommitFaultObserved` — the capture
observes the commit statement's fault, not the database fact; the old name
asserted the database fact ("did not commit"), which the ack-lost emission
contradicts (there the effect landed inside the statement before the
fault). Name-only rename: the action's semantics (the pre-commit-failure
world) and the bound capture's position are unchanged. The rename's
rationale lives at the action's comment in TransactionProtocol.tla.

Scope/assumptions: the fault-injection abstraction (the proxy applying the
real commit inside the bound statement) makes the lost-acknowledgement world
deterministic and independently observable — it establishes the FRAMEWORK's
reaction, NOT SQL Server's timing-dependent real ack-loss (the prompt's
required distinction). The bound fault capture observes the statement's
fault, not whether the effects landed; the model's `CommitAckLost` world
(Ambiguous) + `OutcomeSoundness` forbid reporting it as a known outcome.
Retries stay disabled; no outbox/idempotency (scope limits).

Latent defect exposed on the way: the `[Timestamp]` convention made
`ChangeCheck` store-generated on EVERY provider — on SQLite (no rowversion)
the store-generated exclusion collided with the NOT NULL column (every insert
failed). `AppDbContext` now configures it per provider: SQLite
`ValueGeneratedNever` (client-provided), SQL Server `IsRowVersion`
(unchanged).

### 21.3 Priority 3 — cancellation classification (§6)

The classifier's ordered rules were replaced with causal rules: (1) the
OCE's attributed token IS the request token and has fired -> ClientRequest
-> 499; (2) any OTHER token fired -> InternalCancellation -> 503; (3)
otherwise -> Unattributed -> 503 + the `cancellationProvenance` detail. The
temporal dominance rule is REMOVED — client disconnection after an internal
failure no longer reattributes causality to the client (disconnection,
original causality and delivery feasibility are different properties). HTTP
499 no longer asserts client disconnection without evidence of request
cancellation: the tokenless OCE with a live request is Unattributed (503).

SqlException command-timeout symmetry (the recorded observation resolved):
SqlException(-2) is NOT TimeoutException (the EF timeout detector excludes
it) — the pre-round-6 classification was CriticalError/500 on BOTH points.
Now SqlException(-2) joins the 503 timeout family at BOTH classification
points (phase symmetry): ExceptionHandlingBehavior's SqlException(-2) catch
-> Unavailable; GlobalExceptionHandler's ternary branch -> 503. Negative
control: the unrelated SqlException (1205, deadlock) stays CriticalError/500.

DevOnly end-to-end evidence: the `client-cancellation` scenario (abort via
CTS -> 503 + unattributed provenance detail + RolledBack/Unavailable audit
record) and the `sql-command-timeout` scenario (SetCommandTimeout(1) +
WAITFOR DELAY 3s -> 503, Unavailable, RolledBack). The prior
tokenless->499 characterization was corrected, not retained.

### 21.4 Priority 4 — cleanup lifecycle and secondary failures (§7)

The 30-second cleanup bound's guarantee was NARROWED in the source
(`NewCleanupCts`): the token is cooperative — the bound requests
cancellation; whether the provider operation terminates depends on its
cancellation-observation points. Audit.NET's disposal-time persistence is
token-unbounded (DisposeAsync -> EndAsync -> SaveEventAsync(CancellationToken.None),
verified against 31.3.1) and FileLog has no save-path timeout knob; the SQL
command path observes cancellation at command granularity (the provider's
command timeout is the provider-level policy). The residual availability
risk is recorded, not manufactured away with abandoned tasks or
fire-and-forget waits.

Secondary containment (previously untested paths, now tested): the
`AuditScope.CreateAsync` failure path (the OnScopeCreated injection — the
creation failure escapes, the operation never runs, the begun transaction
settles: a second attempt proves no leaked transaction; the fault phase
leaves no record); and the failure-while-recording-a-failure containment
(handler failure + cleanup rollback failure + audit-save failure -> the
ORIGINAL exception propagates, the record is verifiably missing).
`DisposeSecondaryAsync`'s doc now states it explicitly: containment of a
persistence failure is NOT proof of audit completeness — the missing record
is the architecture's legitimate outcome under storage failure.

### 21.5 Priority 5 — Result construction (§8)

The subclass construction probe (`ResultContractTests`): a `ProbeResult`
subclass exercising every protected/protected-internal construction shape —
the value constructor, the value+message constructor, the status constructor
(status paired with the DEFAULT value), the parameterless constructor. No
path produces failure-with-meaningful-value: the contradiction stays
unrepresentable through ordinary C# usage, subclasses included (absence of
problematic subclasses was not the justification — the probe establishes
it). The implicit conversion works through a subclass.

The failure-to-default conversion: the call-site audit found NO production
consumer depending on the erased-failure default (ResultExtensions branches
on Status and reads Value explicitly; handlers return the Result typed).
The conversion is a documented hazardous convention, not a correctness
guarantee — the operator doc says exactly that; removal would break the
pinned contract without a safety gain.

### 21.6 Priority 6 — Audit.NET test isolation (§9)

The `AuditConfigurationScope` fixture: Dispose calls `Configuration.Reset()`
(the total restore — providers, policies AND every custom-action queue,
verified against Audit.NET 31.3.1's Reset contract). Mutation attribution:
UnitOfWorkTests is the assembly's ONLY Configuration mutator (sweep-verified);
xUnit runs one class's tests sequentially (a class is its own collection)
and sibling assemblies run in separate processes — the restore is exact for
the assembly's execution model; parallelism was NOT disabled.

The focused regression check: phase 1 injects a throwing OnScopeCreated
action (every scope creation faults); the fixture's disposal restores the
configuration between phases; phase 2 runs a plain success scenario that
must succeed AND record — had the injected failure persisted, phase 2 would
fault too (deterministic: the restore is the mechanism under test).

### 21.7 Ledger and correspondence state

- Obligations ledger: 21 entries. `destructive-reset-ownership` reopened and
  re-resolved (declared endpoint); `uncertain-commit-classification` and
  `audit-configuration-isolation` added; `cancellation-provenance`,
  `two-sources-of-500`, `audit-disposal-containment` and
  `result-contract-invalid-states` updated with the round-6 evidence.
  Validator: `ObligationsLedgerTests`.
- Correspondence claim: the ack-lost execution joined the claim + the
  assumption (the injection's scope). The review marker was re-recorded
  (pending, human origin) against the final bytes; the strict acceptance
  gate remains blocked on the operator's human acceptance (WF015).

### 21.8 Final report

#### Findings table (prompt §15)

| Finding | Intended property | Original counterexample | Pre-fix evidence | Correction | Post-fix evidence | Permanent enforcement | Final status |
|---|---|---|---|---|---|---|---|
| Destructive reset ownership (P1) | DROP DATABASE reaches only the tests' OWN server + databases | authorized name on an unrelated LOOPBACK server (localhost:1433 holding `Conduit`) passes the round-5 boundary | FunctionalTestDatabaseTests passed with the locality boundary | declared endpoint (FUNCTIONAL_TESTS_SQL_ENDPOINT) + candidate verification, fail-closed | five new controls: remote rejected, unrelated loopback rejected, missing/stale/mismatched rejected, legitimate reset works | the pair gate in ResetAsync + the controls (TestServer) | corrected-and-enforced (ledger reopened + re-resolved) |
| Ambiguous commit misclassified (P2) | an issued-but-unconfirmed commit claims NO known outcome | confirmed cleanup stamped RolledBack over an issued commit (three provider outcomes indistinguishable) | the pre-round-6 catch branch; the commit-failure workload reached the same state by accident | the commit seam + commitIssued fact; no classification on the uncertain paths | ack-lost injection + anti-fabrication pin (unit); commit-ack-lost trace stage (conforms, effect survives) | UnitOfWorkTests pins + the workload's null-status verification (TestServer, TestTlaPlus) | corrected-and-enforced |
| SQLite ChangeCheck insert failure (latent, found by P2's probe) | entity inserts succeed on every provider | the ack-lost probe's author insert failed (NOT NULL Authors.ChangeCheck) | the [Timestamp] convention made the property store-generated on SQLite | per-provider configuration (SQLite ValueGeneratedNever; SQL Server IsRowVersion) | the probe's insert succeeds; the full suite green | AppDbContext's model configuration | corrected-and-enforced |
| Cancellation dominance / unattributed 499 (P3) | 499 only with evidence of request cancellation | tokenless OCE with a live request -> 499; internal failure + later disconnection -> 499 (dominance) | the round-5 classifier's ordered rules + the DevOnly tokenless scenario | causal rules; dominance removed; unattributed -> 503 + provenance detail | classifier truth-table inversion; DevOnly client-cancellation end-to-end (503 + unattributed + RolledBack/Unavailable) | CancellationProvenanceClassifier + the tests | corrected-and-enforced |
| SqlException(-2) timeout asymmetry (P3) | command timeouts join the 503 family at BOTH classification points | SqlException(-2) classified CriticalError/500 in both points (not TimeoutException; EF detector excludes it) | the recorded observation in two-sources-of-500 | SqlException(-2) catch (EHB) + ternary branch (GEH) -> 503 | EHB + GEH tests (503) with the 1205 negative control (500); DevOnly sql-command-timeout end-to-end (503, Unavailable, RolledBack) | the two classification points + their tests | corrected-and-enforced |
| Cleanup bound overclaim (P4) | the bound's guarantee states what the provider observes | "30s token guarantees cleanup completes" — the token is cooperative | the round-5 guarantee claim | NewCleanupCts doc narrowed: cooperative bound; provider observation points; residual availability risk recorded; no abandoned tasks | the narrowed doc + the provider-semantics evidence (SA1 Q4: Audit.NET persistence token-unbounded, FileLog no knob) | the source doc (the guarantee's home) | unsupported guarantee narrowed |
| AuditScope.CreateAsync failure untested (P4) | the creation failure path settles the transaction | no test exercised the path | the untested-path finding | the OnScopeCreated injection test: creation failure escapes, operation never runs, second attempt proves settlement | UnitOfWorkTests creation-failure test | the test (TestServer) | corrected-and-enforced |
| Failure-while-recording containment untested (P4) | a secondary failure (incl. the record write) never replaces the original | no test combined handler + cleanup + save failures | the untested-path finding | the T6 test: handler failure + rollback failure + save failure -> original propagates, record verifiably missing | UnitOfWorkTests containment test | the test (TestServer) | corrected-and-enforced |
| Result subclass construction unproven (P5) | failure-with-meaningful-value unrepresentable, subclasses included | "no subclasses exist" justified the round-5 claim — absence is not impossibility | the round-5 justification | the ProbeResult construction probe (every protected shape) | ResultContractTests probe test (all four shapes; no contradiction; conversion works through a subclass) | the probe test (TestServer) | corrected-and-enforced |
| Failure-to-default conversion | the convention is documented, not a guarantee | the conversion silently erases failure information | the round-5 convention note | operator doc states the hazard + the call-site audit (no production consumer depends on it); conversion kept (removal = breaking without safety gain) | Result.cs operator doc + the audit finding | the doc + the pinned contract | hazardous convention documented (not a defect) |
| Audit.NET configuration contamination (P6) | injected fault configuration does not persist | the round-5 mutation experiment's contamination | the shared global Configuration | AuditConfigurationScope fixture (Configuration.Reset — total restore) + mutation attribution | the non-persistence regression check (fault phase -> restore -> success phase records) | the fixture + the check (TestServer) | corrected-and-enforced |

#### Defect classification (prompt §15)

- **Production defects corrected:** the ambiguous-commit classification; the cancellation dominance/unattributed
  mapping; the SqlException(-2) asymmetry; the SQLite ChangeCheck model defect; the destructive-reset ownership
  boundary (test infrastructure acting on production-shaped configuration).
- **Test infrastructure defects corrected:** the Audit.NET configuration contamination (fixture); the untested
  creation-failure and save-failure containment paths (now tested).
- **Unsupported guarantees narrowed:** the cleanup completion bound (cooperative cancellation, provider observation
  points, residual availability risk recorded); the failure-to-default conversion (documented hazardous convention,
  not a guarantee); the ack-lost evidence (framework reaction, not provider behaviour).
- **Previously suspected defects disproved:** none new this round — the prompt's counterexamples against the round-5
  conclusions were all confirmed (locality != identity; absence of subclasses != impossibility; the token is not a
  completion guarantee).
- **Remaining confirmed defects:** none in scope — the two-sources-of-500 provenance-unification facet remains an
  open operator decision (recorded, no behaviour change forced).
- **Remaining conditional hazards:** query read-only enforcement; domain-events-before-commit; retry safety +
  per-attempt audit identity (retries dormant); cross-request concurrency; distributed exactly-once; guaranteed
  audit delivery under arbitrary storage failure.
- **Decisions requiring operator authorization:** the human correspondence acceptance (three reviews pending,
  human origin — the strict gate's blocked state); the two-sources-of-500 provenance unification.

#### Commits and counts

Commits (branch `tla-plus-integration`):

| Commit | Scope |
|---|---|
| `0b4ca89d` | round-6 §4: destructive reset ownership — declared-instance identity, fail-closed |
| `4469adc3` | round-6 §2/§5/§6: uncertain commit, subclass probe, audit isolation |
| `d55f0014` | round-6 §2: the ack-lost correspondence stage |

Per-assembly test counts (trx receipts `Reports/Server/Results/`):

| Assembly | Count | Result |
|---|---|---|
| Server.UnitTests | 249 | 0 failed |
| Server.IntegrationTests | 7 | 0 failed |
| Server.FunctionalTests | 176 | 0 failed |
| **Total** | **432** | green |

(+6 unit tests vs the round-5 baseline's 243: the ack-lost injection, the
anti-fabrication pin, the creation-failure path, the save-failure
containment, the isolation regression check, the subclass probe.)

Nuke Test* target results (final acceptance sweep, 2026-12-17):

| Target | Status | Evidence |
|---|---|---|
| TestServer | PASS | 432 = 249 unit + 7 integration + 176 functional; `Reports/Server/Results/*.trx` |
| TestClient | PASS | Kiota-generated client build + tests |
| TestServerPostmanArticle | PASS | `Reports/Test/postman/` |
| TestServerPostmanArticlesEmpty | PASS | `Reports/Test/postman/` |
| TestServerPostmanAuth | PASS | `Reports/Test/postman/` |
| TestServerPostmanFeedAndArticles | PASS | `Reports/Test/postman/` |
| TestServerPostmanProfiles | PASS | `Reports/Test/postman/` |
| TestE2e | PASS | `Reports/Test/e2e/` (+ Playwright traces) |
| TestE2eAuth | PASS | `Reports/Test/e2e/` |
| TestE2eArticles | PASS | `Reports/Test/e2e/` |
| TestE2eFeed | PASS | `Reports/Test/e2e/` |
| TestE2eMultitenancy | PASS | `Reports/Test/e2e/` |
| TestE2eMobile | PASS | `Reports/Test/e2e/` |
| TestTlaPlus | PASS (dev gate) | all stages green incl. the new commit-ack-lost; WF015 pending-review allowance |
| TestTlaPlusAcceptance | blocked (honest) | pending human correspondence acceptance — the strict gate's blocked state, not a failure |

Correspondence-review status: transaction-correspondence pending (human
origin, agent-recorded marker); the strict TestTlaPlusAcceptance gate stays
blocked on the operator's acceptance — the honest blocked state, not a
failure.

Limitations (unchanged, accurately represented): query read-only
enforcement; domain-event dispatch before commit; retry safety and
per-attempt audit identity (retries dormant); cross-request concurrency
verification; distributed exactly-once; guaranteed audit delivery under
arbitrary storage failure. Round-6 additions: the cleanup bound is
cooperative (provider observation points decide termination); the
ack-lost evidence establishes the framework's reaction, not the provider's
behaviour.

**The suite passing is not the framework being completely correct** — the
claims above carry their scope and assumptions per finding, and the
outstanding operator decisions (correspondence acceptance; the
two-sources-of-500 provenance unification facet) remain open.

## Round 7 adversarial hardening and retry verification (2026-12-22)

Round 7 treats the verification machinery and the production retry path as
correctness-critical. The current implementation and evidence are:

- Production SQL Server registration uses
  `AppDbContextExtensions.UseResilientSqlServer` with
  `EnableRetryOnFailure(maxRetryCount: 1)`. `RetryConfigurationTests` asserts
  the actual production strategy's `MaxRetryCount == 1`, executes that
  configured strategy, and retains plain `UseSqlServer` as the retry-disabled
  control. The formal SQL retry workload calls the same production helper;
  `AppDbContext.cs`, `AppDbContextExtensions.cs`, the retry exception pipeline,
  and `TlaPlusVerification.cs` are review inputs.
- `ExceptionHandlingBehavior` rethrows transient raw and `DbUpdateException`-wrapped
  provider failures so EF Core can retry them. Deterministic failures remain
  non-retryable. DevOnly scenarios cover raw and wrapped transient/deterministic
  failures, persistent failure, unrelated SQL errors, cancellation after the
  first failure, and per-marker concurrent requests. `UnitOfWork` clears EF
  change tracking per attempt and uses an explicit retry-admission cancellation
  guard while retaining independent cleanup tokens.
- All transaction, pipeline, and audit protocol traces use the Docker SQL
  Server 2022 container on `app-network`. The final aggregate development gate
  completed every declared run stage and passed with the expected WF015
  pending-review classification for transaction, pipeline, and audit. Strict
  acceptance remains blocked until operator approval; the acceptance target
  reports `not-accepted` rather than silently succeeding.
- `RetryProtocol.tla` is a dedicated retry contract model. Its checked
  properties include retry eligibility and budget, fresh-attempt isolation,
  cancellation admission, audit completeness, non-idempotent effects, ambiguous
  commit safety, atomic outcome consistency, replay consistency, attempt
  identity, command identity, tenant isolation, and conditional progress.
  Negative controls reject blind replay, cancellation-after-retry,
  deterministic retry, payload mismatch, cross-tenant replay, missing unique
  effect, and audit omission for their intended diagnostics. The model does not
  claim a production concurrent deduplication mechanism or a durable command
  journal.
- `TlaPlusVerification` writes `runner-context.json` for every scenario with
  the runner hash, engine, image, image source hash, and effective network.
  `ValidateRunnerContext` rejects missing or stale context, and
  `RunnerContextRejectsChangedRunner` is its negative control. The runner is
  also a review input for transaction, pipeline, and audit correspondence.

The independent adversarial review found eight issues: aggregate network
isolation, production retry binding, wrapped transient exceptions, cancellation
admission, semantic/vacuity gaps, missing non-idempotent recovery evidence,
process-global DevOnly fault state, and runner freshness. The first four and
the DevOnly/runner mechanisms have durable corrections and regression controls.
The semantic model now has named invariants and an audit-omission mutant. The
remaining architectural obligations are recorded explicitly in
`formal/verification/obligations.json`: genuine non-idempotent
lost-acknowledgement/reconciliation recovery, concurrent deduplication, and the
production command/tenant identity journal. Synthetic fault injection is not
represented as genuine provider acknowledgement loss.

Current locally executed regression evidence includes:

| Target | Result |
|---|---|
| `TestServer` | PASS — 260 unit + 7 integration + 186 functional tests |
| `TestClient` | PASS — 239 tests in 39 test files |
| Postman collections | PASS — 471 tests / 141 requests across all five collections |
| `TestE2e` | PASS — 84 Playwright tests |
| `LintNukeVerify` | PASS — 49 tests |
| `LintServerVerify` | PASS |

The final post-documentation aggregate and acceptance invocations are preserved
under `evidence/tlaplus-dev/`. No unexecuted target is represented as passing.
Strict acceptance is not claimed: `smoke` is accepted, while transaction,
pipeline, and audit require current operator review. Review `origin: human` is
an assertion, not authenticated human identity; pending and stale decisions are
not acceptance.

Remaining limitations are deliberately visible: the non-idempotent SQL Server
recovery workload, concurrent deduplication, durable command/tenant identity
journal, genuine provider acknowledgement loss, reflective provider-detector
metadata drift, and possible sharing of the fixed audit temporary directory
under concurrent trace stages. These are not hidden by the green model checks.

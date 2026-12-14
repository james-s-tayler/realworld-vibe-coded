# Formal verification report

**Scope:** the core request execution framework — MediatR pipeline
composition, `TransactionBehavior` / `IUnitOfWork` / `UnitOfWork`, the
`Result<T>` contract, and the Audit.NET audit infrastructure.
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
  canonical `TestTlaPlus` aggregate (house style: everything CI runs is a
  `Test*` NUKE target): per scenario it sequences preflight (`doctor`), the
  verification `run` and the acceptance policy (`accept`) by driving the
  tlalink-container runner from C#; `TestTlaPlusAcceptance` is the strict
  promotion gate; `--TlaScenario` / `TLALINK_SCENARIO` selects one scenario.
- **`.husky/pre-commit`** — `TestTlaPlus` runs on staged formal-surface
  changes; fail-closed (missing toolchain fails the commit). Measured suite:
  ~25 s warm / ~45 s cold.
- **`.github/workflows/ci.yml`** — `formal` path filter + the
  `formal-verification` job: sibling `tlalink-container` checkout, pinned
  image build, `./build.sh TestTlaPlus`, evidence artifact.
- **Docs + agent rules** — `Docs/System/FormalVerification/` (this report +
  the harness document), `.claude/rules/formal-verification.md`, CLAUDE.md
  index entries.
- **No production source was modified.** The framework's C# is referenced,
  never edited; defects are findings, not silent fixes (see §6).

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
  bonus-round infrastructure of its own; Conduit's suite (max 370 states,
  ~45 s) leaves no room for acceleration to pay off, so the canonical path
  stays TLC-on-CPU and the parity evidence records compatibility. Porting
  the qualification harness is a follow-up (§11).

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
| `SingleTerminalOutcome` | exactly one terminal outcome per attempt | model-checked |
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
| `HandlerExceptionsConverted` | handler exceptions never escape as infra exceptions | model-checked |
| `InfraExceptionsEscape` | infrastructure exceptions bypass the conversion | model-checked + control (routing) |
| `ResultPropagation` | the handler's Result reaches the response unchanged | model-checked + control (drift) |
| `ResponseConsistency` | response class matches the Result | model-checked |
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
  framework sources — referenced, never modified), compiled by TlaLink's
  Roslyn stage against 299 references (the 158 built-server DLLs plus the
  container's shared-runtime AspNetCore assemblies — framework-provided
  packages are absent from `bin/`), with `formal/ImplicitUsings.cs`
  restating the build's global usings (TlaLink compiles without MSBuild).
- **Bindings (seven, tool-emitted symbol ids):** `BeginAttempt1` ← the
  command-path entry log in `TransactionBehavior.Handle` (invoke);
  `TransactionCreated` ← the `Transaction started` log in
  `UnitOfWork.ExecuteInTransactionAsync` (invoke — after transaction and
  audit-scope creation); `HandlerRunning` ← the operation invocation
  (invoke); `HandlerSucceeds` ← the operation declaration (complete — the
  result-recording moment); `CommitIssued` / `CommitConfirmed` /
  `CommitFailsBeforeCommit` ← the `transaction.CommitAsync` statement
  (invoke / commit / fault — the fault capture is what discriminates the
  failure execution). Three placements deviate from the ideal token because
  of documented TlaLink capability limits (lambda-carrying statements are
  not capture sites; `await using` declarations are not completion points;
  `if` statements are not capturable) — each deviation lands on the
  semantically equivalent moment, and the limits are recorded here rather
  than worked around.
- **Workload (`formal/TransactionTrace.cs`):** real MediatR DI registration
  (handlers from the workload assembly, the four behaviors closed-generic
  in `MediatrConfigs` order), real `UnitOfWork` + `AppDbContext` on
  in-memory SQLite (the `UnitOfWorkTests` recipe), Audit.NET file provider
  with `InsertOnEnd`. `healthy` mode sends `TestCommand` through `IMediator`
  — the full pipeline runs; `corrupt` mode drives `IUnitOfWork` directly,
  bypassing `TransactionBehavior`; `commit-failure` mode closes the
  transaction's connection in the handler so the commit throws and the
  failure captures fire.
- **Outcomes:** `transaction-trace` — six events recorded in causal order
  (BeginAttempt1 → TransactionCreated → HandlerRunning → HandlerSucceeds →
  CommitIssued → CommitConfirmed), TLC validated the execution against the
  model (15 states generated / 7 distinct; witness found): **conforms**.
  `transaction-trace-corrupt` — five events (no BeginAttempt1); from Init
  (`txState = "Idle"`) no emitted event can match (the only exit from Idle
  is the unemitted BeginAttempt1): **rejected, TL511**, pinned text *"The
  complete recorded execution has no witness in the selected model and
  hidden-step assumptions."* — the task plan's "remove a required
  implementation observation" mutation, detected at the conformance layer.
- The generated capture build: 0 errors; the CS0436 type-conflict warnings
  (instrumented sources vs. the same types in the referenced server
  assemblies) are inherent to instrumenting types that live in a referenced
  DLL, and MSB3277 version-conflict noise comes from the full-bin reference
  list — warnings only; the workload runs clean.
- **Failure-path conformance** (`transaction-trace-commit-failure`, mode
  `commit-failure`): the handler closes the physical connection the
  transaction holds, so the commit issued on the success branch throws —
  the CommitAsync statement's *fault* capture fires (`CommitFailsBeforeCommit`,
  bound at the same token as CommitIssued/CommitConfirmed: invoke → complete
  → fault) instead of the complete capture. The unit of work's catch branch
  rethrows and the exception escapes the pipeline (the InfraExceptionsEscape
  routing); the workload expects the escape. Recorded trace:
  BeginAttempt1 → TransactionCreated → HandlerRunning → HandlerSucceeds →
  CommitIssued → CommitFailsBeforeCommit (fault) — a valid model execution,
  **conforms**. Success and failure paths are both exercised at the
  conformance layer (plus the corrupt control for removed observations).
- **A fourth capability limit, recorded not worked around:** the
  Result-failure record (handler returns an unsuccessful Result → rollback
  branch) has no bindable capture site. The record moment is the
  `if (result.IsSuccess)` check — an IfStatement, not capturable — and the
  only pre-decision token (the operation declaration's complete point) is
  shared between outcomes, so it fires identically on success and failure
  runs. Branch-discriminating record capture would need statement-level
  branch selection, which TlaLink's capture grammar does not offer; the
  failure worlds are therefore carried by the model controls (rollback
  invariants) and the commit-failure trace above, which the fault point
  discriminates honestly.

**Pipeline composition** (`RequestPipeline.tla`, target `ConduitPipeline`,
eight bindings): the same real pipeline run emits the phase lifecycle —
recorded trace `SendCommandRequest → EnterLogging → EnterTransaction →
InvokeHandler → HandlerSucceeds → DecideTransaction → ExitFromTransaction →
ExitLogging` (behavior entry/exit anchored at each behavior's first/last
observable statement, e.g. `EnterLogging` at `Stopwatch.StartNew()` in
`LoggingBehavior.Handle`). Stage `pipeline-trace` (component-pipeline.json,
`depends_on` pipeline-model): **conforms**; the pipeline scenario is
`accepted`.

**Transaction auditing** (`TransactionAudit.tla`, target `ConduitAudit`,
six bindings): the workload's handler performs one repository mutation and
auto-saves inside the open transaction (PV014-faithful — the analyzer's
command contract), so the audit lifecycle is exercised for real: recorded
trace `BeginAttempt1 → FlushEntityEvents → HandlerSucceeds → StartCommit →
CommitConfirmed → WriteOutcomeRecord`. Stage `audit-trace`
(component-audit.json, `depends_on` audit-model): **conforms**; the audit
scenario is `accepted`. The audit scope's disposal-time persistence is
approximated by the last pre-disposal observable (`WriteOutcomeRecord` at
the commit confirmation) — the scope disposal itself is a `await using`
declaration, not a completion point (the recorded capability limit); the
approximation is recorded in the spec's binding comment.

## 6. Discovered defects

Classified per the task plan (confirmed implementation defect / formal
specification defect / missing implementation observation / tooling
limitation / ambiguous intended contract / unsupported environmental
assumption / potential future enhancement). Evidence paths; none fixed in
place — decisions with materially different semantics are left visible.

1. **Vacuous test assertion — confirmed test defect.**
   `UnitOfWorkTests.ExecuteInTransactionAsync_WithErrorResult_ShouldNotInsertAuditEvent`
   filters audit events by `EventType == "Transaction"`, but the recorded
   type is `DatabaseTransactionEvent` — the filter never matches, so the
   assertion passes vacuously. The failure path *does* write a RolledBack
   record. Fixing the assertion requires choosing what the error path should
   promise (no event vs. a RolledBack event) — a semantic decision left for
   human review. (Evidence: App/Server/tests/Server.UnitTests/Infrastructure/
   UnitOfWorkTests.cs; the model guards the inverse via `NoFalseRollback`.)
2. **Audit outcome record discarded on the exception path — confirmed
   implementation defect against the audit contract.**
   `UnitOfWork`'s catch path discards the `DatabaseTransactionEvent` while
   entity-level `EntityFrameworkEvent`s persist (AuditScopes do not nest;
   Audit.EntityFramework owns those scopes). A rolled-back or ambiguous
   mutation can leave a trail of entity events with no outcome context.
   Modelled both ways: the positive scenario requires the stronger audit
   infrastructure; `audit-control-persistence`/`audit-control-soundness`
   prove the invariants catch the current gap.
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

9. **Functional-test fixture: startup-migration conflict on a fresh
   database — newly discovered defect (framework/environment), pre-existing
   to this branch.** Evidence: `TestServer` runs Server.UnitTests 162/162
   and Server.IntegrationTests 7/7 green, while Server.FunctionalTests
   fails 156/156 at `ApiFixture` initialisation —
   *"There is already an object named 'Tags' in the database"* thrown from
   `AppDbContext.Database.MigrateAsync()` (`MiddlewareConfig.cs:113`) during
   the app's startup migration. Reproduced with a fresh empty `Conduit`
   database and with no database at all; the database stays at 0 tables
   after the run; the failure window is ~150 ms. Mechanism (evidence-
   backed hypothesis): two contexts (`AppDbContext`, `TenantStoreDbContext`)
   share one assembly (`Server.Infrastructure`) with migrations split across
   two namespaces; `TenantStoreDbContext` falls back to `DefaultConnection`
   when `TenantStoreConnection` is unset
   (`InfrastructureServiceExtensions.cs:27`) — both contexts' `MigrateAsync`
   run against the same database at startup
   (`MiddlewareConfig.cs:110-113`, tenant store first); and
   `TenantStoreDbContextModelSnapshot` exists in two locations (root
   `Migrations/` and `Data/TenantStoreMigrations/`), so snapshot/lineage
   resolution is ambiguous. The official migration flow
   (`Test/Migrations/run-apply-migrations.sh`) applies AppDbContext *first*
   and the tenant store second — ordering is load-bearing, and the
   startup order plus assembly-wide migration application produces the
   `CREATE TABLE Tags` conflict. Pre-existing to this branch: the branch's
   diff over `App/Server/` is zero lines (`git diff <base>..HEAD --
   App/Server/`). Fix options (startup order, a dedicated tenant-store
   database, snapshot de-duplication) are materially different semantics —
   left visible for human review, per the task plan's handling rules.
   Environment notes for running `TestServer` on this host: docker-socket
   access via the rootless podman socket (`DOCKER_HOST=unix:///run/user/1000/podman/podman.sock`),
   `~/.dotnet/tools` on PATH (liquid), and a .NET 9 runtime for the liquid
   report tool (the host has 10 — report generation exits 150; the test
   results themselves are in the trx logs).

No formal specification defect was found: every control rejects for the
reason the property predicts, and no invariant had to be weakened to make a
world pass.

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
model). Valid executions are accepted by the healthy trace stage (§5).
No mutated production code remains in the working tree: every defect lives
in a `.cfg` knob or the trace workload's mode switch.

**Where TlaLink alone cannot test** (Result→HTTP mapping, endpoint
composition): existing mechanisms — `ErrorHandlingTests`, functional tests,
registration tests — carry those properties (noted per-property in §4).

## 8. Verification performance

| Scenario | Max distinct states (TLC) | TLC generated | Suite stage |
|---|---|---|---|
| smoke | 9 | 9 | model |
| transaction | 370 | 2,041 | model |
| pipeline | 112 | 122 | model |
| audit | 83 | 462 | model |

- **Backend:** TLC on CPU (the canonical path; every model is small enough
  for exhaustive exploration — no symmetry reduction, no bounds beyond the
  declared domains).
- **WarpSpec differential parity (0.3.2, CPU backend, `--cpu --json`):**
  verdict + state counts match TLC exactly on all four models — smoke 9/9,
  transaction 370/2,041, pipeline 112/122, audit 83/462, all `result: ok`
  (= TLC no-error). The reference project's GPU/Berth result-store
  integration is not wired into Conduit's canonical path: the suite's
  largest model is 370 states (~1 s of model checking), so acceleration has
  no headroom to pay off; CPU remains available and authoritative (task
  criterion). The parity evidence is the compatibility qualification;
  porting the reference's qualification harness is a follow-up.
- **Suite runtime:** ~25 s warm (result store caches stage outcomes by
  model+config fingerprint), ~45 s cold; the full gate including the trace
  stages and the server build ~62 s (warm server build). Pre-commit runs
  the full suite inside the 300 s budget; CI runs the same target.
- **Conformance coverage:** all three protocol specs are bound to real
  C# — the transaction lifecycle (healthy + corrupt + commit-failure
  traces), the pipeline composition (healthy trace) and the audit
  infrastructure (healthy trace) (§5).

## 9. Limitations and assumptions

**Limitations:**
- Bounded domains by design: attempts ≤ `MaxAttempts` (2 in the checked
  worlds), entity events ≤ 2, single command/query per run — protocol
  shapes, not a scalability study.
- Correspondence reviews are not yet recorded for any stage — model-level
  and trace alike. The trace stages' claim is the TLMatch validation of
  the recorded execution against the model; the review mechanism
  (fingerprinted against the bound sources; a bound-source change re-opens
  the review — WF015) is available and recording the reviews is the
  documented next step (§11).
- Query-path and failure-path conformance drives (query bypass, rollback,
  ambiguous commit, exception-path audit discard) are not yet bound — the
  healthy commit path is; each needs its own workload mode + bindings.
- The audit framework is abstracted to event records (type, status,
  correlation, uniqueness); Audit.NET's internal scope machinery is not
  modelled, and the audit trace's `WriteOutcomeRecord` is the
  last-pre-disposal observable (the disposal itself is not a completion
  point — recorded capability limit).
- Cross-request interleaving (shared DbContext pools, connection contention)
  is out of scope — the models are per-request.
- CI prerequisite: `tlalink-container` must be pushed under the same GitHub
  owner (same prerequisite the reference documents); until then the
  `formal-verification` CI job fails at the sibling checkout.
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
| *(this commit)* | Pipeline + audit trace conformance (items 7-8): `pipeline-trace` + `audit-trace` stages, bindings, workload mutation, doc updates |

**Follow-ups:** query-path and failure-path conformance drives (query
bypass, rollback, ambiguous commit, exception-path audit discard — each
needs a workload mode + bindings); correspondence reviews
(`tlalink record-review` + human approval); the §6 implementation fixes
(each has a model knob that turns the gap into a rejected world); push
`tlalink-container` under the repo owner to activate CI; port the
reference's WarpSpec qualification harness if the suite grows.
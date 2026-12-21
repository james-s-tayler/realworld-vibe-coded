# Formal verification (TLA+ / TlaLink)

Selected framework properties are mechanically model-checked, with bounded
implementation correspondence and supplementary executable verification.
TLA+ model checking asks whether the implemented contracts hold under every
interleaving; TlaLink keeps the models, the C# implementation and the evidence
honest together; the `TestTlaPlus` Nuke target wires the full aggregate into
the normal engineering workflow. This is not a claim that the entire framework
is correct.

This document is the project half of the formal verification: what is
modelled, how each scenario is structured, how to run the suite, and where
the evidence lives. The per-property verification status, discovered defects,
assumptions and limitations live in
[`verification-report.md`](./verification-report.md).

## The harness

Everything runs in a pinned container (`tlalink-container`, a sibling checkout
at `../tlalink-container`), so no Java, PowerShell or .NET TlaLink install is
needed on the host. The Nuke engine (`Task/Runner/Nuke/TlaPlusVerification.cs`)
sequences the phases per scenario — preflight (`doctor`), the verification
`run` and the acceptance policy (`accept`) — by invoking the container's own
runner (`tlalink-container/scripts/run.sh`); Conduit keeps the reference
project's phase structure but drives it from C# (no Conduit-owned bash
layer).

```
./build.sh TestTlaPlus                           # FULL aggregate; overrides cannot reduce it
./build.sh TestTlaPlusScenario --TlaScenario audit  # one development scenario
./build.sh TestTlaPlusAcceptance                 # STRICT FULL aggregate; acceptance must be ACCEPTED
```

`TLALINK_SCENARIO` is consumed only by `TestTlaPlusScenario`; it never reduces
`TestTlaPlus` or `TestTlaPlusAcceptance`.

Each scenario's phases:

1. **doctor** — project preflight: the declared stages, their configurations
   and their reviews are checked for consistency (WF001–WF015). A stage whose
   configuration drifted from the approved bound fails here, before any model
   is checked (`config_sha256` pins in `verification/requirements.json`).
2. **run** — the verification run: every stage's TLC model check executes;
   each stage's outcome (passed / rejected with diagnostics / incomplete) is
   recorded under the scenario's evidence directory.
3. **accept** — the acceptance policy: every stage's observed outcome is
   compared against the outcome its requirement declares, including the
   expected rejections. A green run means every obligation is satisfied on
   current inputs — not merely that no model errored.

The suite fails closed: a missing container repo, image or engine is an error,
never a silent skip. Environment overrides (no machine-specific absolute paths
are committed): `TLALINK_CONTAINER_REPO` (the container checkout),
`TLALINK_IMAGE` (the image reference; default: the pin from the container
repo's `pins.env`), `TLALINK_ENGINE` (optional explicit override; Docker is the default), `TLALINK_EVIDENCE_ROOT` (the host evidence
root; default `evidence/tlaplus-dev`), `TLALINK_SCENARIO` (one scenario).

## The evidence layout

Evidence is **data, not source** — `evidence/` is git-ignored and the
pre-commit gate runs the suite instead of committing it. Each scenario's run
is preserved under its own directory:

```
evidence/tlaplus-dev/
  <scenario>/
    run/                 # this run's stages: result.json, TLC logs, traces
    acceptance.json      # the acceptance policy's verdict for this run
```

A run's output directory must be new (WF001): the engine removes the previous
`run/` so this one starts clean, while `acceptance.json` is rewritten per
execution. The result store (`tlc-store`) caches stage outcomes by model +
config fingerprint — unchanged models re-check in seconds; a changed model or
config is re-explored.

## Scenario structure

A scenario is a **component** (`formal/component-<scenario>.json`) that
declares a list of **stages**, the **check obligations** they discharge and
the **review obligations** that certify the C# correspondence. Every scenario
follows the same shape:

- **model** — the TLC model check of the specification's safety invariants.
  Expected outcome: `passed`.
- **negative controls** — mutation stages: a deliberate flaw (a knob flipped
  to its defect value) and TLC is expected to **reject** it with the pinned
  diagnostic code and text. A control that passes is as alarming as one that
  errors — it means the flaw no longer has a counterexample, so the property
  it guards has gone soft.
- **witnesses** — the liveness/progress check: each declared situation is
  reachable (settle-style escapes: the situation occurs, or the run settles
  into a regime where it can no longer arise). The original temporal witnesses
  are expected to `pass`. Dedicated negated-invariant reachability configurations
  are expected to **reject** with their named TLC2110 counterexample, while
  action-disabled controls are expected to `pass`.
- **trace** (as bound) — trace conformance: the real C# is instrumented at
  `(* @link ... *)` bindings and driven through a scenario; the recorded
  execution is checked against the model. Expected outcome: `passed`, with a
  **corrupt** negative control expected to be rejected (`TL511`: no witness
  in the model).

## The scenarios

### `smoke` — the wiring proof (`Smoke.tla`)

A miniature of the transaction protocol (commit gated on a successful handler
result; rollback discards effects) proving the harness end to end: project
schema, config pinning, model stage, one negative control, witness stage and
the acceptance policy. Small enough to read in one sitting; every later
scenario generalises its shape.

### `transaction` — the transaction lifecycle (`TransactionProtocol.tla`)

The core contract: a command opens a transaction, the handler runs inside
it, `result.IsSuccess` (Ok/Created/NoContent) authorizes the commit, an
unsuccessful Result authorizes the rollback; the EF Core execution strategy
wraps the lifecycle. Production now uses `AppDbContextExtensions.UseResilientSqlServer`
with `EnableRetryOnFailure(maxRetryCount: 1)`, so the configured bound is one
retry after the initial attempt (two total attempts). `ExceptionHandlingBehavior`
rethrows transient provider failures and `TransientRetryException` so the
strategy can make the retry decision; deterministic failures still become
Results. `UnitOfWork` clears EF change tracking at each attempt and applies an
explicit retry-admission cancellation guard while preserving independent
cleanup tokens. The audit scope is disposed with contained secondary failures;
an ambiguous commit (database landed, acknowledgement lost) remains its own
outcome. The dedicated `RetryProtocol.tla` model additionally checks retry
eligibility, budget, audit completeness, outcome consistency and identity
defect controls; it does not by itself prove a production command journal or
concurrent deduplication.

9 safety invariants — `TypeOK`, `NoCommitOnFailure`, `SuccessRequiresCommit`,
`SingleTerminalOutcome`, `TransactionCleanup`, `CancellationSafety`,
`RetryIsolation`, `NoDuplicateEffects`, `OutcomeSoundness` — plus progress
(`Settles`) and 5 reachability witnesses under fairness A1/A2. 8 negative
controls, each expected-rejected with a pinned diagnostic:

| Control | Knob | Expected diagnostic |
|---|---|---|
| `transaction-control-commit` | `CommitRequiresSuccess=FALSE` | `NoCommitOnFailure` violated |
| `transaction-control-no-unique` | `UniqueConstraintOnEffect1=FALSE` | `NoDuplicateEffects` violated |
| `transaction-control-ambiguous` | `MisreportAmbiguousAsRolledBack=TRUE` | `OutcomeSoundness` violated |
| `transaction-control-retry-state` | `RetryCarriesState=TRUE` | `RetryIsolation` violated |
| `transaction-control-cleanup` | `DisposalCanFail=TRUE` | `TransactionCleanup` violated |
| `transaction-control-cancel` | `CancelAbandonsCleanup=TRUE` | `CancellationSafety` violated |
| `transaction-control-premature` | `PrematureSuccess=TRUE` | `SuccessRequiresCommit` violated |
| `transaction-no-progress` | `ProtocolEnabled=FALSE` | `WitnessAttempted` violated (TLC2116) |

Plus `transaction-realistic`: today's configured reality (single attempt,
retries disabled) — the safety properties hold in both worlds; only the
retry machinery differs.

Plus the **trace conformance** quartet: `transaction-trace` (one real
command execution through the real MediatR pipeline — `TransactionBehavior.cs`
+ `UnitOfWork.cs` instrumented at eight bindings, driven by
`TransactionTrace.cs` — validated against the model),
`transaction-trace-result-failure` (the handler returns an unsuccessful
Result after mutating and saving: the rollback branch runs, the branch's
post-rollback log is observed as `RollbackConfirmed`, the failure Result
survives the round trip — a valid failure execution, conforms),
`transaction-trace-corrupt` (the unit of work driven directly, bypassing
the pipeline entry: no witness in the model, rejected `TL511`), and
`transaction-trace-commit-failure` (the handler closes the transaction's
connection, the commit throws, the fault capture fires and the exception
escapes the pipeline — a valid failure execution, conforms; the fault is
classified as an unknown database outcome, not a confirmed rollback).
Details in the verification report §5.

### `pipeline` — the MediatR composition (`RequestPipeline.tla`)

The pipeline COMPOSITION: `Tracing -> Logging -> Transaction ->
ExceptionHandling -> Handler` (first-registered = outermost; MediatR reverses
the DI order), the command-vs-query routing, the exception-conversion vs
escape routing, result propagation and the response path. The transaction's
internal lifecycle is TransactionProtocol's — the pipeline reuses its
settled-outcome vocabulary, not its internals (`ResultVocab.tla` carries the
shared `IsSuccess` rule).

11 safety invariants — `TypeOK`,
`RequiredBehaviorsCannotBeBypassed`, `PipelineOrdering`,
`QueryDoesNotOpenOwnedTransaction`, `QueryDoesNotWrite` (the assumption
audit: the framework does not make queries read-only),
`ExceptionMappingCorrectness`, `HandlerExceptionsConverted`,
`InfraExceptionsEscape`, `ResultPropagation`, `ResponseConsistency`,
`NoPrematureSuccessResponse` — plus progress and 4 witnesses. 8 controls:
reorder, skip, query transaction, query write, map-to-success, result drift,
premature response, routing.

Plus the **trace conformance** stage `pipeline-trace`: the same real
pipeline run that drives the transaction trace emits the phase lifecycle
(eight bindings over the behavior sources — entry/exit anchored at each
behavior's first/last observable statement; the handler completion is
bound outcome-agnostic as `HandlerCompleted`, the result branches hidden) —
the recorded execution `SendCommandRequest → EnterLogging → EnterTransaction
→ InvokeHandler → HandlerCompleted → DecideTransaction → ExitFromTransaction
→ ExitLogging` conforms to the model.

### `audit` — durable effects vs audit records (`TransactionAudit.tla`)

The Audit.NET independence problem documented in UnitOfWork's NOTE comment:
AuditScopes do not nest, Audit.EntityFramework owns the EntityFrameworkEvent
scopes, the UnitOfWork's DatabaseTransactionEvent is written at disposal,
discarded on the exception path — and entity events survive rollback. 8
safety invariants (audit soundness, attempt isolation, outcome consistency,
no-false-rollback, missing-evidence-is-not-success, correlation integrity,
record uniqueness), progress + 5 witnesses, 8 controls. Two controls replay
the current implementation's gaps (exception-path discard; untagged entity
events): the positive scenario models the audit infrastructure the contract
requires, and the controls prove each invariant catches the gap.

Plus the **trace conformance** stage `audit-trace`: the workload's handler
performs one repository mutation and auto-saves inside the open transaction
(PV014-faithful), so the audit lifecycle is exercised for real — the
recorded execution `BeginAttempt1 → FlushEntityEvents → HandlerCompleted →
StartCommit → CommitConfirmed → WriteOutcomeRecord` conforms to the model.
`WriteOutcomeRecord` is bound to the workload's post-execution verification
of the ACTUAL persisted record (the file provider's JSON, read back after
the scope disposal — not the pre-disposal stamp the previous binding used):
the stage fails unless the persisted `DatabaseTransactionEvent` carries the
mode's expected `TransactionStatus`. Audit.NET's serializer flattens custom
fields to the event root (probe-verified); the verifier reads that shape.

## Obligations and reviews

Native TLC outcomes alone do not establish that a model corresponds to the
C#. Each spec carries **review obligations** (`component-*.json`
`obligations[]`): an explicit, reasoned review assertion recorded with
`tlalink record-review`, fingerprinted against the evidence files it relies
on. A review goes stale when any fingerprinted input changes, and the
acceptance policy (WF015) refuses to accept a scenario whose review is
missing or stale — so a change to a bound source re-opens the review.
Until the required authority approves, the honest state is
`disposition: "pending"`: the suite reports HUMAN REVIEW PENDING (mechanical
verification completed; acceptance not granted), and
`TestTlaPlusAcceptance` fails with the cause named.

The three substantive components carry one correspondence obligation each
(`transaction-correspondence`, `pipeline-correspondence`,
`audit-correspondence`) — claim, assumptions and fingerprinted inputs
(bound sources, model, config, scope) in the component JSON. The recorded
decisions use **human origin** with **pending disposition**: the implementing
agent records an honest pending marker on the strength of the adversarial spec
review (`spec-review-notes.md`) and the trace evidence. The operator-only
acceptance path later records the accepted decision and its current
fingerprints; origin-mismatch, stale or rejected decisions fail closed. The
authority level remains disclosed in the decision file (`reviewer`, `origin`,
`rationale`). The smoke
component carries no obligation: its claim is the wiring proof (the
miniature protocol generalises into the transaction lifecycle), not a C#
correspondence.

## The formal vocabulary

The specs establish a small, reusable vocabulary for reasoning about
application execution — consistent meanings across modules, bindings and
tests (the task plan's Phase 5):

| Concept | Where it lives | Meaning |
|---|---|---|
| Request / Command / Query | `RequestPipeline.tla` (`RequestKind`) | the two request shapes; commands open a transaction, queries bypass it |
| Logical operation | `TransactionProtocol.tla` (`operation`) | the handler's effect, one logical step inside the transaction |
| Execution attempt | `TransactionProtocol.tla` / `TransactionAudit.tla` (`attemptNo`) | one handler execution; retries increment it, state resets |
| Pipeline behaviour | `RequestPipeline.tla` (behaviour phases) | the four registered behaviors as ordered phases |
| Handler | all specs (`handlerResult`, `HandlerRunning/...`) | the command's business logic inside the transaction |
| Transaction | `TransactionProtocol.tla` (`txState`), `TransactionAudit.tla` (`dbOutcome`) | the database transaction: opening, open, committing, committed/rolled back/ambiguous |
| Durable effect | `TransactionAudit.tla` (`entityEventCount`) | entity-level mutations recorded by the audit infrastructure |
| Result | `ResultVocab.tla` | the `Result<T>` contract: `IsSuccess` defined once (Ok/Created/NoContent), response classes |
| Exception | `TransactionProtocol.tla` (`HandlerThrows*`), `RequestPipeline.tla` | handler exceptions (converted) vs infrastructure exceptions (escape) |
| Cancellation | `TransactionProtocol.tla` (`CancelRequest`, `CancellationSafety`) | token cancellation mid-flight |
| Response | `ResultVocab.tla` (response classes), `RequestPipeline.tla` (`SendResponse`) | what the endpoint sends |
| Audit record | `TransactionAudit.tla` (`outcomeStatus`, `outcomeRecordCount`) | the outcome record written at scope disposal |
| Correlation identity | `TransactionAudit.tla` (`correlationOk`) | the identity tying records and entity events to the attempt |

`ResultVocab.tla` is the shared module: the pipeline and audit specs extend
it, so the success rule is defined once and means the same everywhere.

## Working with the suite

**Interpreting a model-checking counterexample.** A rejected stage's
`result.json` names the violated property and the diagnostic (`TLC2110`
invariant, `TLC2116` temporal); the TLC log carries the state trace — the
sequence of actions from Init to the violation. Read it against the spec's
action definitions (each action's guard is the enabled-condition of one
step); the knob values in the stage's `.cfg` tell you which world was
checked. For expected-rejected controls, the counterexample *is* the point:
it shows the defect class the control guards.

**Interpreting TlaLink conformance failures.** Trace stages classify
failures by code: `TL511` — the recorded execution has no witness in the
model (a bound event fired in an order/state the spec forbids — the corrupt
control's intended outcome); `WF004` — a configuration drifted from its
pinned hash; `WF015` — a requirement unsatisfied (including a pending or
stale review). The stage's `execution/` and `validate/` directories carry
the instrumented copies and the validation log.

**Introducing a new formal property.** Add the definition to the spec
(action guards + the invariant/property), the header charter's inventory,
and a `requirements.json` entry (expected outcome; for a control, the
pinned diagnostic). If the property needs a defect world, add a knob +
control `.cfg` and re-pin. Run `./build.sh TestTlaPlus --TlaScenario <s>`
until green, then commit.

**Adding implementation bindings.** Bindings are `(* @link ... *)` comments
above the model action (`bind` entries name the target alias, the C#
declaration's Roslyn documentation ID — emitted by `tlalink symbols find`,
never synthesized — plus syntax-kind and token selectors; `capture`
entries carry actor/operation/point/classification). `scope.json` lists
the required bindings per target; a required binding with no capture (or
vice versa) fails preflight. Use the container's source-navigation skill
for symbol discovery; the trace stage compiles the bound sources with the
project's compiler block, so restated global usings (`formal/ImplicitUsings.cs`)
must mirror the real build.

**Which changes require specification updates.**
- Any `.cfg` byte change → re-pin `config_sha256` in requirements.json.
- A model action's meaning or guard → the header charter + any bound
  trace stage's bindings (fingerprinted reviews re-open).
- A bound C# source change (TransactionBehavior, UnitOfWork) → the
  correspondence review goes stale (WF015) — re-record and re-approve.
- A new requirement/obligation → component JSON + requirements.json +
  the scenario's Scenarios declaration.
- A new scenario → component JSON, project scenarios list, requirements,
  and `TlaPlusVerification.Scenarios`.

**Guarantees outside formal verification:** Result→HTTP status mapping
(endpoint layer — functional tests), endpoint composition, client-side
behaviour, cross-request resource contention, Audit.NET's internal scope
machinery, and anything the §9 assumptions list excludes.

## Execution time and the pre-commit decision

Measured on this host: the full four-scenario aggregate, including trace
stages and the server build the bound sources compile against
(`DependsOn(BuildServer)`), takes **~2–3 minutes** with a warm server build;
a cold machine adds the server build itself. The expanded witness and trace
controls are included in that measurement.
That lands inside the reference project's 300 s pre-commit budget —
over-budget runs warn, they never silently skip. The reference project's
operator decision for its own suite (full suite in pre-commit, 300 s
budget, warn-only) is the house pattern: the pre-commit hook
(`.husky/pre-commit`) delegates to `GitPreCommitFormal`. That Nuke target
derives the declared component surface from the TlaLink declarations and
includes the entire `App/Server/src` production tree and all `Task/Runner/Nuke`
infrastructure trees, so transitive dependencies and build-input changes cannot
escape. It rejects every unstaged or untracked surface input, including ignored
declared inputs, and runs the
FULL `TestTlaPlus` aggregate when required. Missing toolchains and discovery failures fail the commit;
they are never silent skips.

**Local-only acceptance.** The CI job that mirrored this target was removed
with the local-only decision: the pinned `tlalink-container` image is a
local/pre-commit concern, and CI keeps the test matrix (TestServer,
TestClient, E2E, Postman) without the formal-surface prerequisite. The
prerequisite that remains is local: the sibling `tlalink-container` repo
with its pinned image (`tlalink-container:local`, engine docker on this
host).

## Running it

```
./build.sh TestTlaPlus                         # FULL aggregate
./build.sh TestTlaPlusScenario --TlaScenario transaction  # development only
./build.sh TestTlaPlusAcceptance               # strict FULL authorized acceptance
```

Evidence per scenario: `evidence/tlaplus-dev/<scenario>/run/` (stage
`result.json` + TLC logs) and `acceptance.json`. Stage diagnostics are
machine-readable (`diagnostics[].code`): `TLC2110` invariant violation,
`TLC2116` temporal property violation, `TL511` trace rejected, `WF004`
config drift, `WF015` requirement unsatisfied (incl. pending reviews).
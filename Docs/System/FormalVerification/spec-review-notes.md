# Spec review notes — adversarial pass over the four TLA+ modules

**Working note** (not committed; orchestrator integrates). Review of
`formal/TransactionProtocol.tla` (702 l, 9 inv), `formal/RequestPipeline.tla`
(570 l, 11 inv), `formal/TransactionAudit.tla` (532 l, 8 inv),
`formal/ResultVocab.tla` (50 l), plus Smoke.tla, all 34 `.cfg` files,
`verification/requirements.json`, `scope.json`, component JSONs —
cross-checked against the C# (TransactionBehavior, UnitOfWork,
ExceptionHandlingBehavior, MediatRConfigs, Result/ResultStatus,
LoggingBehavior, TracingBehavior) and against `evidence/tlaplus-dev/` run
results. Analysis only; no `.tla`/`.cfg`/`.json` file was modified.
Method per the `tla-modeling` skill (property inventory, vacuity, mutation
controls, assumption audit, witness escapes) and
`tlalink-container/skills/tla-modeling/references/tlc-gotchas.md`.

**Verdict summary:** the suite is strong — every one of the 34
`config_sha256` pins verifies against the actual cfg bytes; every control's
pinned diagnostic matches its `result.json`/`tlc.log`; the report's §4/§5/§8
counts (28 invariants, 7/8/6 bindings, 2041/370 · 122/112 · 462/83 · 9/9
states, trace 15/7 states + 6 events, TL511 corrupt) all check out. The
findings below are refinements, not rebuilds: one pin-vs-header control
mismatch, one under-modelled mutant, one retry over-generalisation, four
control-less tautologies, and several documentation/vocabulary drifts.

**Currency (round-3 reconciliation).** The counts above are the round-2
snapshot's; they predate the round-2/3 correspondence additions. Current:
bindings are **10** transaction (incl. `HandlerOutcomeObserved` — the
independent handler-outcome observation — and `CommandSettled`), **13**
pipeline (incl. the four query-path bindings) and **7** audit (incl.
`AuditPersistenceObserved`); the transaction model independently observes the
handler outcome (`observedOutcome`, report §13.1) and the query path is bound
(`pipeline-trace-query`); the audit-persistence failure is exercised by the
`audit-failure` trace mode. Current state spaces: transaction **784** distinct
(99,805 generated), pipeline **145** (65,014), audit **83** (4,030). The
per-invariant analysis below is the round-2 assessment and stands; its line
references are as of the snapshot.

---

## 1. Per-model, per-invariant review

Verdict key: **sound** / **questionable** / **defect**. "Control" = pinned
negative control in `requirements.json`. Line refs are the module's own.

### 1.1 TransactionProtocol.tla (9 invariants)

| Invariant | Meaningful? | Name accurate? | Failure-plausible + control reason sound? | Reachability | Assumptions baked in? | Verdict |
|---|---|---|---|---|---|---|
| `TypeOK` (605–621) | Yes — guards every bounded domain (`attemptNo ∈ 0..MaxAttempts`, `effects*Commits ∈ 0..MaxAttempts`, set subsets, `committedAttempts ⊆ 1..attemptNo`) | Yes | No control (house pattern for TypeOK); structurally a shape guard | Trivial | No | **sound** |
| `NoCommitOnFailure` (624–625) | Yes — the framework's core rule | Yes | **Positive-world truth is guard-enforced**: `CommitIssued`'s guard (380) bakes in `CommitRequiresSuccess ⇒ IsSuccess` and `handlerResult` is carried unchanged to `CommitConfirmed` (399). Falsifiable only via knob. Control `TransactionControlCommit` (FALSE) → pinned `NoCommitOnFailure` ✓, counterexample Failure→commit→confirm is the intended defect | Committed states reachable (trace `CommitConfirmed` conforms; 370-state graph) | The knob IS the conclusion — by design (mutation discipline) | **sound** (knob-driven; the control, not the positive run, is the proof) |
| `SuccessRequiresCommit` (629–630) | Yes — no settled committed outcome before confirmation | Yes (header 127–128 exact) | Positive world: true by construction — `CommitConfirmed` sets `dbOutcome` and `committedOutcome` **in the same action** (393–394), so only the `PrematureSuccess` knob (404–411) can break it. Control pinned ✓, intended reason | Committed reachable ✓ | Same knob-as-conclusion pattern | **sound** (knob-driven) |
| `SingleTerminalOutcome` (634–635) | Yes as a guard — but **unfalsifiable**: each attempt's linear phase chain (Opening→…→AttemptDone, one terminal path per attempt) and the sets' growth only with the *current* `attemptNo` make a double record structurally impossible; no knob decouples it | Yes | **No control, and none could exist** — the mutant space contains no violator | Sets reachable ✓ | Yes — the linearity of the phase machine is the assumption | **questionable** — tautology; report §4 lists it "model-checked" (true) but the verification contract asks for a negative control per important property. Either document as structural guard or add a decoupling knob |
| `TransactionCleanup` (638–639) | Yes | Yes | Control `TransactionControlCleanup` (DisposeFails leaves `disposed=FALSE ∧ ownedTx` at AttemptDone, 530–539) → pinned ✓ intended reason | AttemptDone reachable ✓ | No | **sound** |
| `CancellationSafety` (644–646) | Yes — cleanup race must not drop the outcome | Yes | Control `TransactionControlCancel` (abandoned cleanup → `dbOutcome="None"` at AttemptDone, 495–500) → pinned ✓ intended reason. Note `cancelDuringCleanup` only ever set during RollingBack (490–504); `CancelRequest` outside cleanup leaves it vacuous — correct scope | cancelDuringCleanup reachable ✓ (CancelDuringCleanupAction enabled in RollingBack) | No | **sound** |
| `RetryIsolation` (651–657) | Yes | Yes | Control `TransactionControlRetryState` → pinned ✓. Side observation: the mutant creates **dead-end states** (Open with carried non-Pending `handlerResult` — `HandlerRunning` guard 292 requires Pending, no other action enabled from Open) — harmless (`CHECK_DEADLOCK FALSE`) but shows the carried state cannot proceed | Opening-after-retry reachable ✓ | No | **sound** |
| `NoDuplicateEffects` (663–664) | Yes — effect-1 exactly-once; effect 2 harmlessly duplicated (invariant checks only effect 1 ✓) | Yes | **Emergent, not guard-enforced** — the counterexample needs the composition: ack-lost (effects increment, outcome stays None, 421–431) → retry → second commit. Control `TransactionControlNoUnique` → pinned ✓ (evidence gen=1274). The uniqueness knob's real interaction (HandlerDuplicateEffect1 vs HandlerSucceeds guards, 306/319–320) is genuinely checked | Duplicate path reachable ✓ | No | **sound** — the strongest invariant in the module |
| `OutcomeSoundness` (669–670) | Yes | Yes | Control `TransactionControlAmbiguous` → pinned ✓ intended reason | Ambiguous reachable ✓ (CommitAckLost enabled in Committing) | No | **sound** |

**Progress `Settles` (675–677):** holds under A1/A2. Two notes:
- **A2 is subsumed by A1**: `CleanupSettles` = {RollbackConfirmed,
  RollbackFails, DisposeTransaction} (595) ⊆ `StrategyProgress` (591–593).
  SF is strictly stronger than WF, so A2 adds strong fairness on a subset —
  not wrong, but the assumption inventory (117–121) presents A1/A2 as
  independent. Remove or document the subsumption.
- `StrategyProgress` **omits `PrematureSuccessSettle`** (404–411 vs 584–593).
  Harmless today (CommitConfirmed et al. are enabled in Committing; mutant
  worlds don't run liveness configs) but the omission is unexplained.
- Naming note: `SettleCommand` (545–553) fires with `committedOutcome="None"`
  (e.g. realistic world + ack-lost) — "settle" means "the strategy stops",
  not "an outcome is recorded". Defensible; worth one header sentence.

**Witnesses (688–701):** `WitnessAttempted` is the **only strict** witness —
deliberately (the no-progress control pins TLC2116 on it ✓). The other four
use the settle-style `<>[]NonArrival` escape (correct per tlc-gotchas §7;
legitimate non-arrival exists — rollback runs, ambiguity-free runs,
single-attempt runs). Consequence to record: escape-shaped witnesses are
**starvation-freedom claims, not reachability claims** — under TLC's
all-behaviour semantics they pass on every behaviour that settles without
the situation. Strict reachability of committed/retried/ambiguous states is
established only by state-space exploration (370 states), not by a pinned
property. Acceptable; document it.

### 1.2 RequestPipeline.tla (11 invariants)

| Invariant | Meaningful? | Name accurate? | Failure-plausible + control sound? | Reachability | Assumptions baked in? | Verdict |
|---|---|---|---|---|---|---|
| `TypeOK` (478–492) | Yes — `entered ∈ Seq(Behaviors)`, `Len ≤ 5`, domains | Yes | Shape guard | — | No | **sound** |
| `RequiredBehaviorsCannotBeBypassed` (495–497) | Yes | Yes | Falsifiable by SkipLogging — **but no pinned control asserts it**: `pipeline-control-skip` pins *"Invariant PipelineOrdering is violated."* and its 4-state/depth-3 counterexample stops **before Handler entry** (tlc.log has exactly one violation line), so RBCB's violation is never the reported reason. The knob doc (56–57) says "RequiredBehaviorsCannotBeBypassed must catch it" — true in the state space, unpinned in the control | Handler-entry states reachable ✓ | No | **questionable** — pin/header mismatch + RBCB teeth unpinned (see §4, finding F1) |
| `PipelineOrdering` (500–501) | Yes | Yes | Controls order ✓ and skip ✓ both pinned to it, intended reason | entered sequences reachable ✓ | No | **sound** — but see the mutant-shape defect below |
| `QueryDoesNotOpenOwnedTransaction` (504–505) | Yes | Yes | Control ✓ pinned ✓ | Query path reachable ✓ | `EnterTransaction` bakes "commands always open a tx" (233) — faithful to TransactionBehavior | **sound** |
| `QueryDoesNotWrite` (510–511) | Yes | Yes | Control ✓ pinned ✓. Honest **assumption audit**: the framework enforces nothing (the knob doc 60–65 says so) | QueryHandlerWrite reachable ✓ | The read-only convention is the assumption — documented | **sound** |
| `ExceptionMappingCorrectness` (514–515) | Yes | Yes | Control map-to-success ✓ pinned ✓; infra-conversion path also lands in MappedExceptionResults (384–385) ✓ | HandlerThrows reachable ✓ | Mapping targets are implementation facts (ExceptionHandlingBehavior catches verified) | **sound** |
| `HandlerExceptionsConverted` (519–520) | Yes as a claim | Yes — but the "order-robust" part is never tested across orders by a control | **Tautology**: `handlerException` is set only in `HandlerThrows`, which sets `converted` in the same action (280–281); no knob decouples them; no control (report lists model-checked only — consistent) | — | Yes | **questionable** — tautology; document or add a decoupling knob |
| `InfraExceptionsEscape` (525–526) | Yes | Yes | Control routing ✓ pinned ✓; the outermost world keeps pos/txOutcome and converts (383–386) — the continued-path modelling is careful | Infra failures reachable ✓ | No | **sound** |
| `ResultPropagation` (529–530) | Yes | Yes | Control drift ✓ pinned ✓ (drift maps Critical→Unavailable — identity drift, same class) | ✓ | No | **sound** |
| `ResponseConsistency` (533–535) | Yes as a claim | Yes | **Tautology**: `responseSent` is set by `ResponseClassOf(resultPropagated)` (403), by `SendEscapeResponse` (438, escaped disjunct) or by the guarded `PrematureSuccessResponse` (426); no knob flips success↔error class (drift preserves class). No control possible today | — | Yes | **questionable** — tautology |
| `NoPrematureSuccessResponse` (538–539) | Yes | Yes | Positive-world truth structural (commands must decide before exit: 332/341 guards); knob breaks it; control ✓ pinned ✓ | ✓ | Knob-as-conclusion pattern | **sound** (knob-driven) |

**Progress `SettlesPipeline` (544–545):** WF(PipelineProgress); exclusions
(QueryHandlerWrite, the three InfraExceptionAt, ResponseTransmissionFails,
PrematureSuccessResponse — 462–469) are documented environment-without-
fairness (83–84, 458–461). Justified. **Sound.**

**Witnesses (553–569): the weakest set of the three models.** All four are
escape-shaped; `WitnessQueryCompleted`'s escape `<>[](reqKind # "Query")`
passes on query-free runs, and under fairness every behaviour satisfies the
disjunction — so the witness stage asserts "no fair behaviour starves", not
"queries/committed-success/escaped-error occur". Transaction and audit each
keep at least one strict witness; pipeline keeps none. The escape shape is
forced by TLC's all-behaviour semantics (a strict `<>P` fails on
avoiding behaviours), so this is a *documented weakening*, not a fixable
defect — but the report should say the pipeline witness stage proves no
strict reachability, and the query-path conformance drive (§9 follow-up) is
what will carry query reachability.

**Mutant-shape defect (F2):** `EnterTransaction` (229–230) has **no
ReorderEntryOrder variant** — in the reorder world, once ExceptionHandling
is entered from Logging, `pos="Transaction"` is a dead end (only
BeginInfraFails enabled; the forward path needs pos=Logging), and the
EH-first branch never enters Transaction at all (entered = ⟨Tr, Logging,
EH, Handler⟩). A faithful "ExceptionHandling registered before Transaction"
swap should enter **all four** behaviors in a different order
⟨Tr, Logging, EH, Transaction, Handler⟩. The **unwind path is already
reorder-aware** (HandlerDone 309, ExitFromTransaction 342–344,
ExitExceptionHandling 316) — so the model's entry and exit disagree about
what the mutant means. PipelineOrdering still rejects (both branches
violate it), but via a richer defect (bypass *and* reorder) than documented.
Minimal fix: add `\/ (ReorderEntryOrder /\ pos = "ExceptionHandling")` to
EnterTransaction's guard; the order control then rejects on a true
permutation.

### 1.3 TransactionAudit.tla (8 invariants)

| Invariant | Meaningful? | Name accurate? | Failure-plausible + control sound? | Reachability | Assumptions baked in? | Verdict |
|---|---|---|---|---|---|---|
| `TypeOK` (449–462) | Yes — bounds `entityEventCount ∈ 0..2`, `outcomeRecordCount ∈ 0..2`, etc. | Yes | Shape guard | — | No | **sound** — but note `handlerResult` domain {Pending,Success,Failure} is **hardcoded** (452), narrower than ResultVocab.Results; the module EXTENDS ResultVocab (129) yet consumes none of it |
| `AuditSoundness` (470–473) | Yes — the NOTE-comment independence problem | Yes | Two controls (discard: ExceptionPathRecordsOutcome=FALSE → DiscardOutcomeRecord with events but count=0; persistence: AuditPersistenceCanFail=TRUE → LoseOutcomeRecord → Died) — **both pinned to AuditSoundness ✓**, intended reasons | RolledBack-with-events reachable ✓; the `HandlerReturns` gate (241–249, `entityEventCount > 0`) guarantees every attempt has events — the PV014 bake-in is deliberate and double-justified (gate + WF FlushAction, 237–240, 443–444) | PV014 gate = documented assumption | **sound** |
| `AuditAttemptIsolation` (478–479) | Yes — models finding 4 (untagged events across retries sharing a correlation id) | Yes | Control ✓ pinned ✓ | Untagged + events reachable ✓ | No | **sound** |
| `AuditOutcomeConsistency` (482–483) | Yes | Yes | Control false-commit ✓ pinned ✓ (Ambiguous→"Committed" lie; WriteOutcomeRecord's guard 345 admits it only under the knob — careful) | ✓ | No | **sound** |
| `NoFalseRollback` (486–487) | Yes | Yes | Control false-rollback ✓ pinned ✓ | ✓ | No | **sound** |
| `MissingOutcomeIsUnknown` (491–492) | Yes | Yes | Positive-world truth structural (verdict=Success ⇒ status=Committed ⇒ Write fired ⇒ count>0); misread knob breaks it; control ✓ | ✓ | Knob pattern | **sound** (knob-driven) |
| `AuditCorrelationIntegrity` (496–497) | Yes | Yes | Control ✓ pinned ✓ | ✓ | No | **sound** |
| `AuditRecordUniqueness` (500–501) | Yes | Yes | Control duplicate (count 0→2, 352) ✓ pinned ✓ | ✓ | No | **sound** |

**Progress `SettlesAudit` (506–508):** WF(AuditProgress) + WF(FlushAction).
**FlushAction ⊆ AuditProgress** (438 vs 430) — the second assumption is
subsumed by the first (same redundancy note as TransactionProtocol A2).
ReadAudit exclusion (reader, no fairness) is documented (92–93). **Sound**
with the redundancy note.

**Witnesses (513–531):** `WitnessAttemptSettled` and `WitnessEntityAudit`
are **strict** — good teeth (EntityAudit's teeth come from WF(FlushAction),
i.e. the witness is "PV014 assumption ⇒ entity audit occurs"; fair, since
the assumption is documented). The other three use the documented
`NonArrivalRecorded` escape (521–522). **Sound.**

**Retry over-generalisation (F3):** `RetryAttempt` (204–208) retries **any**
Settled attempt — including a clean `RollbackDone` (failure-Result, lambda
returned normally) and a committed+recorded attempt. The C# strategy
re-executes the lambda **only when it threw** (exception paths:
CommitFails, ack-lost masking, RollbackFails — UnitOfWork.cs:95–104);
normal returns are never retried. TransactionProtocol gets this right with
`committedOutcome = "None"` ("nothing settled → retryable end", 249);
TransactionAudit lacks the equivalent qualifier. No invariant depends on
the extra retry space (all per-attempt invariants survive), so nothing is
falsified today — but the model explores non-implementation behaviour.
Minimal fix: add `/\ exceptionPath` to RetryAttempt's guard (exceptionPath
is set TRUE by exactly the three exception-path actions: 294, 307, 326).

### 1.4 Smoke.tla (wiring proof — brief)

`NoCommitOnFailure` (136–137) + control ✓ — the miniature does its job.
`RollbackDiscardsEffects` (140–141) is a **tautology** (Rollback sets
`effects' = {}` in the same action, 110; no knob decouples) — fine for a
wiring proof, list it with the tautologies. `WitnessCommitted`'s escape
`<>[](txState="RolledBack")` is sound (RolledBack is absorbing). Fairness
A1/A2 fine. Note Smoke defines its own local `Results` (59) instead of
EXTENDS-ing ResultVocab — acceptable for the miniature, but the "shared
vocabulary" story is weakest here.

### 1.5 ResultVocab.tla

Clean. `IsSuccess` (39) = the Result.cs:30 rule (Ok/NoContent/Created) via
the `{"Success"}` abstraction — consumed consistently by TransactionProtocol
(CommitIssued 380, RollbackIssued 454) and RequestPipeline (DecideTransaction
333, InfraExceptionAt 379/381, ResponseTransmissionFails 414,
ResponseConsistency 534–535). `ResponseClassOf` (49) used only by
SendResponse. **Sound.** Gaps are in the consumers (audit's non-use; smoke's
local redefinition), not here.

---

## 2. Cross-cutting findings

**C1 — Vocabulary consistency.** IsSuccess means the same everywhere it is
used ✓. Two drifts: (a) **`dbOutcome` documented differently per module** —
TransactionProtocol:182 "the CURRENT attempt's **known** outcome" vs
TransactionAudit:147 "the **actual** database state". Both use "Ambiguous"
epistemically (audit's CommitAmbiguous: the db *did* commit, the ack was
lost — so "actual database state" is the wrong description for the value;
the protocol's phrasing is the correct one). Align audit's comment.
(b) TransactionAudit EXTENDS ResultVocab but consumes nothing from it (its
handlerResult domain is hardcoded at 452) — the "defined once" claim holds
where used (TP, RP), nominally for audit.

**C2 — Terminal vs intermediate.** Well handled. TP's three-way split
(txState phases / dbOutcome attempt-known / committedOutcome
command-settled, with SettledOutcomes excluding Ambiguous — 200–201) cleanly
separates "attempt terminal" from "outcome settled": an ack-lost attempt is
AttemptDone with committedOutcome="None" ✓. RP: Responded terminal;
txOutcome="Escaped" distinguished from Committed/RolledBack;
ResponseTransmissionFails models "committed, response never delivered"
(409–418) ✓. Audit: Settled/Died terminal; verdict is a separate reader act
(ReadAudit, no fairness) ✓.

**C3 — Known vs actual outcomes.** The best modelling in the suite: TP's
CommitAckLost increments effects1/2Commits (**actual** durable effects
landed) while dbOutcome="Ambiguous" and committedOutcome stays None
(**known** outcome unknown, command unsettled, 421–431) — the
effects-committed-but-unacknowledged distinction is exactly right. RP splits
resultRecorded / resultPropagated / responseSent. Audit splits dbOutcome /
outcomeStatus (record) / verdict (reader). No defects found here.

**C4 — Hidden-step exposure.** scope.json declares `hidden_actions` only for
the pipeline target (EnterExceptionHandling, HandlerDone,
ExitExceptionHandling, ExitTracing — each with a capability-limit reason);
transaction and audit declare none, which is correct because their healthy
traces are consecutive bound actions (verified against the guards:
BeginAttempt1→TransactionCreated→HandlerRunning→HandlerSucceeds→CommitIssued→
CommitConfirmed and BeginAttempt1→FlushEntityEvents→HandlerSucceeds→
StartCommit→CommitConfirmed→WriteOutcomeRecord are all directly enabled
sequences). Consequence to keep visible: the traces exercise the **success
spine only**; every failure/ambiguous/rollback/cancel action is hidden in
conformance and carried by the model controls instead (report §9 documents
this). One binding asymmetry: `ExitFromTransaction` (RP:338–339) is bound
only to the **commit-branch** log ("Transaction committed…",
TransactionBehavior.cs:50–52); the rollback branch's distinct log
("Transaction rolled back…", :54–56) is unbound, though the model action
covers both exits. Fine for the success trace; belongs in the recorded
limitations with the other capability limits.

**C5 — INIT pinning.** House rule (tlc-gotchas §1; restated in
Smoke.tla:61–63): pin every boolean `= FALSE` in Init. Two deviations, both
harmless but unexplained: TransactionProtocol Init `disposed = TRUE` (222)
and TransactionAudit Init `correlationOk = TRUE` (175). Neither is observed
before an exiting action re-pins it (BeginAttempt1/RetryAttempt/
TransactionCreated; the invariants' antecedents are vacuous at Init), and
the gotcha's evaluation rationale only requires *some* pin — the value is a
semantic choice ("nothing to dispose yet" / "correlation not yet dropped").
Either document the intent in the headers or align to FALSE (both are safe
to flip; verified against the guards). RP and Smoke comply.

**C6 — Fairness redundancy.** TP A2 ⊆ A1; TA WF(FlushAction) ⊆ WF(AuditProgress).
Both harmless; both presented as independent assumptions. Remove or note
the subsumption (SF vs WF: if strong fairness on those actions is intended,
keep and say so).

**C7 — Report-claims verification (all pass).** 28 invariants = 9+11+8 ✓
(§4). HandlerSucceeds bound at the operation declaration's **complete**
point in all three substantive modules (TP:303–304, RP:267–268, TA:251–252,
token `var result = await operation(cancellationToken);`) ✓. WriteOutcomeRecord
bound at `scope.SetCustomField("TransactionStatus","Committed")` complete —
the commit-confirmation stamp, success branch only (TA:342–343), with the
InsertOnEnd approximation recorded in the binding reason ✓. Binding counts
7/8/6 = scope.json required_bindings ✓. 34 cfg files ✓. State counts
transaction 2041/370, pipeline 122/112, audit 462/83, smoke 9/9 = §8 and
evidence ✓. Trace: 15 states/7 distinct, 6 events, conforms ✓; corrupt
TL511 with the pinned text ✓. Commit table §11 matches git log ✓. All 34
config_sha256 pins re-hash-verified ✓. The one claim needing nuance: §6's
"No formal specification defect was found: every control rejects for the
reason the property predicts" — see F1 (skip control) and F2 (order mutant
shape) below.

---

## 3. Spec-vs-implementation discrepancies (file:line evidence)

| # | Discrepancy | Evidence | Severity |
|---|---|---|---|
| D1 | Retry promise vs configured reality (docs promise retries; `UseSqlServer` without `EnableRetryOnFailure`) — modelled via knobs, report finding 3 | UnitOfWork.cs:9 doc comment; AppDbContextExtensions.cs:7, InfrastructureServiceExtensions.cs:36,47; TP knobs 168–170, TransactionRealistic.cfg | Known, consistent |
| D2 | Retry *eligibility* over-generalised in the audit model (F3): C# retries only lambda-exception ends; TA retries any Settled attempt | UnitOfWork.cs:33–104 (strategy lambda; catch rethrows); TA:204–208 vs TP:249 | **Spec defect (minor)** |
| D3 | Ack-lost record semantics: C# catch runs RollbackAsync **before** SetCustomField/Discard (UnitOfWork.cs:96–104) — on ack-lost the rollback throws, so fields are never set and Discard never runs; the scope disposes with an **unfielded** event (not a discard). TA header fact 3 (23–26, "fields set, then scope.Discard() → NOT written") over-generalises; TA's RecordMissingAmbiguous (374–381) is a fair approximation (unfielded event carries no status → reads as missing), and TP's refinement note (69–73) documents the masking dance — TA's header should cross-reference it | UnitOfWork.cs:95–104; TA:23–26, 291–299, 374–381; TP:69–73 | Doc nuance |
| D4 | Reorder mutant under-models the registration swap (F2): entry guards lack the reorder variant; unwind is reorder-aware | RP:229–230 vs RP:309, 316, 342–344 | **Spec defect (minor)** |
| D5 | `dbOutcome` documentation drift ("known outcome" vs "actual database state") | TP:182 vs TA:147 | Doc drift |
| D6 | Former commit-branch-only exit binding; superseded by the actual return response; binding covering both exits | RP:338–339; TransactionBehavior.cs:50–56 | Corrected |
| D7 | Exception mapping, behaviour order, query bypass, IsSuccess rule, resilient retry strategy — all verified faithful | ExceptionHandlingBehavior.cs:43–77; MediatrConfigs.cs:71–75; TransactionBehavior.cs:33–37; Result.cs:30 | ✓ no discrepancy |

No case found where a spec guard *prevents* a failure path the
implementation has: HandlerFails/Throws*, TransactionCreationFails,
CommitAckLost, CommitFaultObserved, RollbackFails, CancelDuringCleanup,
DisposeFails (TP); InfraExceptionAt×3, ResponseTransmissionFails (RP);
Discard/Lose/RecordMissing (TA) are all guard-reachable.

---

## 4. Negative-control assessment

**Pins vs reported diagnostics** (evidence `result.json` + `tlc.log`;
acceptance passed for all four scenarios, so pins match reports — verified
independently for the questionable cases):

- **Transaction (8 controls):** all pin the invariant their header predicts
  (commit→NoCommitOnFailure, no-unique→NoDuplicateEffects,
  ambiguous→OutcomeSoundness, retry-state→RetryIsolation,
  cleanup→TransactionCleanup, cancel→CancellationSafety,
  premature→SuccessRequiresCommit, no-progress→TLC2116 WitnessAttempted).
  Counterexample shapes checked against the guards: all intended.
  The no-progress control is clean — invariants all hold vacuously
  (ProtocolEnabled=FALSE), only the strict temporal witness fails.
- **Audit (8 controls):** all match (soundness & persistence both →
  AuditSoundness, as documented; false-commit→AuditOutcomeConsistency;
  false-rollback→NoFalseRollback; missing-read→MissingOutcomeIsUnknown;
  correlation→AuditCorrelationIntegrity; duplicate→AuditRecordUniqueness).
  Verified each world's *earlier*-listed invariants hold at the violation
  state, so the pinned diagnostic is the first violated invariant.
- **Pipeline (8 controls):** order/query-tx/query-write/map-to-success/
  drift/premature/routing all match. **One mismatch — F1:**
  `pipeline-control-skip` pins *"Invariant PipelineOrdering is violated."*
  while the knob doc (RequestPipeline.tla:56–57) and the property inventory
  (112–113) say the control targets **RequiredBehaviorsCannotBeBypassed**.
  Evidence: the skip world's shortest counterexample (4 states, depth 3:
  SendCommandRequest → EnterTransaction, entered=⟨Tr, Transaction⟩)
  violates PipelineOrdering at position 2 **before Handler is entered**, so
  RBCB's antecedent is still false; tlc.log carries exactly one violation
  line. RBCB *is* violated in the mutant's deeper state space, but no
  pinned control asserts it — **RBCB has no negative control proving its
  teeth.** This is the task's "pinned diagnostic names an invariant other
  than the one the control targets" case. (The audit controls in report §7
  set the house pattern — "the pinned control names the first diagnostic
  the checker reports" — but the pipeline header was never aligned to it.)
- **Smoke:** control → NoCommitOnFailure ✓.
- **Trace controls:** corrupt → TL511 with the pinned text ✓ (the
  model's Init is Idle; the only Idle exit is the unemitted BeginAttempt1 —
  verified).

**Controls that could reject for an unrelated reason:** none found beyond
F1 — every other control's world was checked for earlier-listed invariants
that might preempt the pinned one, and all hold.

---

## 5. Ranked defects / corrections (minimal fix each)

1. **F1 — skip-control pin vs header; RBCB unpinned** (control-integrity).
   *Fix (doc-level):* correct RequestPipeline.tla:112–113 (and the knob doc
   at 56–57) to state that the SkipLogging mutant violates both
   RequiredBehaviorsCannotBeBypassed and PipelineOrdering, and that the
   pinned diagnostic is PipelineOrdering — the first violation found
   (shortest counterexample stops before Handler entry) — citing the audit
   controls' "first diagnostic reported" pattern. Re-pin nothing (cfg bytes
   unchanged); the requirements pin stays as-is. Alternative if a pinned
   RBCB proof is wanted: TLC reports the shortest counterexample, not the
   list order, so a cfg re-order will **not** surface RBCB — a dedicated
   mutant that bypasses a behavior *after* handler entry would be needed
   (larger change; not recommended now).
2. **F2 — reorder mutant is not a true permutation** (spec defect, minor).
   *Fix:* add `\/ (ReorderEntryOrder /\ pos = "ExceptionHandling")` to
   `EnterTransaction`'s guard (RequestPipeline.tla:230); the unwind path is
   already reorder-aware. The order control then rejects on
   ⟨Tr, Logging, EH, Transaction, Handler⟩ — reorder without bypass.
   Model-byte change: re-run the suite; cfg pins unaffected (bytes
   unchanged); pipeline-trace (non-reorder) unaffected.
3. **F3 — audit retry over-generalisation** (spec defect, minor).
   *Fix:* add `/\ exceptionPath` to `RetryAttempt` (TransactionAudit.tla:204)
   so only exception-ended attempts retry — mirroring TP's
   `committedOutcome = "None"` discipline (TP:249) and the C# strategy's
   lambda-exception semantics. WitnessRetriedAttempt stays
   reachable (CommitFails path ends Settled with exceptionPath=TRUE).
   Model-byte change: re-run.
4. **Tautology labelling** (honesty of §4). TP `SingleTerminalOutcome`
   (634–635), RP `HandlerExceptionsConverted` (519–520), RP
   `ResponseConsistency` (533–535), Smoke `RollbackDiscardsEffects`
   (140–141): true by construction, no knob can falsify them, no controls.
   *Fix (minimal):* mark them in verification-report §4 as "model-checked
   (structural — no decoupling knob exists)" instead of plain
   "model-checked", and soften §6's "every control rejects for the reason
   the property predicts" to acknowledge F1. (Knob-adding alternatives —
   e.g. a double-terminal knob, a conversion-bypass knob — are available if
   the orchestrator wants teeth, but documentation is the minimal honest
   step.)
5. **D5 — `dbOutcome` documentation drift.** Align TransactionAudit.tla:147
   to the epistemic phrasing ("the attempt's *known* outcome — Ambiguous =
   landed but unacknowledged"), matching TP:182.
6. **C5 — INIT pin deviations.** TransactionProtocol.tla:222
   (`disposed = TRUE`) and TransactionAudit.tla:175 (`correlationOk = TRUE`)
   vs the house "pin booleans FALSE" rule (Smoke.tla:61–63; tlc-gotchas §1).
   *Fix:* either add one header sentence each explaining the deliberate
   TRUE pin (nothing-to-dispose-yet / correlation-not-yet-dropped; both
   unobserved before re-pinning actions) or flip to FALSE (verified safe).
7. **C6 — fairness redundancy.** TP A2 (595, 600) ⊆ A1; TA WF(FlushAction)
   (443–444) ⊆ WF(AuditProgress). *Fix:* remove, or note the subsumption
   and say strong fairness on those actions is the intent.
8. **C4/D6 — binding limitations to record:** ExitFromTransaction's
   commit-branch-only binding; success-spine-only trace conformance (both
   already partly in §5/§9 — make the ExitFromTransaction asymmetry
   explicit alongside the other capability limits).
9. **Pipeline witness weakness (C-note):** all four pipeline witnesses are
   escape-shaped and pass on query-free runs; the stage proves
   starvation-freedom, not reachability. *Fix:* one sentence in the report
   §4/§9; the query-path conformance drive (existing follow-up) is the real
   carrier.
10. **Naming notes (optional):** TP "SettleCommand" settles with
    committedOutcome="None" (strategy-stop ≠ outcome-recorded);
    `StrategyRetries` (TP:555–563) is a labelled stutter duplicating
    RetryAttempt's guard — harmless, models the decision moment; consider
    one comment each.

---

## What the suite gets right (so the orchestrator doesn't over-correct)

- The knob-mutation discipline is real: every knob-driven invariant's
  positive-world truth is guard-enforced **by design**, and the pinned
  controls (not the positive runs) carry the proof — with one pin mismatch
  (F1).
- `NoDuplicateEffects` is the model's strongest property: its counterexample
  is emergent (ack-lost → retry → duplicate) rather than guard-enforced.
- The known-vs-actual outcome modelling (C3) and terminal-vs-intermediate
  split (C2) are genuinely careful — the ambiguous-commit handling
  (effects land; outcome unknown; command unsettled) is the suite's
  best modelling.
- TOCTOU splits are real: CommitIssued vs CommitConfirmed, HandlerRunning
  vs HandlerSucceeds (same C# token, invoke vs complete), decision vs
  observation — not hidden in atomic actions.
- Every documented capability limit (lambda statements, `await using`
  disposal, non-capturable `if`) lands on a semantically equivalent moment
  and is recorded rather than worked around — verified at the bindings.
- All 34 config pins, all pinned diagnostics, all report state counts:
  re-verified against the evidence, no drift.

---

## Round-4 addendum (2026-12-16) — superseded descriptions and landed decisions

- **D3's line references are pre-round-4.** The catch branch it describes
  (RollbackAsync before SetCustomField/Discard; the "masking dance") was
  replaced: cleanup runs on an independent bounded token, the exception path
  records a truthful outcome (no `Discard`), and a failed cleanup logs a
  warning and leaves the classification honestly absent while carrying the
  `Exception` field. The TA header fact 3 cross-reference D3 asked for landed
  with the round-4 header rewrite.
- **D-X / D-E / D-H landed** (round-4 authorisation): bounded cleanup token;
  honest exception-path records; `Canceled` → 499 classification. The model
  knobs carry the pre-round-4 worlds (`ExceptionPathRecordsOutcome=FALSE`,
  `AuditControlSoundness`, `CancelAbandonsCleanup`), so the controls remain
  valid negative controls for the corrected defect.
- **Terminality is now enforced** (the workload requires its declared
  terminal; negative control recorded) — C2's "well handled" stands, with the
  enforcement moved from matched-but-not-required to required.

---

## Round-5 addendum (2026-12-17) — focused correctness closure

- **Spec precedence landed (the §2 gap).** TransactionProtocol had no state
  for "cancelled before entry" — production bent to the model (the cancelled
  request entered the protocol anyway). The model gained the state:
  `CancelBeforeEntry` (bound to the guard's return statement, character-for-
  character), the `PreCancelledSettlesUnrecorded` witness, the
  `PreCancelledAdmitted` control knob (the defect world), the `SettleCommand`
  disjunct, and fairness. The cancel-vs-begin race is modelled by
  nondeterminism (both entries enabled from cancelled-at-Idle). The
  admission boundary now enforces what D1/D2's reading assumed: a cancelled
  request acquires no transaction, runs no handler, records nothing.
- **Failure provenance (§1).** The cancellation classification was
  type-based (every OCE → 499). Production now decodes the attributed token
  (shared `CancellationProvenanceClassifier`, ordered rules, request-token
  dominance) in both classification points, and the request token propagates
  into the handler. The model's cancellation knob worlds
  (`CancelAbandonsCleanup`, the round-4 controls) are unchanged — the knob
  worlds were already provenance-honest; only the implementation's
  classification was not.
- **Lifecycle containment (§3) supersedes D3's line references again.** The
  disposals are no longer `await using` at lambda end: explicit finally,
  scope-then-transaction, secondary failures logged and never propagated;
  the failure path's bounded rollback is contained the same way (round-5
  review finding 4). The TransactionProtocol disposal comment (~line 727) was
  updated to match — the review found the contradiction. TransactionAudit's
  `AuditPersistenceObserved` escape flag remains unconstrained — the escape
  fact is observed either way; the workload's escaped-flag assertion is the
  containment pin.
- **ResultVocab (§4).** The implicit conversion's failure-to-default
  convention is now documented on the operators and pinned exhaustively
  (ResultContractTests); the construction surface is sealed (Value private
  init, auxiliary setters private) — the contradictory state is
  unrepresentable from outside the type, not merely factory-guarded.
- **Stale-pin detection (process).** Round-5's cfg edits (the
  `PreCancelledAdmitted` constant; `PreCancelledSettlesUnrecorded` in
  TransactionLiveness.cfg's PROPERTIES) initially missed re-pinning three
  requirements.json hashes (transaction-control-premature,
  transaction-no-progress, transaction-witnesses). WF004 caught the drift on
  the first pass (the doctor failed and the transaction scenario never ran);
  the pins were re-taken against the current bytes. The detection is
  mechanical; the edit discipline ("every cfg edit invalidates its pin") is
  the instruction — the doctor is the mechanism that makes the omission
  visible rather than silent.

## Round-6 addendum (2026-12-17) — targeted semantic correctness closure

- **Uncertain commit (§5) supersedes the cleanup-stamped classification.**
  The pre-round-6 implementation stamped TransactionStatus=RolledBack from
  the CLEANUP's outcome — but a confirmed cleanup cannot establish the
  commit's outcome (rollback-after-commit's three provider outcomes are
  indistinguishable from the caller's side — SA1 Q1). The model's reading
  landed in the implementation: an issued-but-unconfirmed commit records NO
  definitive classification (the CommitIssued fact + the Exception field);
  the commit seam `CommitOwnedTransactionAsync` is the correspondence's
  commit statement. The model was already honest here (CommitAckLost —
  Ambiguous; OutcomeSoundness); the implementation was not. The
  anti-fabrication pin regresses the old behaviour.
- **Cancellation provenance (§6) replaced the ordered rules with causal
  rules.** The round-5 addendum's "request-token dominance" is REMOVED:
  disconnection after an internal failure no longer reattributes causality
  to the client. Unattributed (tokenless OCE with a live request) joins the
  503 family — HTTP 499 no longer asserts client disconnection without
  evidence. SqlException(-2) timeout symmetry landed at both classification
  points (the round-5 recorded observation resolved; negative control: the
  unrelated SqlException stays 500).
- **The cleanup bound's guarantee narrowed (§7).** The 30-second token is
  cooperative: provider observation points decide termination; Audit.NET's
  disposal-time persistence is token-unbounded (verified against 31.3.1) and
  FileLog has no save-path timeout knob. The residual availability risk is
  recorded in the source, not manufactured away.
- **ResultVocab (§8) extended to the subclass surface.** The round-5
  sealing claim was justified partly by the absence of subclasses — the
  construction probe now establishes it: every protected construction shape
  is exercised; failure-with-meaningful-value stays unrepresentable. The
  failure-to-default conversion is documented as a hazardous convention
  (call-site audit: no production consumer depends on it).
- **Test isolation (§9).** The Audit.NET global-configuration mutation got a
  mechanism (the AuditConfigurationScope fixture — Configuration.Reset, the
  total restore) + the non-persistence regression check. Mutation
  attribution: UnitOfWorkTests is the assembly's only mutator; class
  collections + separate processes make the restore exact.
- **Action rename (follow-up).** `CommitFailsBeforeCommit` ->
  `CommitFaultObserved`: the capture observes the commit statement's fault,
  not the database fact (the old name asserted the database fact, which the
  ack-lost emission contradicts). Name-only — the action's semantics and the
  bound capture's position are unchanged; the rationale lives at the action's
  comment in TransactionProtocol.tla.
- **SQLite latent defect (found on the way).** The [Timestamp] convention
  made ChangeCheck store-generated on every provider — on SQLite the
  store-generated exclusion collided with the NOT NULL column (every insert
  failed). AppDbContext now configures ChangeCheck per provider.

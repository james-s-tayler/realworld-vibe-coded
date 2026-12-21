# Round 7 — Adversarial Verification Soundness, Enforcement Integrity and Retry Safety

## 1. Context

The `tla-plus-integration` branch of `james-s-tayler/realworld-vibe-coded` has been pushed to GitHub:

https://github.com/james-s-tayler/realworld-vibe-coded/pull/706

The branch has undergone six rounds of formal specification development, implementation correspondence verification, adversarial engineering and production defect correction.

At the time of the independent review, the branch contained:

- 51 commits.
- 259 changed files.
- 25,712 added lines.
- 432 passing server tests, as reported by the repository.
- 21 machine-readable verification obligations.
- TLA+ specifications covering the transaction lifecycle, MediatR pipeline composition and transaction auditing.
- TlaLink implementation correspondence.
- Positive and negative model-checking configurations.
- Implementation mutations and fault-injection workloads.
- Development and strict acceptance gates.
- Human correspondence acceptance requirements.

Round 6 established meaningful improvements to production correctness, particularly around ambiguous commits, cancellation provenance, transaction admission, cleanup failure containment, audit persistence and destructive database reset authorization.

However, an independent review of PR #706 at commit `59184664b5a806104c0ab3683c36acf6a30b06de` identified remaining weaknesses in both the implementation and the machinery responsible for establishing its correctness.

Round 7 must address these weaknesses.

Additionally, the operator has explicitly identified retry safety as an area where the formal modelling and framework guarantees should improve. This is no longer an area that should simply be left indefinitely as a conditional future hazard.

## 2. Primary objective

Increase confidence that the verification machinery cannot mistakenly certify an incorrect implementation.

A successful model check, accepted trace, passing test suite or green verification gate is not inherently evidence that the intended property has been established.

The verification mechanism must itself be subjected to adversarial scrutiny.

The central principle for this round is:

> Every mechanism that establishes correctness should itself have a mechanism that detects when it becomes unsound.

Apply this principle to:

- Formal specifications.
- Safety invariants.
- Temporal progress properties.
- Existential reachability witnesses.
- Implementation correspondence.
- Trace observation boundaries.
- Runtime assertions.
- Verification-surface discovery.
- Git index and working-tree consistency.
- Acceptance classification.
- Review fingerprinting and invalidation.
- Human review authority.
- Aggregate verification gates.
- The assumptions underpinning retry safety.

The objective is not to maximize the number of formal properties, tests, documentation pages or verification stages.

The objective is to establish stronger, independently falsifiable guarantees.

## 3. Independent review — findings requiring changes

The following findings are reproduced from the independent review of PR #706.

Treat them as adversarial hypotheses to investigate against the actual implementation. Do not assume that the proposed corrections are necessarily the best solutions. Establish the root cause, independently reproduce the failure where possible, evaluate appropriate corrections and mechanically verify the resulting behavior.

### P1 — Pre-commit verification can validate the wrong source tree

[.husky/pre-commit, lines 76–88](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/.husky/pre-commit#L76-L88)

The hook recognises the distinction between the Git index and working tree, but its protection is incomplete.

```python
partial = [f for f in hit if f in unstaged]
```

`hit` contains only staged verification-surface files.

Consider this counterexample:

| File | Staged | Working tree |
|---|---|---|
| Model A | Modified | Matches index |
| Implementation B | Original | Modified |

The gate verifies the modified implementation B, even though the commit retains the original implementation B.

The formal verification can therefore succeed against a combination of sources that never actually exists in the resulting commit.

**Correction:** Verify an isolated snapshot of the index, or reject all unstaged changes within the verification surface whenever the formal gate runs.

---

### P1 — Formal verification trigger fails open

[.husky/pre-commit, lines 31–98](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/.husky/pre-commit#L31-L98)

The Python process responsible for determining whether formal verification is necessary can fail without aborting the commit.

The shell does not check its exit status. Additionally, the Python code silently ignores malformed component definitions:

```python
except (OSError, ValueError):
    continue
```

Consequently, the following conditions could compromise enforcement:

- Python is unavailable.
- A component definition cannot be parsed.
- A subprocess used to inspect Git fails.
- The derived verification surface is incomplete.

This conflicts with the explicitly documented fail-closed policy.

**Correction:** Treat failure to determine the verification surface as a verification failure. Add negative controls against the gate itself, not just the models it invokes.

---

### P1 — Several reachability witnesses are logically vacuous

[TransactionProtocol.tla, lines 1003–1022](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/formal/TransactionProtocol.tla#L1003-L1022)

This is probably the most interesting formal-methods finding.

Consider:

```tla
WitnessRetried ==
    <>(attemptNo >= 2)
    \/ <>[](attemptNo < 2 \/ NonArrival)
```

Suppose the model is mutated so that a second attempt is completely impossible.

The witness still passes, because `attemptNo < 2` remains true forever.

The same structural problem exists elsewhere:

| Witness | Problem |
|---|---|
| `WitnessRetried` | Can pass when retries are unreachable |
| `WitnessCommitted` | Can pass when every attempt rolls back |
| `WitnessAmbiguousCommit` | Can pass when ambiguous commits are unreachable |
| `WitnessCommittedSuccessResponse` | Can pass when successful responses are unreachable |
| `WitnessOutcomeRecorded` | Can pass without any outcome record being written |

See also [RequestPipeline.tla, lines 688–704](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/formal/RequestPipeline.tla#L688-L704) and [TransactionAudit.tla, lines 614–626](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/formal/TransactionAudit.tla#L614-L626).

These are not necessarily invalid temporal properties. They are, however, insufficient as evidence of existential reachability.

There is an important logical distinction:

```
∀ π: ◇P ∨ ◇□Q
```

does not establish:

```
∃ π: ◇P
```

**Correction:** Retain the temporal properties where useful, but establish reachability independently. For example, check `~P` as an invariant in a dedicated witness configuration and require TLC to produce the intended counterexample.

The negative control should then disable the relevant action and demonstrate that the witness can no longer be obtained.

This would materially strengthen your anti-vacuity methodology.

---

### P1 — The acknowledgement-loss trace can match the wrong database outcome

[TransactionProtocol.tla, lines 626–665](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/formal/TransactionProtocol.tla#L626-L665)

The Round 6 acknowledgement-loss test is an excellent addition. It executes a real commit, injects a subsequent failure and independently checks that the database effect survives.

However, the formal correspondence remains weaker than the runtime test.

The bound `CommitFaultObserved` action assigns:

```tla
dbOutcome' = "RolledBack"
```

Whereas `CommitAckLost` assigns:

```tla
dbOutcome' = "Ambiguous"
effects1Commits' = effects1Commits + 1
```

The model explicitly acknowledges that the acknowledgement-loss emission matches the former action.

The terminal observation then accepts either interpretation:

```tla
status = "Absent" =>
    committedOutcome \in {"None", "RolledBack"}
```

Consequently, the trace can conform to a model execution in which the effect did not land, despite the actual workload independently establishing that it did.

The unit and workload assertions still provide meaningful verification. But **trace conformance is not independently establishing correspondence of the durable database outcome.**

**Correction:** Separate the actual durable database state from the caller's knowledge of that state.

| Database reality | Application knowledge |
|---|---|
| Committed | Unknown |
| Durable effects exist | Commit acknowledgement lost |

**Audit classification: Unknown**

Neither confirmed commit nor confirmed rollback.

Bind the workload's independently observed durable effect into the trace. A trace matcher should not be permitted to substitute a rolled-back database state for the actual committed state.

---

### P2 — TransactionCleanup excludes a failure that production explicitly permits

[TransactionProtocol.tla, lines 789–810](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/formal/TransactionProtocol.tla#L789-L810) · [UnitOfWork.cs, lines 343–355](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L343-L355)

The production implementation catches and contains transaction-disposal exceptions.

That is a sensible decision: a secondary disposal failure should not overwrite a confirmed successful commit.

However, the realistic model configuration sets:

```tla
CONSTANT DisposalCanFail = FALSE
```

The model then verifies:

```tla
TransactionCleanup ==
    txState = "AttemptDone" => disposed /\ ~ownedTx
```

This proves cleanup completeness in a world where disposal cannot fail, not that production always achieves cleanup completeness.

The production containment guarantee and the resource-release guarantee are different obligations.

I would model them separately:

- Secondary failures never replace the primary outcome.
- Resource release succeeds under explicitly stated provider assumptions.
- Failure to establish resource release is observable.

The first is enforceable today. The second is conditional.

---

### P2 — Incorrect rollback telemetry survives the Round 6 corrections

[TransactionBehavior.cs, lines 70–77](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/App/Server/src/Server.SharedKernel/MediatR/TransactionBehavior.cs#L70-L77)

```csharp
if (response.IsSuccess)
{
    _logger.LogInformation("Transaction committed ...");
}
else
{
    _logger.LogWarning("Transaction rolled back ...");
}
```

`UnitOfWork` now deliberately preserves an unsuccessful handler Result even when rollback itself fails.

The outer transaction behavior subsequently logs that the transaction rolled back, although rollback was never confirmed.

This reintroduces the very epistemic error that Round 6 corrected in the audit records.

**Correction:** The outer behavior should log the application Result, not infer the database outcome from it. Only the component observing the rollback confirmation should assert that rollback succeeded.

---

### P2 — The destructive database reset still has an unsafe SQL construction surface

[FunctionalTestDatabase.cs, lines 80–82](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/App/Server/tests/Server.FunctionalTests/FunctionalTestDatabase.cs#L80-L82) · [Lines 258–272](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/App/Server/tests/Server.FunctionalTests/FunctionalTestDatabase.cs#L258-L272)

The ownership validation has been substantially improved. Nevertheless, the scratch database authorization permits any name beginning with `ConduitReset`, and the resulting name is interpolated directly into SQL string literals and identifiers.

The prefix check does not ensure that the database name is a safe SQL identifier.

Given that this code explicitly performs destructive operations, I would require a restrictive scratch-name grammar, parameterized value expressions and correctly quoted identifiers.

Also, an endpoint declaration establishes intended ownership, not independently verified identity of the SQL Server instance currently listening on that endpoint. The documentation should preserve that distinction.

---

### P2 — The strict acceptance target can perform partial acceptance

[Build.TlaPlus.cs, lines 40–64](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/Task/Runner/Nuke/Build.TlaPlus.cs#L40-L64)

Both `TestTlaPlus` and `TestTlaPlusAcceptance` honour `TLALINK_SCENARIO`.

This means that the nominally full-suite strict acceptance target can succeed after checking only the smoke scenario, which has no human correspondence obligations.

Likewise, the pre-commit gate inherits this scenario selection mechanism.

Individual scenario verification is useful, but the aggregate enforcement gates should not silently inherit a reduced scope from the environment.

---

### P3 — Potential process deadlock in the verification runner

[TlaPlusVerification.cs, lines 390–395](https://github.com/james-s-tayler/realworld-vibe-coded/blob/59184664b5a806104c0ab3683c36acf6a30b06de/Task/Runner/Nuke/TlaPlusVerification.cs#L390-L395)

```csharp
string stdout = process.StandardOutput.ReadToEnd();
string stderr = process.StandardError.ReadToEnd();
process.WaitForExit();
```

Sequentially draining redirected streams can deadlock when the child process fills its stderr pipe while the parent waits for stdout to close.

Drain both streams concurrently. This is particularly relevant for a verification harness intended to process potentially verbose diagnostics.

## 4. Establish the baseline

Before making changes:

1. Read the existing formal verification documentation, adversarial review prompts, closure reports, correspondence reviews and obligations ledger.
2. Understand the architectural decisions and operator authorizations established in previous rounds.
3. Inspect the current implementation rather than relying exclusively on the verification report.
4. Establish the current repository and verification baseline.
5. Reconcile the reported Round 6 test inventory against actual test execution.
6. Record the current mechanical and strict acceptance states.
7. Identify which existing assumptions, properties, controls and correspondence claims are affected by the independent review findings.

Do not treat 432 passing tests as a fixed acceptance threshold. It is a historical baseline that must be reconciled against the actual current tree.

Distinguish defects introduced by this branch from pre-existing defects, while addressing both where they materially affect the framework guarantees under investigation.

## 5. Verification boundary and enforcement integrity

Address the pre-commit, verification-surface and aggregate acceptance findings as a coherent integrity problem.

### 5.1 Source identity

Establish what source tree is actually being verified by every enforcement mechanism.

Investigate:

- Staged changes.
- Unstaged changes.
- Partially staged files.
- Untracked inputs.
- Deleted and renamed files.
- Component-definition changes.
- Changes to transitive verification dependencies.
- Differences between compiled references and verified source.
- Verification inputs modified during execution.
- Concurrent verification invocations.
- Cached verification results.

The committed source tree, the verified source tree, the compiled implementation and the review fingerprints must correspond wherever the gate makes that claim.

Choose an appropriate enforcement mechanism consistent with the existing development workflow.

Do not claim exact source correspondence merely because the initially detected staged files match their working-tree copies.

### 5.2 Fail-closed discovery

Investigate the complete failure behavior of verification-surface discovery.

A failure to determine whether verification is required must not be interpreted as evidence that verification is unnecessary.

Establish executable regression coverage for discovery failures, including malformed configuration, missing dependencies and Git inspection failures.

Review whether the derived verification surface is complete with respect to the actual project configuration and transitive implementation dependencies.

### 5.3 Aggregate acceptance

Make the distinction between individual scenario verification and aggregate verification explicit.

The aggregate acceptance gate must not be capable of representing partial verification as full verification.

Investigate parameter overrides, environment overrides, scenario inventory drift and newly introduced components.

Preserve convenient individual scenario execution for development.

Do not allow such convenience mechanisms to weaken aggregate enforcement.

### 5.4 Verification runner reliability

Correct the subprocess output-draining defect.

Inspect adjacent process execution mechanisms for equivalent failure modes.

Establish regression evidence that sufficiently verbose subprocess output does not deadlock verification.

Do not introduce arbitrary execution time limits that silently abandon valid verification work.

## 6. Formal property soundness and anti-vacuity

Systematically review the complete formal property inventory, not only the specific examples identified by the independent review.

For every property, establish:

- The exact intended claim.
- Whether the property logically expresses that claim.
- Whether its antecedent is reachable.
- Which assumptions contribute to its validity.
- Which implementation behavior it abstracts.
- What deliberate defect should violate it.
- Whether the existing negative control exercises that defect.
- Whether another invariant masks the intended counterexample.
- Whether the evidence establishes the claimed assurance level.

Distinguish:

- State invariants.
- Temporal safety properties.
- Conditional liveness.
- Universal progress properties.
- Existential reachability.
- Environmental assumptions.
- Structural properties.
- Implementation correspondence.

### 6.1 Existential reachability

Introduce mechanically checked existential reachability evidence for the significant states and execution paths of the existing specifications.

Investigate the proposed technique of checking a negated witness predicate as an invariant and requiring a counterexample demonstrating reachability.

A witness counterexample is positive evidence of reachability; it is not equivalent to an arbitrary model-checking failure.

The acceptance policy must distinguish the intended witness violation from unrelated errors, incomplete execution or violations of other properties.

For each significant witness, demonstrate:

1. The intended state or behavior is reachable in the applicable positive model.
2. The generated counterexample genuinely establishes that reachability.
3. A suitable mutation makes the witnessed state unreachable.
4. The verification machinery detects the absence of the required witness.

Retain settle-style temporal properties only where they express meaningful, independently identified guarantees.

Do not retain them under the characterization that they establish existential reachability when they do not.

### 6.2 Assumption sensitivity

Identify properties that pass primarily because a failure mode has been excluded from the model.

Where appropriate, introduce separate environmental configurations that permit the failure and verify the guarantees the implementation can genuinely uphold in that world.

A model that accurately verifies a weaker, conditional guarantee is preferable to a stronger guarantee established by silently excluding realistic behavior.

Do not weaken existing properties merely to regain green verification.

## 7. Database reality, application knowledge and implementation correspondence

The acknowledgement-loss finding reveals a fundamental modelling distinction that should become explicit throughout the transaction verification architecture.

Distinguish:

1. What actually happened in the database.
2. What the application observed.
3. What the application can legitimately infer.
4. What is recorded in the audit trail.
5. What is returned to the caller.
6. Whether the caller received the response.

These are separate facts and must not be collapsed into a single outcome variable where doing so conceals meaningful differences.

### 7.1 Transaction outcome semantics

Model the relevant combinations of durable effects, commit confirmation, rollback confirmation, uncertainty and application outcome.

Include the cases where:

- The transaction commits and confirmation arrives.
- The transaction commits but confirmation is lost.
- The transaction does not commit and the commit operation faults.
- Rollback is confirmed.
- Rollback cannot be confirmed.
- Audit persistence fails.
- The caller disconnects before receiving the outcome.

Preserve uncertainty where knowledge is unavailable.

Do not infer a database outcome from exception type, handler Result, telemetry wording or the absence of an audit record.

### 7.2 Independently observed durable effects

Strengthen the acknowledgement-loss correspondence workload so that the model is constrained by independently observed durable effects.

The trace must distinguish a committed transaction with lost acknowledgement from an uncommitted transaction whose commit operation faulted.

The expected workload mode must not substitute for an observation of database reality.

Where possible, observe durable state through an independent database context or connection.

The model must not be permitted to select a hidden execution that contradicts the independently observed database state.

### 7.3 Adversarial correspondence controls

Introduce appropriate implementation mutations or trace corruptions demonstrating that the strengthened correspondence rejects:

- A false committed classification.
- A false rolled-back classification.
- A mismatch between observed durable effects and the model's database outcome.
- A fabricated terminal observation.
- An incomplete execution represented as complete.
- A trace that conforms only by substituting an incompatible hidden execution.

Retain and re-execute the meaningful correspondence controls established during earlier rounds.

## 8. Cleanup lifecycle and observability

Separate the guarantees currently conflated under transaction cleanup.

Investigate and formalize the distinction between:

- Primary application outcome preservation.
- Database outcome knowledge.
- Successful rollback.
- Successful resource disposal.
- Attempt termination.
- Cooperative cancellation.
- Provider-dependent termination.
- Secondary failure observability.
- Audit persistence completeness.

Production may legitimately encounter a resource disposal failure without changing an already established database outcome.

The model must represent this without claiming that the resource was successfully released.

Strengthen the implementation and verification where appropriate.

Correct misleading rollback telemetry and inspect other transaction-related telemetry for equivalent epistemic errors.

Logs, audit records and returned Results must not assert stronger conclusions than the observations available at their respective execution boundaries.

## 9. Destructive database reset safety

Treat destructive database reset authorization as a substantive safety boundary.

Investigate the remaining SQL construction weakness and the distinction between intended endpoint ownership and actual resource identity.

Establish that:

- Database identifiers cannot escape their intended syntactic context.
- Name validation cannot be bypassed through malformed identifiers.
- Data values are parameterized where applicable.
- Destructive operations remain restricted to explicitly authorized disposable resources.
- Missing or inconsistent ownership declarations fail closed.
- The documented ownership guarantee accurately describes what is mechanically established.

Use disposable, explicitly authorized test resources for adversarial verification.

Do not exercise destructive counterexamples against existing developer databases or unrelated SQL Server instances.

Preserve the ownership protections established in Rounds 5 and 6.

## 10. Dedicated workstream — stronger retry modelling and guarantees

The independent review classified retry safety as a hypothetical configuration.

The operator would like this area to improve materially.

The current obligations ledger identifies retry preconditions, per-attempt audit identity and ambiguous-commit safety as conditional hazards or deferred work.

Revisit these obligations with the objective of transforming the existing retry assumptions into explicit, falsifiable contracts and establishing a credible path towards mechanically enforced framework-level retry safety.

Production retry activation is not authorized merely by this request.

### 10.1 Investigate the current retry model and implementation

Inspect the actual implementation and relevant upstream provider behavior.

In particular, investigate:

- EF Core execution strategy configuration.
- The execution strategy's retry eligibility rules.
- The interaction between `ExceptionHandlingBehavior` and the execution strategy.
- The reuse of the existing `DbContext` and operation delegate across attempts.
- EF Core change tracking and generated values after failed or ambiguous attempts.
- Mutable handler and scoped dependency state.
- Domain event dispatch during `SaveChangesAsync`.
- Audit correlation and attempt identity.
- Cancellation propagation and retry admission.
- Commit acknowledgement loss.
- Reconciliation of uncertain transaction outcomes.
- Existing uniqueness and concurrency constraints.
- Multi-tenant implications.

Consult the actual EF Core and SQL Server provider implementation and documentation where provider semantics materially affect the guarantees.

Distinguish experimentally demonstrated provider behavior from documented behavior and model assumptions.

Do not assume that enabling `EnableRetryOnFailure` establishes safe command replay.

### 10.2 Challenge the existing duplicate-effect guarantee

The current transaction model relies on `UniqueConstraintOnEffect1` to establish `NoDuplicateEffects`.

Investigate the limitations of this guarantee.

A unique constraint can prevent a duplicate insertion, but it does not generally prevent:

- Repeating an increment.
- Updating an existing entity twice.
- Repeating a non-idempotent state transition.
- Repeating an external side effect.
- Executing a logically identical command through a different request.
- Returning a conflict for a command that actually succeeded previously.

Model meaningful examples of non-idempotent business effects independently of the records used to track command execution.

The guarantee must concern the actual business effect, not merely the existence of a unique execution record.

### 10.3 Distinguish logical commands from execution attempts

Investigate a model in which the logical command is distinct from its individual attempts.

Consider separate identities for:

| Identity | Intended semantics |
|---|---|
| `CommandId` | Stable identity of the logical command |
| `AttemptId` | Unique identity of each execution attempt |
| `CorrelationId` | Request tracing and observability |
| `TenantId` | Tenant isolation boundary |
| Request fingerprint | Evidence that repeated command identities refer to the same intended operation |

These names and implementation details are architectural candidates, not mandatory solutions.

The underlying semantic distinctions must nevertheless be represented wherever they affect the correctness contract.

Investigate whether the existing `TransactionProtocol.tla` should be extended or whether a dedicated retry protocol should compose with it.

Avoid creating an isolated specification that duplicates the existing transaction semantics without establishing their relationship.

### 10.4 Target formal guarantees

Investigate and establish meaningful formal specifications for the following proposed guarantees.

| Property | Intended guarantee |
|---|---|
| `AtMostOnceLogicalCommit` | A logical command cannot durably apply its transactional business effects twice |
| `AtomicCommandOutcome` | The durable success record and business mutations commit atomically |
| `NoFalseSuccess` | Success cannot be reported without evidence of a durable successful outcome |
| `NoFalseFailure` | An unknown or committed outcome cannot be represented as a confirmed rollback |
| `RetryIsolation` | A new attempt cannot inherit mutable execution state from a previous attempt |
| `RetryEligibility` | Only explicitly eligible failures trigger retries |
| `AmbiguousCommitSafety` | Re-execution cannot duplicate effects when a prior commit's outcome is unknown |
| `ResultReplayConsistency` | Repeated submissions of a completed command recover its original outcome |
| `AttemptIdentityUniqueness` | Each execution attempt has a unique identity |
| `AuditAttemptIsolation` | Audit records remain attributable to the correct attempt |
| `RetryBudgetSafety` | Neither attempt count nor configured retry admission budget is exceeded |
| `CancellationStopsRetry` | Observed request cancellation prevents admission of additional business execution attempts |
| `TenantIsolation` | Commands cannot deduplicate or retrieve another tenant's outcomes |
| `CommandIdentityIntegrity` | The same command identity cannot authorize different request payloads |
| `ConcurrentDeduplication` | Concurrent executions of the same logical command cannot both apply its effects |
| `ConditionalProgress` | Under explicit availability and fairness assumptions, the command eventually reaches a terminal state |

These properties represent proposed target contracts, not claims about the existing implementation.

Refine them where necessary.

Do not merely introduce variables whose permitted transitions make the intended property tautological.

Independently represent the relevant implementation and environmental behavior so that deliberately defective worlds can violate the intended guarantees.

### 10.5 Ambiguous commits and outcome reconciliation

Investigate reconciliation as a first-class operation in the retry protocol.

An exception from a commit operation is not evidence that the transaction did not commit.

The retry protocol must distinguish:

- A confirmed committed outcome.
- A confirmed uncommitted outcome.
- An uncertain outcome.
- A recoverable previously committed outcome.
- A temporarily unavailable reconciliation mechanism.
- Exhaustion of the retry or reconciliation policy.

Failure to observe a durable success record is not necessarily sufficient evidence that an earlier in-flight transaction cannot subsequently commit.

Investigate the concurrency and atomicity requirements necessary to prevent duplicate execution in that situation.

### 10.6 Architectural candidates

Investigate appropriate mechanisms for implementing stronger framework-level guarantees.

Candidates include:

- A durable transactional command execution journal.
- Atomic persistence of business effects and command outcome records.
- Command identity uniqueness scoped to the appropriate tenant boundary.
- Request identity and payload consistency checks.
- Fresh execution scopes for each attempt.
- Fresh `DbContext` instances where necessary.
- Explicit retry eligibility classification.
- Durable outcome reconciliation.
- Per-attempt audit identity.
- Transactional outbox mechanisms for effects that cannot participate directly in the database transaction.

These are architectural candidates to evaluate, not instructions to implement all of them.

Compare alternatives against the formal contracts, implementation complexity, existing framework architecture, provider semantics and operational implications.

Do not undertake substantial production architectural redesign simply to make the model correspond to an arbitrarily chosen solution.

Where the required implementation exceeds the authorized scope of this round, establish the model, executable evidence where possible, precise architectural decision material and the remaining implementation obligations.

### 10.7 Adversarial retry verification

Develop appropriate negative controls for the retry contracts.

Investigate at least the following failure hypotheses where applicable to the selected model:

| Injected defect | Intended violated property |
|---|---|
| Remove command identity uniqueness | `AtMostOnceLogicalCommit` |
| Commit the command record separately from business effects | `AtomicCommandOutcome` |
| Lose acknowledgement and blindly replay | `AmbiguousCommitSafety` |
| Reuse dirty `DbContext` state | `RetryIsolation` |
| Retry validation failures | `RetryEligibility` |
| Retry after observed cancellation | `CancellationStopsRetry` |
| Remove attempt identifiers | `AuditAttemptIsolation` |
| Reset the retry counter | `RetryBudgetSafety` |
| Allow concurrent duplicate submissions to both commit | `ConcurrentDeduplication` |
| Reuse an identity with a different payload | `CommandIdentityIntegrity` |
| Remove tenant identity from deduplication | `TenantIsolation` |
| Dispatch irreversible external effects before commit and replay | External-effect safety |
| Disable retry execution entirely | Independent retry reachability witness |

Do not treat this table as a prescribed inventory of configuration files.

Design the controls around the actual semantic failure modes and verification capabilities.

### 10.8 Runtime evidence

Translate meaningful retry counterexamples into executable implementation-level tests or qualification workloads.

Where provider semantics are material, use the actual SQL Server provider rather than relying exclusively on SQLite simulations.

A particularly important target workload is one where:

1. A command performs a non-idempotent modification to an existing durable value.
2. The transaction commits.
3. The acknowledgement is lost.
4. The retry protocol encounters the uncertain outcome.
5. The original successful outcome is recovered.
6. The durable modification is independently established to have occurred exactly once.

This is a target qualification scenario for a retry-capable implementation, not a claim that the current framework already supports it.

Distinguish genuine provider-induced acknowledgement loss from fault injection that simulates the application's observation of acknowledgement loss.

Both can provide valuable evidence, but they establish different claims.

### 10.9 Scope of Round 7 retry work

Round 7 should leave retry safety in a materially stronger state than the current hypothetical configuration.

At minimum, establish:

- A more accurate and expressive retry model.
- Independently falsifiable retry properties.
- Genuine reachability evidence for retry execution.
- Explicit modelling of non-idempotent durable effects.
- Explicit modelling of ambiguous outcomes and reconciliation.
- Precise retry isolation requirements.
- Clear distinctions between current implementation guarantees and target architecture guarantees.
- An updated, actionable obligations ledger.
- Mechanical enforcement of the current single-attempt configuration wherever the safety argument depends on it.
- Architectural decision material for remaining implementation work.

Where a correction is small, well understood and consistent with existing authorizations, implement and verify it.

Where the required change constitutes substantial architectural redesign, establish the evidence and decision material necessary for the operator to authorize it.

Do not activate production retries before their safety prerequisites have been implemented, mechanically verified and appropriately accepted.

The intended long-term target is:

> Effectively-once transactional command execution, with durable outcome recovery, bounded retries and explicit uncertainty under environmental failure.

This is not a claim of unrestricted distributed exactly-once execution.

## 11. Independent adversarial review of the verification machinery

After correcting the identified findings, conduct a separate adversarial review of the resulting verification architecture.

The reviewer must not merely confirm that the requested changes were implemented.

The reviewer should actively attempt to construct executions, mutations or environmental conditions under which an incorrect implementation could still receive an accepted verification result.

Investigate particularly:

- Whether model-checking success is being overinterpreted.
- Whether a mutation can disable a significant behavior without invalidating its witness.
- Whether a trace can conform by substituting a different hidden execution.
- Whether observations originate from actual runtime state or expected workload configuration.
- Whether outcome records can conceal incorrect business effects.
- Whether verification can execute against source other than the committed source.
- Whether cached results can become stale.
- Whether aggregate verification can silently become partial.
- Whether an invalid or incomplete acceptance report can be interpreted as acceptable.
- Whether correspondence reviews remain valid after relevant changes.
- Whether a supposedly closed obligation relies on an unenforced assumption.
- Whether a provider-specific guarantee has been generalized beyond its evidence.

Use an independent review process consistent with the established adversarial engineering methodology.

Review against actual source and independently obtained evidence.

Do not use the implementation agent's self-assessment as a substitute for independent verification.

Any new substantive findings must be reproduced, classified, addressed where authorized and added to the permanent regression surface.

## 12. Preserve existing architectural decisions and progress

Do not inadvertently regress the production correctness improvements established during earlier rounds.

Preserve:

- Cancellation provenance classification.
- Pre-cancelled command admission protection.
- Independent cleanup cancellation.
- Primary outcome preservation.
- Ambiguous-commit uncertainty.
- Audit disposal failure containment.
- Result construction invariants.
- Audit.NET test configuration isolation.
- Destructive database reset safeguards.
- Independent handler outcome observations.
- Terminal correspondence requirements.
- Negative controls with meaningful expected diagnostics.
- Human correspondence acceptance authority.
- The distinction between development verification and strict acceptance.

The existing local-only formal verification decision remains in force. Do not introduce formal verification into CI as an incidental consequence of this round.

Existing architectural deferrals unrelated to the retry safety workstream remain in force unless independent evidence establishes that they invalidate a guarantee this round is responsible for establishing.

Do not expand the formal verification scope into unrelated application functionality.

## 13. Obligations ledger and assurance inventory

Update the existing machine-readable obligations ledger.

For every finding and new guarantee, record:

- Its identity.
- The intended contract.
- The root cause or identified hazard.
- The applicable formal property.
- The applicable implementation boundary.
- Its assumptions and environmental preconditions.
- Its executable evidence.
- Its negative controls.
- Its enforcement mechanism.
- Its correspondence status.
- Its remaining limitations.
- Its resolution criteria.
- Its current disposition.

Distinguish the following assurance levels:

| Assurance level | Meaning |
|---|---|
| Model-checked | Established in the specified bounded model |
| Reachability-established | Independently demonstrated existential reachability |
| Conformance-checked | Observed implementation execution constrained by the formal model |
| Implementation-tested | Established through executable implementation tests |
| Mechanically enforced | Protected by an executable regression or acceptance mechanism |
| Conditional | Dependent on explicitly identified assumptions |
| Unenforced assumption | Required by the safety argument but not mechanically enforced |
| Architectural target | Proposed guarantee not yet implemented |
| Deferred | Explicitly authorized outstanding work |
| Pending operator decision | Requires human architectural or acceptance authority |

Do not use a stronger assurance classification than the available evidence establishes.

An obligation must not be closed merely because it has documentation, a passing model configuration or an associated test name.

Where multiple assurance mechanisms exist, describe what each independently contributes.

## 14. Documentation and correspondence review material

Update the existing documentation rather than unnecessarily creating parallel sources of truth.

Review and reconcile:

- `Docs/System/FormalVerification/formal-verification.md`
- `Docs/System/FormalVerification/verification-report.md`
- `Docs/System/FormalVerification/spec-review-notes.md`
- `Docs/System/FormalVerification/correspondence-review-material.md`
- `Docs/System/FormalVerification/correspondence-reviews.md`
- `formal/verification/obligations.json`
- `formal/verification/requirements.json`
- Relevant formal component definitions.
- Relevant agent engineering rules.

Correct misleading historical or introductory claims where they no longer represent the implementation.

In particular, reconsider the broad claim that the core request execution framework is mechanically verified.

A more defensible formulation is:

> Selected framework properties are mechanically model-checked, with bounded implementation correspondence and supplementary executable verification.

Documentation must distinguish what has been established from what remains conditional, deferred or proposed.

Regenerate correspondence review material and invalidate stale review evidence as required by changes to the reviewed inputs.

Do not impersonate human authority or record human acceptance.

Strict acceptance must continue to report an honest blocked state while required human approvals remain outstanding.

## 15. Methodology improvement

Consider what Round 7 reveals about the existing adversarial engineering and formal verification methodology itself.

In particular:

- Why did vacuous reachability witnesses survive previous review rounds?
- Why was the distinction between actual database state and application knowledge insufficiently represented?
- Why did source-tree correspondence checks overlook unstaged verification inputs?
- Why were fail-closed enforcement claims not independently subjected to failure injection?
- Why did the retry model's assumptions remain disconnected from the implementation mechanisms needed to establish them?
- What reusable verification techniques would have detected these problems earlier?

Extract durable, generalizable improvements to the applicable engineering guidance, skills or evaluations where justified by the evidence and permitted by the established workflow.

Do not merely add instructions specific to the discovered counterexamples.

The objective is to improve the likelihood that future agents detect analogous classes of defects in other systems.

## 16. Final verification sweep

Execute the applicable existing verification targets after the work is complete.

Include the established server, client, Postman, end-to-end and formal verification inventories.

Establish and report separately:

- Baseline test counts.
- Final test counts.
- Added, removed or replaced tests.
- Passed, failed and skipped tests.
- Formal positive-stage outcomes.
- Expected negative-control outcomes.
- Existential reachability results.
- Implementation correspondence results.
- Implementation mutation results.
- Verification-gate mutation results.
- Development acceptance status.
- Strict acceptance status.
- Remaining blocked obligations.

Use the existing evidence locations and reporting mechanisms.

Investigate and reconcile any discrepancies between reported totals and actual execution evidence.

A passing development verification target must not be represented as strict acceptance.

A blocked strict acceptance gate awaiting legitimate human review is an expected state, not a reason to weaken or circumvent the gate.

Do not silently omit expensive or failing verification stages.

Where a stage cannot be executed because of an environmental or tooling limitation, identify the limitation precisely and preserve the distinction between unexecuted and passing verification.

## 17. Required final report

Produce a substantive Round 7 report in the existing verification reporting structure.

### 17.1 Findings disposition

For each independent review finding, report:

| Finding | Severity | Reproduced | Root cause | Correction | Negative control | Regression enforcement | Final disposition |
|---|---|---|---|---|---|---|---|

Where a finding is not reproducible or its proposed interpretation is incorrect, provide the evidence establishing that conclusion.

### 17.2 Formal assurance inventory

Provide an updated property inventory distinguishing:

- Safety.
- Conditional liveness.
- Existential reachability.
- Implementation correspondence.
- Environmental assumptions.
- Structural guarantees.
- Mechanically enforced implementation guarantees.

Identify which previously overstated properties have been corrected or reclassified.

### 17.3 Retry safety report

Provide a dedicated assessment of:

- What the previous retry model established.
- What it failed to establish.
- What the strengthened model establishes.
- Which retry guarantees are currently implemented.
- Which guarantees remain architectural targets.
- Which guarantees are conditional on provider behavior.
- How the model handles non-idempotent business effects.
- How the model handles ambiguous commits and reconciliation.
- How attempt isolation is established or remains unresolved.
- What prevents accidental premature activation of retries.
- Which architectural alternatives were evaluated.
- What implementation work and operator decisions remain necessary.

Include a clear recommendation for the next retry implementation milestone.

### 17.4 Verification integrity assessment

Answer explicitly:

1. Can the verification gate certify a different source tree from the one being committed?
2. Can verification-surface discovery fail open?
3. Can a significant formal witness pass when its intended behavior is unreachable?
4. Can an accepted trace contradict independently observed durable database state?
5. Can an aggregate verification gate silently execute only a subset of the required scenarios?
6. Can a passing formal configuration conceal a failure mode permitted by production?
7. Can the verification machinery accept incomplete, stale or otherwise invalid evidence?
8. Can retry activation occur without mechanically enforced prerequisites?
9. Can a human correspondence approval be bypassed through an agent-controlled execution path?
10. What material assurance gaps remain after Round 7?

Do not answer these questions with unsupported assertions.

Reference the actual implementation, formal properties, executable controls and observed results.

### 17.5 Remaining risks and decisions

Explicitly identify:

- Remaining production defects.
- Conditional guarantees.
- Unenforced assumptions.
- Tooling limitations.
- Architectural decisions requiring authorization.
- Outstanding correspondence reviews.
- Unverified environmental behavior.
- Newly discovered hazards.
- Authorized deferrals.

Do not hide legitimate outstanding work behind a green aggregate result.

## 18. Round 7 closure criteria

Round 7 is complete when:

- All nine independent review findings have been investigated and accurately dispositioned.
- Reproduced defects have been corrected where authorized.
- The corrections are protected by meaningful executable regression mechanisms.
- Significant existential reachability claims have independent verification evidence.
- Transaction correspondence distinguishes actual durable database outcomes from application knowledge.
- Cleanup guarantees accurately reflect permitted production failure modes.
- Verification enforcement cannot silently certify partial or mismatched source.
- Retry safety has materially stronger formal modelling, explicit guarantees and actionable implementation obligations.
- Current production retry restrictions are preserved and mechanically enforced where necessary.
- The obligations ledger accurately represents the resulting assurance state.
- An independent adversarial review has challenged the corrected verification architecture.
- The applicable verification sweep has been executed and reconciled.
- Documentation and correspondence review material accurately reflect current evidence.
- Remaining architectural and human acceptance decisions are clearly presented to the operator.

A successful Round 7 does not require claiming that the entire framework is correct, that every environmental failure is recoverable or that all future retry architecture has already been implemented.

It requires materially stronger evidence, more accurate guarantees and fewer opportunities for incorrect implementations to be mistakenly accepted.

## 19. Execution principles

Work against the existing `tla-plus-integration` branch.

Use the established software factory, formal verification and adversarial engineering practices.

Preserve unrelated work.

Investigate actual source code and actual behavior.

Prefer root-cause correction over accommodation of a deficient model or verification tool.

Do not:

- Weaken properties merely to obtain passing model checks.
- Remove negative controls merely because they expose inconvenient failures.
- Substitute expected workload behavior for independently observed runtime behavior.
- Treat model assumptions as implementation guarantees.
- Represent an unexecuted test as passing.
- Fabricate verification evidence.
- Bypass verification or review gates to obtain a green result.
- Impersonate human review authority.
- Activate production retries prematurely.
- Undertake unrelated architectural redesign.
- Expand scope merely to increase the volume of work.

Commit coherent changes with the appropriate verification evidence and follow the established repository workflow.

The deliverable is an improved framework and an improved assurance mechanism, not simply a report explaining what could be improved.

The most important measure of success is whether the corrected verification architecture can distinguish a genuinely correct implementation from a plausible but incorrect one.
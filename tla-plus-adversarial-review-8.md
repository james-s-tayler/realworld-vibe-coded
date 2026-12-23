# Round 8 — Production Retry Correctness, Formal Semantics, Implementation Correspondence and Adversarial Engineering Improvement

## 1. Context

Repository:

https://github.com/james-s-tayler/realworld-vibe-coded

Branch: `tla-plus-integration`

Pull request:

https://github.com/james-s-tayler/realworld-vibe-coded/pull/706

Round 7 changeset:

https://github.com/james-s-tayler/realworld-vibe-coded/compare/59184664...567886be

Independently reviewed revision:

`567886be28e124a5669dc578836bd3c4c1f1b123`

The framework has undergone seven rounds of formal specification development, implementation correspondence, adversarial engineering, production defect correction and verification infrastructure development.

Round 7 introduced several meaningful improvements:

- Genuine existential reachability witnesses.
- More robust formal verification surface discovery.
- Fail-closed verification infrastructure.
- Aggregate scenario inventory validation.
- Acceptance evidence validation.
- Concurrent subprocess output draining.
- Independent durable database observations.
- SQL Server-based correspondence workloads.
- A dedicated `RetryProtocol.tla` specification.
- Production SQL Server execution-strategy retries.
- Executable retry-related implementation tests.

The reported server test inventory increased from 432 to 453 passing tests.

However, independent review identified significant remaining defects in the retry architecture, its formal specification, its implementation correspondence and the verification mechanisms responsible for establishing its correctness.

The most serious defect is that production retries can blindly replay an entire command following an ambiguous commit, potentially duplicating non-idempotent durable business effects.

The positive formal model excludes this behavior, even though production permits it.

This is a failure of implementation correspondence and of the broader engineering methodology.

## 2. Operator authorization and intended outcome

The operator explicitly authorized enabling production retries, modelling their semantics and establishing implementation correspondence sufficient to make them safe.

Production retry activation was therefore intentional.

The problem is not that retries were enabled. The problem is that the implementation does not satisfy the required safety contract.

Round 8 must correct this.

The operator authorizes the architectural and production implementation changes necessary to establish safe retry semantics, including changes to transaction orchestration, dependency scopes, exception classification, durable command identity, outcome reconciliation, persistence, audit infrastructure and associated database migrations where justified.

Do not interpret the earlier restrictions against substantial architectural redesign as a reason to leave essential retry-safety mechanisms unimplemented.

This round is not complete merely because:

- A better retry model exists.
- Architectural alternatives have been documented.
- Unsafe production behavior has been acknowledged.
- Additional obligations have been recorded.
- Production retries have been disabled.
- A pre-commit transient failure can be retried successfully.
- A positive model configuration passes TLC.
- The existing test suite passes.

The intended final state is a production retry implementation that satisfies the formally specified contract, with independently established implementation correspondence, meaningful adversarial controls and permanent regression enforcement.

Temporarily disabling unsafe retries during development is acceptable. Permanently disabling retries is not the intended solution.

Where a guarantee is impossible under arbitrary environmental failure, specify the strongest achievable guarantee, preserve uncertainty honestly and identify the environmental assumptions required for stronger progress guarantees.

The target is:

> Effectively-once transactional command execution, with durable outcome recovery, bounded retries, execution-attempt isolation, correct audit attribution and explicit uncertainty under environmental failure.

This is not a claim of unrestricted distributed exactly-once execution.

## 3. Primary objective

Establish a coherent chain of assurance from intended semantics to actual production behavior:

1. Define the intended framework contract.
2. Formalize the contract in TLA+.
3. Establish that the model accurately represents the relevant environmental and implementation behavior.
4. Model-check the safety and conditional progress properties.
5. Establish existential reachability of significant behaviors.
6. Construct deliberately defective worlds that violate the intended properties.
7. Implement the mechanisms required to satisfy the contract.
8. Establish implementation correspondence against the actual production implementation.
9. Independently observe durable outcomes.
10. Execute meaningful production implementation mutations.
11. Mechanically enforce the resulting guarantees.
12. Independently review the entire assurance chain.

The verification machinery must be capable of rejecting a plausible, compiling, agent-generated implementation that does not satisfy the intended retry contract.

Do not adapt the model to accommodate an incorrect implementation merely to obtain passing verification.

Do not introduce abstract assumptions that effectively grant the implementation guarantees it has not established.

## 4. Independent review — findings requiring changes

The following findings are reproduced verbatim from the independent review of Round 7, with presentation-only conversion of graphical elements to Markdown.

The operator's clarification concerning production retry authorization supersedes any earlier interpretation that retry activation itself was unauthorized. The technical findings remain applicable.

Treat these findings as adversarial hypotheses to investigate against the actual source, model, runtime behavior and verification machinery.

Independently reproduce the defects wherever possible.

### P0 — Production retries permit blind replay after an ambiguous commit

[AppDbContextExtensions.cs, lines 9–14](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/AppDbContextExtensions.cs#L9-L14) · [UnitOfWork.cs, lines 298–334](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L298-L334)

The production configuration now contains:

```csharp
options.UseSqlServer(
    connectionString,
    sqlServer => sqlServer.EnableRetryOnFailure(maxRetryCount: 1));
```

The entire transaction attempt remains inside `strategy.ExecuteAsync`.

When a commit throws, the implementation records the `CommitIssued` fact, preserves uncertainty in the audit record, and rethrows the exception.

There is no retry suppression for issued-but-unconfirmed commits. There is no durable command journal. There is no reconciliation operation.

Consequently, a retry-eligible exception during commit can cause the entire command to execute again.

Consider a non-idempotent command that increments a durable value by 10.

**Counterexample: lost commit acknowledgement**

| Execution stage | Durable value |
|---|---:|
| Initial value | 100 |
| Attempt 1 commits — acknowledgement lost; application observes a transient exception. | 110 |
| EF Core retries — the handler executes again and commits the same logical operation. | 120 |
| Correct durable value | 110 |
| Possible durable value | 120 |

This is exactly the failure mode that motivated the retry workstream.

The attached agent report explicitly acknowledges that non-idempotent lost-acknowledgement recovery and the durable command journal remain outstanding. Yet retries are already active.

**Required correction:** Immediately restore single-attempt production semantics, or implement and mechanically verify a policy that prevents replay of an uncertain commit and establishes every other required replay-safety precondition.

Preserving uncertainty in an audit record is not equivalent to preventing duplicate effects.

---

### P1 — The verified retry configuration excludes actual production behavior

[Retry.cfg, lines 1–10](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/formal/Retry.cfg#L1-L10)

The new retry model's positive configuration declares:

```tla
CONSTANT MaxAttempts = 2
CONSTANT RetryEnabled = TRUE
CONSTANT BlindReplayAllowed = FALSE
CONSTANT ReconcileAvailable = TRUE
CONSTANT UniqueEffect = TRUE
```

Compare that with the implementation:

| Mechanism | Verified model | Production |
|---|---|---|
| Retry enabled | Yes | Yes |
| Maximum attempts | 2 | 2 |
| Blind replay prohibited | Yes | Not enforced |
| Reconciliation available | Yes | Not implemented |
| Logical command uniqueness | Yes | Not established |
| Per-attempt audit identity | Represented | Not established |

This is a significant correspondence failure.

The new formal specification does establish properties of a proposed retry architecture. It does **not** establish those properties for the retry architecture that has just been enabled.

The positive model represents a safer system than production.

**Required correction:** Introduce an implementation-faithful configuration representing the actual retry policy, including the missing mechanisms. Require it to expose the corresponding counterexamples until those mechanisms are implemented.

The target architecture model should remain separate from the production correspondence claim.

---

### P1 — The acknowledgement-loss workload avoids the newly enabled retry policy

[TransactionTrace.cs, lines 352–367](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/formal/TransactionTrace.cs#L352-L367) · [Lines 217–221](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/formal/TransactionTrace.cs#L217-L221)

This explains why the formal suite can remain green despite the preceding production defect.

```csharp
if (mode == "sql-retry")
{
    optionsBuilder.UseResilientSqlServer(connectionString);
}
else
{
    optionsBuilder.UseSqlServer(connectionString);
}
```

Only the `sql-retry` workload uses the production retry configuration.

The acknowledgement-loss workload uses the non-retrying configuration. Furthermore, its injected exception is an `IOException`, rather than an exception demonstrated to be retry-eligible under the production SQL Server strategy.

The two critical behaviors are therefore verified separately:

- Retrying a transient failure before commit.
- Preserving uncertainty after an ambiguous commit without retries.

Their dangerous interaction is not tested.

**Required correction:** Combine the production execution strategy, an actual non-idempotent database mutation, and an acknowledgement-loss injection that the configured execution strategy considers retryable.

The test must independently establish the durable effect count, application outcome, number of attempts and audit evidence.

---

### P1 — Clearing the change tracker does not establish retry isolation

[UnitOfWork.cs, lines 99–132](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L99-L132)

The implementation now performs:

```csharp
_dbContext.ChangeTracker.Clear();
```

This is useful, but it is not equivalent to reconstructing an execution attempt.

| Execution state | Reset by `ChangeTracker.Clear()` |
|---|---|
| EF Core tracked entity entries | Yes |
| Mutated CLR entity instances | No |
| Mutable handler fields | No |
| Scoped dependency state | No |
| Mutable command payloads | No |
| Previously dispatched domain events | No |
| External effects | No |
| DbContext instance state generally | No |

Furthermore, the clearing operation is unconditional. It executes on the initial attempt too, potentially detaching pending state belonging to an existing direct caller of `IUnitOfWork`.

The formal retry model expresses isolation as:

```tla
RetryIsolation ==
    (phase = "Running" /\ attemptNo > 1)
        => attemptEffect = 0
```

And the retry action explicitly assigns `attemptEffect' = 0`.

That establishes a narrow abstract reset, not fresh implementation execution state.

**Required correction:** Establish precisely which execution state may survive an attempt, and either mechanically enforce replay-safe handler constraints or reconstruct the per-attempt execution scope.

Add an adversarial workload with mutable scoped dependency state that survives `ChangeTracker.Clear()`.

---

### P1 — The deferred audit identity hazard is now active

[UnitOfWork.cs, lines 108–117](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L108-L117) · [Lines 182–193](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L182-L193)

The previous rounds deferred per-attempt audit identity because production retries were disabled.

That precondition no longer holds.

Each attempt now creates a new audit scope, but a unique attempt identifier is not propagated into every associated entity-level audit event.

The SQL retry workload verifies that two transaction outcome records exist, with a rollback followed by a commit. That does not establish which individual entity events belong to which attempt.

The existing `CorrelationId` is insufficient because both attempts belong to the same request.

**Required correction:** Either restore the condition under which the deferral was authorized or implement and verify per-attempt audit identity across transaction and entity records.

The agent must revisit every existing deferral whose justification depended on single-attempt execution.

---

### P1 — The new retry model still contains structurally weak guarantees

[RetryProtocol.tla, lines 292–332](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/formal/RetryProtocol.tla#L292-L332)

Introducing a dedicated retry specification was the right direction. However, several of its properties have names that imply substantially stronger guarantees than their predicates establish.

| Property | Remaining weakness |
|---|---|
| `AtomicCommandOutcome` | No independently persisted command journal exists in the model, so atomicity between journal and business effects is not actually tested. |
| `ResultReplayConsistency` | Checks the effect count, not whether the replay returns the original Result or payload. |
| `AttemptIdentityUniqueness` | Attempt identifiers are generated from an incrementing counter and checked using set cardinality. No independent identity allocation mechanism is represented. |
| `CommandIdentityIntegrity` | Checks a boolean that can only become true through an explicitly enabled defect action. No actual command identities or payloads are represented. |
| `TenantIsolation` | Checks an effect counter that can only change through the cross-tenant defect action. No competing tenants are represented. |
| `AmbiguousCommitSafety` | Checks reconciliation against an effect counter that the reconciliation action itself uses to determine the outcome. |
| `ConditionalProgress` | Defined but not checked as a meaningful positive terminal-progress property in the main retry configuration. |

There is also a direct reachability problem.

`ReconcileRolledBack` requires:

```tla
phase = "Ambiguous"
effectCommits = 0
```

But the normal action that enters `"Ambiguous"` is `CommitAckLost`, which increments `effectCommits`.

The model therefore does not adequately represent the world where a commit faults and the transaction genuinely did not commit.

Additionally, `ReplayCompleted` does not model a second submission of a logical command. It transitions the existing execution to `"Terminal"` without changing its state.

**Required correction:** Model actual logical command identities, independently represented durable outcome records, competing submissions, request payloads, reconciliation observations and multiple tenants.

A property should constrain independently evolving system state, rather than simply check that a defect flag has not been activated.

---

### P1 — The disposal correspondence binding observes containment, not successful disposal

[TransactionProtocol.tla, lines 828–838](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/formal/TransactionProtocol.tla#L828-L838) · [UnitOfWork.cs, lines 366–378](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs#L366-L378)

Round 7 introduces an explicit disposal observation, which is an improvement over entirely hidden cleanup.

Unfortunately, it binds to the completion of:

```csharp
await DisposeSecondaryAsync(transaction, "transaction");
```

That helper catches and contains disposal exceptions.

Consequently, completion of the helper does not establish that the transaction was successfully disposed.

The corresponding model action nevertheless assigns:

```tla
disposed' = TRUE
ownedTx' = FALSE
txState' = "AttemptDone"
```

The binding therefore asserts facts that the observed implementation event does not establish.

The new `TransactionRealisticCleanup.cfg` correctly demonstrates that `TransactionCleanup` fails when disposal fails. However, that negative control does not resolve the implementation correspondence problem.

**Required correction:** Independently observe successful disposal and contained disposal failure. Model them as different transitions with different resource-ownership implications.

Introduce an implementation-level fault-injection workload demonstrating that a swallowed disposal exception cannot produce a trace asserting successful disposal.

**Resolution in this pass:** `UnitOfWork` now disposes the owned transaction through `DisposeOwnedTransactionAsync`, which awaits `transaction.DisposeAsync()` inside a try/catch and logs and contains disposal failures. `DisposeSecondaryAsync` remains used for the audit scope. The model binds `DisposeTransaction` to normal completion and `DisposeFails` to the fault point of that same statement; `DisposeFails` leaves `disposed = FALSE` and `ownedTx = TRUE`, while `CleanupSettles` includes both disposal transitions. The `missing-disposal` workload now preserves a successful commit and injects `IOException("transaction disposal failed (injected)")` only during disposal. The workload emits the actual sequence `... CommitConfirmed -> DisposeFails -> CommandSettled("Committed")`. An initial run with `Transaction.cfg` exposed a correspondence-mapping defect: both formal endpoints selected the same native statement, so event 8 was mapped to `DisposeTransaction`. The annotations were split so each formal action binds to that statement independently. A new `TransactionTraceDisposalFailure.cfg` enables `DisposalCanFail`, and the corrected `transaction-trace-missing-disposal` validation now maps event 8 to `DisposeFails`; its TLC witness reaches `AttemptDone` with `disposed = FALSE` and `ownedTx = TRUE`, followed by a committed command settlement. The separate `TransactionControlCleanup.cfg` safety control still rejects `TransactionCleanup` when `DisposalCanFail = TRUE`, and the isolated liveness experiment with `DisposeFails` included in cleanup fairness completed without a temporal violation. Trace acceptance and human correspondence review remain separate from this mechanical conformance result.

---

### P1 — Durable-state observation can still manufacture model history

[TransactionProtocol.tla, lines 687–704](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/formal/TransactionProtocol.tla#L687-L704)

The new `DurableCommitObserved` binding is a meaningful improvement.

However, the observation action changes the model's durable effect counters:

```tla
effects1Commits' =
    IF outcome = "Committed" /\ effects1Commits = 0
    THEN 1
    ELSE effects1Commits
```

This means the observation is not solely constraining existing database reality. It can create the durable-effect accounting that makes the observation consistent.

A database read should establish knowledge about an independently existing durable state, not retroactively establish the state itself.

For a single attempt, this can serve as a useful abstraction of an unknown outcome. Under retries and non-idempotent effects, however, the distinction becomes essential.

**Required correction:** Separate actual commit transitions from knowledge acquisition.

A durable effect should change when the database commits. Reconciliation should constrain or reveal that effect without modifying it.

---

### P2 — Production retry activation also changes behavior outside transactional commands

[InfrastructureServiceExtensions.cs, lines 33–47](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/InfrastructureServiceExtensions.cs#L33-L47) · [ExceptionHandlingBehavior.cs, lines 47–81](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.SharedKernel/MediatR/ExceptionHandlingBehavior.cs#L47-L81)

The resilient SQL Server configuration is applied to both `AppDbContext` and `TenantStoreDbContext`.

Meanwhile, the exception handling behavior now rethrows transient provider failures for every applicable request.

Queries, however, bypass `TransactionBehavior` and therefore do not receive its whole-request execution strategy.

There are now potentially different retry and exception-routing semantics for:

- Transactional commands.
- Queries.
- ASP.NET Identity operations.
- Tenant store operations.
- Direct DbContext consumers.

This is a broader production change than the dedicated command retry model establishes.

**Required correction:** Inventory every affected execution boundary and qualify its retry semantics independently. Do not generalize evidence from a single transactional DevOnly command to every consumer of the configured provider.

---

### P2 — The Git index identity check still compares filenames rather than content

[Build.TlaPlus.cs, lines 74–98](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/Task/Runner/Nuke/Build.TlaPlus.cs#L74-L98)

The new `FormalVerificationSurface` substantially improves the pre-commit gate.

It now rejects unstaged and untracked verification inputs, checks configuration parsing failures, broadens the production-source surface and verifies compiled reference hashes.

However, the post-verification Git index comparison is:

```csharp
if (!after.StagedFiles.SequenceEqual(
        decision.StagedFiles,
        StringComparer.Ordinal))
    throw new InvalidOperationException(...);
```

This compares staged filenames.

Consider a file that is modified and staged while verification is running. The filename remains the same, and the working tree matches the new index.

Both the dirty-file check and filename equality check can succeed, despite the verified content differing from the final staged content.

**Required correction:** Capture and compare the actual Git index tree identity, for example using `git write-tree`, or verify an immutable snapshot.

There is also a smaller path-discovery issue in [FormalVerificationSurface.cs, lines 265–290](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/Task/Runner/Nuke/FormalVerificationSurface.cs#L265-L290): Git's newline-delimited filename output can quote unusual filenames, interfering with prefix matching. Use NUL-delimited output and parse paths without Git's display quoting.

---

### P2 — Retry activation introduces a previously dormant domain-event hazard

[AppDbContext.cs, lines 40–59](https://github.com/james-s-tayler/realworld-vibe-coded/blob/567886be/App/Server/src/Server.Infrastructure/Data/AppDbContext.cs#L40-L59)

The framework still dispatches and clears domain events during `SaveChangesAsync`, before the enclosing transaction commits.

If an attempt dispatches an event and subsequently encounters a retryable failure, database rollback does not necessarily undo the dispatched effect.

A second attempt can repeat the event.

Previous rounds explicitly identified this as a conditional hazard. Retry activation makes its interaction with command replay material.

**Required correction:** Either mechanically restrict retriable commands to replay-safe transactional effects or establish an appropriate transactional outbox or equivalent mechanism.

The absence of domain events in the current verification workloads is not a general framework guarantee.

## 5. Establish the actual baseline and reproduce the defects

Before designing the replacement architecture:

1. Read the existing formal specifications, obligations ledger, component definitions, correspondence reviews, Round 7 prompt and verification report.
2. Inspect the complete relevant production implementation.
3. Establish the actual configured retry policy at every affected execution boundary.
4. Reconcile the reported test counts and formal verification outcomes against actual execution.
5. Identify all previously accepted assumptions and deferrals that depended on single-attempt execution.
6. Reproduce the independent review's findings.
7. Record which defects are established through source inspection, formal counterexamples, runtime reproduction or a combination of these.

### 5.1 Mandatory initial counterexample

Before correcting the ambiguous-commit replay defect, construct an executable workload against the current production implementation that:

1. Establishes a known durable initial value.
2. Executes a command performing a non-idempotent modification.
3. Allows the actual SQL Server transaction to commit.
4. Injects an exception after the commit succeeds but before acknowledgement reaches the transaction orchestrator.
5. Uses an exception that the actual configured production execution strategy recognizes as retry-eligible.
6. Observes whether the handler executes again.
7. Independently reads the final durable database state.
8. Records the actual returned outcome and persisted audit evidence.

For example:

```text
Initial durable value: 100
Command effect: increment by 10

Attempt 1:
  Durable value becomes 110.
  Commit acknowledgement is lost.

Attempt 2:
  The logical command executes again.
  Durable value becomes 120.
```

The test should demonstrate the current defect if the independent review's analysis is correct.

Do not substitute a unique-key insertion workload for this test.

A uniqueness violation could conceal duplicate execution of an operation that is not generally idempotent.

Verify the retry eligibility of the injected exception against the actual provider strategy rather than assuming it from the exception's name.

If the counterexample cannot be reproduced, investigate and establish the reason using actual implementation and provider evidence.

Retain the reproducer as a permanent regression workload after correction.

## 6. Investigate the real provider and framework semantics

The retry protocol must accurately reflect the mechanisms that execute in production.

Investigate the actual pinned versions of:

- EF Core.
- EF Core SQL Server provider.
- Microsoft.Data.SqlClient.
- MediatR.
- Audit.NET and Audit.EntityFramework.
- Finbuckle multi-tenancy.
- ASP.NET Identity.
- TlaLink.

Use actual upstream source code, documented contracts and executable provider probes where necessary.

Do not rely solely on generic documentation about retry strategies.

Establish precisely:

- Which exceptions are considered retryable.
- How wrapped exceptions are classified.
- How retry exhaustion is represented.
- Whether provider-level retries can occur inside application-level attempts.
- How nested execution strategies behave.
- What state survives repeated execution of a delegate.
- Which operations can fail before sending a commit.
- Which operations can fail after sending a commit.
- Which observations establish whether a commit landed.
- Whether rollback can establish the outcome of an already-issued commit.
- How transaction disposal failures affect connection and context usability.
- How cancellation affects retry admission, retry delay, reconciliation and cleanup.
- Whether the existing retry budget covers every relevant execution boundary.
- Which database isolation and uniqueness semantics are necessary to establish safe concurrent command execution.

Distinguish documented guarantees, implementation-derived behavior, experimentally observed behavior and unsupported assumptions.

Investigate the reflective invocation of EF Core's internal transient exception detector.

Either establish a reliable compatibility contract with the pinned provider or implement an appropriate alternative. A provider version change must not silently invalidate the exception-routing assumptions on which retry safety depends.

## 7. Formal architecture — distinguish logical commands, attempts and requests

The retry specification must represent the relevant entities and their relationships independently.

At minimum, distinguish:

| Entity | Required semantics |
|---|---|
| Logical command | The business operation whose effects must not be duplicated |
| Command identity | Stable across retries and supported resubmissions of that logical operation |
| Execution attempt | One execution of the command against a particular attempt environment |
| Attempt identity | Unique attribution of each execution attempt |
| Request identity | One external or internal submission |
| Correlation identity | Observability and request tracing |
| Tenant identity | Security and isolation boundary |
| Request payload | The intended operation and its input |
| Durable business state | Actual committed application data |
| Durable command outcome | Persisted evidence of logical command completion |
| Application knowledge | What the current process can legitimately infer |
| Client knowledge | What the caller has actually observed |
| Audit evidence | Persisted observations of individual attempts |

These must not be collapsed into a single phase or outcome variable where doing so conceals meaningful failure modes.

An execution attempt is not itself a logical command.

A request can end without the logical command's outcome becoming known to that request.

A transaction can commit without the application receiving confirmation.

A logical command can have a committed outcome even when its final HTTP response was never delivered.

### 7.1 Identity semantics

Establish a precise identity contract.

Investigate how command identity is generated, supplied, validated, propagated, persisted and recovered.

Distinguish:

- Internal retry of the same execution request.
- External resubmission after a response is lost.
- Concurrent duplicate submission.
- A genuinely new command with an identical payload.
- Reuse of a command identity with a different payload.
- Reuse of a command identity in a different tenant.
- Resubmission by a different authenticated principal.

A payload fingerprint alone must not be treated as proof that two independent requests are the same intended logical command.

Establish how deduplication interacts with authorization. Replaying a previously stored outcome must not disclose another tenant's or principal's data or bypass applicable access controls.

Define the supported identity lifetime and retention contract.

Deleting a command outcome record must not silently invalidate an advertised deduplication guarantee.

Do not claim protection against external duplicate requests that do not carry or resolve to the same logical command identity.

## 8. Formal architecture — actual database reality versus knowledge

Refactor the relevant specifications so actual durable state and knowledge of that state are represented separately.

For example, conceptually distinguish:

```tla
actualDatabaseState
durableCommandRecords
attemptDatabaseOutcomes
applicationKnowledge
clientKnowledge
auditRecords
```

These names are illustrative, not prescribed implementation details.

### 8.1 Actual commit transitions

The durable business effect must change when the database commits.

Model both relevant commit-fault worlds:

1. The commit does not land, and the application receives an exception.
2. The commit lands, but the application receives an exception instead of confirmation.

Both may produce an identical application-level exception.

The model must therefore support different actual database outcomes with the same application observation.

### 8.2 Observation transitions

A reconciliation or durable-read observation must constrain existing model state.

It must not create historical durable business effects to accommodate the observation.

Conceptually:

```tla
ObserveDurableOutcome(command, observedOutcome) ==
    /\ observedOutcome = ActualDurableOutcome(command)
    /\ applicationKnowledge' =
         [applicationKnowledge EXCEPT
             ![command] = observedOutcome]
    /\ UNCHANGED actualDatabaseState
    /\ UNCHANGED durableCommandRecords
```

This is illustrative pseudocode.

Investigate the correct treatment of observations made when a prior attempt may still be in flight.

An absent command outcome record is not necessarily proof that no earlier transaction can subsequently commit.

Represent appropriate isolation, serialization, uniqueness or fencing mechanisms.

### 8.3 Transaction lifecycle composition

Establish the actual semantic relationship between:

- `TransactionProtocol.tla`
- `RetryProtocol.tla`
- `RequestPipeline.tla`
- `TransactionAudit.tla`

The models do not necessarily need to be merged into one large specification.

However, their shared concepts must have coherent contracts, and the implementation must satisfy the relevant assumptions at their boundaries.

Investigate TLA+ module composition, shared abstractions, refinement mappings and assume-guarantee reasoning as appropriate.

A statement in the verification report that two specifications are related is not sufficient evidence that their semantics compose correctly.

Avoid duplicating incompatible transaction semantics across independently passing specifications.

## 9. Design and implement safe command retry orchestration

Design an architecture that satisfies the formal contract.

The operator authorizes implementing the necessary production changes.

Evaluate alternatives based on correctness, simplicity, provider semantics, operational consequences, existing architecture and the ability to establish meaningful formal and implementation evidence.

The following mechanisms are strong candidates, but the implementation should follow from the verified contract rather than being forced into a predetermined design.

### 9.1 Atomic durable command outcome

Investigate and implement a durable command execution journal or an equivalent mechanism that can establish whether a particular logical command has committed.

Where a transaction successfully commits, the durable command outcome and its business effects must be committed atomically.

The model must independently represent both, so that separating their persistence can violate a meaningful invariant.

Establish the required database uniqueness or concurrency mechanism.

Do not rely on uniqueness constraints attached to arbitrary business entities as the general retry-safety mechanism.

### 9.2 Reconciliation

Implement explicit reconciliation for uncertain commit outcomes.

The protocol must support:

- Confirmed successful commit.
- Confirmed failure before commit.
- Confirmed rollback.
- Unconfirmed commit.
- Commit that landed without acknowledgement.
- Commit that did not land.
- Reconciliation that discovers a previous successful outcome.
- Reconciliation that establishes safe retry admission.
- Reconciliation that cannot establish an outcome.
- Temporary reconciliation infrastructure failure.
- Reconciliation and retry-budget exhaustion.

The framework must not blindly replay a command merely because an exception is classified as transient.

Retry eligibility must depend on the transaction phase, the logical command's existing durable outcome and the guarantees provided by the replay-safety mechanism.

Provider-transient classification is necessary for some retry decisions. It is not sufficient to establish that replay is safe.

### 9.3 Durable outcome recovery

When a previously committed logical command is recovered, establish what outcome is returned to the caller.

If the contract promises replay of the original Result, the model and implementation must preserve the relevant Result status and payload.

A repeated command must not merely return a generic success response or a duplicate-key Conflict when the contract requires the original successful outcome.

Investigate serialization, schema evolution, payload size, sensitive information and retention requirements for durable outcomes.

Explicitly document any result types or command categories that cannot support the general outcome replay contract.

### 9.4 Concurrency

Implement and verify safe execution when multiple requests simultaneously submit the same logical command.

The protocol must prevent more than one committed application of the logical command.

Investigate:

- Concurrent identity reservation.
- Competing transaction attempts.
- Database uniqueness enforcement.
- Locking and isolation semantics.
- In-flight attempts whose outcome has not yet become visible.
- A process dying while another request waits.
- Deadlock and timeout behavior.
- Recovery after process restart.
- Independent execution of unrelated commands.

Do not serialize all application commands globally merely to simplify the model unless there is a compelling architectural justification.

## 10. Implement genuine retry-attempt isolation

The current `ChangeTracker.Clear()` mechanism is insufficient as a general execution-isolation contract.

Establish what state belongs to:

- The logical command.
- The incoming request.
- A single execution attempt.
- A transaction.
- A scoped dependency.
- The process.

Investigate moving retry orchestration outside the per-attempt dependency scope.

Where appropriate, create a fresh attempt scope containing:

- A fresh `DbContext`.
- A fresh transaction.
- Fresh repositories.
- Fresh handler state.
- Fresh mutable scoped dependencies.
- Fresh domain-event collections.
- Fresh attempt audit context.
- Explicitly propagated immutable command and tenant context.

Do not assume a fresh dependency scope automatically establishes complete isolation. Singleton state, mutable objects passed into scopes, static state and external resources require their own treatment.

Establish which state is intentionally shared across attempts and which state is prohibited from surviving a failed attempt.

Investigate the implications for MediatR pipeline construction, nested command execution and the existing `IUnitOfWork` API.

Preserve or explicitly revise the direct-caller contract. Do not silently discard previously tracked state belonging to a caller.

Introduce executable adversarial tests demonstrating the difference between clearing EF change-tracking state and obtaining genuine attempt isolation.

Include a test in which mutable scoped state changes the business outcome on the second attempt if it is incorrectly reused.

The test must fail under the defective implementation and pass under the corrected production architecture.

## 11. Implement and verify audit-attempt attribution

Establish a coherent audit identity contract across:

- Logical commands.
- Execution attempts.
- Requests.
- Transaction outcome records.
- Entity-level audit events.
- Domain events where applicable.
- Reconciliation operations.

An entity-level audit event must be attributable to the attempt that generated it.

Do not infer attempt identity from record ordering, timestamps, file names or shared request correlation identifiers.

Establish that a rolled-back first attempt and a committed subsequent attempt can be independently reconstructed from actual persisted audit records.

Represent the case where the first attempt committed but acknowledgement was lost.

The audit system must distinguish:

- Actual durable effects.
- What the application knew at the time.
- What later reconciliation established.

Later reconciliation must not falsify the historical observation that the application was uncertain at an earlier point.

Investigate append-only reconciliation evidence or another appropriate mechanism.

Preserve the previously established distinction between audit persistence failure and application outcome.

Do not promise complete audit delivery under arbitrary storage failure.

Where audit evidence is required for a particular stronger guarantee, establish the appropriate persistence and atomicity mechanism instead of assuming availability.

## 12. Domain events and irreversible effects

Retry activation changes the significance of effects occurring outside the owned database transaction.

Investigate every framework mechanism through which command handlers can cause effects that database rollback does not undo.

Include:

- Domain event dispatch.
- Background job scheduling.
- Message publication.
- HTTP calls.
- Filesystem writes.
- Cache mutation.
- External service invocation.
- Other database connections or contexts.

Establish the supported contract for retriable command handlers.

Where a retriable command must produce an irreversible external effect, implement a transactional outbox or an equivalent mechanism as appropriate.

Where external effects are not supported inside retriable command handlers, establish mechanically enforced restrictions appropriate to the framework.

Do not rely solely on developer documentation instructing handlers to behave safely.

Distinguish:

- Atomic persistence of an intention to publish.
- Successful publication.
- Duplicate delivery.
- Consumer-side deduplication.
- Actual external effect.

Do not represent an outbox as proof of arbitrary distributed exactly-once delivery.

The formal specification must model the relevant external-effect boundary and demonstrate why replay cannot cause unapproved duplicate effects.

## 13. Retry eligibility, cancellation and progress

### 13.1 Explicit retry policy

Establish precise rules for retry admission.

Distinguish:

- Transient infrastructure failures before commit.
- Deterministic application failures.
- Validation failures.
- Authorization failures.
- Concurrency conflicts.
- Provider command timeouts.
- Deadlocks.
- Cancellation.
- Unknown commit outcomes.
- Cleanup failures.
- Audit persistence failures.
- Reconciliation failures.

A retryable exception must not automatically imply a retryable logical command state.

Prevent nested retry layers from silently multiplying the intended retry budget.

Document the exact meaning of the attempt limit and whether provider-operation retries and reconciliation attempts have separate budgets.

### 13.2 Cancellation

Model and verify cancellation across the entire logical command lifecycle.

Include:

- Cancellation before initial admission.
- Cancellation during a handler.
- Cancellation during a database operation.
- Cancellation before commit issuance.
- Cancellation during commit.
- Cancellation after a durable commit.
- Cancellation during rollback.
- Cancellation during retry delay.
- Cancellation during reconciliation.
- Cancellation after the next attempt becomes eligible but before admission.

The contract must distinguish cancellation of the caller's request from actual cancellation of a durable business operation.

A caller disconnecting after a successful commit does not undo that commit.

Observed cancellation must prevent admission of further business execution attempts, subject to the precisely specified admission race.

Cleanup or recovery work that is intentionally independent of request cancellation must have separately defined semantics and bounds.

### 13.3 Conditional progress

Define meaningful positive progress properties.

Do not equate retry reachability with logical command termination.

Establish the environmental assumptions under which:

- An admitted attempt eventually settles.
- An eligible retry is eventually admitted or deliberately abandoned.
- An ambiguous commit eventually becomes resolved when sufficient evidence and infrastructure availability exist.
- Retry exhaustion eventually produces an appropriate terminal application outcome.
- Concurrent duplicate requests do not remain blocked indefinitely under the stated fairness assumptions.

Model persistent failure and unavailable reconciliation honestly.

Do not manufacture unconditional liveness by excluding indefinite environmental unavailability.

## 14. Target formal property inventory

The following properties are proposed semantic targets.

Refine their exact names and predicates as necessary, but do not weaken their intended contracts merely to obtain passing model checks.

| Property | Intended guarantee |
|---|---|
| `AtMostOnceLogicalCommit` | A logical command cannot durably apply its transactional business effects more than once |
| `AtomicCommandOutcome` | Durable command completion and the associated business mutations are atomically committed |
| `NoFalseSuccess` | A successful command outcome cannot be asserted without sufficient evidence |
| `NoFalseFailure` | A committed or unresolved outcome cannot be misrepresented as a confirmed rollback |
| `RetryIsolation` | A new attempt does not inherit prohibited mutable state from an earlier attempt |
| `RetryEligibility` | Retry admission occurs only for eligible failures and replay-safe command states |
| `AmbiguousCommitSafety` | An uncertain commit cannot lead to duplicate business effects |
| `ResultReplayConsistency` | A recovered logical command outcome is consistent with its original durable Result |
| `AttemptIdentityUniqueness` | Independently allocated execution attempt identities cannot collide within their required scope |
| `AuditAttemptIsolation` | Entity and transaction audit evidence is attributable to the correct attempt |
| `AuditOutcomeSoundness` | Audit classification cannot assert more knowledge than is available |
| `RetryBudgetSafety` | Attempt admission cannot exceed the applicable retry budget |
| `CancellationStopsRetry` | Observed cancellation prevents additional business execution admission |
| `TenantIsolation` | One tenant cannot recover, mutate or deduplicate another tenant's logical commands |
| `CommandIdentityIntegrity` | A logical command identity cannot authorize a different operation or incompatible payload |
| `ConcurrentDeduplication` | Competing submissions of the same logical command cannot both apply its effects |
| `ObservationDoesNotMutateReality` | Durable-state observations cannot manufacture or modify durable business history |
| `ExternalEffectSafety` | Re-execution cannot cause prohibited duplicate irreversible effects |
| `PrimaryOutcomePreservation` | Secondary cleanup failures cannot falsify an already established primary outcome |
| `ConditionalResourceRelease` | Resources are released under explicitly stated provider assumptions |
| `ConditionalProgress` | Logical command execution eventually settles under stated availability and fairness assumptions |

### 14.1 Non-tautological modelling

For every property, identify the independent state and behavior it constrains.

Examples of unacceptable verification patterns include:

- Representing command identity integrity solely as `~payloadMismatch`.
- Representing tenant isolation solely as `crossTenantEffect = 0`, where only an explicitly named defect action can change the counter.
- Checking replay consistency without modelling independently represented replayed Results.
- Checking journal atomicity without modelling the journal separately from business effects.
- Checking attempt isolation immediately after an action unconditionally assigns the only modeled mutable state to zero.
- Assuming successful reconciliation in the same action that verifies reconciliation correctness.
- Modelling only one request while claiming concurrent deduplication.
- Modelling only one tenant while claiming tenant isolation.
- Generating an identity directly from a counter while claiming verification of an independent identity allocator.

Mutation knobs remain useful.

However, the defect world must represent a meaningful alternative mechanism or environmental behavior, rather than simply assign the violation of the property being checked.

Where a property is true by construction, describe it as a structural guarantee and establish correspondence between that construction and the implementation.

### 14.2 Independent property review

For every significant property, require an independent reviewer to establish:

1. The intended natural-language claim.
2. The exact logical predicate.
3. The state variables and actions on which it depends.
4. Whether the relevant antecedent is reachable.
5. The environmental assumptions.
6. The implementation mechanism responsible for satisfying it.
7. A plausible implementation defect that would violate it.
8. Whether the current model represents that defect meaningfully.
9. Whether the verification infrastructure detects the defect.
10. Whether the claimed assurance level is justified.

Do not treat a successful TLC run as an independent review of the specification's intended meaning.

## 15. Reachability and anti-vacuity

Preserve the genuine existential reachability methodology introduced in Round 7.

Extend it to the retry protocol's significant semantic paths.

At minimum, establish independently checked reachability of:

- Successful first-attempt commit.
- Retry following a transient pre-commit failure.
- Successful subsequent attempt.
- Retry-budget exhaustion.
- Deterministic failure without retry.
- Commit that lands but loses acknowledgement.
- Commit that does not land and produces an indistinguishable failure observation.
- Reconciliation discovering a committed outcome.
- Reconciliation establishing safe admission of another attempt.
- Reconciliation remaining unresolved.
- Concurrent duplicate command submission.
- Recovery of a previously completed command.
- Rejection of a command identity reused with incompatible input.
- Independent execution of commands belonging to different tenants.
- Cancellation preventing subsequent attempt admission.
- Contained resource disposal failure.
- Domain-event or outbox behavior relevant to the selected architecture.

Each significant positive witness should have an appropriate anti-vacuity control.

Where an action is necessary to reach a state, disable or corrupt that mechanism and demonstrate that the required witness can no longer be established.

Disabling the entire protocol is a useful gross control, but it is not sufficient evidence that every individual witness is sensitive to loss of its relevant behavior.

Distinguish intended witness counterexamples from unrelated invariant violations and infrastructure errors.

## 16. Model the actual production configuration

Maintain a clear distinction between:

1. The previous defective implementation.
2. The target retry architecture during development.
3. The actual corrected production implementation.
4. Deliberate negative-control configurations.
5. Environmental failure configurations.

Before correction, establish an implementation-faithful model configuration that represents the unsafe Round 7 behavior.

It should expose the actual ambiguous-commit replay hazard, assuming the reproduced behavior confirms the finding.

Do not simply configure:

```tla
BlindReplayAllowed = FALSE
ReconcileAvailable = TRUE
UniqueEffect = TRUE
```

and claim that the actual implementation satisfies the resulting properties.

For each safety-critical configuration setting, identify:

- The precise semantic meaning.
- The production mechanism establishing it.
- The implementation correspondence.
- The executable qualification evidence.
- The mechanism detecting removal or weakening of the implementation guarantee.

Where practical, derive configuration facts from actual implementation configuration or mechanically validate them against the production mechanisms.

The final positive production model must accurately represent the implementation that is actually deployed.

## 17. Implementation correspondence

The retry model must be connected to real production C# through meaningful TlaLink implementation correspondence.

Native TLC model checking alone is insufficient.

Ordinary integration tests alone are also insufficient for the specific objective of establishing implementation-to-model correspondence.

### 17.1 Bind actual semantic boundaries

Investigate bindings for the production mechanisms governing:

- Logical command admission.
- Command identity resolution.
- Existing command outcome lookup.
- Attempt admission.
- Attempt identity allocation.
- Attempt scope creation.
- Transaction creation.
- Handler execution.
- Handler outcome observation.
- Durable command outcome persistence.
- Commit issuance.
- Commit confirmation.
- Commit fault observation.
- Rollback confirmation.
- Resource release success.
- Contained resource release failure.
- Retry eligibility classification.
- Retry admission.
- Retry-budget exhaustion.
- Cancellation observation.
- Reconciliation.
- Independent durable database observation.
- Result recovery.
- Audit evidence persistence.
- Logical command settlement.

Bind the observations at the implementation boundaries that actually establish the corresponding facts.

A log message, expected workload mode or successful return from a failure-containing helper must not be interpreted as stronger evidence than it is.

### 17.2 Observation provenance

For every bound observation, document:

- What actually occurred in production.
- What the capture point observes.
- Which state or event it constrains.
- What information is not available at that capture point.
- What assumptions are necessary for the binding to be sound.
- Which hidden transitions remain possible.
- Why hidden transitions cannot contradict independent observations.

Review TlaLink's actual instrumentation and trace validation semantics.

Where the tool supports only prefix conformance, establish the additional terminal observations and external checks required to justify complete-execution claims.

Do not silently treat prefix matching as full implementation refinement.

### 17.3 Tooling capability

If TlaLink cannot currently express an essential retry correspondence boundary, investigate the actual capability limitation.

Prefer:

1. A semantically sound existing capture mechanism.
2. A production refactoring that naturally exposes the semantic boundary without changing the intended contract.
3. A justified improvement to the verification tool or its integration.
4. An explicitly documented complementary verification mechanism.

Do not invent a misleading observation merely because it is easy for the instrumentation grammar to capture.

An unobservable guarantee must not be classified as conformance-checked.

### 17.4 Mandatory correspondence workloads

Establish meaningful implementation correspondence for the central retry paths, including:

| Workload | Required observation |
|---|---|
| First-attempt success | Exactly one committed business outcome |
| Transient pre-commit failure | Failed attempt does not leave durable business effects |
| Successful retry | New isolated attempt commits the intended logical effect |
| Persistent transient failure | Bounded exhaustion with no unapproved durable effect |
| Deterministic failure | No additional execution attempt |
| Commit fault without durable commit | Correct uncertainty and safe retry behavior |
| Commit landed with acknowledgement lost | No duplicate durable effect |
| Recovery of committed outcome | Original durable Result recovered |
| Unavailable reconciliation | Uncertainty preserved without unsafe replay |
| Concurrent duplicate submission | At most one committed logical effect |
| Incompatible payload reuse | Rejected without applying the conflicting operation |
| Tenant separation | Independent effects and no cross-tenant recovery |
| Cancellation during retry lifecycle | No prohibited subsequent admission |
| Disposal failure | Failure containment is not represented as successful release |
| Audit-attempt correlation | Persisted entity events identify their actual execution attempt |

Use the actual production retry orchestration and provider configuration for these workloads.

Do not establish central guarantees through alternate test-only implementations that exclude the production failure modes under investigation.

## 18. Adversarial runtime verification and mutation testing

Translate the formal defect worlds into executable implementation-level fault injection or mutation tests.

Prioritize plausible defects an agent might introduce while attempting to simplify or optimize the production architecture.

### 18.1 Required defect families

Investigate meaningful implementation mutations for the following:

| Mutation | Intended detection |
|---|---|
| Retry blindly after a commit fault | Duplicate-effect safety violation |
| Remove logical command uniqueness | Concurrent deduplication violation |
| Persist the command outcome separately from business effects | Atomicity violation |
| Treat an absent outcome record as definitive rollback | Unsafe retry admission |
| Return a fabricated successful Result during reconciliation | Outcome soundness violation |
| Return a different Result payload on replay | Result replay consistency violation |
| Reuse a dirty DbContext | Attempt isolation violation |
| Reuse mutable handler or scoped dependency state | Attempt isolation violation |
| Admit a retry after observed cancellation | Cancellation safety violation |
| Reset or multiply retry budgets | Retry budget violation |
| Retry a deterministic failure | Retry eligibility violation |
| Remove attempt identity from entity audit records | Audit attribution violation |
| Remove tenant identity from command lookup | Tenant isolation violation |
| Reuse a logical command identity with incompatible input | Command identity integrity violation |
| Dispatch an irreversible external effect before commit | External-effect safety violation |
| Treat disposal-helper completion as successful disposal | Resource-release correspondence violation |
| Allow a durable observation to manufacture model history | Observation soundness violation |
| Disable the retry execution path entirely | Required reachability witness disappears |

The exact mutation design should follow the chosen architecture.

Do not mechanically add defect switches to production merely to make this table easy to satisfy.

### 18.2 Detection mechanism classification

For each mutation, record the actual reason it was rejected.

Distinguish:

- Compile-time failure.
- Analyzer rejection.
- Structural binding rejection.
- Review fingerprint invalidation.
- Ordinary unit-test assertion.
- Integration-test assertion.
- Formal invariant violation.
- Temporal property violation.
- Existential witness failure.
- Semantic implementation correspondence rejection.
- Verification-gate failure.

A mutation rejected because it no longer compiles is not evidence that semantic correspondence would have rejected its behavior.

A mutation rejected because its binding token changed is not necessarily a demonstrated semantic rejection.

Prioritize plausible, compiling mutants whose incorrect behavior is detected by the assurance mechanism responsible for the relevant guarantee.

### 18.3 SQL Server workloads

Use actual SQL Server execution for guarantees that materially depend on SQL Server transaction, isolation, uniqueness or execution-strategy semantics.

Retain distinctions between:

- Genuine provider-induced failures.
- Controlled fault injection after actual durable commit.
- Synthetic exception classification.
- Model-level environmental behavior.

Fault injection may establish the framework's reaction to a particular observation without reproducing the provider's entire failure mechanism.

Describe precisely what each workload establishes.

## 19. Qualify every affected production execution boundary

Production retry configuration affects more than MediatR transactional commands.

Inventory all affected consumers, including:

- `AppDbContext`.
- `TenantStoreDbContext`.
- `IUnitOfWork`.
- Transactional command handlers.
- Queries.
- ASP.NET Identity operations.
- Direct DbContext consumers.
- Startup migrations.
- Background processing.
- Nested transactional operations.

For each, establish:

| Concern | Required assessment |
|---|---|
| Retry owner | Which component decides whether to retry? |
| Retry scope | What exactly can execute again? |
| Attempt budget | How many times can execution occur? |
| Isolation | What mutable state survives? |
| Transaction boundary | Which effects are atomic? |
| Exception routing | Which failures become Results or escape? |
| Ambiguous outcomes | How are uncertain commits handled? |
| Correspondence | What formal or executable evidence applies? |

The framework may legitimately use different retry policies for different execution boundaries.

Those distinctions must be explicit and justified.

Do not apply a broad `EnableRetryOnFailure` configuration and infer that every consumer satisfies the transactional command retry contract.

Where a boundary requires a different configuration or restricted retry policy, implement it.

## 20. Correct the remaining verification infrastructure defects

### 20.1 Git index content identity

Correct the remaining index identity defect identified in the independent review.

Capture the actual content identity of the Git index rather than merely its staged filename inventory.

Investigate an immutable index snapshot or an appropriate tree-identity mechanism.

Establish that:

- The verified source corresponds to the intended committed source.
- Changes to already-staged file contents are detected.
- Changes to the working tree during verification cannot silently change the verified execution.
- Relevant compiled reference identities correspond to the verified source.
- Unusual Git filenames are handled correctly.
- Concurrent verification or staging does not invalidate the assurance claim.

Use NUL-delimited Git output where appropriate.

Add an executable regression control in which the contents of an already-staged file change during verification without changing the staged filename inventory.

A filename-only comparison must not allow that control to pass.

### 20.2 Disposal observation

Correct the correspondence binding that currently equates successful completion of `DisposeSecondaryAsync` with successful disposal.

Model and observe:

- Disposal requested.
- Disposal successfully completed.
- Disposal failed.
- Disposal failure contained.
- Resource ownership or release remains uncertain.

Preserve the primary application outcome when secondary cleanup fails.

A model must not assert successful resource release merely because a failure was caught.

### 20.3 Acceptance and activation integrity

Investigate why the verification architecture could accept a retry-enabled production configuration while its safety prerequisites remained open.

Establish explicit dependencies between production capabilities and their required safety obligations.

Conceptually:

```tla
RetryActivationSafety ==
    ProductionRetriesEnabled =>
        /\ AmbiguousCommitSafetyEstablished
        /\ RetryIsolationEstablished
        /\ AttemptIdentityEstablished
        /\ ReplaySafetyEstablished
```

This is illustrative, not a sufficient implementation.

Do not merely create booleans in the obligations ledger that an agent can set to `TRUE`.

The actual activation check must depend on mechanically validated production configuration, implementation evidence, verification results and applicable acceptance authority.

Introduce meaningful negative controls in which:

- Production retries are enabled while a required mechanism is absent.
- A safety-critical implementation change invalidates previous evidence.
- A required verification stage is removed.
- A target architecture model passes while the actual production configuration is unsafe.
- An incomplete acceptance report claims success.

The enforcement mechanism must reject these states.

Preserve the existing distinction between development verification and strict human-authorized acceptance.

## 21. Independent adversarial review

Conduct independent review at multiple stages rather than relying solely on a final implementation review.

### Stage A — Contract and specification review

Before treating the formal model as an authoritative contract, independently review its semantics.

Challenge:

- State representation.
- Hidden assumptions.
- Environmental abstraction.
- Property strength.
- Reachability.
- Fairness.
- Model composition.
- Mutation quality.
- Whether the proposed invariants express the intended production guarantees.

### Stage B — Architecture review

Challenge the proposed production mechanism before completing implementation.

Construct counterexamples involving:

- Concurrent submissions.
- Crash and recovery.
- Commit acknowledgement loss.
- Uncertain prior attempts.
- Stale mutable execution state.
- Nested retries.
- External side effects.
- Incorrect identity scoping.
- Cancellation races.
- Infrastructure unavailability.

### Stage C — Implementation correspondence review

Review whether the production implementation actually satisfies the accepted formal contract.

Inspect the actual source code, dependency lifetimes, SQL behavior, configuration and observation boundaries.

Do not rely solely on the implementation agent's explanation of its own work.

### Stage D — Verification soundness review

Attempt to construct plausible incorrect implementations that can still obtain accepted verification results.

Identify the mechanisms through which the verification infrastructure could mistakenly accept:

- Vacuous properties.
- Unreachable significant behavior.
- An unrealistic positive configuration.
- Incorrect hidden transitions.
- Misleading runtime observations.
- Unverified production configuration.
- Stale or partial evidence.
- A model disconnected from production behavior.

Use independent reviewer agents and the established adversarial engineering workflow.

Where multiple independent model families are available, consider using them to reduce correlated review blind spots.

Review findings must be backed by actual source, concrete counterexamples or executable evidence.

Do not interpret disagreement between reviewers as sufficient reason to dismiss a finding.

## 22. Improve the code review skills and adversarial engineering methodology

Round 7 exposed failure modes that are generalizable beyond this repository.

The operator explicitly wants these findings to improve the agent's future code review capabilities.

Inspect the existing code review skills, adversarial engineering skills, formal verification guidance, agent rules and evaluation infrastructure.

Update the appropriate existing assets rather than unnecessarily introducing parallel skill systems.

Do not merely paste the Round 7 findings into the code review skill.

Extract reusable review techniques.

### 22.1 Capability activation invalidates previous assumptions

When a feature or configuration changes, investigate which previous safety arguments depended on the old configuration.

Review questions:

- Which risks were previously dormant?
- Which deferrals were authorized only under the previous configuration?
- Does the change invalidate assumptions elsewhere in the system?
- Have all consumers of the changed configuration been inventoried?
- Can a previously acceptable implementation now violate a safety contract?

Generalize beyond retries to feature flags, concurrency, asynchronous execution, caching, distributed deployment, permission changes and resource sharing.

### 22.2 Verify dangerous feature interactions

A system can independently pass tests for two features while failing when they interact.

Review significant combinations of:

- Failure and recovery.
- Retry and ambiguous outcomes.
- Cancellation and cleanup.
- Concurrency and deduplication.
- Caching and authorization.
- Failover and durability.
- Configuration changes and previously deferred hazards.

Identify the interaction boundaries most likely to expose new failure modes.

Do not infer correctness of feature composition from independently passing component tests.

### 22.3 Distinguish provider eligibility from operation safety

An infrastructure mechanism may determine that an operation can be attempted again without establishing that replay is semantically safe.

Generalize this distinction to:

- HTTP retries.
- Queue redelivery.
- Database execution strategies.
- Background jobs.
- Workflow recovery.
- Distributed task execution.
- Compensation mechanisms.

Review the complete semantic effects of repeating the operation, not merely whether the underlying infrastructure supports repetition.

### 22.4 Distinguish actual state from observed state

Reviewers must explicitly separate:

- What happened.
- What the implementation observed.
- What it inferred.
- What it recorded.
- What it communicated externally.

An exception is not necessarily proof that an operation failed.

A missing record is not necessarily proof that an event did not occur.

A successful helper return is not necessarily proof that its internal operation succeeded.

A read-back operation must not manufacture the historical state it purports to observe.

Generalize this distinction to distributed systems, storage, asynchronous messaging, telemetry, external APIs and verification instrumentation.

### 22.5 Inspect failure-containing abstractions

When a helper catches, suppresses, transforms or contains failures, inspect its actual semantic contract.

Do not assume:

- Successful return implies successful internal execution.
- Cleanup completion implies resource release.
- Logging implies successful persistence.
- An accepted application Result establishes the database outcome.
- An acknowledgement establishes every associated side effect.

Review any verification binding or caller that infers stronger postconditions than the helper guarantees.

### 22.6 Challenge partial reset mechanisms

Review whether a purported reset, rollback, retry or cleanup mechanism actually restores every relevant state boundary.

Investigate:

- Object identity.
- Mutable references.
- Dependency lifetimes.
- Static state.
- Scoped state.
- Cached state.
- External resources.
- Previously emitted effects.
- Transactional and non-transactional state.

A reset of one subsystem must not be generalized to complete execution isolation.

### 22.7 Verify identity semantics under concurrency and replay

Where a system relies on identities for deduplication, isolation, attribution or authorization, review:

- Identity allocation.
- Collision scope.
- Lifetime.
- Payload binding.
- Tenant binding.
- Principal binding.
- Concurrent creation.
- Reuse.
- Retention.
- Recovery.
- Independent observation.

A unique identifier in a local execution context does not automatically establish global identity semantics.

### 22.8 Challenge formal property semantics

For reviews involving formal specifications, require explicit inspection of:

- Whether the property actually expresses its stated claim.
- Whether significant antecedents are reachable.
- Whether important behavior is excluded by configuration.
- Whether the model contains independently evolving state.
- Whether a property is tautological or structural.
- Whether the defect world represents a meaningful alternative implementation.
- Whether environmental assumptions are justified.
- Whether liveness properties express the intended progress.
- Whether existential reachability is independently established.

A passing formal property must not receive stronger assurance merely because its name sounds authoritative.

### 22.9 Challenge verification-to-production correspondence

Require reviewers to inspect whether qualification workloads actually use the relevant production mechanisms.

Investigate:

- Alternate test configuration.
- Test-only dependency registration.
- Disabled production features.
- Different execution strategies.
- Simplified storage providers.
- Synthetic exceptions.
- Missing feature interactions.
- Instrumentation that observes expected behavior rather than actual state.
- Hidden model transitions that can accommodate contradictory execution histories.

A test that avoids the production failure mode cannot establish safety against that failure mode.

### 22.10 Verify evidence identity, not labels

Generalize the Git index finding.

Where an assurance mechanism depends on identity, compare the actual relevant content or state rather than superficial labels.

Examples include:

- Git trees rather than filename inventories.
- Binary hashes rather than executable names.
- Container identities rather than mutable tags.
- Configuration content rather than environment names.
- Review fingerprints rather than document titles.
- Actual execution evidence rather than test names.

Investigate whether inputs can change during verification.

### 22.11 Distinguish declared safeguards from enforced safeguards

When documentation, configuration or an obligations ledger declares that a prerequisite is required, establish the mechanism that actually prevents violation of that prerequisite.

A safeguard that exists only as an instruction is not equivalent to an executable enforcement boundary.

Review the activation paths of capabilities whose safety depends on required prerequisites.

### 22.12 Skill update quality

Integrate these techniques into the existing code review methodology at the appropriate level of abstraction.

The updated skills should help reviewers discover novel instances of these defect classes without needing prior knowledge of this specific repository or Round 7.

Avoid overfitting to:

- Specific file names.
- Specific variable names.
- Specific exception types.
- The existing review's exact counterexamples.
- TLA+ syntax alone.
- EF Core-specific implementation details.

Preserve the general applicability of the code review skills.

Where the existing skill is already capable of detecting a failure mode, investigate whether the weakness lies in:

- Skill wording.
- Skill selection.
- Review execution.
- Available context.
- Evidence requirements.
- Review depth.
- Evaluation coverage.
- Incentives to accept plausible-looking implementation work.

Correct the actual methodological weakness rather than indiscriminately expanding the prompt.

## 23. Evaluate the improved review skills

Use the established skill evaluation or adversarial engineering evaluation infrastructure where available.

Establish whether the skill changes materially improve detection of the identified defect classes.

### 23.1 Historical regression cases

Construct or preserve review cases derived from meaningful Round 7 failures.

Evaluate whether a reviewer using the original skill detects them and whether a reviewer using the revised skill detects them.

Where practical, use blinded review inputs that do not disclose the expected findings.

### 23.2 Novel transfer cases

Create independent cases that instantiate the same underlying failure classes in different systems.

Examples:

- An HTTP retry mechanism repeats a non-idempotent external operation after an ambiguous response.
- A background job uses a stable label but lacks durable execution identity.
- A cleanup helper suppresses an exception while a caller assumes release succeeded.
- A feature flag activates a previously dormant concurrency hazard.
- A verification workload uses different security configuration from production.
- A deployment gate compares artifact names rather than immutable artifact identities.
- A formal model verifies a journal-related guarantee without independently modelling the journal.

Do not reveal these cases to the skill-development agent before the evaluation inputs are fixed where a meaningful holdout process is available.

Evaluate transfer rather than merely memorization of the Round 7 findings.

### 23.3 Evaluation methodology

Record:

- Baseline detection performance.
- Revised-skill detection performance.
- False positives.
- Missed findings.
- Severity classification quality.
- Quality of supporting evidence.
- Quality of proposed corrections.
- Performance on novel holdout cases.
- Additional review cost or latency where material.

A longer skill is not inherently a better skill.

Avoid claiming a demonstrated improvement without comparative evidence.

If an appropriate evaluation framework is unavailable, clearly distinguish the skill changes from experimentally validated improvements.

Do not fabricate evaluation results.

## 24. Preserve previous framework guarantees

The retry architecture must not regress the production correctness improvements established in earlier rounds.

Preserve or explicitly reconcile:

- Request cancellation provenance.
- Pre-cancelled command admission protection.
- Independent cleanup cancellation.
- Primary outcome preservation.
- Honest ambiguous-commit classification.
- Audit persistence failure containment.
- Result construction invariants.
- Query-versus-command routing semantics.
- Multi-tenant isolation.
- Destructive database reset authorization.
- Restrictive SQL identifier handling.
- Independent handler outcome observations.
- Terminal correspondence requirements.
- Genuine existential reachability witnesses.
- Negative controls with meaningful pinned diagnostics.
- Fail-closed verification-surface discovery.
- Aggregate scenario inventory validation.
- Concurrent subprocess output draining.
- Acceptance evidence validation.
- Review fingerprint invalidation.
- Human correspondence acceptance authority.

The existing local-only formal verification decision remains in force.

Do not introduce formal verification into CI as an incidental consequence of this work.

Do not expand the formal verification scope into unrelated application domains.

Architectural changes necessary for the retry contract are explicitly within scope.

## 25. Update the obligations ledger and documentation

Update the existing machine-readable obligations ledger to accurately represent the corrected production implementation and formal guarantees.

For each significant obligation, record:

- Intended semantics.
- Applicable formal property.
- Model configuration.
- Implementation mechanism.
- Correspondence boundary.
- Executable evidence.
- Adversarial negative control.
- Environmental assumptions.
- Enforcement mechanism.
- Current acceptance status.
- Remaining limitations.

Revisit every existing obligation or authorized deferral whose justification depended on production retries being disabled.

Do not leave a hazard classified as dormant when the capability that activates it is enabled.

Distinguish:

| Assurance classification | Meaning |
|---|---|
| Model-checked | Established in the specified bounded model |
| Reachability-established | Significant behavior independently demonstrated reachable |
| Conformance-checked | Actual implementation observations constrained by the model |
| Implementation-tested | Supported by executable implementation-level evidence |
| Mechanically enforced | Protected by an executable enforcement mechanism |
| Structural guarantee | Established by a construction whose implementation correspondence is justified |
| Conditional | Dependent on explicitly stated environmental assumptions |
| Unenforced assumption | Required by the safety argument but not mechanically established |
| Architectural target | Proposed guarantee not yet implemented |
| Pending human acceptance | Requires genuine human correspondence authority |

An architectural target is not an implemented guarantee.

A passing model is not automatically a production correspondence result.

Update the existing documentation, including:

- `Docs/System/FormalVerification/formal-verification.md`
- `Docs/System/FormalVerification/verification-report.md`
- `Docs/System/FormalVerification/spec-review-notes.md`
- `Docs/System/FormalVerification/correspondence-review-material.md`
- `Docs/System/FormalVerification/correspondence-reviews.md`
- `formal/verification/obligations.json`
- `formal/verification/requirements.json`
- Relevant formal component and scope definitions.
- Relevant agent rules.
- Updated code review and adversarial engineering skills.

Regenerate correspondence review material against the final implementation and specification.

Invalidate stale review evidence.

Do not impersonate the operator or fabricate human acceptance.

## 26. Final verification sweep

Execute the applicable full verification inventory against the actual final repository state.

Include:

- Server unit tests.
- Server integration tests.
- Server functional tests.
- Client tests.
- Postman tests.
- End-to-end tests.
- Database migration verification.
- Formal model checking.
- Formal negative controls.
- Existential reachability witnesses.
- TlaLink correspondence workloads.
- Production implementation mutations.
- Verification-gate regression controls.
- Code review skill evaluations where applicable.

Reconcile:

- Baseline counts.
- Added tests.
- Removed or replaced tests.
- Final counts.
- Passed tests.
- Failed tests.
- Skipped tests.
- Unexecuted stages.
- Blocked stages.
- Expected negative-control results.
- Development acceptance status.
- Strict acceptance status.

Do not treat 453 passing server tests as a fixed final threshold.

It is a reported historical baseline.

Strict acceptance awaiting legitimate human review must remain honestly blocked.

Do not weaken verification requirements or circumvent acceptance mechanisms to obtain a green result.

Use the existing repository evidence and reporting mechanisms.

## 27. Required final report

Produce a substantive Round 8 report in the established verification reporting structure.

### 27.1 Findings disposition

For every independent review finding, provide:

| Finding | Severity | Reproduced | Root cause | Correction | Formal evidence | Implementation evidence | Mutation control | Final disposition |
|---|---|---|---|---|---|---|---|---|
| Blind replay after a committed but unacknowledged command | High | Yes — controlled post-commit failure and independent SQL read-back | The handler could execute again without recovering the durable outcome | Added durable command reservation, recovery and bounded reconciliation | Independent journal model, witness and negative controls | Real production-pipeline non-idempotent recovery test | Missing-reservation control rejects `NoEffectWithoutReservation` | Corrected; provider-loss and correspondence limitations remain explicit |
| Missing independent multi-command journal model | High | Yes — scalar retry flags could not represent competing commands | The formal model did not represent production journal identity and state | Added independent tenant-scoped command-journal model and configurations | Bounded TLC safety run and two-command witness | Composite-key migration and functional recovery coverage | Payload, principal, tenant and reservation controls reject intended invariants | Corrected within bounded-model and correspondence limits |
| Filtered server tests could pass with zero selected tests | Medium | Yes — a nonexistent filter initially produced a successful empty run | Test filtering lacked non-vacuity enforcement | Forward complete filters and fail when no TRX reports execute tests | NUKE architecture regression plus direct zero-match control | Identity and ledger tests pass through the canonical target | Definitely nonexistent filter fails with `matched zero tests` | Corrected |

Where a finding is disproven or requires refinement, provide the evidence establishing that conclusion.

Do not silently omit a finding.

### 27.2 Retry architecture

The implemented mechanism is coordinator-owned, durable, and bounded; it is not a claim of unrestricted distributed exactly-once execution.

- **Logical command identity:** `CommandExecutionContextFactory` accepts exactly one non-empty GUID in `Idempotency-Key`, generates a new identity when the header is absent, and rejects malformed headers. Tenant, principal, command type, correlation, and a SHA-256 payload fingerprint are captured from trusted services and the admitted request. The journal key is `(TenantId, CommandId)`.
- **Attempt identity:** each attempt receives a new `Guid`. `CommandExecutionAttemptContext` carries that identity and the current request reference; reference identity prevents a nested, different command from being treated as the same attempt.
- **Retry ownership:** `CommandRetryCoordinator` permits at most two attempts. `CommandAttemptExecutionStrategy` uses `maxRetryCount: 0` and `ShouldRetryOn => false`, so EF provider retries do not create a second, uncoordinated attempt inside a journaled command.
- **Attempt isolation:** every attempt creates a fresh DI scope and deserializes a fresh request from `CommandRequestSnapshot`. The snapshot is taken once at admission; the scoped request reference is cleared in `finally`.
- **Durable outcomes and atomicity:** `CommandExecutionJournal.Reserve` requires an owned transaction, and `Complete` requires the same tracked reservation, attempt identity, and transaction. The reservation, business changes, and serialized outcome therefore share the unit-of-work commit boundary.
- **Recovery and reconciliation:** existing rows are looked up before execution and again after failures. Principal, command-type, and payload identity are validated before recovery. Committed rows deserialize the original `Result<T>`; uncertain rows and unresolved reservations produce `Result<T>.Unavailable` with `commandOutcomeUncertain` rather than a blind handler replay.
- **Concurrent duplicates:** the composite unique key supplies the durable reservation boundary. Duplicate-key conflicts enter bounded reconciliation. The real concurrent functional scenario observed one handler execution and one durable author, but this is not exhaustive proof of every SQL Server interleaving.
- **Tenant and authorization boundaries:** tenant is part of the key and lookup. Principal mismatch returns `Forbidden`; command-type or payload mismatch returns `Conflict`. A cross-tenant model control rejects `TenantIsolation`.
- **Cancellation and budgets:** caller cancellation is checked at attempt entry and propagated during reservation polling. Reconciliation has an independent 30-second bound; reservation polling uses a 50 ms interval and a linked token. Scope creation is also bounded, with late disposal of a scope that completes after the wait is cancelled.
- **External effects:** no outbox or arbitrary distributed exactly-once guarantee is claimed. Domain events currently dispatch inside `SaveChangesAsync` before the final commit decision, and the ledger records the conditional hazard that no modelled flow emits an irreversible external side effect today.
- **Audit attribution:** the attempt identity flows through the transaction audit scope, `AuditSaveChangesInterceptor`, and the global Audit.NET scope action. Attempt-identity tests inspect the persisted Audit.NET JSON and require distinct attempt identities.
- **Resource cleanup:** transaction/audit disposal failures are contained and logged rather than replacing the primary outcome. A late scope created after a cancelled wait is disposed by a continuation.

The alternatives were provider-only `EnableRetryOnFailure`, a business-entity unique-key insertion, permanently disabled retries, and global command serialization. Provider retry eligibility alone does not establish logical replay safety; a unique business key does not protect every non-idempotent effect; permanent disabling does not implement the authorized contract; and global serialization would unnecessarily restrict independent commands. The durable coordinator was selected because it binds reservation, outcome recovery, attempt isolation, and uncertainty at the actual production execution boundary.

### 27.3 Before-and-after counterexample

The original defective architecture allowed EF's provider retry to execute the handler again after a commit fault when no durable command outcome had been recovered. The corrected coordinator instead looks up the durable `(TenantId, CommandId)` record, reconciles ambiguous failures, and recovers the committed result instead of blindly replaying the handler.

The corrected DevOnly `non-idempotent-ack-lost-once` scenario supplies the following executable evidence through the real ORM and production MediatR pipeline:

| Stage | Observed evidence |
|---|---|
| Initial durable state | The scenario uses the registered tenant's existing Author row and its current durable `Bio` value; it does not rely on a unique-key insertion as a substitute for a non-idempotent effect. |
| First attempt | The handler loads that row, increases the `Bio` length through the ORM, and saves it. |
| Commit outcome | The SQL Server commit applies the durable increment. |
| Injected failure | DevOnly fault injection raises `TransientRetryException` after the actual commit. This is controlled fault injection, not a claim that the provider spontaneously lost an acknowledgement. |
| Provider retry eligibility | The coordinator classifies the injected exception as retryable; the journaled EF execution strategy itself has provider retries disabled. |
| Subsequent attempt count | The functional test observed one handler attempt rather than a blind second handler execution. |
| Reconciliation behavior | The coordinator finds the committed journal record, validates its identity, and recovers the serialized original result. |
| Final durable state | Independent raw-SQL read-back proves exactly one durable `Bio` increment. |
| Returned application outcome | The original successful username and original serialized `ResultJSON` are recovered. |
| Persisted audit evidence | `RetryScenarios_EntityEventsCarryDistinctAttemptIdentities` independently reads Audit.NET JSON and checks distinct attempt identities; this is separate evidence, not an assertion that every audit event in every scenario was inspected. |
| Formal trace conformance | The transaction, pipeline, and audit scenarios completed their mechanical runs in the pre-commit gate. Their acceptance reports remain `not-accepted` because the required correspondence reviews are pending with WF015; pending is not represented as accepted correspondence. |

The central durable-business-effect assertion is therefore supported by independent SQL Server observation. The formal controls `RetryControlBlindReplay` and `RetryControlUniqueEffect` additionally reject `NonIdempotentEffectSafety` for their intended reasons, while the real scenario establishes implementation-level behavior for the supported contract.

### 27.4 Formal assurance inventory

The independent `CommandJournal` model represents multiple logical commands, durable tenant-scoped journal records, business effects, replay, and negative controls. Its bounded safety exploration completed without an invariant violation. The dedicated `command-journal-witness` stage rejects `NoTwoLogicalCommandsWitness` with TLC2110 after a real four-step trajectory that admits and commits command-a and command-b; the previous implication-style witness had passed vacuously. `command-journal-control-duplicate-reservation` uses `AllowDuplicateReservation = TRUE` with unrelated defect knobs disabled and rejects `NoDuplicateEffects` with TLC2110 after two identical effect occurrences increment the scalar commit count while the effect set remains collapsed. The missing-reservation control still rejects `NoEffectWithoutReservation` for its intended reason. These are bounded model results, not exhaustive proof of every production interleaving or provider failure.

| Property family | Exact specification and positive evidence | Negative controls | Implementation correspondence and regression evidence | Remaining limitation |
|---|---|---|---|---|
| Journal uniqueness and reservation correspondence | `CommandJournal::JournalKeyUniqueness`, `NoEffectWithoutReservation`, `EffectJournalCorrespondence`, and `NoDuplicateEffects`; `CommandJournal.cfg` passed bounded TLC exploration. `CommandJournalWitness.cfg` rejects `NoTwoLogicalCommandsWitness` after a genuine two-command trajectory. | `CommandJournalControlMissingReservation.cfg` rejects `NoEffectWithoutReservation` with TLC2110; `CommandJournalControlDuplicateReservation.cfg` enables unique-reservation removal and rejects `NoDuplicateEffects` with TLC2110. | Composite-key migration, `CommandExecutionJournal`, and real concurrent/recovery functional scenarios. | Bounded state space and pending implementation-correspondence acceptance; not every provider interleaving is explored. |
| Command identity integrity | `CommandJournal::CommandIdentityIntegrity`; the positive journal model passed. | Payload and principal controls reject `CommandIdentityIntegrity` with TLC2110. | `CommandExecutionContextFactory`, payload fingerprinting, and `CommandRetryCoordinator.ValidateIdentity`; unit and SQL Server recovery tests. | Generic `Result<T>` serialization and full production correspondence remain partially established. |
| Tenant isolation | `CommandJournal::TenantIsolation`; the positive model passed. | `CommandJournalControlTenant.cfg` rejects `TenantIsolation` with TLC2110. | `(TenantId, CommandId)` key and lookup, plus tenant-specific functional read-back. | Cross-tenant behavior is not an exhaustive authorization proof for every endpoint. |
| Non-idempotent effect safety | `RetryProtocol::NonIdempotentEffectSafety` and `AtMostOnceLogicalCommit`; `retry-model` passed. | `retry-control-blind-replay` and `retry-control-unique-effect` reject `NonIdempotentEffectSafety` with TLC2110. | Coordinator reconciliation and the real non-idempotent SQL Server scenario. | The provider failure is controlled injection, not genuine spontaneous acknowledgement loss. |
| Retry eligibility, isolation, cancellation, and audit completeness | `RetryProtocol::RetryEligibility`, `RetryIsolation`, `CancellationStopsRetry`, `AuditAttemptCompleteness`, and `AttemptIdentityUniqueness`; positive retry model and reachability controls are pinned in `requirements.json`. | Deterministic-retry, cancellation, and audit controls reject their named invariants with TLC2110/TLC2116 as declared. | Fresh scopes and request snapshots, attempt contexts, cancellation regression tests, and Audit.NET JSON inspection. | Environmental timing and arbitrary external-side-effect behavior remain assumptions. |
| Pipeline and audit correspondence | `RequestPipeline.tla` and `TransactionAudit.tla`, with pipeline/audit models, witnesses, and correspondence traces in the declared inventory. | Pipeline controls reject ordering, routing, query-transaction, mapping, and propagation defects; audit controls reject soundness, isolation, false-outcome, correlation, and uniqueness defects for their named invariants. | Production MediatR order, `UnitOfWork`, `TransactionBehavior`, and Audit.NET scope propagation; TlaLink trace workloads. | WF015 human correspondence acceptance remains outstanding; trace conformance is not human acceptance. |

The complete stage inventory and expected diagnostics remain pinned in `formal/verification/requirements.json`; this table summarizes the significant families rather than replacing that inventory.

### 27.5 Production configuration assessment

Production retries are enabled through the coordinator-owned bounded retry mechanism, with the database execution strategy's own retry count set to zero for journaled commands. The durable journal prevents a blind replay from applying the same logical command twice when the supported reservation and recovery path is available, while reconciliation can recover a committed outcome or report an uncertain outcome when no definitive result can be established. Fresh request snapshots and attempt contexts prevent mutable scoped state from leaking between attempts. Tenant, principal, payload, and audit-attempt identity are checked or propagated explicitly. The remaining unestablished guarantees are genuine provider acknowledgement-loss coverage, exhaustive provider interleaving coverage, external-effect/outbox coverage, and operator acceptance of the current correspondence reviews.

1. **Are production retries enabled?** Yes, for the journaled logical-command path, with at most two coordinator attempts. The EF strategy used for those commands has `maxRetryCount: 0` and `ShouldRetryOn => false`.
2. **Which production execution boundaries have retries enabled?** `CommandRetryCoordinator.ExecuteAsync` wraps `IUnitOfWork.ExecuteInTransactionAsync` for `ICommand<T>` through `TransactionBehavior`. Queries bypass the command coordinator. This statement does not claim that every unrelated provider operation in the application has retries disabled.
3. **Can a retry-eligible commit fault blindly replay a command?** Not when the durable reservation and committed outcome are available: the coordinator reconciles and recovers the original result. A retryable failure with no recoverable durable outcome can still consume the bounded retry budget, and an unresolved outcome becomes `Unavailable` rather than being presented as success.
4. **Can a non-idempotent durable effect be applied twice for the same logical command?** The supported journaled SQL Server path prevents a blind duplicate, and the real scenario observed exactly one increment. The model also rejects blind replay and unique-effect removal. This is not a universal guarantee for external effects or every possible failure/interleaving.
5. **What happens when a commit lands but acknowledgement is lost?** The coordinator reconciles the durable journal and recovers the original serialized result when the committed record is present. The DevOnly scenario demonstrates this with a controlled post-commit retryable exception; genuine provider acknowledgement loss remains unproven.
6. **What happens when reconciliation cannot establish the outcome?** The retryable/unresolved path returns `Result<T>.Unavailable` with `commandOutcomeUncertain` after the applicable reconciliation or retry bound. Deterministic failures retain their established exception classification.
7. **Can a retry inherit mutable scoped state?** Not for the request payload or scoped DbContext/DI state: each attempt gets a fresh scope and a deserialized snapshot. Singleton, static, and external state are outside that guarantee.
8. **Can concurrent submissions of the same logical command both commit their effects?** The composite unique key prevents two committed journal reservations for the same tenant/command, and duplicate-key conflicts enter reconciliation. The real concurrent scenario observed one handler execution and one durable author; exhaustive provider interleaving coverage is not claimed.
9. **Can a recovered command return an inconsistent Result?** For the supported serialized command contract, recovery deserializes the original result, with serializer round-trip and recovery tests. Arbitrary unsupported payload types and full generic serialization coverage remain limitations.
10. **Can one tenant retrieve another tenant's command outcome?** The journal lookup filters by both tenant and command identity, and the tenant model control rejects a cross-tenant effect. This is not an exhaustive authorization proof for every endpoint.
11. **Can an entity audit event be attributed to the wrong execution attempt?** The implemented attempt identity is propagated through the audit scopes and checked by persisted-JSON tests requiring distinct attempt identities. Arbitrary Audit.NET storage failure and events created outside the scoped mechanism are not guaranteed complete.
12. **Can retry activation occur while a required safety mechanism is absent?** For the registered command pipeline, missing coordinator dependencies fail explicitly instead of silently selecting an unjournaled transaction, and the production container analyzer checks registration. Other execution boundaries are outside this guarantee.
13. **Which guarantees depend on environmental assumptions?** They depend on SQL Server uniqueness and transaction atomicity, durable storage availability, transient-error classification, bounded reconciliation timing, Audit.NET availability for complete audit delivery, the absence of unmodelled irreversible external effects before commit, and the query-read-only assumption.
14. **Which guarantees are not yet established?** Genuine provider acknowledgement loss, exhaustive provider interleavings, external-effect/outbox behavior, mechanical query read-only enforcement, complete generic `Result<T>` serialization, exhaustive implementation correspondence, and accepted human correspondence reviews are not established.

### 27.6 Code review skill improvements

The current verification pass applied the existing `formal-verification-engineering`, `tla-modeling`, `tlalink-container`, `code-review-failure-handling`, `code-review-verification-integrity`, and `factory-doctrine` lenses. The principal generalizable failure modes extracted were incomplete next-state frames, witness trajectories that stutter instead of performing real transitions, negative controls rejected for unintended reasons, zero-test filtered runs passing vacuously, encoding/line-ending lint failures, stale review fingerprints after formatting, and generated compiler references being treated as dirty source identity.

- **Skills or rules updated:** the executable repository mechanisms and this report were updated; no comparative shared-skill evaluation is claimed by this pass.
- **How the revised methodology addresses them:** each failure mode now has a model control, regression test, lint gate, or review-fingerprint mechanism rather than only a prose instruction.
- **Historical regression cases evaluated:** TLC parser and semantic failures, empty witness transitions, the missing-reservation control, nonexistent test filters, NUKE encoding errors, and stale correspondence reviews.
- **Novel holdout or transfer cases evaluated:** the independent multi-command journal model, non-idempotent SQL Server recovery, caller-cancellation and reconciliation-timeout regressions, and concurrent duplicate submission.
- **Baseline versus revised detection performance:** direct controls demonstrate that the revised mechanisms reject the intended defects, but no quantitative baseline-versus-revised skill evaluation has been completed; no performance percentage is invented.
- **Remaining methodological weaknesses:** comparative skill evaluation in both harnesses, Stage C/D adversarial reviews, and durable propagation of the lessons into shared skill files remain incomplete.
- **Experimentally established versus proposed:** the executable controls and regression tests establish the listed mechanisms; the claim that the review skills themselves have been comparatively improved remains proposed rather than experimentally established.

### 27.7 Remaining decisions and limitations

Round 8 remains incomplete until the outstanding implementation and review obligations are resolved. Implementation commit `e2d53e65f973fbcdabc32f73927e60a71e0c1999` was made and pushed, and the subsequent corrections in this pass were committed as `79a1df012fe1274bd74a3946f6967e82eed70f75` and pushed to `tla-plus-integration`. Those commits do not by themselves satisfy every closure criterion. The full `TestServer` run at 2026-12-23T04:31Z passed 7 integration, 267 unit and 191 functional tests, and `LintNukeVerify` passed all 50 NUKE tests; the final pre-commit formal gate also completed with expected WF015 pending-review outcomes. These are historical evidence points, not a claim that every applicable target has been executed again after the final documentation edit.

The focused corrections in this pass have separate, newer evidence. The journal model, witness, and reservation controls were rerun after adding `AllowDuplicateReservation`; the duplicate control rejects `NoDuplicateEffects` for the intended repeated-effect reason, and the base journal model passes bounded exploration. The canonical `TestTlaPlusScenario --TlaScenario transaction --agent` run completed successfully with the corrected disposal annotations, dedicated `DisposalCanFail = TRUE` configuration, and scope declaration. All 46 transaction requirements matched their pinned outcomes: 13 conforming/passing results and 33 intentional rejections, including the negative trace controls. `transaction-trace-missing-disposal` emitted `DisposeFails` before `CommandSettled("Committed")`, and its TLC witness reached `AttemptDone` with `disposed = FALSE` and `ownedTx = TRUE`. The canonical full `TestTlaPlus --agent` aggregate also completed successfully: all 86 requirements across smoke, transaction, pipeline, and audit matched their pinned outcomes (26 passing/conforming results and 60 intentional rejections). Its acceptance reports are `accepted` for smoke and `not-accepted` for transaction, pipeline, and audit solely because the three correspondence reviews are honestly recorded as pending with WF015; no stale-review failure remains. The canonical `TestServer --agent` run at 2026-12-23T13:20Z passed all 7 integration, 267 unit, and 191 functional tests, with zero failures in each TRX report. The focused `TestServer` run at 2026-12-23T12:18Z also passed 26 unit tests covering `UnitOfWorkTests` and `ObligationsLedgerTests`. The Liquid report warning remains nonfatal. These are mechanical verification results, not correspondence acceptance or human approval.

Strict acceptance remains `not-accepted` for transaction, pipeline, and audit correspondence. The pending review markers are agent-recorded pending dispositions, not human acceptance. The canonical development targets `TestServer`, `TestTlaPlusScenario --TlaScenario transaction`, and `TestTlaPlus` have now been executed successfully after the substantive corrections; the strict `TestTlaPlusAcceptance` target has not been rerun because its required human reviews remain pending. The final documentation-only edits after those runs do not change executable behavior, but they do require the normal final review and commit checks.

The remaining limitations are:

- **Production defects and partially corrected obligations:** `two-sources-of-500` still requires an explicit provenance-unification decision; `non-idempotent-recovery`, `concurrent-deduplication`, and `command-identity-and-tenant-isolation` remain `partially-corrected` because provider, concurrency, and correspondence evidence is not exhaustive.
- **Conditional guarantees:** ambiguous-commit safety and domain-event ordering remain conditional on the stated transaction and external-effect assumptions. No outbox or arbitrary distributed exactly-once mechanism is claimed.
- **Unenforced assumptions:** query handlers are not mechanically prevented from writing durable state; the query-read-only property remains an explicit assumption.
- **Tooling limitations:** TLC exploration is bounded, TlaLink trace conformance has documented capture and prefix limitations, the Liquid report generator still emits a missing-`liquid` warning, and comparative code-review skill evaluation is incomplete.
- **Environmental limitations:** the SQL Server acknowledgement-loss scenario uses controlled fault injection rather than a genuine provider acknowledgement loss, and concurrent coverage is observed rather than exhaustive.
- **Architectural decisions:** infrastructure-exception provenance unification and the external-effect/outbox strategy still require explicit decisions; global serialization and permanent retry disabling were not selected.
- **Outstanding correspondence reviews:** transaction, pipeline, and audit correspondence reviews have fresh pending markers after formatting, but strict acceptance remains `not-accepted`; the operator has designated human acceptance out of scope for the current goal without converting those markers into acceptance.
- **Authorized deferrals:** no outbox was added and no behavior change was forced for infrastructure-exception provenance unification; these deferrals remain visible in the obligations ledger.

Do not conceal limitations behind aggregate verification success.

### 27.8 Independent trace-audit closing message (verbatim)

```text
⏵ Final trace audit complete; repeated TL511 cycles remain unresolved.

**Verdict:** The agent is going in circles. Multiple transaction-model patch/verify cycles produced the same TL511 failures. The latest available artifacts still reject both `transaction-trace-commit-failure` and `transaction-trace-commit-ack-lost`, so the repairs are not proven sufficient. The primary blocker is formal model/trace correspondence, with secondary harness/CLI and evidence-provenance issues.

At initial inspection, HEAD was `b507ff87` with uncommitted repairs. The parent subsequently committed them as `6e20eb8f`; the workspace was clean at that commit during the final check. This audit edited no files and started no verification runs.

**Concrete findings**

1. **Repeated cycles are documented.** MLflow’s `runs` table is empty and `runs/search` returns `{}`, but `trace_info` and `spans` are accessible. Parent trace `tr-24f43d3d85614d6f7559f9e5e771746e` contains the relevant activity; representative job IDs include `bash-dcc491f7738c470a` and `bash-bc57eea034164fc2`. Repeated artifact cycles exist in:
   - `/tmp/tlalink-transaction-scenario-final` and `scenario-final-2` (16:54–17:02).
   - `/tmp/tlalink-transaction-traces-final` (17:25–17:31).
   - `/tmp/tlalink-transaction-settlement-check` and `interleaving-check` (17:35–17:53).
   - Newer rollback, terminal, and settlement-check directories (18:18–18:49).

2. **An earlier terminal-guard defect caused TL511.** `DurableCommitObserved` set `dbOutcome' = outcome`, while `CommandSettled("Absent")` required `dbOutcome = "Ambiguous"`. Both traces contained `DurableCommitObserved` followed by `CommandSettled("Absent")`, making a witness impossible in that revision. Commit `6e20eb8f` changes the guard at `formal/TransactionProtocol.tla:979-990` to require only `committedOutcome = "None"`, addressing this specific defect in source.

3. **A commit-failure rollback-state gap remained before the latest repair.** The earlier `CommitFaultObserved` at `:713-730` left `actualDbOutcome` unchanged, while `DurableCommitObserved("RolledBack")` required the durable rollback state. Commit `6e20eb8f` adds `CommitFaultRollback` at `:734-745` and includes it in hidden actions, addressing that specific gap in source. However, the newest available artifacts still report TL511 for both stages, so an additional correspondence mismatch remains unisolated.

4. **Model-quality defects remain.** Duplicate `durableCommittedAttempts` and `durableRolledBackAttempts` entries occur in `vars` at `:285-290` and in `UNCHANGED` lists. The latest `TLC.log:31-37` also reports `cancelDuringCleanup` and `txState` changing while specified `UNCHANGED`.

5. **Harness and evidence-integrity issues are secondary but concrete.** Direct `dotnet` use was blocked in trace `tr-883e5808a4ed018dd3166197822705a7`; wrong paths and glob timeouts caused additional wasted cycles. The empty MLflow runs API is a trace-store usage issue, not a verification failure. The latest `settlement-check-2` `result.json` reports rejected/TL511 while `TLC.log:38` says “No error has been found,” leaving result/log provenance inconsistent.

**Latest edits assessment:** The `ObservationManufacturesHistory`, `actualDbOutcome`, durable-attempt, `CommitFaultRollback`, and Absent-guard changes plausibly address the identified source defects. They do not establish a verified fix: the newest available artifacts at 18:49 still reject both target stages, and no later passing result was found.

**Recommended next steps**

1. Do not start the full aggregate. Run only `transaction-trace-commit-failure` and `transaction-trace-commit-ack-lost` with the current `Transaction.cfg`, preserving `result.json`, generated `TlaLinkTraceCheck.tla`, `TLC.log`, `trace.json`, and model/config hashes as one atomic evidence set.
2. Compare the generated `TLMatch` sequence with the actual event sequence and obtain a concrete counterexample before further broad edits. Remove duplicate tuple entries and resolve the UNCHANGED warnings in the same scratch repair.
3. If the focused checks still fail, correct the remaining model/trace correspondence rather than changing the CLI blindly. Re-pin requirements and review fingerprints and regenerate clean evidence afterward.
4. Keep human correspondence acceptance separate; WF015 remains pending, and no human acceptance is claimed.
```

## 28. Round 8 closure criteria

Round 8 is complete when:

- Every independent review finding has been investigated and accurately dispositioned.
- Reproduced production defects have been corrected.
- The actual production retry configuration satisfies the intended retry contract.
- Production retries are enabled through a safe, qualified mechanism.
- A retry-eligible acknowledgement-loss failure cannot blindly duplicate a non-idempotent durable business effect.
- Actual durable database reality is independently distinguished from application knowledge.
- Durable command outcome recovery is implemented for the supported command contract.
- The formal retry model independently represents logical commands, attempts, business effects, outcome records and relevant competing submissions.
- Significant safety properties are non-vacuous and meaningfully falsifiable.
- Conditional progress properties express actual logical command settlement.
- Retry-attempt isolation is implemented and verified.
- Audit-attempt attribution is implemented and verified.
- Relevant external-effect restrictions or transactional mechanisms are implemented and verified.
- The actual production retry configuration corresponds to the verified model.
- Meaningful production implementation mutations are rejected.
- The remaining disposal correspondence defect is corrected.
- The Git index content-identity defect is corrected.
- Production retry prerequisites are mechanically enforced.
- Previous framework correctness guarantees remain intact.
- The code review skills have been improved using generalizable lessons from the independent findings.
- The skill improvements have comparative evaluation evidence where feasible.
- Independent adversarial review has challenged the final architecture, implementation and verification machinery.
- The full applicable verification inventory has been executed and reconciled.
- The obligations ledger and documentation accurately describe the final assurance state.
- Required human correspondence acceptance remains subject to genuine operator authority.

If an environmental or tooling blocker prevents satisfying a closure criterion, report Round 8 as incomplete with the precise blocker and the evidence already established.

Do not redefine the closure criteria to accommodate incomplete engineering work.

## 29. Execution principles

Work against the existing `tla-plus-integration` branch.

Use the established software factory, formal verification and adversarial engineering methodology.

Make the architectural changes necessary to satisfy the authorized retry contract.

Prefer a coherent, correct architecture over incremental accommodation of a fundamentally unsafe execution mechanism.

Do not:

- Permanently disable retries as a substitute for implementing safe retries.
- Leave essential retry-safety mechanisms as architectural proposals.
- Assume away production behavior in the positive model.
- Weaken properties merely to obtain passing model checks.
- Introduce tautological properties and represent them as substantive guarantees.
- Substitute unique-key insertion tests for non-idempotent replay qualification.
- Infer database outcomes from exceptions or application Results.
- Infer successful cleanup from contained failure.
- Substitute expected workload behavior for independent observations.
- Use alternate test-only provider configuration to avoid production failure modes.
- Treat provider retry eligibility as proof of safe logical command replay.
- Represent structural rejection as semantic mutation detection.
- Fabricate verification evidence.
- Bypass review or acceptance authority.
- Overfit review skills to the known counterexamples.
- Expand into unrelated application functionality.

Commit coherent production, specification, verification, documentation and methodology changes according to the established repository workflow.

The deliverable is not merely a better model, a larger test suite or a more comprehensive report.

The deliverable is a correctly implemented production retry protocol whose behavior corresponds to a sound formal specification, together with a verification and review methodology capable of independently detecting plausible violations of that protocol.
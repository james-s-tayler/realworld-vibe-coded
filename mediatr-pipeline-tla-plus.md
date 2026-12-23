# Formal Verification of the Core Request Execution Framework

## Objective

Introduce TLA+ formal specification, model checking and TlaLink implementation conformance checking into `realworld-vibe-coded`, initially targeting the core backend request execution framework.

The objective is to make the framework mechanically verifiable and more resistant to behavioural regressions introduced by coding agents.

This is not a documentation-only exercise. The formal specifications must be connected to the actual C# implementation and integrated into the existing build and test infrastructure.

## Working environment

Your current working directory should already be the repository:

`/run/media/me/big_monster/source/realworld-vibe-coded`

You are expected to perform this work on the existing branch:

`tla-plus-integration`

Verify the current directory, branch and working tree before beginning. Preserve unrelated existing changes.

### Existing reference implementations

The following repositories are available locally:

| Repository | Path |
|---|---|
| Resource Aware Execution | `/run/media/me/big_monster/source/resource-aware-execution` |
| TlaLink container | `/run/media/me/big_monster/source/tlalink-container` |
| Local TlaLink source | `/home/me/.local/share/tlalink/source` |

The `resource-aware-execution` project contains an established reference implementation of:

- TLA+ specification organisation.
- TlaLink configuration and implementation bindings.
- Implementation trace capture and conformance checking.
- Nuke build target integration.
- Formal verification test execution.
- WarpSpec integration.
- GPU-aware verification backend selection and fallback, where implemented.
- Verification evidence and reporting.

Inspect the actual reference implementation before making architectural or tooling decisions.

Reuse its established conventions and infrastructure wherever applicable. Do not unnecessarily reinvent tooling that already exists.

Treat the current local repositories as authoritative regarding installed tooling versions, supported configuration formats and invocation commands.

Do not modify the reference repositories.

Do not perform system-wide package upgrades, driver upgrades, ROCm upgrades, CUDA upgrades or unrelated environment changes.

## Engineering principles

1. Prefer existing tooling over custom tooling.
2. Prefer small, comprehensible specifications over large, monolithic models.
3. Make meaningful progress incrementally, establishing working verification early.
4. Model intended behavioural contracts, not merely a transcription of the current implementation.
5. Distinguish verified properties from assumptions.
6. Do not weaken specifications or invariants merely to make the implementation pass.
7. Do not silently change existing framework semantics to satisfy a speculative invariant.
8. Ensure verification failures are actionable for relatively weak local coding agents.
9. Integrate verification into the normal engineering workflow rather than requiring a separate manual process.
10. Avoid unrelated refactoring and scope expansion.

## Phase 1 — Discovery and verification infrastructure

Inspect the existing `realworld-vibe-coded` architecture, tests, build targets and repository conventions.

Pay particular attention to:

- `Server.SharedKernel/MediatR/TransactionBehavior.cs`
- `Server.SharedKernel/MediatR/ExceptionHandlingBehavior.cs`
- `Server.SharedKernel/MediatR/LoggingBehavior.cs`
- `Server.SharedKernel/MediatR/TracingBehavior.cs`
- `Server.SharedKernel/Persistence/IUnitOfWork.cs`
- `Server.SharedKernel/Result/Result.cs`
- `Server.SharedKernel/Result/ResultStatus.cs`
- `Server.Infrastructure/Data/UnitOfWork.cs`
- `Server.Infrastructure/ResultExtensions.cs`
- `Server.Web/Configurations/MediatrConfigs.cs`
- Existing unit tests, integration tests and architectural analyzers relating to these components.
- Existing audit infrastructure and transaction correlation mechanisms.

Inspect `resource-aware-execution` to determine how the TlaLink container, verification scenarios, Nuke targets, trace capture and WarpSpec integration are implemented.

Establish a working minimal verification scenario in `realworld-vibe-coded` before attempting the full framework models.

### Nuke integration

Introduce a `TestTlaPlus` Nuke target, following the conventions established in `resource-aware-execution` and the current repository's build infrastructure.

Reuse the existing TlaLink container and its invocation mechanisms.

Where supported by the reference implementation, include:

- TLC model checking.
- TlaLink implementation conformance checking.
- WarpSpec verification.
- GPU-aware backend selection.
- Berth-managed GPU leasing.
- CPU fallback when WarpSpec or a GPU lease is unavailable.
- Appropriate exit codes and diagnostic output.

Do not assume WarpSpec supports every specification construct or verification capability supported by TLC. Establish backend compatibility and preserve verification semantics when selecting a backend.

A fallback must not conceal a genuine verification failure. An unavailable backend and a failed invariant are fundamentally different outcomes.

Do not stop, evict or terminate existing inference engines to acquire GPU resources outside the established resource leasing protocol.

The normal verification path must remain usable without an available GPU.

## Phase 2 — Formal verification of framework behaviour

Develop three related formal specifications.

The suggested module names below are illustrative; follow existing repository conventions where appropriate.

### Milestone A — TransactionProtocol.tla

This is the highest-priority specification.

Model the transaction lifecycle implemented through `TransactionBehavior`, `IUnitOfWork` and `UnitOfWork`, including the EF Core execution strategy.

Initially use an abstract command and abstract durable database effects rather than concrete application entities.

Model relevant concepts such as:

- Logical command identity.
- Transaction attempt identity.
- Transaction ownership.
- Transaction lifecycle.
- Handler execution.
- Handler result.
- Exception classification.
- Durable effects.
- Commit and rollback.
- Cancellation.
- Retry eligibility.
- Transaction disposal.
- Confirmed and ambiguous transaction outcomes.

Distinguish a logical command from an individual execution attempt. A logical command may have multiple attempts.

Distinguish the actual database outcome from the outcome known to the application. A failed commit acknowledgement does not necessarily mean that the database failed to commit.

#### Candidate safety properties

Investigate and formalise properties including:

| Property | Intended meaning |
|---|---|
| `NoCommitOnFailure` | A failed handler result cannot authorize a commit. |
| `SuccessRequiresCommit` | A successful command result cannot escape before commit confirmation. |
| `SingleTerminalOutcome` | An individual transaction attempt cannot successfully commit and roll back. |
| `TransactionCleanup` | A completed execution cannot retain an owned transaction. |
| `CancellationSafety` | Cancellation cannot silently abandon required transaction cleanup. |
| `RetryIsolation` | A subsequent attempt cannot inherit invalid transactional state from a prior attempt. |
| `NoDuplicateEffects` | Retrying an operation cannot duplicate effects that are contractually required to occur once. |
| `OutcomeSoundness` | An unknown database outcome cannot be represented as a confirmed commit or rollback. |

These are candidate contracts, not assertions that the current framework satisfies them.

Identify the assumptions necessary for each property. For example, exactly-once effects may require idempotency mechanisms or database guarantees that the framework does not currently provide.

Include appropriate conditional liveness properties where meaningful, with explicit fairness and environmental assumptions.

#### Failure scenarios

Explore:

- Successful handler and successful commit.
- Failed handler result.
- Handler exception.
- Transaction creation failure.
- Commit failure before the database commits.
- Commit acknowledgement failure after the database commits.
- Rollback failure.
- Transaction disposal failure.
- Cancellation before and during execution.
- Cancellation during commit or rollback.
- Retryable database exceptions.
- Retry exhaustion.
- Multiple attempts of the same logical command.
- Non-idempotent effects during retries.

Start with bounded retries and a small finite state space. Expand concurrency and failure combinations incrementally.

### Milestone B — RequestPipeline.tla

Model the composition of the MediatR request pipeline rather than treating its behaviours as independent components.

The currently observed registration order is:

```text
TracingBehavior
  LoggingBehavior
    TransactionBehavior
      ExceptionHandlingBehavior
        RequestHandler
```

Commands enter the transaction protocol. Queries bypass transaction creation by `TransactionBehavior`.

The model should capture:

- Command and query distinction.
- Required pipeline ordering.
- Entry into and exit from behaviours.
- Handler invocation.
- Exception propagation and conversion.
- Result classification.
- Retry interactions.
- Transaction outcome propagation.
- Final request result.
- HTTP response mapping where relevant to end-to-end correctness.

Reuse the transaction protocol specification where practical. Avoid maintaining two independent definitions of transaction semantics.

#### Result semantics

Inspect the actual `Result<T>` implementation and its status definitions.

The currently observed successful statuses are:

- `Ok`
- `Created`
- `NoContent`

Other statuses represent unsuccessful outcomes.

Investigate invariants such as:

| Property | Intended meaning |
|---|---|
| `PipelineOrdering` | Required behaviours execute in the intended order. |
| `RequiredBehaviorsCannotBeBypassed` | Requests cannot silently bypass mandatory framework behaviours. |
| `QueryDoesNotOpenOwnedTransaction` | Query execution does not open a command transaction through the framework. |
| `QueryDoesNotWrite` | Queries cannot produce durable mutations, subject to explicit enforcement mechanisms and assumptions. |
| `ExceptionMappingCorrectness` | Exceptions are converted or propagated according to the defined policy. |
| `ResultPropagation` | Results cannot silently change meaning as they propagate through the pipeline. |
| `ResponseConsistency` | A completed HTTP response corresponds to the final application outcome. |
| `NoPrematureSuccessResponse` | A successful command response cannot precede confirmed transaction success. |

Do not assume that bypassing transaction creation automatically makes queries read-only.

Use ordinary exhaustive or parameterised tests for deterministic mappings such as `ResultStatus` to HTTP status code. Include those mappings in the formal model only where their interaction with the execution protocol is meaningful.

#### Known source-level concerns

Investigate the following observations from a preliminary source review.

**Exception handling and retries**

`ExceptionHandlingBehavior` is registered inside `TransactionBehavior`.

The unit of work uses EF Core's execution strategy for automatic retries.

A retryable exception thrown during handler execution may be converted into an unsuccessful `Result<T>` before it reaches the execution strategy. This may cause the execution strategy to observe normal completion instead of a retryable exception.

Conversely, exceptions thrown by transaction creation, commit, rollback or disposal may occur outside the exception handling behaviour.

Determine the actual runtime behaviour and whether it conforms to the intended framework contract.

Do not assume that simply reversing the behaviour registration order is a sufficient or correct fix.

**Cancellation**

The general exception handler may convert `OperationCanceledException` into `CriticalError`.

Transaction rollback uses the supplied cancellation token, which may already be cancelled.

Investigate whether cancellation can prevent cleanup, mask the original exception or produce an inappropriate application result.

Also investigate cancellation token propagation through nested delegates and EF execution strategy callbacks.

**Result and response consistency**

Investigate whether the eventual HTTP response can misrepresent the durable outcome of a command.

Pay particular attention to failures occurring after a transaction has committed, including response mapping failures, cancellation and response transmission failure.

A committed command does not necessarily imply that the client successfully received a response.

Model these distinctions explicitly where relevant.

### Milestone C — TransactionAudit.tla

Model the relationship between durable database effects and audit records.

The existing `UnitOfWork` contains comments describing the independence of EF Core transaction handling and Audit.NET audit scope lifecycles.

The current design attempts to address this through correlated audit records describing transaction outcomes.

Investigate the actual implementation before choosing the abstraction.

Model concepts including:

- Logical command.
- Transaction attempt.
- Entity-level audit record.
- Transaction-level audit record.
- Correlation identity.
- Actual durable database effect.
- Observed transaction outcome.
- Audit persistence.
- Missing audit records.
- Duplicate audit records.
- Audit scope disposal.

Investigate properties such as:

| Property | Intended meaning |
|---|---|
| `AuditSoundness` | Audit evidence cannot justify falsely concluding that a rolled-back mutation committed. |
| `AuditAttemptIsolation` | Audit records from different transaction attempts cannot be incorrectly combined. |
| `AuditOutcomeConsistency` | Confirmed audit outcomes correspond to the associated transaction outcomes. |
| `MissingOutcomeIsUnknown` | Missing transaction outcome evidence is not interpreted as proof of success. |
| `NoFalseRollback` | A committed transaction cannot be represented as definitively rolled back. |
| `AuditCorrelationIntegrity` | Audit evidence remains attributable to the correct logical command and attempt. |

Explore:

- Entity audit emitted before transaction commit.
- Entity audit emitted before rollback.
- Process termination before transaction outcome audit persistence.
- Audit persistence failure after successful database commit.
- Audit scope creation or disposal failure.
- Multiple attempts sharing a correlation ID.
- Out-of-order audit delivery.
- Missing audit records.
- Duplicate audit records.
- Exception paths that discard audit scopes.

Distinguish properties guaranteed by the current implementation from properties requiring stronger audit infrastructure.

Do not attempt to redesign the entire auditing subsystem as part of this milestone.

## Phase 3 — TlaLink implementation conformance

Connect the specifications to the actual C# framework implementation using TlaLink.

Follow the integration approach established in `resource-aware-execution`.

The following are candidate correspondence points:

| Formal action | Implementation observation |
|---|---|
| `BeginRequest` | Entry into the actual MediatR pipeline |
| `BeginAttempt` | EF execution strategy callback entry |
| `BeginTransaction` | Successful completion of transaction creation |
| `ExecuteHandler` | Actual MediatR handler delegate invocation |
| `HandlerCompleted` | Actual handler result |
| `ClassifyException` | Exception classification branch |
| `CommitTransaction` | Successful commit completion |
| `RollbackTransaction` | Successful rollback completion |
| `DisposeTransaction` | Actual transaction disposal completion |
| `RecordAuditOutcome` | Actual audit persistence or independently observed audit outcome |
| `ReturnResult` | Actual pipeline result propagation |
| `SendResponse` | Actual HTTP response observation |

Adapt these to the supported TlaLink instrumentation and correspondence mechanisms.

### Instrumentation soundness

Inspect the capabilities and limitations of the locally installed TlaLink version, especially with respect to:

- Async methods.
- Nested delegates.
- `await using`.
- Exception handlers.
- Asynchronous disposal.
- Generic methods and classes.
- Cancellation.
- Concurrent execution.

Do not assume that all constructs can be instrumented automatically.

Where automatic instrumentation is insufficient, prefer existing supported mechanisms or minimal, behaviour-preserving observation points.

Avoid introducing a bespoke tracing framework.

Critically:

- Do not emit a successful commit observation before commit has completed.
- Do not equate setting audit scope metadata with successful audit persistence.
- Do not equate a rollback attempt with a successful rollback.
- Do not treat an exception from a commit call as definitive proof of rollback.
- Do not fabricate implementation traces from the specification.
- Do not instrument only the expected path while excluding relevant failure paths.

Conformance evidence must originate from actual execution of the implementation.

Use correlation and attempt identity sufficient to distinguish concurrent requests and retries.

Explicitly document any unobservable state and trusted assumptions. Do not claim that application-side instrumentation can observe an ambiguous database outcome without independent evidence.

### Test execution

Prefer the existing test infrastructure.

Exercise the actual MediatR dependency injection registration and request pipeline, rather than only constructing isolated pipeline behaviours.

Use real persistence integration tests where required to establish database semantics.

Controlled test doubles and fault injection are appropriate for systematically exercising failure paths, but distinguish simulated dependency behaviour from observed database behaviour.

Do not replace the entire implementation with mocks and then claim implementation conformance.

Establish useful conformance coverage for each specification before expanding it.

## Phase 4 — Verify the verifier

Demonstrate that the formal verification infrastructure detects meaningful defects.

Use temporary, controlled mutations of the implementation or specification.

Suggested mutations:

| Mutation | Expected detection |
|---|---|
| Commit on an unsuccessful result | Transaction safety violation |
| Return success before commit completion | Premature success violation |
| Remove required rollback | Transaction lifecycle violation |
| Remove required transaction disposal | Cleanup violation |
| Reorder transaction and exception behaviours | Pipeline contract violation |
| Suppress an exception required for retry | Retry policy violation |
| Retry an already committed non-idempotent operation | Duplicate effect violation |
| Map an unsuccessful result to HTTP success | Response consistency violation |
| Represent a rolled-back mutation as committed | Audit soundness violation |
| Associate an audit outcome with the wrong attempt | Audit correlation violation |
| Remove a required implementation observation | Conformance coverage or correspondence failure |

Choose mutations appropriate to the implemented models and established contracts.

Demonstrate both:

1. Valid implementation executions are accepted.
2. Deliberately invalid implementation executions are rejected.

Where a property cannot be tested by TlaLink alone, use the appropriate existing mechanism, such as model checking, integration tests, registration tests or static analysis.

Do not count a compilation failure, unrelated test failure or invalid test setup as successful detection of a behavioural defect.

Do not leave mutated production code in the final working tree.

## Phase 5 — Establish the framework's formal vocabulary

The formal specifications should establish a small, reusable vocabulary for reasoning about application execution.

At minimum, consider:

- Request
- Command
- Query
- Logical operation
- Execution attempt
- Pipeline behaviour
- Handler
- Transaction
- Durable effect
- Result
- Exception
- Cancellation
- Response
- Audit record
- Correlation identity

Use consistent meanings across specifications, implementation bindings and tests.

Prefer reusable TLA+ definitions and modules where meaningful.

This vocabulary may later form part of a machine-readable software engineering ontology, but do not introduce a new ontology framework, database, DSL or custom enforcement engine during this task.

The immediate objective is to establish precise behavioural semantics that are mechanically checked and connected to the implementation.

## Phase 6 — Integration into the engineering workflow

Ensure that future coding agents can discover and execute the verification without extensive contextual knowledge.

Follow existing repository conventions for agent instructions and engineering documentation.

Document:

- Where the specifications reside.
- How to run `TestTlaPlus`.
- How to run individual verification scenarios.
- How to interpret model-checking counterexamples.
- How to interpret TlaLink conformance failures.
- How to introduce a new formal property.
- How to add implementation bindings.
- Which framework components are formally constrained.
- Which changes require corresponding specification updates.
- Which guarantees remain outside the scope of formal verification.

Integrate verification into the existing build or CI workflow where appropriate.

Inspect the existing pre-commit strategy. If a fast verification subset can be integrated consistently with the reference project, do so without introducing an excessively slow pre-commit workflow.

Aim for a fast pre-commit verification subset of no more than approximately 60 seconds. Keep more expensive exploration available through the full verification target.

Do not silently skip required verification because a GPU is unavailable.

## Handling existing defects and ambiguous contracts

The formalisation may reveal genuine defects in the current framework.

Classify findings as:

- Confirmed implementation defect.
- Formal specification defect.
- Missing implementation observation.
- Tooling limitation.
- Ambiguous intended contract.
- Unsupported environmental assumption.
- Potential future enhancement.

For confirmed implementation defects, provide concrete evidence, such as a failing conformance test or a reproducible execution scenario.

Small, unambiguous corrections directly necessary for the established framework contract may be implemented with regression tests and a separate commit.

Where resolving a defect requires choosing between materially different semantics, document the alternatives and leave the decision visible for human review.

Do not redefine the specification to legitimise defective behaviour simply because that behaviour currently exists.

Do not represent an unresolved verification failure as passing.

## Execution strategy

Work incrementally.

The preferred implementation order is:

1. Inspect the reference project and establish the integration infrastructure.
2. Run one minimal TLA+ verification through Nuke.
3. Establish the initial transaction specification.
4. Connect one real transaction execution to TlaLink.
5. Demonstrate detection of one meaningful transaction defect.
6. Expand transaction failure and retry coverage.
7. Model and connect the MediatR pipeline composition.
8. Model and connect transaction auditing.
9. Complete workflow integration and documentation.

Commit coherent, independently understandable milestones.

Do not spend the entire task designing specifications before establishing that implementation conformance works in this repository.

Do not introduce unrelated business-domain specifications, domain event redesigns, distributed transaction infrastructure or new framework abstractions.

## Acceptance criteria

The task is successful when:

- The existing TlaLink container infrastructure is reused.
- `TestTlaPlus` runs through Nuke.
- WarpSpec integration follows the established reference implementation where compatible.
- Verification remains available through a CPU backend.
- The transaction protocol has a meaningful, executable formal specification.
- The MediatR pipeline composition has a meaningful, executable formal specification.
- Transaction audit consistency has a meaningful, executable formal specification.
- Actual C# implementation executions are connected to the specifications through TlaLink.
- Relevant success and failure paths are exercised.
- Meaningful intentional defects are detected by the appropriate verification mechanisms.
- Existing framework tests continue to pass, except for explicitly documented pre-existing or newly discovered defects.
- Specifications, bindings and verification instructions are committed to `tla-plus-integration`.
- Unresolved properties and verification limitations are accurately reported.

## Final report

Provide a concise report containing:

1. **Implementation summary** — what was introduced and how it integrates with the existing repository.
2. **Infrastructure reuse** — what was reused from `resource-aware-execution` and the TlaLink container.
3. **Formal specifications** — modules, scope and relationships.
4. **Invariant inventory** — each property, its meaning and verification status.
5. **Implementation conformance** — concrete implementation paths and scenarios checked.
6. **Discovered defects** — reproducible findings and their implications.
7. **Mutation testing** — defects deliberately introduced and whether they were detected.
8. **Verification performance** — execution times, explored state counts where available, backend used and conformance coverage.
9. **Limitations and assumptions** — what has not been verified and why.
10. **Reproduction commands** — exact commands for running the verification.
11. **Commits** — milestone commit hashes.

For every formal property, distinguish between:

- Model checked.
- Implementation conformance checked.
- Verified through another testing mechanism.
- Assumed.
- Failed.
- Not yet verified.

The ultimate objective is not merely to produce TLA+ files. It is to establish a mechanically enforced behavioural contract for the shared execution framework that makes future agentic engineering safer and more productive.
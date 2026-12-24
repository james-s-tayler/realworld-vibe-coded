# Core Framework Formal Verification — Consolidation and Hardening

## Objective

Continue the existing TLA+/TlaLink integration in `realworld-vibe-coded`.

The initial implementation has established the formal verification infrastructure, three substantive protocol specifications, model-level negative controls, and preliminary implementation conformance.

The objective of this iteration is to make that verification trustworthy enough to serve as a meaningful guardrail for future agentic engineering.

Prioritise verification soundness, implementation coverage, defect resolution and local enforcement over adding new specifications or expanding the architectural scope.

Additionally, restore and maintain the correctness of the entire repository as measured by its existing Nuke test targets.

**All Nuke `Test*` targets must be passing before this task can be considered complete.**

Formal verification must complement the existing verification infrastructure, not become a substitute for it.

## Working environment

Your current working directory should be:

`/run/media/me/big_monster/source/realworld-vibe-coded`

You should already be on the branch:

`tla-plus-integration`

Verify both before beginning. Preserve existing unrelated changes.

Read the existing implementation and reports before undertaking further work:

- `Docs/System/FormalVerification/formal-verification.md`
- `Docs/System/FormalVerification/verification-report.md`
- `formal/`
- `Task/Runner/Nuke/Build.TlaPlus.cs`
- `Task/Runner/Nuke/TlaPlusVerification.cs`
- `.claude/rules/formal-verification.md`
- `.husky/pre-commit`

Use the existing reference implementation where necessary:

`/run/media/me/big_monster/source/resource-aware-execution`

Discover and reuse the existing local `tlalink-container` repository and image. The previously established image is `tlalink-container:local`.

The local TlaLink installation and reference repositories are authoritative regarding supported functionality and invocation mechanisms.

Do not unnecessarily reimplement existing infrastructure.

## Non-negotiable constraints

### Local-only verification

This project is being developed and verified locally.

- CI integration is not required.
- Do not publish repositories, container images, verification evidence or other artefacts.
- Do not introduce external service dependencies.
- Remove the formal verification-specific CI configuration introduced during the previous iteration.
- Preserve all unrelated pre-existing CI configuration.
- Remove documentation that treats publishing `tlalink-container` or activating CI as an outstanding requirement.

The canonical enforcement mechanisms are local Nuke targets, local tests, local correspondence reviews and pre-commit hooks.

### All Nuke Test* targets must pass

Discover every Nuke target whose name begins with `Test`, including existing targets unrelated to formal verification.

Do not rely on a manually maintained list or assume that running `TestServer` and `TestTlaPlus` constitutes complete verification.

Use Nuke's existing target discovery mechanisms and inspect the build definitions where necessary.

The entire repository must have a passing verification baseline at the conclusion of this task.

This includes, wherever present:

- Backend unit tests.
- Backend integration tests.
- Backend functional tests.
- Frontend tests.
- End-to-end tests.
- Architecture and analyzer tests.
- Migration verification.
- Contract verification.
- Other existing Nuke `Test*` targets.
- `TestTlaPlus`.
- `TestTlaPlusAcceptance`.

Pre-existing failures are not exempt from this requirement.

Investigate and resolve failures whether they originate from the application, test infrastructure, local environment, dependency compatibility or the formal verification integration.

Do not:

- Disable failing tests.
- Introduce unjustified skips or exclusions.
- Remove test targets to obtain a green result.
- Weaken assertions.
- Narrow test discovery.
- Suppress failing exit codes.
- Treat an infrastructure failure as a successful test run.
- Treat an unexecuted target as passing.
- Change test expectations merely to accommodate defective behaviour.
- Fabricate test results or human approvals.

Where targets overlap, a verified aggregate invocation is acceptable if it genuinely executes every required target and preserves individual failure reporting.

Use targeted tests during implementation for efficient feedback. Execute the complete set of `Test*` targets against the final repository state before reporting completion.

If a target cannot pass without a human decision, external prerequisite or an environment change requiring approval, report that blocker explicitly. Continue independent work, but do not declare the overall task complete.

In particular, mandatory human correspondence reviews must not be fabricated or bypassed to make `TestTlaPlusAcceptance` pass.

### Environment preservation

Do not perform system-wide package upgrades, driver upgrades, CUDA upgrades, ROCm upgrades or unrelated environment modifications.

Do not stop or evict running inference engines.

If additional dependencies are required, identify the smallest scoped change necessary. Do not make invasive environment changes without approval.

### Scope control

Do not introduce:

- New substantive TLA+ models unrelated to the existing three protocols.
- A new ontology framework.
- A custom formal specification language.
- A bespoke tracing framework.
- A new application framework.
- Cross-request concurrency modelling.
- WarpSpec GPU acceleration infrastructure.

The existing models are sufficiently small that TLC on CPU is appropriate. Preserve the existing WarpSpec CPU parity evidence, but defer additional WarpSpec work.

Resolving failures in existing Nuke `Test*` targets is explicitly within scope. Prefer the smallest correction that restores the intended behaviour rather than using this requirement as justification for unrelated refactoring.

### Verification integrity

Never weaken a specification, invariant, acceptance requirement or test merely to make verification pass.

Do not change an implementation observation's meaning to accommodate a tooling limitation.

Do not equate:

- A passing abstract model with verified production behaviour.
- A model configuration mutation with a production implementation mutation.
- An operation invocation with successful completion.
- An operation completing with a successful application result.
- An audit metadata update with durable audit persistence.
- An exception from commit with proof of rollback.
- A missing observation with proof that an event did not occur.

An honest unresolved verification gap is preferable to a misleading passing result.

## Phase 1 — Restore a trustworthy baseline

### 1.1 Discover and reproduce the current state

Discover all existing Nuke `Test*` targets.

Establish a complete test target inventory, including aggregate targets and their dependencies.

Run the existing verification and test targets.

Establish the current status of:

- Model checking.
- Negative controls.
- Implementation conformance.
- Acceptance requirements.
- Correspondence reviews.
- Server unit tests.
- Server integration tests.
- Server functional tests.
- All other discovered Nuke `Test*` targets.
- Pre-commit enforcement.

Compare the results with the previous verification report.

Distinguish existing failures from failures introduced by this iteration.

Record the baseline result of each discovered test target.

Avoid repeatedly running the entire suite when a narrower test provides sufficient feedback.

### 1.2 Investigate the functional-test startup migration failure

The previous report identified:

- 162/162 unit tests passing.
- 7/7 integration tests passing.
- 156/156 functional tests failing during fixture initialisation.

The reported exception is:

`There is already an object named 'Tags' in the database`

The previous investigation identified potential interactions between:

- `AppDbContext`
- `TenantStoreDbContext`
- Startup migration ordering.
- Shared migration assembly discovery.
- Duplicate tenant-store model snapshots.
- Connection string fallback.
- The established migration application scripts.

Treat the previous diagnosis as an evidence-backed hypothesis, not an established root cause.

Establish a minimal reproduction and determine the actual mechanism.

Inspect the intended deployment and tenant-store architecture before making changes.

If an unambiguous implementation correction can restore the intended behaviour, implement it with a regression test.

If resolution requires selecting between materially different deployment or persistence architectures, present the alternatives and their implications for human review.

Do not arbitrarily introduce separate databases, change tenancy architecture or delete migration history to make tests pass.

Do not let an unresolved migration design decision prevent independent progress on formal verification.

However, restoring the functional tests remains a mandatory completion criterion.

### 1.3 Resolve other baseline test failures

Investigate failures discovered in any other Nuke `Test*` targets.

For each failure:

1. Establish a reproducible failure.
2. Determine whether the cause is implementation correctness, test correctness, environment compatibility or test infrastructure.
3. Establish the intended behaviour.
4. Implement the smallest appropriate correction.
5. Demonstrate that the affected target passes.
6. Add regression coverage where appropriate.

Preserve the existing test intent.

If test failures result from stale local tooling requirements, investigate compatible, scoped solutions before proposing environment changes.

Do not defer unrelated pre-existing test failures merely because they fall outside the three formal specifications.

A completely passing Nuke test suite is an explicit deliverable.

## Phase 2 — Review the formal specifications

Review:

- `TransactionProtocol.tla`
- `RequestPipeline.tla`
- `TransactionAudit.tla`
- `ResultVocab.tla`

The previous report describes 28 invariants across the three substantive models, together with liveness properties, witnesses and negative controls.

Review the actual specifications rather than accepting the report's descriptions at face value.

### Review objectives

Determine whether:

- Each invariant expresses a meaningful behavioural contract.
- The invariant's name and documentation accurately describe its semantics.
- The invariant can fail in a plausible defective execution.
- Relevant states and transitions are reachable.
- Liveness claims rely on justified fairness assumptions.
- The model does not assume the property it purports to establish.
- Failure states are not inadvertently excluded.
- Hidden transitions cannot conceal relevant implementation defects.
- Shared vocabulary is consistently interpreted across models.
- Terminal outcomes are correctly distinguished from intermediate states.
- The model distinguishes known outcomes from actual outcomes.

Pay particular attention to properties whose positive model requires stronger infrastructure than the existing implementation provides.

Separate:

1. Intended framework contracts.
2. Current implementation behaviour.
3. Environmental assumptions.
4. Aspirational guarantees requiring implementation changes.

For example, a model assuming database uniqueness does not establish that the production framework prevents duplicate effects.

Likewise, a model prohibiting query writes does not establish that actual query handlers are prevented from writing.

### Negative controls

Retain the existing pinned negative controls.

Assess whether each negative control provides meaningful evidence about its corresponding property.

Where a control rejects an execution, verify that it rejects for the intended reason rather than an unrelated invariant, malformed configuration or unreachable state.

Do not expand the suite indiscriminately. Add or correct controls where they materially improve assurance.

## Phase 3 — Correct unsound implementation correspondence

This is the highest-priority formal verification work.

The previous report identified several observation bindings that approximate rather than directly establish their claimed semantic events.

Investigate the current TlaLink capabilities and supported instrumentation mechanisms before deciding how to resolve them.

### 3.1 Handler completion versus handler success

The existing `HandlerSucceeds` observation is associated with completion of the operation declaration.

The same declaration can complete when a handler returns an unsuccessful `Result<T>`.

Therefore, completion alone is not sufficient evidence of success.

Establish observations that distinguish:

- Handler invocation.
- Handler completion.
- Successful result.
- Unsuccessful result.
- Exceptional completion.
- Cancellation, where distinguishable.

Use the actual `Result<T>` status or another sound, branch-specific observation.

Demonstrate that a handler returning a failure cannot produce a successful-handler observation.

If TlaLink cannot currently capture the necessary distinction, consider a minimal behaviour-preserving refactoring or an existing supported explicit observation mechanism.

If neither is feasible, narrow the conformance claim and record the limitation.

Do not retain a misleading `HandlerSucceeds` binding merely because it allows a healthy trace to pass.

### 3.2 Audit persistence versus commit confirmation

The existing audit trace associates `WriteOutcomeRecord` with commit confirmation, before the Audit.NET scope has actually completed disposal and persistence.

This is not a sound correspondence.

The database may successfully commit while subsequent audit persistence fails.

Establish distinct observations for:

- Database commit confirmation.
- Audit outcome metadata preparation.
- Audit persistence initiation, where observable.
- Successful audit persistence.
- Failed audit persistence.

Where appropriate, observe the actual configured audit provider or independently inspect the persisted records.

Do not label commit confirmation as audit persistence.

Demonstrate that an execution in which the database commits but audit persistence fails cannot produce a trace claiming successful audit persistence.

If the existing TlaLink instrumentation cannot observe asynchronous disposal, investigate minimal behaviour-preserving alternatives.

Any alternative must preserve actual disposal ordering, cancellation behaviour and exception semantics.

### 3.3 Logical request versus transaction attempt

The existing `BeginAttempt1` binding is anchored at the command-path entry in `TransactionBehavior.Handle`, outside the EF execution strategy callback.

This may be sufficient for a single-attempt execution, but it does not faithfully represent retries.

Distinguish:

- Logical request entry.
- Execution strategy invocation.
- Individual attempt entry.
- Transaction creation.
- Handler execution within an attempt.
- Attempt completion.
- Logical request completion.

Where retries are modelled, observations must identify individual attempts rather than treating the entire request as a single attempt.

Do not claim retry conformance until retries are genuinely observed.

### 3.4 Commit failure versus known database outcome

Review the existing `CommitFailsBeforeCommit` fault binding.

A fault from `CommitAsync` is not generally sufficient to establish that the database failed to commit.

The existing SQLite workload closes the connection to produce a particular failure scenario. Determine what that specific test establishes.

Distinguish:

- Commit issued.
- Commit acknowledged.
- Commit fault observed.
- Confirmed failure before commit.
- Confirmed rollback.
- Unknown actual outcome.

Use independent evidence where required to classify the actual database outcome.

A generic commit fault observation must not imply stronger knowledge than the application possesses.

### 3.5 Transaction creation, rollback and disposal

Review all existing lifecycle observation points.

Establish that each event accurately represents:

- Successful transaction creation.
- Commit initiation and completion.
- Rollback initiation and completion.
- Transaction disposal.
- Exceptional termination.

Avoid using log messages as definitive evidence of transactional outcomes when a stronger observation is necessary.

Where existing log-based bindings are retained, demonstrate that they are semantically sound and cannot fire in inappropriate circumstances.

### 3.6 Hidden-step assumptions

Review the TlaLink trace matching configuration.

Determine whether hidden steps permit the model checker to infer important transitions that were not actually observed.

For each important property, establish which transitions are:

- Directly observed.
- Soundly inferred from observed evidence.
- Trusted environmental assumptions.
- Unverified.

In particular, determine whether an incomplete trace can pass because the model supplies an unobserved successful rollback, disposal or audit persistence transition.

Do not claim implementation conformance for a critical transition solely because it exists in some abstract witness execution.

## Phase 4 — Extend implementation conformance

Extend the existing workload incrementally using the actual MediatR pipeline, real framework components and appropriate persistence infrastructure.

Prefer existing tests and fixtures over creating parallel test infrastructure.

Establish the smallest useful new scenario first, demonstrate that it works, then expand.

### Priority scenarios

| Scenario | Required evidence |
|---|---|
| Successful command | Handler success, confirmed commit, result propagation |
| Unsuccessful handler result | Actual failure result, rollback, no durable mutation |
| Handler exception | Actual exception classification and transaction outcome |
| Query | Required pipeline execution and transaction bypass |
| Commit failure | Fault observation and honest outcome classification |
| Cancellation | Correct classification, cleanup and failure preservation |
| Successful audit persistence | Actual persisted outcome record |
| Audit persistence failure | Database and audit outcomes distinguished |
| Exception-path audit discard | Actual resulting audit evidence |
| Transaction disposal | Resource lifecycle completion |

Do not claim support for scenarios that have only been explored in the abstract model.

### Dependency realism

The existing conformance workload uses in-memory SQLite.

SQLite is useful for exercising framework control flow, but it is not proof of SQL Server-specific execution strategy, isolation, constraint or retry semantics.

Use the existing SQL Server integration infrastructure where necessary to establish database-specific claims.

Controlled fault injection is appropriate for failures that cannot be reliably reproduced against a real database.

Clearly distinguish:

- Actual database behaviour.
- Simulated dependency behaviour.
- Framework control-flow conformance.
- Model-only verification.

Do not attempt to establish ambiguous-commit or retry guarantees that the current infrastructure cannot actually observe.

## Phase 5 — Verify the verifier against real implementation mutations

The previous iteration established extensive model-level negative controls but only limited implementation-level negative testing.

The objective now is to demonstrate that the local verification infrastructure rejects meaningful defects introduced into the actual C# framework.

### Mutation strategy

Use temporary, controlled production source mutations or an equivalent isolated mechanism that exercises the actual implementation.

Select a small, high-value set of mutations corresponding to the established conformance coverage.

Prioritise:

| Implementation mutation | Expected detection |
|---|---|
| Commit despite an unsuccessful handler result | Transaction safety violation |
| Skip required rollback | Transaction lifecycle or durable-effect violation |
| Report success before confirmed commit | Premature success violation |
| Reorder or bypass required pipeline behaviours | Pipeline correspondence violation |
| Misclassify a failed handler result as successful | Result correspondence violation |
| Omit or falsely claim audit persistence | Audit outcome violation |
| Suppress a required transaction outcome observation | Trace or acceptance failure |

Start with the first two mutations before expanding the set.

For every mutation:

1. Establish a passing baseline.
2. Introduce the isolated defect.
3. Verify that the affected implementation compiles.
4. Execute the relevant verification scenario.
5. Establish that the intended defect is actually exercised.
6. Verify rejection by the expected mechanism.
7. Restore the original implementation.
8. Verify that the baseline passes again.

A compiler error, unrelated test failure, stale capture build, source fingerprint mismatch or missing review is not sufficient evidence that the behavioural property detected the mutation.

Record separately:

- Behavioural rejection.
- Structural or correspondence rejection.
- Fingerprint or review invalidation.
- Ordinary test rejection.
- Undetected mutation.

All are potentially useful enforcement mechanisms, but they establish different guarantees.

Ensure implementation mutations cannot accidentally be committed or left in the working tree.

### Escaped mutations

If an important mutation passes verification, treat it as a valuable finding.

Determine whether the cause is:

- Insufficient model semantics.
- Missing implementation observations.
- Unsound bindings.
- Excessively permissive hidden steps.
- Inadequate workload coverage.
- Tooling limitations.

Improve the relevant mechanism and repeat the experiment where practical.

Do not conceal escaped mutations.

## Phase 6 — Resolve discovered framework defects

Use the previous report's findings as the starting point.

Do not fix defects merely to satisfy an abstract model whose contract has not been established.

### 6.1 Vacuous audit test

Investigate:

`UnitOfWorkTests.ExecuteInTransactionAsync_WithErrorResult_ShouldNotInsertAuditEvent`

The previous report identified a filter for `EventType == "Transaction"` while the actual event type is `DatabaseTransactionEvent`.

Establish the intended audit contract from the implementation, documentation and architectural purpose.

The test must inspect the correct events and meaningfully assert the required behaviour.

A failed command rolling back a transaction does not necessarily imply that no transaction audit record should exist.

If the expected audit policy is ambiguous, present the alternatives rather than silently choosing one.

Demonstrate that the corrected test fails against an appropriate defective implementation.

### 6.2 Audit outcome discarded on exception

Investigate the exception path that discards the transaction audit scope while entity-level audit events may persist.

The architectural purpose of the correlated transaction record is to enable reconstruction of what actually happened.

Evaluate whether the framework can satisfy that purpose when:

- Rollback is confirmed.
- Rollback fails.
- Commit outcome is unknown.
- Audit persistence fails.

Do not falsely record an unknown outcome as rolled back.

Where a correction is unambiguous, implement it and establish appropriate regression coverage.

Where stronger guarantees require architectural changes, document the necessary decision.

### 6.3 Cancellation and rollback

Investigate:

- `OperationCanceledException` being classified as `CriticalError`.
- Rollback using an already-cancelled request token.
- Cleanup exceptions masking the original failure.
- Cancellation token propagation through nested delegates.
- Resource disposal after cancellation.

Determine the intended framework cancellation contract.

Investigate the appropriate distinction between cancelling application work and completing necessary transaction cleanup.

Do not simply suppress all cancellation during cleanup without considering bounded completion, provider behaviour and preservation of the original failure.

Where practical, establish a reproducible cancellation scenario before changing implementation behaviour.

### 6.4 Retry contract

The previous report indicates that retry behaviour is documented but that `EnableRetryOnFailure` is not configured.

Determine the actual execution strategy configuration.

Do not enable automatic retries merely to make the implementation agree with its documentation.

Enabling retries may introduce duplicate effects, audit ambiguity and domain event duplication.

Present the relevant alternatives:

- Explicit single-attempt semantics.
- Retriable execution with defined idempotency guarantees.
- Another established contract supported by the implementation.

Until a decision is made, maintain an accurate distinction between the current implementation and the stronger hypothetical model.

### 6.5 Audit attempt identity

Investigate whether entity-level audit records and transaction outcome records can be reliably associated with individual attempts.

Establish what the current correlation identifier actually identifies.

Do not introduce an extensive audit redesign merely to support hypothetical retries.

Document the minimum architectural change required if retry support is subsequently adopted.

### 6.6 Domain events before commit

The previous report identifies domain event dispatch during `SaveChangesAsync`, potentially before the owning transaction commits.

Investigate and document the actual execution semantics.

Distinguish:

- In-process domain events with transactional effects.
- External or irreversible side effects.
- Effects that can survive database rollback.
- Retry-induced duplicate effects.

This is a potentially important framework contract, but do not introduce an outbox, messaging redesign or a new formal model in this iteration.

### 6.7 Exception handling boundaries

Investigate the difference between:

- Exceptions originating inside the request handler.
- Exceptions originating in transaction creation, commit, rollback or disposal.
- Exceptions reaching the global HTTP exception handler.

Determine whether the existing behaviour is intentional.

Do not reorder the MediatR behaviours without establishing the resulting transaction, retry and exception semantics.

### Defect resolution policy

For each finding, classify it as:

- Confirmed implementation defect.
- Confirmed test defect.
- Formal specification defect.
- Missing implementation observation.
- Tooling limitation.
- Ambiguous intended contract.
- Unsupported environmental assumption.
- Deferred architectural concern.

Fix small, unambiguous defects with accompanying verification evidence.

Where multiple materially different contracts are reasonable, record a concise decision request containing:

- Current behaviour.
- Intended architectural purpose.
- Available alternatives.
- Consequences of each alternative.
- Your recommended option and reasoning.
- Relevant evidence.

Continue with independent work while decisions remain outstanding.

Do not invent human approval.

## Phase 7 — Activate correspondence review obligations

The previous report indicates that correspondence reviews have not yet been recorded and that review infrastructure exists.

Establish whether review obligations are actually configured.

A review mechanism that exists but is not required provides little protection against semantic drift.

### Required review properties

Using the existing TlaLink acceptance and correspondence review mechanisms:

- Identify substantive model contracts requiring review.
- Identify implementation correspondence bindings requiring review.
- Establish machine-readable review obligations.
- Associate obligations with the relevant source, specification and binding fingerprints.
- Ensure material changes invalidate previous approval.
- Ensure missing required approval is distinguishable from behavioural verification failure.

The strict local acceptance target must not report successful acceptance when mandatory reviews are missing or invalidated.

Maintain a useful development verification path that allows work on unapproved specifications without misrepresenting them as approved.

### Human review

Prepare concise review material for the human operator.

For each review obligation, explain:

- The intended behavioural contract.
- Its relationship to the implementation.
- The observation points used.
- The assumptions required.
- What the model checker establishes.
- What TlaLink establishes.
- Known coverage limitations.
- Relevant mutation evidence.
- Decisions requiring approval.

Do not record a human approval on behalf of the operator.

Do not approve your own correspondence work while representing it as independently reviewed.

Request necessary human decisions sufficiently early that they do not unnecessarily delay independent implementation work.

Until mandatory reviews have genuinely been approved, `TestTlaPlusAcceptance` remains an outstanding acceptance blocker.

## Phase 8 — Harden local enforcement

Preserve the established Nuke targets:

- `TestTlaPlus`
- `TestTlaPlusAcceptance`

Review the existing implementation before changing their semantics.

### Development verification

`TestTlaPlus` should provide actionable verification feedback during normal local development.

It should fail on genuine required verification failures.

Pending human reviews may be reported separately if the established development policy permits this.

It must never describe pending review obligations as satisfied.

### Strict acceptance

`TestTlaPlusAcceptance` should require:

- Required model-checking stages.
- Required negative controls.
- Required implementation conformance stages.
- Required evidence integrity checks.
- Required correspondence reviews.
- No unapproved changes to reviewed correspondence.

Verify the actual acceptance behaviour with appropriate negative controls.

### Integration with existing Nuke test infrastructure

Inspect how existing Nuke test targets are organised and aggregated.

Integrate formal verification consistently with the existing house style.

Preserve all existing verification mechanisms.

Do not replace, weaken or bypass ordinary tests because a related formal property exists.

Ensure there is a reliable, discoverable local procedure for executing all `Test*` targets.

Reuse an existing aggregate target if one exists and genuinely covers the complete test surface.

Avoid introducing a redundant test orchestration system.

### Pre-commit enforcement

Review the existing pre-commit trigger.

Ensure relevant changes cannot evade verification merely because they occur outside `formal/`.

Consider changes to:

- Bound framework source files.
- Request pipeline registration.
- Transaction and persistence implementation.
- Result status semantics.
- Audit implementation and configuration.
- Relevant dependency configuration.
- Formal specifications.
- TlaLink bindings.
- Verification requirements.
- Verification workloads.
- Verification engine implementation.
- Pre-commit trigger configuration itself.

Derive the verification surface from existing machine-readable project configuration where practical.

Avoid maintaining multiple independent lists that can drift.

Demonstrate that relevant staged implementation changes trigger verification.

Also investigate the difference between the staged Git index and the current working tree.

A hook that verifies unstaged corrected code while committing a defective staged version does not provide a sound guarantee about the committed code.

Use an existing staged-content verification mechanism where practical. Alternatively, prevent ambiguous partially staged verification-surface changes or explicitly document and enforce another sound policy.

Do not silently introduce a complex custom Git orchestration framework.

### Performance

The previous iteration reports approximately:

- 25 seconds warm verification.
- 45 seconds cold verification.
- 62 seconds including the warm server build and full trace gate.

Keep local feedback reasonably fast.

Aim for a pre-commit verification path around 60 seconds where practical.

Do not sacrifice verification soundness to achieve a timing target.

Use caching and targeted scenarios only where cache invalidation and dependency coverage are demonstrably correct.

A verification result must not be reused after relevant implementation, model, binding, workload or toolchain changes.

The requirement for all Nuke `Test*` targets to pass is a final acceptance requirement. It does not imply that the complete test suite must execute on every intermediate commit.

Preserve fast incremental development feedback while ensuring comprehensive verification of the final repository state.

### Enforcement limitations

Git hooks are not a security boundary against an agent with unrestricted filesystem and command execution access.

Do not claim otherwise.

Document what the local enforcement mechanisms guarantee under their stated operating assumptions.

Do not introduce a new permissions or autonomy management system during this task.

## Phase 9 — Complete repository verification

This phase is mandatory before declaring the task complete.

Rediscover all Nuke `Test*` targets from the final repository state.

Compare the final inventory against the baseline inventory.

Investigate any missing or changed targets to ensure verification coverage has not been accidentally reduced.

Execute every discovered `Test*` target, using existing aggregate targets where appropriate.

For each target, record:

- Target name.
- Invocation command.
- Exit code.
- Execution status.
- Test counts, where applicable.
- Failed and skipped test counts, where applicable.
- Execution time.
- Evidence location.
- Any remaining prerequisite or blocker.

Do not count a target as passing unless it genuinely executed successfully under its intended verification configuration.

For expected-failure scenarios and negative controls, passing means that the verification harness successfully detects and validates the expected failure.

Investigate and resolve unexpected failures.

Where corrections are made after the final verification run has begun, ensure all affected targets are rerun.

Perform the final comprehensive verification against the intended final repository state, with no temporary implementation mutations or uncommitted fixes that would make the verified state differ from the committed implementation.

All Nuke `Test*` targets must pass.

No pre-existing failure exemption is permitted.

If genuine human approval or an authorised environmental prerequisite is still outstanding, report the task as blocked or incomplete rather than weakening the acceptance criteria.

## Execution strategy

Work incrementally and produce useful results early.

The preferred order is:

1. Discover every Nuke `Test*` target and reproduce the complete baseline.
2. Remove formal verification-specific CI dependencies.
3. Establish the functional-test migration failure mechanism.
4. Restore failing existing test targets wherever unambiguous corrections are possible.
5. Review the transaction model and its existing correspondence.
6. Correct handler outcome observations.
7. Establish actual rollback conformance.
8. Demonstrate rejection of a real commit-on-failure implementation mutation.
9. Correct audit persistence observations.
10. Establish audit failure-path conformance.
11. Expand other failure-path coverage.
12. Resolve unambiguous framework defects.
13. Activate correspondence review obligations.
14. Harden local enforcement.
15. Execute all Nuke `Test*` targets against the final repository state.
16. Resolve any remaining failures and repeat affected verification.

This order is guidance, not a requirement to block independent progress.

Prefer completing a trustworthy vertical slice over making partial changes across every phase.

The first substantial formal verification milestone should demonstrate:

- A successful command conforms.
- An unsuccessful command conforms.
- Actual commit and rollback outcomes are correctly observed.
- A real implementation mutation that commits on failure is rejected.
- The original implementation is restored and passes again.

Commit coherent milestones separately.

Avoid unrelated refactoring.

## Acceptance criteria

### Mandatory repository-wide acceptance gate

The task is not complete until:

- Every Nuke `Test*` target has been discovered.
- Every Nuke `Test*` target has been executed, directly or through a verified aggregate.
- Every Nuke `Test*` target passes.
- No test failures are waived merely because they predate this work.
- No tests or targets have been disabled to achieve a passing result.
- No unjustified test skips or exclusions have been introduced.
- The final verification results correspond to the final intended repository state.
- All required human correspondence reviews have genuinely been approved.
- No temporary implementation mutations remain.

An outstanding blocker must be reported as an outstanding blocker, not as successful acceptance.

### Verification soundness

- Handler success and failure are genuinely distinguished.
- Transaction attempts are not confused with logical requests.
- Commit faults are not falsely classified as known rollback outcomes.
- Audit persistence is not falsely inferred from commit confirmation.
- Critical hidden-step assumptions are reviewed.
- Unsound or unsupported bindings are corrected or explicitly withdrawn.

### Implementation coverage

- Actual successful and unsuccessful command execution.
- Actual transaction commit and rollback.
- Query transaction bypass.
- Meaningful exception and cancellation scenarios.
- Actual audit outcome persistence.
- Meaningful audit failure scenarios.

### Verifier effectiveness

- Existing model-level negative controls remain meaningful.
- Real C# implementation mutations are exercised.
- Mutation rejection is attributed to the mechanism that actually detected the defect.
- Escaped mutations are reported.
- No temporary defective production code remains.

### Framework correctness

- Confirmed unambiguous defects are corrected with regression evidence.
- Ambiguous contracts are explicitly surfaced for human decisions.
- The functional-test baseline is restored.
- All other failing existing test targets are restored.
- Existing verification claims are corrected where necessary.

### Local enforcement

- `TestTlaPlus` passes.
- `TestTlaPlusAcceptance` passes following genuine required human reviews.
- Relevant implementation changes trigger pre-commit verification.
- Evidence caching does not permit stale verification results.
- Human review cannot be silently fabricated or bypassed through normal verification workflows.
- No CI or repository publishing dependency remains for formal verification.

Do not claim that an acceptance criterion has been achieved when tooling limitations or unresolved architectural decisions prevent it.

## Final report

Update the existing formal verification documentation and report.

Provide a concise summary covering:

### 1. Baseline and final state

Report actual test and verification results before and after this iteration.

Include a complete Nuke test target inventory:

| Target | Baseline | Final result | Duration | Evidence / blocker |
|---|---|---|---|---|

Include every discovered `Test*` target.

Report:

- Total number of test targets discovered.
- Number successfully executed.
- Number passing.
- Number failing.
- Number blocked or not executed.
- Individual test counts where available.

Explicitly state whether the mandatory repository-wide acceptance gate has been satisfied.

Do not use a general statement such as "all relevant tests pass" as a substitute for the complete target inventory.

### 2. Verification soundness

Identify corrected bindings, withdrawn claims and remaining observation limitations.

### 3. Invariant and conformance inventory

For each substantive property, distinguish:

- Abstract model checked.
- Model-level negative control demonstrated.
- Implementation directly observed.
- Implementation partially observed.
- Real implementation mutation detected.
- Verified by ordinary tests or static analysis.
- Assumed.
- Failed.
- Not yet verified.

### 4. Mutation results

For every real implementation mutation, record:

- The actual defect introduced.
- The scenario exercised.
- The expected rejection.
- The actual rejection or escape.
- The mechanism responsible.
- Reproduction instructions.

### 5. Framework defects

Identify:

- Confirmed defects corrected.
- Confirmed defects remaining.
- Test defects corrected.
- Previously reported findings that were not substantiated.
- Architectural decisions requiring human approval.

### 6. Human review queue

Provide actionable review obligations with the necessary supporting evidence.

Clearly distinguish pending reviews from approved reviews.

### 7. Local enforcement

Report what triggers verification, what each Nuke target guarantees, cache invalidation behaviour and known enforcement limitations.

Confirm that the verification workflow is entirely local.

### 8. Performance and reproduction

Provide measured execution times and exact reproduction commands.

Include the canonical local command or sequence of commands for executing every Nuke `Test*` target.

### 9. Commits

List the commits and their purposes.

Identify the final verified commit and confirm that the test evidence corresponds to that repository state.

## Guiding objective

The ultimate deliverable is not a larger collection of formal specifications or a greener verification dashboard.

It is a trustworthy chain of assurance:

Intended contract → meaningful formal model → sound implementation correspondence → demonstrated detection of defective implementations → human-approved correspondence → continuous local enforcement.

Prioritise establishing that chain for the existing transaction, request pipeline and audit protocols before expanding formal verification elsewhere in the application.

Where that chain remains incomplete, make the missing link explicit.

Formal verification must strengthen the existing software engineering verification infrastructure. It must not compensate for or obscure failures elsewhere in the repository.

**The required final state is a trustworthy formal verification implementation and a completely passing Nuke `Test*` suite.**
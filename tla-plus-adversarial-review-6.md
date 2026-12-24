# Result<T> framework — targeted semantic correctness closure

## 1. Objective

Complete the remaining substantive correctness work on the `Result<T>` framework and its surrounding MediatR pipeline, transaction management, exception classification and audit infrastructure.

Five rounds of formal verification and production correctness improvements have already been completed. The latest reported implementation has 409 passing server tests, passing development formal verification and substantial regression protection.

However, subsequent independent reviews exposed several remaining correctness gaps, unsupported guarantees and invalid reasoning in previous agents' assessments.

Your responsibility is to investigate these specific findings, correct confirmed implementation defects, establish durable regression protection and accurately represent any remaining limitations.

**This is a targeted production correctness task, not another open-ended verification infrastructure project.**

Production framework changes within the scope below are explicitly authorized.

## 2. Working environment

Repository:

`/run/media/me/big_monster/source/realworld-vibe-coded`

Expected branch:

`tla-plus-integration`

Round-5 implementation commit:

`a9f66385`

Verify the actual working tree and branch before beginning. Preserve unrelated changes.

Load our existing house skills and doctrine:

- `formal-verification-engineering`
- `harness-engineering`
- Factory doctrine

The factory doctrine's canonical document is:

`~/.config/opencode/doctrine/FACTORY.md`

Discover the installed skill locations through the harness's normal mechanisms.

### Relevant documentation and verification artifacts

Relative to the repository root:

- `Docs/System/FormalVerification/verification-report.md`
- `Docs/System/FormalVerification/formal-verification.md`
- `Docs/System/FormalVerification/spec-review-notes.md`
- `Docs/System/FormalVerification/correspondence-review-material.md`
- `formal/verification/obligations.json`
- `formal/verification/requirements.json`
- `formal/verification/reviews/`
- `formal/tlalink.project.json`
- `formal/scope.json`
- `formal/TransactionProtocol.tla`
- `formal/RequestPipeline.tla`
- `formal/TransactionAudit.tla`
- `formal/ResultVocab.tla`
- `formal/TransactionTrace.cs`
- `evidence/tlaplus-dev/`

The latest implementation history is primarily in sections 19 and 20 of the verification report.

Earlier sections contain historical descriptions that may have been superseded. Do not mistake historical limitations or behaviour for the current implementation.

### Relevant production code

- `App/Server/src/Server.SharedKernel/Result/`
- `App/Server/src/Server.SharedKernel/MediatR/`
- `App/Server/src/Server.SharedKernel/MediatR/TransactionBehavior.cs`
- `App/Server/src/Server.SharedKernel/MediatR/ExceptionHandlingBehavior.cs`
- `App/Server/src/Server.SharedKernel/MediatR/LoggingBehavior.cs`
- `App/Server/src/Server.Infrastructure/Data/UnitOfWork.cs`
- `App/Server/src/Server.Infrastructure/Data/AuditConfiguration.cs`
- `App/Server/src/Server.Web/Infrastructure/GlobalExceptionHandler.cs`
- `App/Server/src/Server.Web/Configurations/MediatrConfigs.cs`

Locate `CancellationProvenanceClassifier`, `ResultExtensions`, `IUnitOfWork` and related implementations through source search.

Verify paths against the current tree rather than assuming every historical path remains accurate.

### Existing testing infrastructure

- `App/Server/tests/Server.UnitTests/`
- `App/Server/tests/Server.IntegrationTests/`
- `App/Server/tests/Server.FunctionalTests/`
- `App/Server/tests/Server.FunctionalTests/FunctionalTestDatabase.cs`
- `App/Server/tests/Server.FunctionalTests/FunctionalTestDatabaseTests.cs`
- `App/Server/tests/Server.FunctionalTests/FrameworkTest/`
- `App/Server/tests/Server.FunctionalTests/ApiFixture.cs`
- `App/Server/src/Server.Web.DevOnly/`

Locate existing:

- `UnitOfWorkTests`
- `TransactionBehaviorTests`
- `CancellationProvenanceTests`
- `ExceptionHandlingBehaviorTests`
- `GlobalExceptionHandlerTests`
- `ResultContractTests`
- `ObligationsLedgerTests`
- `FrameworkVerificationTests`

Reuse the existing DevOnly `test-framework` endpoints to exercise real framework behaviour through the actual application pipeline.

### Formal verification tooling

Reuse the established `tlalink-container:local` image and Nuke integration.

The local reference project is:

`/run/media/me/big_monster/source/resource-aware-execution`

Relevant Nuke implementation:

- `Task/Runner/Nuke/Build.TlaPlus.cs`
- `Task/Runner/Nuke/TlaPlusVerification.cs`

Do not create another verification architecture or modify reference repositories unnecessarily.

## 3. Mandatory reasoning discipline

Previous reviews repeatedly made the following mistakes:

- Treating necessary conditions as sufficient conditions.
- Generalizing from one observed execution to every possible execution.
- Introducing environmental assumptions that effectively assume the correctness property being investigated.
- Treating different execution histories as equivalent without establishing equivalence.
- Treating verification of a mechanism as verification of its intended guarantee.
- Treating a documented implementation policy as proof that the policy is semantically correct.
- Dismissing a demonstrated counterexample as an accepted trade-off without operator authorization.
- Treating existing passing tests or obligation statuses as authoritative conclusions.

Do not repeat these mistakes.

For each finding, distinguish:

1. The intended correctness property.
2. The actual enforcement mechanism.
3. Independently justified assumptions.
4. Concrete counterexamples.
5. What the existing evidence actually establishes.
6. The required production correction or appropriately narrowed guarantee.

A counterexample invalidates an unconditional guarantee. Calling it a trade-off does not make the guarantee true.

A test demonstrating one execution establishes behaviour in that execution. It does not establish universal behaviour across untested execution histories.

Where practical, systematically enumerate relevant conditions using ordinary parameterized tests, truth tables, property-based tests or existing formal specifications.

Prefer deterministic checks over subjective judgments.

## 4. Priority 1 — destructive database reset ownership

### Existing defect

The current database reset authorization reportedly requires:

- An authorized database name such as `Conduit` or `ConduitReset*`.
- A loopback SQL Server address.

Previous agents concluded that the combination establishes test-resource ownership.

It does not.

Consider:

- The test-owned SQL Server listens on `localhost:14330`.
- An unrelated SQL Server listens on `localhost:1433`.
- The unrelated server contains a database named `Conduit`.

The current predicate can authorize destruction of the unrelated database.

A previous agent explicitly identified that arbitrary loopback ports pass the predicate, but dismissed this by assuming machine locality establishes ownership.

That assumption is invalid.

### Required work

Investigate how the functional-test infrastructure provisions, identifies and connects to its SQL Server instance.

Establish a fail-closed authorization boundary based on actual test-resource ownership, not merely connection-string naming or locality.

Prefer reusing existing container provisioning, resource handles, isolated credentials and explicit test-resource identity.

Consider whether destructive authorization can be tied to the specific provisioned test instance and databases actually created or designated by the test infrastructure.

An expected host and port alone are not necessarily proof of instance identity.

Verify the identity of the resource that will actually receive the destructive operation.

If ownership cannot be established, refuse the operation.

### Required executable protection

Demonstrate that:

- The intended test-owned resource is accepted.
- An authorized database name on an unauthorized remote server is rejected.
- An authorized database name on an unrelated loopback server is rejected.
- Missing, stale or mismatched ownership information is rejected.
- Legitimate reset operations continue working.

Use disposable test resources or non-destructive authorization probes for negative controls.

**Never execute destructive experiments against unrelated, shared or production databases.**

A previous investigation also discovered that `tcp:localhost,1433` is rejected because of connection-string parsing.

That is secondary. Do not broaden the existing authorization predicate merely to accept additional connection-string syntax before establishing actual ownership.

Reopen `destructive-reset-ownership` until its stated safety guarantee is genuinely established.

## 5. Priority 2 — ambiguous commit and uncertain rollback outcomes

### Existing reasoning defect

Previous agents claimed that two SQL Server probes established the correctness of ambiguous commit handling:

- Rollback after an acknowledged successful commit throws.
- A cancelled commit in one observed execution leaves the transaction open and permits rollback.

These observations do not establish the behaviour of a transaction that committed on the database server but whose commit acknowledgement was lost.

The existing commit-failure workload closes the connection before commit. That is also not equivalent to losing the acknowledgement after the server has committed.

### Required semantic distinctions

Keep these execution histories distinct:

1. Commit confirmed.
2. Commit definitely not performed.
3. Commit attempted, acknowledgement lost.
4. Rollback confirmed.
5. Rollback attempted but failed.
6. Transaction outcome unknown.
7. Audit persistence failed independently of the database outcome.

Distinguish actual database state from what the application can establish about that state.

A thrown `CommitAsync` exception does not universally imply that the database did not commit.

A failed rollback does not establish absence of durable effects.

An unsuccessful application Result does not necessarily establish that no database mutation survived.

### Required work

Inspect `UnitOfWork`, the transaction protocol model, the audit model, response mapping and existing trace workloads.

Determine whether the implementation can:

- Falsely classify an uncertain commit as rolled back.
- Return an ordinary unsuccessful Result whose outward semantics imply that no mutation occurred, when that fact is not established.
- Lose or obscure the distinction between the original failure and an uncertain transaction outcome.
- Encourage unsafe retries through misleading status classification.

Correct confirmed defects.

Where commit has been attempted and its outcome cannot be established, preserve uncertainty rather than manufacturing a definite classification.

Do not infer a confirmed rollback merely from a cleanup operation unless its semantics actually establish the original transaction's outcome.

Preserve original failure information alongside transaction-outcome information.

Do not casually introduce a new public Result status if a smaller, semantically sound mechanism is available. Assess existing contracts and consumers.

### Verification

Use separate scenarios for the distinct execution histories.

Where feasible, establish the ambiguous-commit scenario through controlled fault injection with independent database-state observation.

If genuine acknowledgement-loss reproduction is impractical, use a narrowly scoped fault-injection abstraction to verify the framework's reaction to the observable failure, and explicitly distinguish that evidence from real SQL Server acknowledgement-loss behaviour.

Do not claim that a simulated scenario proves database-provider behaviour.

Update the existing TLA+ models and correspondence workloads where necessary to reflect the corrected intended semantics.

Keep automatic retries disabled. Do not introduce idempotency infrastructure or an outbox as part of this task.

## 6. Priority 3 — cancellation classification and provenance

### Existing defect

Round 5 introduced a shared `CancellationProvenanceClassifier`.

The reported policy still maps both:

- `ClientRequest`
- `Unattributed`

to HTTP 499.

A tokenless exception such as:

```csharp
throw new OperationCanceledException();
```

with a live, non-cancelled HTTP request is not evidence that the client disconnected.

The existing DevOnly cancellation scenario reportedly pins precisely this questionable behaviour.

There is also a temporal dominance rule: an internal deadline can cause the original exception, then the client disconnects during error propagation, and the classifier attributes the failure to the client.

Client disconnection, original failure causality and response-delivery feasibility are different properties.

### Required work

Inspect:

- `CancellationProvenanceClassifier`
- `ExceptionHandlingBehavior`
- `GlobalExceptionHandler`
- `TransactionBehavior`
- Result status and HTTP mapping
- Relevant logging and audit consumers

Define accurate semantics for:

- Confirmed request cancellation.
- Attributed internal cancellation.
- Unattributed cancellation.
- Tokenless `OperationCanceledException`.
- Exceptions carrying a token that has not fired.
- Multiple cancellation sources.
- Client disconnection occurring after an internal failure.
- Cleanup deadline expiration.

Do not assume the token stored in an exception necessarily identifies the causal cancellation source.

Do not assume shared classifier logic establishes that the pipeline and HTTP boundary always receive identical tokens.

Distinguish observed cancellation facts from inferred causal provenance.

HTTP 499 must not be used to assert client disconnection when there is no evidence of request cancellation.

Where provenance cannot be established, preserve that uncertainty.

Ensure the MediatR and global exception paths apply consistent semantics.

Review `SqlException` command-timeout classification as part of this work. Correct confirmed inconsistencies where justified by existing timeout contracts, without broadly reclassifying unrelated database exceptions.

### Verification

Extend the existing classifier truth-table tests to cover the intended semantic contract, not merely reproduce the current implementation's ordered rules.

Add or correct DevOnly scenarios demonstrating the distinction between actual request cancellation and application-originated or unattributed cancellation.

Do not retain a characterization test of incorrect behaviour simply because it previously passed.

Check raw HTTP status, Result classification, audit information and relevant telemetry where applicable.

## 7. Priority 4 — cleanup completion and secondary failures

### Existing overclaim

The previous agent claimed that a 30-second cancellation token guarantees that cleanup completes or returns an uncertain outcome instead of hanging.

A cancellation token is cooperative.

These are different claims:

- Cancellation is requested after 30 seconds.
- The operation observes cancellation.
- The operation terminates.
- Transaction disposal terminates.
- Audit persistence terminates.
- The entire request lifecycle terminates.

Audit.NET's disposal-time persistence is already known to be token-unbounded under the current dependency implementation.

### Required work

Inspect the full transaction and audit lifecycle, including:

- Transaction creation.
- Audit scope creation.
- Rollback.
- Transaction disposal.
- Audit scope disposal.
- Audit persistence.
- Logging of secondary failures.

Investigate whether a secondary failure, including a failure while recording another failure, can still replace the original exception or outcome.

Specifically examine the currently untested `AuditScope.CreateAsync` failure path.

Preserve the genuine round-4/5 improvements:

- Independent cleanup cancellation.
- Cleanup deadline measured from cleanup start.
- Original exception preservation.
- Confirmed transaction outcomes not replaced by audit persistence exceptions.

Determine what timeout guarantees the actual database provider and audit provider establish.

Where an appropriate provider-level timeout policy is available, prefer it over inventing custom asynchronous timeout machinery.

Do not use `Task.WhenAny`, abandoned tasks or fire-and-forget cleanup to manufacture apparent bounded completion while resource operations continue running.

If a hard completion bound cannot be established economically, accurately narrow the guarantee to cooperative cancellation and record the residual availability risk.

Audit persistence failure may legitimately produce a missing audit record under the current architecture. Do not describe containment of that failure as proof of audit completeness.

Add focused regression tests for confirmed lifecycle defects.

## 8. Priority 5 — Result<T> construction and failure propagation

### Existing overclaim

Round 5 restricted setters and added exhaustive status tests.

Previous agents concluded that contradictory states are unrepresentable from outside the type.

However, they also identified protected and internal constructors and justified their safety partly by observing that no subclasses currently exist.

Absence of a current problematic subclass does not establish that problematic subclass construction is impossible.

### Required work

Inspect the actual generic and non-generic Result implementations.

Review:

- Public, protected and internal constructors.
- Inheritance and subclass construction.
- Factory methods.
- Implicit conversions.
- Null and default values.
- Status/value/error combinations.
- Existing serialization contracts and consumers.

Determine precisely which contradictory states are representable through ordinary supported C# usage.

Use small executable construction probes where useful.

Correct confirmed construction defects through the type system or factory boundaries, preserving legitimate existing usage.

Do not expand the contract to unsupported reflection or serialization scenarios merely to manufacture defects.

### Failure-to-default conversion

The existing implicit conversion from unsuccessful `Result<T>` to `T` returns `default`.

This may silently erase failure information.

Investigate actual call sites and establish whether the convention currently permits incorrect framework or application behaviour.

Do not automatically remove a widely used conversion or introduce breaking changes without understanding compatibility implications.

If a small safe correction exists, implement it with regression protection.

Otherwise, accurately document the hazardous convention and distinguish it from a correctness guarantee.

Preserve the exhaustive Result status and HTTP mapping tests.

## 9. Priority 6 — Audit.NET test isolation

The round-5 mutation experiments reported that a deliberately throwing Audit.NET global configuration contaminated subsequent tests.

This is a confirmed test-hygiene concern, not merely a hypothetical defect.

Existing verification may be order-dependent or produce misleading mutation results because the global configuration is shared.

Investigate the current test fixtures and Audit.NET configuration lifecycle.

Ensure tests introducing fault-injection configuration cannot contaminate unrelated tests.

Prefer established fixture, collection, configuration-restoration or isolation mechanisms.

Add a focused regression check demonstrating that an injected failure does not persist into subsequent independent scenarios.

Verify that mutation failures are attributable to the intended mutant rather than incidental cross-test contamination.

Do not simply disable all parallel test execution unless narrower isolation is impractical and the decision is justified.

## 10. Out-of-scope expansion

Do not undertake a general rewrite of the framework.

The following remain known limitations or conditional hazards:

- Query read-only enforcement.
- Domain-event dispatch before commit.
- Automatic retry safety and per-attempt audit identity.
- Comprehensive cross-request concurrency verification.
- Distributed exactly-once execution.
- Guaranteed audit delivery under arbitrary storage failure.

Keep these accurately represented in the obligation inventory.

Do not introduce a new analyzer, outbox, retry framework or formal specification suite merely to address every theoretical limitation.

A small correction directly necessary for one of the in-scope findings is acceptable.

Do not merge or rebase the branch as part of this task. Branch integration and human correspondence acceptance are separate operator decisions.

## 11. Subagent usage

You may use up to two subagents for research assistance, verification and adversarial review.

Use them selectively.

Recommended separation of responsibilities:

### Subagent 1 — semantic correctness research

Assign narrowly scoped questions concerning database-provider semantics, cancellation provenance, resource identity or another uncertain contract.

Require source-level evidence and explicit distinctions between established behaviour and assumptions.

Do not ask it to confirm your intended conclusion.

### Subagent 2 — independent verification and adversarial review

Assign the corrected implementation and its executable evidence.

Require it to search specifically for counterexamples that would pass the proposed verification mechanisms.

It should independently challenge:

- Whether the regression tests establish the claimed guarantee.
- Whether necessary assumptions are justified.
- Whether negative controls fail for the intended reason.
- Whether any obligation has been prematurely marked corrected.
- Whether a confirmed counterexample has been dismissed without authorization.

Where practical, do not provide this reviewer with your own verdict before it conducts its review.

Subagent agreement is not evidence of correctness.

Do not allow agents to run conflicting destructive tests, mutate shared global configuration or modify the same working tree concurrently.

You remain responsible for reconciling their findings and verifying the final implementation.

## 12. Defect-resolution workflow

Work incrementally, beginning with destructive database ownership.

For each confirmed defect:

1. Establish the intended correctness property.
2. Reproduce the violation or establish a concrete source-level counterexample.
3. Introduce an executable regression check that fails against the defective implementation.
4. Correct the production implementation or test infrastructure.
5. Demonstrate that the regression check passes.
6. Where practical, temporarily reintroduce the defect and demonstrate rejection for the intended reason.
7. Restore the correct implementation and integrate the regression check into existing verification targets.
8. Update the relevant correctness obligation.

Do not run the complete test surface after every small edit. Use focused checks during development and the complete sweep at final acceptance.

Prioritize time to first useful result.

If an obligation cannot be fully established, do not conceal the limitation.

Distinguish:

- Corrected and executably enforced.
- Partially corrected.
- Confirmed unresolved.
- Conditional on independently established assumptions.
- Deferred with actual operator authorization.

Do not substitute a model-level defect knob for an implementation-level regression test where the defect exists in production code.

## 13. Verification and evidence integrity

Preserve all established verification guarantees.

Use existing Nuke targets, formal models, TlaLink correspondence, unit tests, integration tests and DevOnly functional tests.

When modifying formal specifications:

- Verify that new actions actually participate in the transition relation.
- Establish reachability under applicable configurations.
- Check for vacuous temporal properties.
- Preserve positive and negative configuration discrimination.
- Refresh affected configuration hashes.
- Preserve pinned diagnostic expectations unless the intended correctness contract legitimately changes.

Do not modify production behaviour merely to accommodate an incomplete formal model.

Keep executable evidence attributable to the actual tested implementation.

Previous investigations established that ordinary builds can erase E2E and Postman artifacts. Preserve relevant machine-generated test receipts outside automatically cleaned output directories using existing evidence conventions.

Record implementation identity and verification commands alongside the evidence.

A report containing test counts is not a substitute for the underlying executable evidence.

Avoid creating a new evidence-management framework.

Finalize fingerprinted review material before refreshing pending correspondence-review markers.

Do not record accepted human correspondence reviews on behalf of the operator.

## 14. Acceptance criteria

- All in-scope findings have been investigated against actual source.
- Confirmed actionable defects have been corrected and protected by durable executable regression tests.
- Destructive database authorization establishes actual test-resource ownership rather than locality alone.
- Ambiguous transaction outcomes are not falsely classified as known outcomes.
- Cancellation provenance is not fabricated from exception type or insufficient observations.
- Cleanup completion guarantees accurately reflect actual provider semantics.
- Secondary failure handling preserves truthful primary outcome information.
- Result construction guarantees are accurately established and enforced.
- Audit.NET fault-injection tests do not contaminate subsequent tests.
- Existing DevOnly scenarios remain excluded from production.
- Formal models reflect intended corrected semantics.
- Existing negative controls continue rejecting their intended defects.
- The obligation inventory contains no corrected-and-enforced claims stronger than their actual evidence.
- Every discovered Nuke `Test*` target is executed against the final implementation and passes, except strict human correspondence acceptance while genuine operator approval remains pending.
- Preserve the test inventory and reconcile all per-assembly test counts.
- Do not weaken or bypass verification requirements.
- All verification remains local. Do not activate CI.
- Do not perform system-wide package upgrades.
- Do not disrupt unrelated inference engines or agent sessions.
- Commit changes in coherent increments.

## 15. Final report

Produce a concise current-state report rather than another lengthy cumulative historical narrative.

Use the following table:

| Finding | Intended property | Original counterexample | Pre-fix evidence | Correction | Post-fix evidence | Permanent enforcement | Final status |

Explicitly distinguish:

- Production defects corrected.
- Test infrastructure defects corrected.
- Unsupported guarantees narrowed.
- Previously suspected defects disproved by adequate evidence.
- Remaining confirmed defects.
- Remaining conditional hazards.
- Decisions requiring operator authorization.

Include:

- Final commit identifiers.
- Final per-assembly test counts.
- Every Nuke `Test*` target result.
- Machine-generated evidence locations.
- Current correspondence-review status.
- Any important limitations discovered by the independent reviewer.

For each established correctness claim, state its actual scope and assumptions.

Do not conclude that the framework is completely correct merely because the verification suite passes.

**The objective is to correct the remaining substantive defects, not to defend previous engineering conclusions or demonstrate that the initiative should be closed.**
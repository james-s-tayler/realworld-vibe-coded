# Formal verification-driven correction of the Result<T> framework

## Objective

Continue work in `realworld-vibe-coded` on the `tla-plus-integration` branch.

Use the existing formal verification infrastructure to improve the correctness of the actual production framework.

Previous iterations established model checking, implementation correspondence, negative controls and acceptance mechanisms. They also identified existing implementation defects that remain unresolved despite passing development verification.

Close the loop between formal verification, defect discovery, implementation correction and durable regression protection.

The deliverable is a more correct framework, not another round of verification infrastructure development.

## 1. Preparation

Load our existing house skills and doctrine:

- `formal-verification-engineering`
- `harness-engineering`
- Factory doctrine

Review:

- `Result<T>` and its associated contracts.
- MediatR pipeline behaviours and registration.
- `IUnitOfWork` and `UnitOfWork`.
- Exception handling and Result-to-response mapping.
- Audit.NET integration.
- Specifications and verification requirements under `formal/`.
- Reports under `Docs/System/FormalVerification/`.
- Existing unit, integration, functional and conformance tests.
- The existing `Server.Web.DevOnly` project and its functional tests.

Treat previous reports as evidence to investigate, not as unquestionable authorities.

## 2. Reuse DevOnly endpoints for framework verification

The repository already has an architectural mechanism specifically designed to test framework-level concerns through the real application pipeline, without introducing artificial scenarios into production application features.

Relevant locations:

- `App/Server/src/Server.Web.DevOnly/`
- `App/Server/src/Server.Web.DevOnly/Configuration/`
- `App/Server/src/Server.Web.DevOnly/Endpoints/`
- `App/Server/src/Server.Web.DevOnly/UseCases/`
- `App/Server/tests/Server.FunctionalTests/ErrorTest/ErrorHandlingTests.cs`
- `App/Server/tests/Server.FunctionalTests/ApiFixture.cs`
- `App/Server/analyzers/Server.Analyzers/FastEndpoints/DevOnlyGroupAnalyzer.cs`

Existing examples include `ThrowInUseCase`, `ThrowConcurrency`, `ThrowSqlTimeout`, nested exception scenarios and validation error scenarios.

Study and extend this established mechanism rather than inventing an additional functional testing architecture.

### Intended approach

Where appropriate, translate formal correctness properties and counterexamples into controlled DevOnly command/query scenarios that exercise:

- Actual HTTP endpoints.
- Production dependency injection and MediatR registration.
- Production pipeline behaviours.
- Production Result construction and propagation.
- Production transaction management.
- Production exception handling.
- Production audit infrastructure.
- Production Result-to-HTTP response mapping.

Keep artificial scenario-specific code in DevOnly or the test projects. Do not pollute production framework code with test-specific branches, simulated outcomes or unnecessary testing hooks.

Prefer functional tests through the real application for cross-cutting framework behaviour. Continue using unit tests, integration tests and TlaLink where they provide stronger or more economical verification.

### Candidate scenarios

Derive scenarios from the existing formal properties and discovered defects, including:

- Successful commands that persist database changes.
- Unsuccessful commands after flushing database changes.
- Handler exceptions after flushing database changes.
- Cancellation during handler execution.
- Cancellation before or during transaction cleanup.
- Transaction infrastructure failures.
- Preservation of original exceptions when cleanup also fails.
- Audit record persistence and truthful outcome classification.
- Result propagation and HTTP response consistency.
- Query transaction bypass and read-only assumptions.

Use independent observations of actual persisted database state, returned responses and audit records.

Do not infer successful rollback merely from a log message, an audit stamp or a failure response.

Use deterministic synchronization and controlled fault injection where appropriate, rather than timing-sensitive sleeps.

### Safety and isolation

- Follow the existing DevOnly architectural conventions and analyzers.
- Verify that DevOnly endpoints and test fault-injection mechanisms are unavailable in production.
- Restrict destructive or mutating scenarios to explicitly authorized, isolated test resources.
- Ensure scenarios are repeatable and do not contaminate one another.
- Verify that test configuration does not inadvertently replace the framework mechanism being tested.

Investigate whether existing DevOnly scenarios can also supply useful TlaLink conformance workloads with minimal adaptation. Do not force this integration if the existing trace workloads are more appropriate.

## 3. Establish the actual correctness gap

For each existing formal correctness property and reported implementation defect, determine:

- What behaviour is required?
- What does the current implementation actually do?
- Is the property established only at the model level, or enforced against the implementation?
- Does a violation cause an ordinary verification target to fail?
- Is the existing test checking intended behaviour or merely characterizing current behaviour?
- Is the issue a confirmed defect, latent hazard, unenforced assumption or unresolved architectural decision?

Create a concise, machine-readable inventory of these obligations using existing repository conventions and verification schemas wherever possible.

Each outstanding obligation should have a stable identifier, status, relevant specification property, implementation location, executable evidence where available, and resolution criteria.

Do not build a new obligation-management framework.

Make outstanding correctness gaps discoverable by future coding agents without requiring them to reconstruct the history from lengthy reports.

## 4. Correct confirmed implementation defects

Production framework changes are explicitly authorized in this iteration, subject to the following architectural directions.

### 4.1 Cancellation-safe transaction cleanup

Investigate and correct the use of an already-cancelled request token during transaction cleanup.

Establish that:

- Request cancellation does not prevent necessary transaction cleanup.
- Cleanup uses an appropriate independent, bounded cancellation policy.
- Cleanup failures do not silently obscure the original failure.
- The framework does not report success when transaction completion is uncertain.
- Resource ownership and cleanup obligations remain sound across success, failure, cancellation and exception paths.

Reproduce existing defects against the real implementation before correcting them.

### 4.2 Exception preservation and classification

Review the interaction between handler exceptions, transaction failures, cancellation and the exception-handling pipeline.

Ensure that:

- Original failure information is preserved when subsequent cleanup also fails.
- Expected cancellation is distinguished from internal application failure.
- Handler and infrastructure exceptions are classified consistently with their actual provenance.
- Result and HTTP response mappings remain truthful.
- Uncertain database outcomes are not converted into misleading success or failure claims.

Inspect existing application and API conventions before selecting cancellation response semantics.

### 4.3 Truthful audit outcomes

Correct exception-path audit behaviour.

The intended direction is to preserve truthful forensic evidence rather than discard useful records precisely when transaction outcomes are uncertain.

Establish that:

- Confirmed committed transactions are recorded as committed.
- Confirmed rolled-back transactions are recorded as rolled back.
- Unknown or ambiguous outcomes are explicitly distinguishable from either.
- Audit records do not falsely claim that operations succeeded or failed.
- Cleanup failures do not silently prevent recording relevant outcome information.
- Entity-level audit events can be interpreted in the context of their associated transaction attempts.

Distinguish database outcomes from the success or failure of audit persistence itself.

Verify actual persisted effects, not merely intentions to perform them.

### 4.4 Result<T> contract correctness

Review the actual `Result<T>` abstraction, not just the infrastructure consuming it.

Investigate its construction mechanisms, state representation, status classifications, value and error handling, propagation, conversions and response mappings.

Identify invalid or contradictory states that the abstraction permits.

Where appropriate, prefer making invalid states unrepresentable or mechanically rejected over relying on caller conventions.

Preserve compatibility with valid existing usage.

Determine which correctness properties should be verified formally and which are better enforced through the type system, static analysis or ordinary tests.

Use DevOnly endpoints and functional tests where the property concerns Result propagation across framework boundaries.

Do not introduce additional formal models merely for the sake of using TLA+.

### 4.5 Retry and ambiguous commit safety

Retain the existing single-attempt transaction semantics.

Do not enable automatic retries.

Ensure documentation, configuration and verification contracts agree.

Record explicit correctness preconditions for future retry support, particularly idempotency, ambiguous commit handling, attempt identity, duplicate-effect prevention and audit correlation.

Distinguish currently reproducible defects from hazards that become active only when retries are enabled.

### 4.6 Query and domain-event assumptions

Review assumptions that queries do not mutate state and irreversible external side effects do not occur before commit.

Determine whether these assumptions are mechanically enforced.

Where a small, appropriate enforcement mechanism is available, prefer it over documentation alone.

Do not introduce an outbox architecture or undertake a substantial application redesign.

Record remaining conditional obligations explicitly.

## 5. Mandatory defect-resolution methodology

For every confirmed implementation defect:

1. Identify the intended correctness property.
2. Reproduce the violation against the actual implementation.
3. Establish an executable regression check that fails against the defective implementation.
4. Correct the production implementation.
5. Demonstrate that the regression check now passes.
6. Where practical, temporarily reintroduce the defect and demonstrate rejection for the intended reason.
7. Permanently integrate the regression protection into the appropriate existing verification target.
8. Update the correctness obligation inventory and supporting evidence.

Prefer the strongest appropriate enforcement mechanism with the least unnecessary complexity:

- Type-system enforcement.
- Static analysis.
- Unit tests.
- Integration tests.
- DevOnly functional tests.
- TLA+ model checking.
- TlaLink implementation correspondence.
- Other existing deterministic verification mechanisms.

Not every defect requires TLA+ or TlaLink.

A model-level negative control alone does not establish that the actual implementation satisfies the corresponding property.

A defect is not resolved merely because it has been documented, modelled or detected in a hypothetical defective model.

## 6. Make verification drive future agent behaviour

Ensure existing verification infrastructure distinguishes:

- A correctly functioning verifier.
- A correct formal model.
- An implementation conforming to required behaviour.
- An unresolved implementation correctness violation.

Expected negative controls must remain distinct from unresolved defects in the actual implementation.

Characterization tests preserving known defective behaviour must not masquerade as correctness tests.

Once corrected behaviour is established, regression tests must enforce that behaviour rather than the previous defect.

Outstanding confirmed correctness violations must remain mechanically discoverable and prevent an unqualified claim of framework correctness.

Reuse existing `TestTlaPlus`, `TestTlaPlusAcceptance`, `TestServer` and related mechanisms.

DevOnly functional tests must participate in the normal existing test targets, rather than requiring a future agent to remember to run a separate bespoke procedure.

Avoid unnecessary additional Nuke targets or parallel acceptance systems.

If an obligation cannot be resolved in this iteration, explicitly record why, what remains necessary and whether operator authorization is required.

Do not silently defer actionable defects.

## 7. Existing verification integrity gaps

Address these existing gaps where practical, without allowing them to dominate the iteration:

- Mechanically require terminal observations needed by correspondence claims. Add a negative control demonstrating rejection when a required terminal event is absent.
- Restrict destructive database reset operations by actual test-resource ownership and isolation, not database names alone.
- Address the known container-wrapper bypass in the existing TlaLink human-authority guard. Do not misrepresent a harness hook as an authenticated security boundary.
- Reconcile the discrepancy in integration-test counts between previous verification runs.

Reuse existing infrastructure and prefer narrowly scoped corrections.

Do not record human approvals on behalf of the operator.

## 8. Independent review and knowledge internalization

Apply the `formal-verification-engineering` skill to review the corrected framework.

Independently investigate whether plausible incorrect implementations could still pass verification.

Do not limit your review to the defects explicitly listed here.

Internalize the following principle into the global skill if not already adequately represented:

**A discovered implementation defect is not resolved by documenting it, modelling it or demonstrating that a verifier detects a hypothetical version of it. Closure requires implementation correction and durable regression protection, or an explicit authorized deferral.**

Also internalize the value of translating formal counterexamples into executable scenarios exercising real production entry points, using established test-only extension mechanisms where available.

Record other genuinely reusable lessons using existing factory doctrine and harness-engineering mechanisms.

Keep skill improvements focused.

## 9. Acceptance criteria

- Confirmed implementation defects are corrected and protected by executable regression checks wherever reasonably possible.
- Production behaviour changes are justified by explicit correctness contracts.
- Existing formal specifications remain aligned with intended corrected behaviour.
- Existing negative controls continue rejecting their intended defects.
- DevOnly functional scenarios exercise the real production framework where appropriate.
- Implementation-level regressions are detected through suitable verification mechanisms.
- No invariant, assertion or acceptance criterion is weakened merely to achieve passing results.
- Every discovered Nuke `Test*` target is executed and passing, except strict human acceptance where genuine operator approval remains outstanding.
- Preserve the test inventory and reconcile changes in test counts.
- All verification runs remain local. Do not activate CI.
- Do not perform system-wide package upgrades.
- Do not disrupt unrelated inference engines or agent sessions.
- Commit changes in coherent increments.

## 10. Final report

Provide a concise, decision-oriented report with the following columns:

| Correctness obligation | Original implementation behaviour | Pre-fix executable failure | Implementation correction | Post-fix verification | Permanent enforcement mechanism | Final status |

Explicitly distinguish:

- Production defects corrected.
- Test or infrastructure defects corrected.
- Newly discovered defects.
- Outstanding implementation defects.
- Conditional future hazards.
- Unverified assumptions.
- Outstanding operator decisions.

Include the final Nuke test inventory, newly introduced DevOnly scenarios and evidence locations.

Answer directly:

1. Is the production framework now more correct than before?
2. Which concrete behaviours have improved?
3. What executable evidence establishes those improvements?
4. Which formal correctness properties are now enforced through real application execution?
5. What prevents future coding agents from reintroducing those defects?
6. Which correctness obligations remain unenforced?

Prioritize time to first useful result. Begin by reproducing and correcting a concrete production defect using the existing testing architecture.

**The objective is not to accumulate more formal verification infrastructure. The objective is to use formal verification to make the actual software more correct.**
# Result<T> framework — focused correctness closure

## Objective

Continue work in `realworld-vibe-coded` on the `tla-plus-integration` branch.

Round 4 successfully translated formal verification findings into production framework corrections, executable regression tests and DevOnly functional scenarios.

This iteration should close the remaining substantive correctness gaps without initiating another broad verification infrastructure project.

Load our existing:

- `formal-verification-engineering` skill.
- `harness-engineering` skill.
- Factory doctrine.

Review the round-4 report, correctness obligation inventory, actual implementation and executable evidence.

Production framework corrections are authorized within the scope below.

## 1. Correct cancellation provenance

Round 4 introduced `ResultStatus.Canceled` and HTTP 499 for `OperationCanceledException`, including exceptions reaching `GlobalExceptionHandler`.

However, exception type alone does not establish that the client cancelled its request.

Investigate and distinguish:

- Client-request cancellation.
- Server-side operation deadlines.
- Database or infrastructure cancellation.
- Internal transaction cleanup deadlines.
- Application-originated cancellation.

Establish the intended classification and propagation semantics before making changes.

Do not classify every `OperationCanceledException` as a client disconnect merely because of its exception type.

Preserve the distinction between cancellation provenance, transaction outcome and application failure.

Ensure classification is consistent across the MediatR pipeline and global exception handler.

Use focused unit tests and DevOnly functional scenarios to demonstrate the different cancellation classes where practical.

## 2. Correct pre-cancelled transaction entry

Round 4 decoupled transaction creation from the request cancellation token, partly because the formal model did not contain a cancelled-before-begin state.

This is potentially an inversion of the intended relationship between specification and implementation.

**The model must represent correct framework behaviour. Production behaviour must not be changed merely to accommodate a limitation of the model.**

Distinguish:

- Cancellation before a transaction has been acquired.
- Cancellation during transaction creation.
- Cancellation after transaction ownership has been established.
- Cancellation during rollback or cleanup.
- Cancellation during or after a potentially ambiguous commit.

An already-cancelled request should not unnecessarily acquire a new transaction or execute a handler.

Once transaction ownership has been established, cancellation must not abandon the resulting cleanup obligations.

Establish the intended semantics, update the existing formal model where necessary, and implement and test the corresponding production behaviour.

Do not simply revert the independent cleanup token introduced in round 4.

## 3. Complete exception preservation and audit cleanup analysis

Round 4 established independent bounded rollback and preservation of the original exception when rollback fails.

However, Audit.NET's disposal-time persistence is not bounded by the token supplied during audit scope creation.

Investigate the complete resource lifecycle, including:

- Transaction creation.
- Handler execution.
- Commit.
- Rollback.
- Transaction disposal.
- Audit scope disposal.
- Audit persistence.

Determine whether exceptions from transaction disposal or audit persistence can still mask an earlier failure.

Also investigate whether an audit persistence failure following a confirmed database commit can cause the caller to receive a misleading failure outcome.

Distinguish:

- Database transaction outcome.
- Application operation outcome.
- Audit persistence outcome.
- Cleanup outcome.

Do not conflate these outcomes or claim stronger guarantees than the implementation establishes.

Correct confirmed defects using the smallest appropriate changes. Preserve truthful forensic information and the original failure provenance.

Do not introduce unsafe timeout workarounds that merely abandon operations while they continue executing in the background.

Use existing test infrastructure and controlled fault injection. Where appropriate, exercise the real framework through DevOnly scenarios.

## 4. Complete the Result<T> contract review

The correctness obligation `result-contract-invalid-states` is marked corrected, but the report still identifies:

- Implicit conversion to `T` silently returning `default` for unsuccessful Results.
- Contradictory status/value combinations that remain constructor-reachable.
- Factory methods that enforce constraints not necessarily enforced by the abstraction itself.

The correction of the unawaited `Created` response is valuable, but it does not establish that these invalid-state concerns are resolved.

Review the complete `Result<T>` contract, including:

- Valid status/value combinations.
- Valid status/error combinations.
- Generic and non-generic conversions.
- Implicit conversions and failure propagation.
- Null and default values.
- Construction and mutation mechanisms.
- Success classification.
- Result-to-HTTP mapping.

Identify which states and operations are genuinely invalid, rather than simply unconventional.

Inspect existing call sites and compatibility requirements before changing public APIs.

Prefer making invalid states unrepresentable or mechanically rejected wherever practical.

Preserve legitimate existing usage. Do not silently introduce breaking semantic changes to widely used conversions.

Use exhaustive or parameterized tests where appropriate. Consider whether the finite Result status space permits systematic verification of its mapping and construction contracts.

Use DevOnly functional scenarios for properties involving actual pipeline and HTTP behaviour.

Only extend the formal specifications where doing so provides meaningful additional assurance.

Update the obligation inventory to accurately distinguish corrected properties from unresolved contract decisions.

## 5. Correct destructive database authorization

The obligation inventory currently states:

> The name predicate IS the ownership declaration.

This is incorrect.

A database name matching `Conduit` or `ConduitReset*` does not establish that the database belongs to the test infrastructure.

A misconfigured connection string could reference a database with an authorized name on an unauthorized server.

Reopen `destructive-reset-ownership`.

Establish an appropriate mechanical boundary based on actual test-resource identity, ownership and isolation.

Investigate existing test-owned database containers, connection configuration, credentials and resource provisioning mechanisms before introducing anything new.

Prefer existing isolated infrastructure and least-privilege credentials.

Add negative controls demonstrating that an authorized database name alone is insufficient to authorize deletion.

Do not execute destructive probes against real shared or production resources.

The obligation may only be marked corrected once its stated ownership and isolation guarantees are actually established.

## 6. Make obligation closure trustworthy

Review `formal/verification/obligations.json`.

It is useful as a machine-readable inventory, but machine readability does not establish correctness or enforcement.

The latest review identified obligations marked corrected whose stated resolution criteria were not fully satisfied.

Establish a lightweight mechanism, preferably using existing verification infrastructure, that distinguishes:

- Corrected and executably enforced.
- Partially corrected.
- Confirmed unresolved defects.
- Authorized deferrals.
- Conditional future hazards.
- Unenforced assumptions.
- Outstanding operator decisions.

Require corrected obligations to reference applicable executable evidence and clearly satisfied resolution criteria.

Where practical, mechanically validate that referenced verification artifacts exist and that required checks participate in existing verification targets.

Do not pretend that file existence alone establishes semantic correctness.

Ensure outstanding confirmed violations are visible in the acceptance process and cannot silently coexist with an unqualified claim of framework correctness.

Avoid building a new obligation-management framework, duplicating TlaLink or introducing unnecessary Nuke targets.

## 7. Preserve established progress

Retain and regression-test the improvements from previous rounds:

- Independent observation of handler outcomes.
- Semantic rejection of commit-on-failure mutations.
- Required terminal trace observations and terminal-position enforcement.
- Production-derived MediatR registration.
- Query-path correspondence.
- Actual audit persistence observations.
- DevOnly framework verification scenarios.
- Independent raw-SQL verification of database effects.
- Bounded transaction cleanup.
- Original exception preservation.
- Truthful transaction outcome records.
- The container-wrapper authority guard.
- Existing negative controls and acceptance requirements.

Keep automatic retries disabled.

Do not introduce an outbox architecture or substantially redesign the application.

Do not represent harness-level authority guards as authenticated OS security boundaries.

Do not record human approvals on behalf of the operator.

## 8. Defect closure methodology

For each confirmed defect:

1. Establish the intended correctness property.
2. Reproduce the violation against the actual implementation.
3. Create an executable regression test that fails for the intended reason.
4. Correct the implementation.
5. Demonstrate that the regression test passes.
6. Where practical, reintroduce the defect temporarily and demonstrate rejection.
7. Incorporate the regression protection into an existing verification target.
8. Update the correctness obligation and supporting evidence.

Use the strongest appropriate verification mechanism with the least unnecessary complexity.

Prefer DevOnly functional scenarios for cross-cutting framework behaviour, unit tests for precise fault injection, and formal verification for protocol and state-transition correctness.

A hypothetical model-level negative control is not a substitute for reproducing an actual implementation defect.

## 9. Knowledge internalization

Review whether the following lessons are adequately represented in the global `formal-verification-engineering` skill:

- **Specification precedence:** Correct intended semantics determine the model and implementation. Never distort production behaviour to accommodate an incomplete model.
- **Failure provenance:** Exception type alone may not establish the source or meaning of a failure.
- **Lifecycle completeness:** Correctness obligations extend through disposal and secondary failures, not merely the main execution path.
- **Outcome separation:** Database, application, audit and cleanup outcomes must not be conflated.
- **Resource identity:** Naming conventions are not proof of ownership or authorization.
- **Closure integrity:** An obligation cannot be marked corrected while its own resolution criteria remain unsatisfied.

Incorporate any missing lessons concisely using existing skill and doctrine conventions.

Where valuable, add a small behavioural evaluation demonstrating that an agent can independently recognize one of these failure classes in an unfamiliar setting.

Do not turn this into a separate skill-development project.

## 10. Acceptance criteria

- Confirmed in-scope production defects are corrected or explicitly surfaced with a concrete blocker.
- Every corrected production defect has durable executable regression protection.
- Formal specifications accurately represent intended framework semantics.
- Existing negative controls continue rejecting their intended violations.
- DevOnly scenarios remain excluded from production.
- The correctness obligation inventory accurately represents remaining gaps.
- Every discovered Nuke `Test*` target is executed against the final committed implementation and passes, except strict acceptance where genuine operator approval remains outstanding.
- Preserve the test inventory and reconcile all per-assembly test counts.
- Do not weaken or bypass verification requirements.
- All verification runs remain local; no CI activation.
- Do not perform system-wide package upgrades.
- Do not disrupt unrelated inference engines or agent sessions.
- Commit changes in coherent increments.

## 11. Final report

Produce a concise report focused on the framework's current correctness rather than appending another extensive historical narrative.

Include:

| Correctness obligation | Original defect | Pre-fix executable failure | Production correction | Permanent regression protection | Final status |

Also provide:

- Remaining unresolved implementation defects.
- Remaining limitations of the Result abstraction.
- Conditional hazards and unenforced assumptions.
- Outstanding operator decisions.
- Final per-assembly test counts and Nuke target results.
- Current correspondence approval status.
- Evidence locations.
- Any reusable engineering lessons incorporated into the global skill.

Explicitly answer:

1. What production behaviour is now more correct?
2. What executable evidence establishes this?
3. What prevents future agents from reintroducing the defects?
4. Which correctness claims remain unjustified?
5. Is the framework ready for human correspondence acceptance?

Prioritize time to first useful result. Start with a concrete semantic defect, reproduce it, correct it and establish regression protection before moving on.

**Do not initiate another open-ended verification infrastructure improvement cycle. The objective is to finish correcting the framework and establish durable, trustworthy enforcement of its intended behaviour.**
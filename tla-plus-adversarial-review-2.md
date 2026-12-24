# Core Framework Formal Verification — Correspondence Soundness and Final Acceptance

## Objective

Continue the existing TLA+/TlaLink integration in `realworld-vibe-coded`.

The previous iterations have established a useful formal verification infrastructure, three substantive protocol models, extensive model-level negative controls, preliminary implementation conformance, and correspondence review mechanisms.

The objective of this iteration is to close the remaining gaps in implementation correspondence and demonstrate that the verification infrastructure provides meaningful protection against defective implementations introduced by coding agents.

**Prioritise the trustworthiness of existing verification over increasing the number of specifications, invariants or verification scenarios.**

All Nuke `Test*` targets must be passing before this task can be considered complete.

## Working environment

Your current working directory should be:

`/run/media/me/big_monster/source/realworld-vibe-coded`

You should already be on the branch:

`tla-plus-integration`

Verify the working directory, branch and working tree before beginning.

Read the existing formal verification implementation, documentation, correspondence review material, specification review notes and verification reports.

Relevant locations include:

- `formal/`
- `formal/TransactionTrace.cs`
- `formal/TransactionProtocol.tla`
- `formal/RequestPipeline.tla`
- `formal/TransactionAudit.tla`
- `formal/ResultVocab.tla`
- `formal/scope.json`
- `formal/component-transaction.json`
- `formal/component-pipeline.json`
- `formal/component-audit.json`
- `formal/verification/`
- `Docs/System/FormalVerification/`
- `Task/Runner/Nuke/Build.TlaPlus.cs`
- `Task/Runner/Nuke/TlaPlusVerification.cs`
- `.husky/pre-commit`

The existing reference implementation remains:

`/run/media/me/big_monster/source/resource-aware-execution`

Reuse the existing local TlaLink container infrastructure, including the established image:

`tlalink-container:local`

Treat the installed tooling and actual repository contents as authoritative.

Do not reimplement infrastructure that already exists.

## Non-negotiable constraints

### Local-only execution

All development, verification, review and enforcement are local.

- Do not introduce CI dependencies.
- Do not publish repositories or container images.
- Do not upload verification evidence.
- Do not introduce external service dependencies.
- Preserve unrelated existing CI configuration.
- Do not reintroduce formal verification-specific CI configuration.

### Environment preservation

- Do not perform system-wide package upgrades.
- Do not upgrade GPU drivers, CUDA or ROCm.
- Do not stop or evict existing inference engines.
- Do not modify unrelated local repositories.
- Do not make invasive environment changes without explicit approval.

### Scope

Do not introduce:

- Additional substantive protocol models.
- New ontology infrastructure.
- A custom specification language.
- A bespoke tracing framework.
- Cross-request concurrency modelling.
- WarpSpec GPU acceleration.
- Unrelated framework abstractions or architectural redesigns.

The existing models are sufficiently small for TLC on CPU.

Prefer minimal, behaviour-preserving implementation changes and existing supported instrumentation mechanisms.

### Verification integrity

Do not weaken specifications, tests, review requirements or acceptance criteria to obtain passing results.

Never confuse:

- Model checking with implementation verification.
- Structural binding validation with behavioural conformance.
- Prefix conformance with complete lifecycle conformance.
- Handler completion with handler success.
- Commit acknowledgement failure with confirmed rollback.
- Audit metadata preparation with audit persistence.
- Agent-authored review decisions with human approval.
- An assumed property with an established implementation guarantee.

An explicitly documented verification limitation is preferable to a misleading claim of correctness.

## Phase 1 — Establish the current baseline

Inspect the current repository state and reconcile it with the latest correspondence review material.

The previous report establishes that:

- `HandlerSucceeds` was replaced with outcome-agnostic `HandlerCompleted`.
- Handler result branches remain hidden in the correspondence configuration.
- Failed-result and rollback executions are now exercised.
- Audit persistence is observed by inspecting actual persisted Audit.NET records.
- Commit faults are modelled as potentially unknown database outcomes.
- The corrected audit unit test detects a production mutation that discards a rollback audit record.
- A commit-on-failure mutation was rejected structurally with `SP001`.
- A skip-explicit-rollback mutation escaped verification, although implicit rollback preserved the durable database outcome.
- Correspondence reviews are configured but currently accepted using agent authority.
- Query-path conformance remains incomplete.
- Audit provider persistence failure is not exercised.
- TLMatch currently validates execution prefixes.

Treat these as reported findings requiring confirmation against the current implementation.

### Repository-wide test baseline

Discover every Nuke target whose name begins with `Test`.

Use the existing Nuke target discovery mechanisms and inspect build definitions where necessary.

Establish the current status of every discovered target, including:

- `TestTlaPlus`
- `TestTlaPlusAcceptance`
- Backend unit, integration and functional tests.
- Frontend and end-to-end tests.
- Architecture and analyzer tests.
- Migration tests.
- Any other existing `Test*` targets.

Determine whether the previously reported functional-test startup migration failure has been resolved.

Do not assume that it has been resolved merely because it is absent from the latest correspondence review material.

Investigate failing targets and restore the intended behaviour using the smallest appropriate corrections.

Pre-existing failures are not exempt from final acceptance.

Use targeted verification during development to minimise time to useful results.

## Phase 2 — Independently observe the actual handler result

This is the highest-priority technical task.

### Problem

The current correspondence observes `HandlerCompleted`, but the model's subsequent successful and unsuccessful result branches are hidden actions.

The recorded commit or rollback decision is then used to discriminate between those branches.

This creates a potentially circular verification relationship.

Consider the following defective execution:

1. The actual handler returns an unsuccessful `Result<T>`.
2. TlaLink observes `HandlerCompleted`.
3. Defective transaction code commits despite the unsuccessful result.
4. TlaLink observes the commit.
5. The model selects an unobserved successful handler outcome that permits the commit.

The resulting trace could potentially conform even though the implementation violates `NoCommitOnFailure`.

The previous commit-on-failure mutation did not establish that this gap is closed because it was rejected structurally by `SP001`, rather than by the behavioural semantics.

### Required correction

Establish an observation of the actual handler result independently of the transaction decision.

The observation must discriminate at least:

- Successful `Result<T>`.
- Unsuccessful `Result<T>`.
- Exceptional completion.
- Cancellation, where relevant.

Prefer observing the actual returned result or its status at a boundary before the commit/rollback decision.

Investigate the capabilities of the installed TlaLink version, including:

- Captured values.
- Outcome-dependent bindings.
- Expression or predicate bindings.
- Method completion observations.
- Supported explicit observation mechanisms.

If necessary, introduce a minimal behaviour-preserving refactoring that provides a sound observation boundary.

For example, extracting an existing operation into a method with an observable completion boundary may be appropriate, provided it does not change transaction, exception or cancellation semantics.

Do not introduce a separate artificial implementation of the transaction protocol merely to make instrumentation possible.

Do not infer handler success from the fact that a commit subsequently occurred.

### Acceptance criteria

Demonstrate that:

- An actual successful handler result produces a successful-result observation.
- An actual unsuccessful handler result produces an unsuccessful-result observation.
- The observation occurs before the transaction decision.
- A transaction decision cannot retrospectively determine the observed handler outcome.
- Hidden actions cannot replace the actual observed outcome with a different outcome.

If TlaLink cannot currently support this correspondence soundly, establish the exact tooling limitation and withdraw the unsupported conformance claim.

Do not claim the problem is resolved by renaming an action.

## Phase 3 — Demonstrate behavioural rejection of a real implementation mutation

Once independent handler outcome observation is established, demonstrate that the formal verification detects an actual commit-on-failure defect.

### Required mutation

Temporarily modify the real C# transaction implementation so that an unsuccessful handler result authorizes a commit.

The mutation must:

- Compile successfully.
- Exercise the actual transaction implementation.
- Reach the defective transaction decision.
- Preserve sufficient instrumentation validity for the behavioural verifier to execute.
- Produce an independently observed unsuccessful handler result.
- Produce an actual commit observation or independently confirmed durable mutation.

The intended result is rejection by the behavioural specification or implementation conformance checker.

### Distinguish rejection mechanisms

Record the actual reason for rejection.

The following are not equivalent:

| Rejection mechanism | What it establishes |
|---|---|
| Compilation failure | The mutant is not executable |
| SP001 or another binding diagnostic | Structural correspondence validation detects the change |
| Source fingerprint invalidation | Existing review or evidence is stale |
| Ordinary test assertion | A conventional test detects the defect |
| TlaLink semantic rejection | The observed implementation execution does not conform |
| TLC invariant violation in a model control | The abstract model rejects the configured defect |

All may be useful, but only behavioural rejection of the actual implementation execution establishes the primary objective of this phase.

Where an implementation mutation invalidates existing review fingerprints, perform the behavioural experiment through the supported development verification path without fabricating approval or weakening the production acceptance requirements.

### Mutation procedure

1. Establish a passing unmutated baseline.
2. Introduce the isolated mutation.
3. Compile the mutated implementation.
4. Establish that the intended defective behaviour executes.
5. Run the relevant conformance scenario.
6. Capture the rejection diagnostic and execution evidence.
7. Restore the original implementation.
8. Demonstrate that the original implementation passes again.

Ensure no temporary mutation remains in the repository.

### Secondary mutation

Revisit the skip-explicit-rollback mutation.

The previous iteration established that EF Core disposal can implicitly roll back the transaction, preserving the durable database outcome.

Determine whether this mutation actually violates an intended framework contract.

Distinguish:

- No durable effects from an unsuccessful command.
- Eventual transaction cleanup.
- Explicit rollback before disposal.
- Rollback outcome observability.
- Audit outcome correctness.
- Resource release.

Do not require a particular implementation sequence unless that sequence is necessary for an established semantic guarantee.

If implicit rollback satisfies the intended contract, the mutation's survival may be legitimate.

Instead, introduce a mutation that genuinely violates the intended rollback, resource lifecycle or durable-effect semantics.

The objective is meaningful semantic mutation detection, not maximising a mutation score through arbitrary implementation restrictions.

## Phase 4 — Establish complete execution correspondence

### Problem

The correspondence review material states that TLMatch validates execution prefixes.

Transitions after the final recorded event are not required.

Consequently, an observed prefix may conform while an unobserved subsequent execution violates an important lifecycle property.

### Required investigation

Determine whether the installed TlaLink version supports:

- Complete trace validation.
- Terminal-state predicates.
- Required final observations.
- End-of-execution markers.
- Restrictions on hidden transitions after the final recorded event.
- Other supported mechanisms for establishing execution completion.

Use existing mechanisms where possible.

### Required lifecycle evidence

Establish appropriate terminal observations for the existing protocols.

| Protocol | Relevant terminal evidence |
|---|---|
| Transaction | Confirmed or honestly classified outcome, resource cleanup, actual returned result or escaped exception |
| Request pipeline | Actual request completion, returned result or escaped exception |
| Audit | Independently observed persistence outcome and final record contents |

Where direct instrumentation is unavailable, use independent observations from the real workload or existing dependency instrumentation.

Ensure that terminal observations are not emitted before the relevant lifecycle events have actually completed.

For example:

- Do not treat the end of a method body as proof that asynchronous disposal completed.
- Do not treat a handler returning as proof that the MediatR request completed.
- Do not treat commit completion as proof that the audit record persisted.
- Do not treat an expected test mode as proof that the implementation produced the expected outcome.

### Hidden-step review

Review every important hidden transition in the existing correspondence configuration.

For each, determine whether it is:

- Irrelevant internal computation.
- Soundly inferable from independent observations.
- A trusted environmental assumption.
- A substantive but unobserved protocol event.
- A potential source of false acceptance.

Critical correctness events must not be silently supplied by the model simply because doing so creates an accepting witness.

### Negative controls

Demonstrate rejection of at least one execution that reaches a valid prefix but fails to satisfy a required terminal obligation.

If the tooling cannot enforce terminal obligations, clearly distinguish prefix-conformance claims from complete-lifecycle claims.

Do not present partial execution evidence as proof of complete execution correctness.

## Phase 5 — Strengthen audit correspondence

The previous iteration made a substantial improvement by inspecting actual persisted Audit.NET records.

Preserve this improvement.

### 5.1 Audit provider persistence failure

Introduce a controlled workload scenario in which:

1. A command performs a database mutation.
2. The database transaction commits successfully.
3. The audit provider subsequently fails to persist the outcome record.
4. The actual database outcome and audit persistence outcome are independently observed.

Use an existing Audit.NET extension mechanism or the smallest appropriate workload seam for fault injection.

Do not simulate failure merely by omitting a trace event.

The actual audit persistence operation must fail.

Establish that:

- A committed database transaction is not represented as rolled back merely because auditing failed.
- A failed audit persistence operation cannot produce a successful-persistence observation.
- The model and correspondence distinguish database outcome from audit outcome.
- The actual framework result or exception is observed.
- Any discrepancy between intended and current behaviour is explicitly reported.

Where relevant, independently inspect the database state after the operation.

### 5.2 Audit outcome semantics

Investigate adopting the following semantic distinction:

| Knowledge of database outcome | Proposed audit representation |
|---|---|
| Commit confirmed | `Committed` |
| Rollback confirmed | `RolledBack` |
| Actual outcome cannot be established | `Unknown` |
| Audit persistence failed | Separate observability failure |

These are proposed framework contracts. Establish their compatibility with the existing architecture and obtain approval for material changes to audit semantics.

In particular, investigate the existing exception-path `Discard()` behaviour.

The purpose of the transaction outcome record is to make entity-level audit evidence interpretable.

Discarding the outcome record can undermine that purpose when independently emitted entity events remain.

Prefer an honest representation of uncertainty over the absence of outcome context or an unjustified claim of rollback.

Do not claim that an unknown outcome has been resolved without evidence.

### 5.3 Outcome evidence versus expected workload mode

Review the current persisted-record verification mechanism.

The workload must inspect actual persisted evidence.

Ensure that `WriteOutcomeRecord` and associated observations represent facts derived from that evidence rather than values supplied by the expected workload mode.

Expected outcomes belong in assertions and scenario configuration. Actual outcomes must originate from the implementation or independently observed dependency state.

### 5.4 Audit failure coverage

Establish appropriate coverage for:

- Successful commit and successful audit persistence.
- Failed handler result and confirmed rollback.
- Commit failure with unknown database outcome.
- Failed cleanup rollback.
- Audit persistence failure after successful commit.
- Missing or incomplete outcome records.

Do not redesign the entire audit subsystem.

Keep outstanding architectural decisions visible.

## Phase 6 — Exercise the actual production request pipeline

### 6.1 Production registration

Determine whether the existing conformance workload invokes the production `MediatrConfigs` registration method or independently reconstructs its registration order.

The report describes closed-generic behaviour registration in `MediatrConfigs` order.

That is not sufficient to establish that production registration itself is verified.

If the workload independently recreates the expected order, a production registration regression could remain undetected.

Prefer exercising the actual production registration mechanism.

Where direct reuse is impractical, establish an independent executable correspondence check against the actual production service registrations.

Avoid maintaining an independent copy of the expected pipeline that can drift from production.

### 6.2 Query-path conformance

Introduce a real query workload using the production MediatR pipeline.

Demonstrate that:

- Required behaviours execute.
- Their actual ordering is correct.
- The handler executes.
- The transaction behaviour does not open an owned command transaction.
- The actual query result propagates correctly.
- The request reaches its terminal observation.

Do not equate transaction bypass with a read-only guarantee.

The existing `QueryDoesNotWrite` property must remain an explicit assumption unless an actual enforcement mechanism or appropriate independent implementation evidence establishes it.

### 6.3 Behaviour exits

The current `ExitFromTransaction` binding is associated with the commit branch.

Establish meaningful exit observations for:

- Successful commands.
- Unsuccessful commands.
- Queries.
- Exceptional execution where relevant.

Do not represent a commit-branch-only binding as complete pipeline coverage.

Where instrumentation limitations prevent full coverage, narrow the claim.

### 6.4 Production registration mutation

Demonstrate that an actual production pipeline registration defect is detected.

For example, temporarily reorder or omit a required behaviour in the production registration code.

The verification must exercise that altered registration rather than an unaffected copy of the expected order.

Distinguish behavioural rejection, registration-test rejection and structural binding rejection.

Restore the original implementation afterward.

## Phase 7 — Resolve remaining framework and test defects

Review the findings from the previous reports and establish their current status.

These include:

- Functional-test startup migration conflicts.
- Vacuous audit assertions.
- Exception-path audit outcome discard.
- Cancellation interfering with transaction cleanup.
- Cleanup exceptions masking original failures.
- Handler cancellation classification.
- Retry documentation contradicting actual configuration.
- Missing audit attempt identity.
- Domain event dispatch before commit.
- Different exception handling boundaries.

Do not assume that a defect has been corrected merely because a model or negative control represents it.

For each finding, establish whether it is:

- Confirmed and corrected.
- Confirmed and unresolved.
- Not substantiated.
- An ambiguous intended contract.
- A tooling limitation.
- An environmental assumption.
- A deferred architectural concern.

Fix unambiguous defects with regression evidence.

Where a correction requires a substantive architectural decision, prepare a concise decision request.

### Retry policy

Do not enable automatic database retries as part of this iteration merely to match existing documentation.

Retry support introduces additional correctness requirements involving:

- Logical operation identity.
- Individual attempt identity.
- Idempotency.
- Ambiguous commit outcomes.
- Audit attribution.
- Domain event duplication.
- External side effects.

Maintain an accurate distinction between current single-attempt behaviour and hypothetical retry-enabled behaviour.

Do not claim implementation retry conformance without exercising actual retries.

### Domain events

Do not introduce an outbox or messaging redesign during this iteration.

Document the existing semantics and identify guarantees that would be required before external or irreversible side effects can safely participate in the transaction protocol.

### Cancellation

Investigate actual cancellation behaviour and transaction cleanup.

Distinguish cancelling the requested operation from performing necessary resource cleanup.

Preserve the original failure where appropriate and avoid falsely reporting confirmed outcomes.

Do not make unbounded cleanup an implicit requirement without considering the environmental assumptions.

## Phase 8 — Human correspondence review obligations

The current correspondence review material reports that all three obligations have:

- `origin: "agent"`
- `disposition: "accepted"`
- `reviewer: dsh-opencode-agent`

Consequently, `TestTlaPlusAcceptance` can currently pass using agent-recorded authority.

This does not satisfy the intended human-approved correspondence acceptance requirement.

The existing mechanism already supports distinguishing agent authority from human authority. Reuse it.

### Required changes

Promote the three substantive correspondence obligations to require human authority:

- `transaction-correspondence`
- `pipeline-correspondence`
- `audit-correspondence`

Use the existing `origin: "human"` mechanism.

Preserve the historical agent review decisions as agent-authored evidence where supported.

Do not misrepresent or rewrite those decisions as human approvals.

Demonstrate that:

- An agent-origin decision cannot satisfy a human-origin obligation.
- An absent human review prevents strict acceptance.
- A stale human review prevents strict acceptance.
- Relevant changes invalidate previous review approval.
- Review failures remain distinguishable from behavioural verification failures.

### Development versus acceptance

Maintain the distinction between:

- `TestTlaPlus` — normal development verification.
- `TestTlaPlusAcceptance` — strict acceptance including mandatory reviews.

The development path should remain useful while correspondence improvements are underway.

The strict acceptance path must not report successful acceptance when required human reviews are outstanding.

### Prepare review material

Once the substantive correspondence gaps have been addressed, prepare concise review material for each obligation.

Include:

1. The intended contract.
2. The actual implementation correspondence.
3. Independent observation boundaries.
4. Terminal-state evidence.
5. Hidden-step assumptions.
6. Environmental assumptions.
7. Actual implementation mutation results.
8. Remaining limitations.
9. The exact decision requiring human approval.

Provide the exact local commands or supported procedure the operator must use to record approval.

Do not fabricate human approval.

Do not approve your own work while representing it as independently reviewed.

Do not revert the required authority to `agent` simply to make `TestTlaPlusAcceptance` pass.

## Phase 9 — Validate local enforcement

Review the existing Nuke integration, pre-commit triggers and evidence caching.

Establish that relevant changes to the following invalidate or rerun the appropriate verification:

- Bound production source files.
- Production MediatR registration.
- Transaction and persistence code.
- Result semantics.
- Audit infrastructure.
- Formal specifications.
- Correspondence bindings.
- Verification workloads.
- Hidden-step configuration.
- Review obligations.
- Verification requirements.
- Relevant dependency and toolchain configuration.

Verify that the implementation being checked corresponds to the intended committed source.

A pre-commit hook must not accidentally verify corrected unstaged code while permitting defective staged code to be committed.

Reuse the established staged-content policy or implement the smallest sound correction if necessary.

Do not claim Git hooks constitute a security boundary against an agent with unrestricted filesystem and command execution access.

### Performance

Maintain fast incremental feedback.

Prefer targeted scenarios during development.

Aim for approximately 60 seconds or less for normal pre-commit verification where practical.

Do not weaken verification soundness or use invalid caches to achieve this target.

The full repository-wide acceptance run is not required on every intermediate commit.

## Phase 10 — Mandatory repository-wide acceptance

All Nuke `Test*` targets must pass.

Rediscover the complete target inventory from the final repository state.

Compare it with the baseline inventory to ensure no existing verification coverage has been removed.

Execute every discovered target, directly or through an existing aggregate that demonstrably executes all required targets.

This includes `TestTlaPlus` and `TestTlaPlusAcceptance`.

For every target, record:

- Target name.
- Invocation command.
- Exit code.
- Pass/fail status.
- Test counts where available.
- Failed and skipped test counts where available.
- Execution duration.
- Evidence location.
- Outstanding prerequisites.

Do not:

- Disable failing tests.
- Remove test targets.
- Introduce unjustified skips.
- Suppress exit codes.
- Weaken assertions.
- Narrow test discovery.
- Treat pre-existing failures as acceptable.
- Treat unexecuted targets as passing.
- Fabricate human approvals.
- Change review authority to circumvent strict acceptance.

Expected-failure scenarios and negative controls count as passing only when the harness detects and validates the intended failure.

Execute final verification against the intended final repository state, with no temporary mutations or uncommitted corrections that would make the verified state differ from the committed state.

If mandatory human approval remains outstanding, complete all independent work and present the review material.

Report strict acceptance as blocked until genuine approval has been recorded.

After approval, rerun the required acceptance targets and establish the final passing repository-wide result.

## Execution strategy

Minimise time to the first useful result.

Do not begin with an extensive redesign of all three specifications.

The preferred order is:

1. Establish the current repository and Nuke test baseline.
2. Independently observe actual handler outcomes.
3. Demonstrate semantic rejection of a compiling commit-on-failure mutation.
4. Restore and verify the unmutated implementation.
5. Establish terminal lifecycle observations.
6. Exercise actual audit persistence failure.
7. Exercise the production query pipeline.
8. Demonstrate detection of a production registration defect.
9. Resolve remaining unambiguous framework and test defects.
10. Validate local enforcement and cache invalidation.
11. Prepare genuine human correspondence reviews.
12. Execute the complete Nuke `Test*` acceptance suite.

Prefer a completed, trustworthy vertical slice over partial progress across every phase.

The first substantial milestone is:

- A real successful handler result is independently observed.
- A real unsuccessful handler result is independently observed.
- A real commit-on-failure implementation mutation compiles and executes.
- The behavioural verifier rejects the defective execution.
- The original implementation is restored and passes again.

If a TlaLink tooling limitation prevents this milestone, investigate the smallest supported workaround before expanding scope.

Do not spend excessive time building infrastructure around an unsupported mechanism.

Commit coherent milestones separately.

## Acceptance criteria

### Independent implementation correspondence

- Actual handler outcomes are observed independently of transaction decisions.
- Actual transaction decisions are observed.
- Hidden actions cannot substitute a successful handler result for an actual unsuccessful result.
- Commit faults are classified without inventing knowledge of the database outcome.
- Audit persistence is independently observed.
- Critical terminal lifecycle obligations are established or explicitly identified as unverified.

### Behavioural mutation detection

- A compiling commit-on-failure implementation mutation is exercised.
- The intended defective behaviour is independently established.
- The mutation is rejected by the behavioural specification or conformance checker.
- Structural rejection is not misrepresented as behavioural rejection.
- Production registration mutation detection is demonstrated.
- Escaped mutations are investigated and reported.
- Temporary mutations are removed.

### Implementation coverage

- Successful commands.
- Unsuccessful commands.
- Commit and rollback.
- Query transaction bypass.
- Relevant exceptional execution.
- Actual audit persistence.
- Audit persistence failure.
- Meaningful lifecycle completion.

### Human review

- All three substantive correspondence obligations require human authority.
- Agent decisions cannot satisfy human obligations.
- Review invalidation is demonstrated.
- Human approvals are genuine.
- Unsupported claims are not included in approved correspondence.

### Framework and repository correctness

- Confirmed unambiguous defects are corrected.
- Ambiguous architectural contracts are explicitly surfaced.
- Every Nuke `Test*` target passes.
- No pre-existing test failure is waived.
- No verification coverage has been silently removed.
- All final evidence corresponds to the intended final repository state.

### Local enforcement

- `TestTlaPlus` passes.
- `TestTlaPlusAcceptance` passes following genuine required human approval.
- Relevant changes trigger or invalidate verification.
- Stale evidence cannot satisfy current acceptance requirements.
- Verification remains entirely local.

An unmet mandatory criterion must be reported as incomplete or blocked.

## Final report

Update the existing verification reports and correspondence review material.

Provide a concise report organised around the following.

### 1. Executive summary

State:

- What was achieved.
- Whether the primary behavioural mutation milestone was achieved.
- Whether all Nuke `Test*` targets pass.
- Whether strict acceptance has been achieved.
- Outstanding blockers.

### 2. Independent handler outcome observation

Describe the actual observation mechanism and why it is independent of the transaction decision.

Include successful and unsuccessful execution evidence.

### 3. Implementation mutation results

| Mutation | Compiles | Defect exercised | Rejection mechanism | Result | Evidence |
|---|---|---|---|---|---|

Distinguish behavioural rejection from structural, fingerprint and ordinary test rejection.

### 4. Terminal correspondence

For each protocol, identify:

- Directly observed terminal events.
- Independently established outcomes.
- Hidden transitions.
- Remaining assumptions.
- Whether correspondence establishes a prefix or complete lifecycle.

### 5. Audit and pipeline coverage

Report actual coverage of audit persistence failure, production registration, query execution and behaviour exits.

### 6. Invariant assurance inventory

For each substantive invariant, distinguish:

- Model checked.
- Model-level negative control demonstrated.
- Implementation correspondence established.
- Implementation correspondence partial.
- Real implementation mutation detected.
- Ordinary test or static analysis enforcement.
- Assumed.
- Failed.
- Not yet verified.

Do not aggregate these into a single misleading verification percentage.

### 7. Framework defects

Report:

- Defects corrected.
- Defects remaining.
- Test defects corrected.
- Earlier findings not substantiated.
- Architectural decisions requiring human approval.

### 8. Complete Nuke test inventory

| Target | Baseline | Final status | Duration | Evidence or blocker |
|---|---|---|---|---|

Include every discovered `Test*` target.

Explicitly state whether the repository-wide acceptance gate is satisfied.

### 9. Correspondence review queue

For each obligation, record its required authority, actual approval status and outstanding decision.

Provide the operator's approval procedure.

### 10. Tooling limitations

Document concrete limitations discovered in TlaLink, including where relevant:

- Outcome-dependent observations.
- Captured result values.
- Nested delegate instrumentation.
- Asynchronous disposal.
- Terminal-state correspondence.
- Hidden-step restrictions.
- Behavioural mutation validation.

Describe each limitation as a concrete reproducible engineering requirement rather than a speculative feature request.

Do not expand this task into modifying TlaLink itself.

### 11. Reproduction and commits

Provide:

- Exact local reproduction commands.
- Verification runtimes.
- Evidence locations.
- Milestone commit hashes.
- Final verified commit identity.

## Guiding objective

The objective is not to produce more TLA+ specifications, more invariants or more passing verification reports.

It is to establish a trustworthy chain of assurance:

**Intended behavioural contract → meaningful formal specification → independent implementation observations → sound execution correspondence → demonstrated rejection of defective implementations → genuine human approval → continuous local enforcement.**

Every link must have concrete evidence.

The most valuable result of this iteration would be demonstrating that a plausible, compiling, agent-generated defect in the actual C# framework is rejected specifically because its behaviour violates a formally specified contract.

That is the capability we ultimately want to leverage to make relatively weak local coding models substantially safer and more productive.

Prioritise that capability over breadth, superficial completeness or additional infrastructure.
# Formal verification follow-up — correspondence integrity and remaining gaps

Continue the existing formal verification work in `realworld-vibe-coded` on the `tla-plus-integration` branch.

Read the existing formal verification reports, correspondence review material, specification review notes and verification infrastructure before making changes.

Load our house harness-engineering skill, factory doctrine and the new `formal-verification-engineering` skill if available.

## Objective

Address the remaining weaknesses identified during review of the round-2 formal verification work, improving confidence in the existing verification infrastructure rather than expanding the specification surface.

## Review findings to address

### 1. Correspondence review accuracy

The human correspondence review material appears partially stale.

In particular, the transaction review still describes inferring handler outcomes from commit/rollback behaviour, despite round 2 introducing independent handler-outcome observation.

Reconcile all three correspondence review documents with the actual final implementation, trace bindings, terminal observations, mutation results and remaining limitations.

Ensure every claim is supported by current evidence.

### 2. Human approval authority

Investigate whether TlaLink's human-origin review mechanism actually enforces an authority boundary or merely accepts a caller-supplied declaration of human origin.

Determine whether an unrestricted coding agent could record its own purported human approval.

Do not record human approvals or misrepresent agent decisions as human decisions.

If the authority boundary is not mechanically enforced, document the limitation and propose the smallest credible improvement. Avoid modifying upstream TlaLink unnecessarily.

### 3. Destructive database operation safety

Review the functional-test database reset mechanism introduced to resolve migration conflicts.

Ensure that database deletion is mechanically restricted to explicitly authorized, disposable test databases.

Add appropriate negative controls demonstrating that unsafe configurations are rejected.

### 4. Pre-commit verification performance

Investigate reducing formal verification pre-commit latency toward our established 60-second target without weakening verification guarantees.

Consider valid caching, incremental execution, dependency-aware verification and parallelism.

Do not skip required verification or reuse stale evidence to achieve the performance target.

Keep the full verification target available.

### 5. WarpSpec differential parity

Re-run WarpSpec differential parity qualification against the current formal specifications and configurations.

Compare verdicts and state-space statistics with TLC and investigate discrepancies.

Reuse the existing qualification infrastructure from:

`/run/media/me/big_monster/source/resource-aware-execution`

Keep TLC authoritative unless parity has been established.

### 6. Trace correspondence completeness

Review the remaining prefix-validation limitations, hidden-step assumptions and terminal observation boundaries.

Investigate whether plausible incorrect implementations could still produce accepted traces.

Prioritize independent observations and meaningful implementation-level negative controls.

Distinguish genuine semantic rejection from structural binding errors and ordinary workload assertions.

Close practical gaps using existing tooling, and accurately document limitations that cannot reasonably be eliminated.

## Outstanding architectural decisions

Use the following proposed directions when evaluating the remaining findings:

- **D-R — Retry policy:** Retain single-attempt semantics for now and reconcile the documentation.
- **D-E — Exception-path audit:** Prefer truthful audit records, including explicitly unknown database outcomes, over discarding potentially valuable forensic evidence.
- **D-C — Ambiguous commits:** Require an explicit idempotency guarantee before enabling automatic retries.
- **D-X — Cancellation during cleanup:** Prefer an independent, bounded cleanup cancellation token that preserves the original exception.
- **D-H — Cancellation classification:** Distinguish cancellation from internal application failures.
- **D-O — Domain events:** Defer outbox implementation for now, but explicitly document and guard against irreversible external side effects before commit.

These are proposed architectural directions, not blanket authorization to make production behaviour changes. Investigate their implications, identify the smallest appropriate changes and surface any consequential decisions requiring operator approval.

## Independent review

Before concluding, apply the formal-verification-engineering skill to adversarially review your own work.

Do not limit the review to the findings explicitly listed above. Independently identify related weaknesses in evidence independence, non-vacuity, correspondence, authority, assumptions and enforcement.

For any newly discovered reusable engineering lessons, identify whether they warrant an improvement to the global skill or its behavioural evaluations.

## Acceptance criteria

- All discovered Nuke `Test*` targets must be executed and passing, except for strict acceptance where genuine human approval remains outstanding.
- Do not disable, weaken, waive or bypass any verification gates.
- Strict acceptance must accurately report outstanding human approval requirements.
- All verification runs must remain local; no CI activation.
- Preserve meaningful negative controls and existing verification guarantees.
- Keep documentation and review material synchronized with the final implementation.
- Report actual evidence, remaining limitations and outstanding operator decisions.
- Commit completed changes in coherent increments.

Prioritize time to first useful result. Keep this follow-up focused on strengthening existing verification rather than introducing additional infrastructure or formal specifications.
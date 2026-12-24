# Independent engineering review and next-iteration planning

You are reviewing the work completed across the five rounds of formal verification and correctness improvement in `realworld-vibe-coded`, on the `tla-plus-integration` branch.

Your responsibility is to independently assess the current state of the engineering work and determine what, if anything, should happen next.

Load our house skills and doctrine, particularly:

- `formal-verification-engineering`
- `harness-engineering`
- Factory doctrine

## Review

Recover the original engineering objectives and examine the latest reports, correctness obligation inventory, formal specifications, implementation, tests and supporting verification evidence.

Treat previous agent reports as claims to be independently evaluated, not authoritative conclusions.

Determine:

- What were we originally trying to accomplish?
- To what extent have we accomplished it?
- Are the reported correctness improvements supported by executable evidence?
- Are any obligations incorrectly classified as resolved?
- Could plausible incorrect implementations still pass verification?
- Are there discrepancies between intended behaviour, formal specifications, implementation and verification?
- Which outstanding issues genuinely warrant further engineering work?
- Which limitations are reasonable to accept or defer?
- Are we reaching diminishing returns?

Distinguish confirmed findings from suspicions and unsupported assumptions.

Use focused empirical probes where necessary to establish material findings. Do not make persistent implementation changes during this review.

## Prioritization

Prioritize findings by their impact on actual software correctness, rather than their potential to generate additional engineering work.

For each significant finding, establish:

- The violated or insufficiently established correctness property.
- Supporting evidence.
- Practical consequences.
- Whether the issue is currently actionable.
- The smallest credible resolution.
- How successful resolution could be verified.

Consider whether further work on this subsystem is justified at all.

## Generate the next engineering prompt

Based on your independent assessment, produce a complete, standalone Markdown prompt for a fresh coding agent to execute the next justified iteration.

The prompt must:

- Have a clear engineering objective.
- Be grounded in your independently established findings.
- Prioritize the highest-value remaining work.
- Define scope, constraints and executable acceptance criteria.
- Reuse existing engineering infrastructure and skills.
- Avoid unnecessary expansion of the project.
- Distinguish authorized changes from decisions requiring operator approval.
- Require durable regression protection for any corrected defects.
- Require preservation of existing verification guarantees.

Do not assume that another implementation round is necessary. If the evidence supports concluding this initiative, explain why and generate an appropriate closure or next-subsystem prompt instead.

## Deliverables

1. A concise, independent assessment of the current engineering state.
2. An evidence-backed, prioritized findings table.
3. A recommendation to continue, conclude or redirect the work.
4. Your complete proposed next engineering prompt.

Do not execute the generated prompt.

Your objective is to independently perform the engineering judgment and planning that an external reviewer would otherwise need to provide.
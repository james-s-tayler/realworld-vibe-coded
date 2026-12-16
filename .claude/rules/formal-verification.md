---
paths:
  - formal/**
  - Task/Runner/Nuke/Build.TlaPlus.cs
  - Task/Runner/Nuke/TlaPlusVerification.cs
---

## Formal Verification (TLA+ / TlaLink)

The core request execution framework is mechanically verified. Entry point:

```
./build.sh TestTlaPlus                 # all scenarios (smoke, transaction, pipeline, audit)
./build.sh TestTlaPlus --TlaScenario transaction   # one scenario (or TLALINK_SCENARIO=...)
./build.sh TestTlaPlusAcceptance       # STRICT: acceptance must be ACCEPTED (no pending-review allowance)
```

### Layout (`formal/`)

- `tlalink.project.json` — the TlaLink analysis project (schema 4): compiler,
  requirements, review directory, result store, components, scenarios.
- `component-<scenario>.json` — stages (kind `tlc` model checks; `trace`
  conformance stages when bound), check obligations, review obligations.
- `<Spec>.tla` — one module per protocol surface: header charter (claim,
  scope, mutation knobs, assumptions, property inventory), CONSTANTS knobs,
  VARIABLES, Init (booleans pinned `= FALSE`), actions, `Spec`, fairness
  sets + `Liveness`, invariants, witnesses with `<>[]NonArrival` escapes.
  Trace bindings are `(* @link {"bind":[...],"capture":[...]} *)` comments
  above the bound actions; `scope.json` lists required bindings per target.
- `<Spec>.cfg` / `<Spec>Liveness.cfg` / `<Spec><Defect>.cfg` — CONSTANT
  overrides; controls named after the defect. `CHECK_DEADLOCK FALSE`
  everywhere; no VIEW/SYMMETRY/CONSTRAINTS (trace stages reject them).
- `verification/requirements.json` — the acceptance policy: one entry per
  stage — expected `passed`/`rejected`, `config_sha256` (sha256 of the cfg
  bytes — a cfg edit without re-pinning fails preflight WF004), and for
  controls the exact `diagnostic` + `diagnostic_text`.
- `verification/reviews/<obligation>/` — review records (source, committed),
  written by `tlalink record-review` (writable workspace: run.sh
  `--workspace-rw`). Each obligation (`component-*.json` `obligations[]`)
  declares its required `origin`; a decision whose origin does not match
  reads `origin-mismatch`, a changed fingerprinted input reads `stale` —
  both surface as WF015 pending: reported, not failed (the strict target
  never inherits the allowance). The recorded decisions' origin is **agent**
  (disclosed in the decision file); flipping an obligation's `origin` to
  `human` re-opens it for human authority. Review material for the operator:
  `Docs/System/FormalVerification/correspondence-reviews.md`.
- Shared vocabulary: `ResultVocab.tla` (the IsSuccess rule, response
  classes) — specs EXTENDS it; never redefine the success rule locally.

### Rules of the road

- **Never weaken an invariant, knob or control to make a run pass.** A
  control that stops rejecting means the guarded property went soft.
- Changing a `.cfg` byte re-pins nothing automatically: update
  `config_sha256` in requirements.json (or re-record the review).
- Negative controls are regression fixtures: each defect setting must be
  rejected with the pinned diagnostic, and the healthy cfg must pass.
- Keep domains tiny and bounded (small enums, bounded attempt numbers);
  guard bounds in TypeOK. Start small; raise bounds deliberately.
- Model intended contracts, not just current behaviour: knobs that model
  the implementation's gaps (e.g. the audit exception-path discard) belong
  in the spec as FALSE-world controls, with the finding recorded in
  `Docs/System/FormalVerification/`.
- Evidence is data, not source: `evidence/tlaplus-dev/<scenario>/`
  (`run/` + `acceptance.json`) is git-ignored. The pre-commit hook derives
  the verification surface from the components' machine-readable
  declarations (bound sources, models, configs, scope, workload, obligation
  inputs, engine, the hook itself) and runs TestTlaPlus on surface changes —
  measured budget: ~2 min (4 scenarios, full trace gate). A partially
  staged surface file (index != worktree) is refused: the hook verifies the
  working tree, the commit records the index.

### Toolchain

Everything runs in the pinned `tlalink-container` image (sibling checkout,
default `../tlalink-container`; `TLALINK_CONTAINER_REPO`, `TLALINK_IMAGE`,
`TLALINK_ENGINE`, `TLALINK_EVIDENCE_ROOT` override). The Nuke engine
(`Task/Runner/Nuke/TlaPlusVerification.cs`) sequences doctor → run → accept
per scenario and classifies WF015 pending reviews. No host Java/.NET
TlaLink install. Fail-closed: a missing repo/image/engine is an explicit
failure. Full documentation:
`Docs/System/FormalVerification/formal-verification.md`.
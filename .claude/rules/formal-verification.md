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
- `verification/reviews/<obligation>/` — review records (source, committed).
  Honest `disposition: "pending"` until a human approves; WF015 pending is
  reported, not failed (the strict target never inherits the allowance).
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
  (`run/` + `acceptance.json`) is git-ignored; the pre-commit hook runs
  TestTlaPlus on formal-surface changes (measured budget: ~45 s cold).

### Toolchain

Everything runs in the pinned `tlalink-container` image (sibling checkout,
default `../tlalink-container`; `TLALINK_CONTAINER_REPO`, `TLALINK_IMAGE`,
`TLALINK_ENGINE`, `TLALINK_EVIDENCE_ROOT` override). The Nuke engine
(`Task/Runner/Nuke/TlaPlusVerification.cs`) sequences doctor → run → accept
per scenario and classifies WF015 pending reviews. No host Java/.NET
TlaLink install. Fail-closed: a missing repo/image/engine is an explicit
failure. Full documentation:
`Docs/System/FormalVerification/formal-verification.md`.
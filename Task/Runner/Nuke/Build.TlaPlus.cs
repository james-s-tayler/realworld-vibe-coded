using Nuke;
using Nuke.Common;

public partial class Build
{
  // The canonical formal-verification aggregate (house style: everything CI
  // runs is a Test* NUKE target, and CI invokes this target rather than
  // re-implementing the workflow). Nuke-native orchestration: the target
  // drives the tlalink-container runner directly (TlaPlusVerification) —
  // preflight (doctor), the verification run and the acceptance policy, per
  // scenario, with each scenario's machine-readable evidence preserved under
  // evidence/tlaplus-dev/<scenario> (run/ + acceptance.json) so the evidence
  // of every scenario survives side by side.
  //
  // DependsOn(BuildServer): the trace stages compile the bound C# sources
  // against the server's built assemblies (the project's compiler
  // references) — the dependency keeps those references fresh, so
  // conformance is checked against the current implementation, never a
  // stale bin/.
  //
  // Fail-closed by contract: a missing container repo, image or engine is an
  // explicit failure, never a silent skip; an unsatisfied, incomplete, stale
  // or blocked obligation fails the target; expected negative controls pass
  // only on their intended diagnostic; an unsatisfied acceptance whose only
  // cause is a PENDING human review (WF015) is reported as the expected
  // pending state, not a failure.
  internal Target TestTlaPlus => _ => _
      .Description("Formal verification (TLA+): containerized TlaLink preflight, run and acceptance over the Conduit verification scenarios (smoke; the transaction, pipeline and audit scenarios join as they land)")
      .DependsOn(BuildServer)
      .Executes(() => new TlaPlusVerification(RootDirectory).RunScenarios(ResolveTlaScenarios(TlaScenario)));

  // The STRICT acceptance claim (reference project, production-readiness
  // round): the same suite, but acceptance must be ACCEPTED — the complete
  // authorized acceptance. A pending human review, an absent/invalid/stale
  // receipt, a rejected review or incomplete evidence fails the target with
  // its cause named. The development-only WF015 pending-review allowance is
  // never inherited. While review obligations await the operator, this
  // target reports the honest state: NOT ACCEPTED (pending). It is the
  // promotion gate.
  internal Target TestTlaPlusAcceptance => _ => _
      .Description("Formal verification (TLA+) — STRICT authorized acceptance: the full suite where acceptance must be ACCEPTED (pending human review, rejected reviews and incomplete evidence all fail)")
      .DependsOn(BuildServer)
      .Executes(() => new TlaPlusVerification(RootDirectory).RunScenarios(ResolveTlaScenarios(TlaScenario), strict: true));

  // The single-scenario knob (the reference project's TLALINK_SCENARIO):
  // the parameter wins, then the environment variable, then every scenario
  // the project declares must run. An unknown scenario fails explicitly.
  [Parameter("Optional: verify a single scenario (default: all declared scenarios)")]
  internal readonly string? TlaScenario;

  private static IEnumerable<string> ResolveTlaScenarios(string? parameter)
  {
    var configured = !string.IsNullOrWhiteSpace(parameter)
        ? parameter
        : Environment.GetEnvironmentVariable("TLALINK_SCENARIO");
    if (string.IsNullOrWhiteSpace(configured)) return TlaPlusVerification.Scenarios;

    var scenario = configured.Trim();
    if (!TlaPlusVerification.Scenarios.Contains(scenario, StringComparer.Ordinal))
      throw new InvalidOperationException(
          $"unknown TLA+ scenario '{scenario}' — declared scenarios: " +
          string.Join(", ", TlaPlusVerification.Scenarios));

    return [scenario];
  }
}

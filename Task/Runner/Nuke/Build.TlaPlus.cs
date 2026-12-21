using Nuke;
using Nuke.Common;
using Nuke.Common.IO;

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
  internal Target PathsPrepareTlaPlusEvidenceDirectories => _ => _
      .Description("Pre-create Docker-mounted formal evidence directories under Nuke ownership")
      .Executes(() =>
      {
        var evidenceRoot = new TlaPlusVerification(RootDirectory).ResolveEvidenceRoot();
        evidenceRoot.CreateDirectory();
        foreach (var scenario in ResolveAggregateTlaScenarios())
          (evidenceRoot / scenario).CreateDirectory();
      });

  internal Target TestTlaPlus => _ => _
      .Description("Formal verification (TLA+): the FULL containerized TlaLink aggregate; scenario overrides never reduce this gate")
      .DependsOn(BuildServer)
      .DependsOn(PathsPrepareTlaPlusEvidenceDirectories)
      .Executes(() => new TlaPlusVerification(RootDirectory).RunScenarios(ResolveAggregateTlaScenarios()));

  // The STRICT acceptance claim (reference project, production-readiness
  // round): the same FULL suite, but acceptance must be ACCEPTED — the complete
  // authorized acceptance. A pending human review, an absent/invalid/stale
  // receipt, a rejected review or incomplete evidence fails the target with
  // its cause named. The development-only WF015 pending-review allowance is
  // never inherited. While review obligations await the operator, this
  // target reports the honest state: NOT ACCEPTED (pending). It is the
  // promotion gate.
  internal Target TestTlaPlusAcceptance => _ => _
      .Description("Formal verification (TLA+) — STRICT authorized acceptance: the FULL suite where acceptance must be ACCEPTED")
      .DependsOn(BuildServer)
      .DependsOn(PathsPrepareTlaPlusEvidenceDirectories)
      .Executes(() => new TlaPlusVerification(RootDirectory).RunScenarios(ResolveAggregateTlaScenarios(), strict: true));

  // Individual scenario execution is a development convenience with its own
  // target. It cannot silently reduce either aggregate enforcement gate.
  internal Target TestTlaPlusScenario => _ => _
      .Description("Formal verification (TLA+): one explicitly selected scenario for development")
      .DependsOn(BuildServer)
      .DependsOn(PathsPrepareTlaPlusEvidenceDirectories)
      .Executes(() => new TlaPlusVerification(RootDirectory).RunScenarios(ResolveTlaScenarios(TlaScenario)));

  // Git pre-commit delegates the complete formal-surface decision to Nuke.
  // Discovery failures, dirty source identity and verification failures all
  // abort the commit; an empty discovery result is never a silent skip.
  internal Target GitPreCommitFormal => _ => _
      .Description("Git pre-commit formal verification: fail-closed surface discovery and the FULL aggregate when required")
      .DependsOn(PathsPrepareTlaPlusEvidenceDirectories)
      .Executes(() =>
      {
        var surface = new FormalVerificationSurface(RootDirectory);
        var decision = surface.Evaluate();
        if (decision.DirtyFiles.Count > 0)
          throw new InvalidOperationException(
              "formal verification surface has unstaged or untracked inputs; " +
              "stage complete versions or resolve the difference: " +
              string.Join(", ", decision.DirtyFiles));

        if (!decision.HasStagedChanges) return;

        Serilog.Log.Information("Git pre-commit formal verification: running the FULL TestTlaPlus aggregate");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        BuildServerCore();
        surface.CaptureReferenceIdentity();
        surface.CommitReferenceIdentity();
        new TlaPlusVerification(RootDirectory).RunScenarios(ResolveAggregateTlaScenarios());
        surface.RequireReferenceIdentityUnchanged();

        var after = surface.Evaluate();
        if (after.DirtyFiles.Count > 0)
          throw new InvalidOperationException(
              "formal verification surface changed during verification: " +
              string.Join(", ", after.DirtyFiles));
        if (!after.StagedFiles.SequenceEqual(decision.StagedFiles, StringComparer.Ordinal))
          throw new InvalidOperationException("the Git index changed during formal verification");
        stopwatch.Stop();
        if (stopwatch.Elapsed > TimeSpan.FromSeconds(300))
          Serilog.Log.Warning("Git pre-commit formal verification exceeded 300s; the suite ran to completion");
      });

  // The single-scenario knob is consumed ONLY by TestTlaPlusScenario. Aggregate
  // targets use ResolveAggregateTlaScenarios, which always returns every
  // declared scenario, regardless of the parameter or environment variable.
  [Parameter("Optional: scenario for TestTlaPlusScenario (aggregate targets always run every scenario)")]
  internal readonly string? TlaScenario;

  internal static IEnumerable<string> ResolveAggregateTlaScenarios() =>
      TlaPlusVerification.Scenarios;

  internal static IEnumerable<string> ResolveTlaScenarios(string? parameter)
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

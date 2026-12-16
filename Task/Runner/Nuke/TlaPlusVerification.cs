using System.Diagnostics;
using System.Text.Json.Nodes;
using Nuke.Common.IO;
using Serilog;

namespace Nuke;

/// <summary>
/// Nuke-native engine for Conduit's TLA+ formal verification (the target's
/// implementation detail — the operator-facing surface is the TestTlaPlus Nuke
/// target, exactly as in the reference project).
///
/// The reference implementation (resource-aware-execution) sequences the
/// verification through scripts/tlaplus.sh; Conduit keeps the same phase
/// structure but drives it from C#: the tlalink-container repo's
/// scripts/run.sh — the container's own documented invocation mechanism — is
/// the only external script invoked, once per TlaLink command. No
/// Conduit-owned bash layer.
///
/// Phases, mirroring the reference engine:
///   1. Fail-closed resolution: container repo, pinned image, container
///      engine. A missing repo, image or engine is an explicit failure,
///      never a silent skip.
///   2. WF001 evidence rotation: a run's output directory must be new; the
///      previous run is removed so this one starts clean (its evidence was
///      already preserved under the scenario's own directory).
///   3. doctor  — project preflight (schema, config pins, reviews).
///   4. run     — every stage's TLC model check executes; outcomes recorded.
///   5. accept  — the acceptance policy compares observed outcomes against
///      the declared requirements, including the expected rejections.
///      Acceptance exit 1 with every unsatisfied item a PENDING human review
///      (WF015) is the expected pending state — reported, not failed. Any
///      other unsatisfied cause fails. Strict mode requires ACCEPTED.
///
/// Exit-code contract (tlalink-container): run 0 = completed (completed
/// rejections included), 2 = incomplete/blocked/changed; accept 0 =
/// satisfied, 1 = unsatisfied (incl. pending reviews), 2 = stale/incomplete.
/// </summary>
internal sealed class TlaPlusVerification
{
  private readonly AbsolutePath _root;

  // Environment overrides (no machine-specific absolute paths are committed):
  //   TLALINK_CONTAINER_REPO  the container toolchain checkout
  //                           (default: the sibling ../tlalink-container).
  //   TLALINK_IMAGE           container image reference
  //                           (default: the image pinned by pins.env).
  //   TLALINK_ENGINE          docker|podman (default: first engine on PATH
  //                           that can see the pinned image).
  //   TLALINK_EVIDENCE_ROOT   host evidence root
  //                           (default: <repo>/evidence/tlaplus-dev).
  private static readonly string[] _engineCandidates = ["docker", "podman"];

  public TlaPlusVerification(AbsolutePath root) => _root = root;

  /// <summary>
  /// The scenarios the suite verifies, in order. Every scenario the project
  /// declares must run; a failure anywhere is an explicit failure.
  /// </summary>
  public static readonly string[] Scenarios = ["smoke", "transaction", "pipeline", "audit"];

  public void RunScenarios(IEnumerable<string> scenarios, bool strict = false)
  {
    var containerRepo = ResolveContainerRepo();
    var runSh = containerRepo / "scripts" / "run.sh";
    var image = ResolveImage(containerRepo);
    var engine = ResolveEngine(image);
    var evidenceRoot = ResolveEvidenceRoot();

    var ordered = scenarios.ToList();

    // Concurrent scenarios. Each scenario verifies its own model into its own
    // evidence directory, and the content-addressed result store is keyed per
    // (model, config, toolchain), so concurrent scenarios do not contend — the
    // trace-conformance stages (the suite's critical path) are per-scenario
    // work. Running them concurrently makes the aggregate latency the SLOWEST
    // scenario instead of the sum: the pre-commit budget is spent on the
    // critical path rather than serialising independent work. Nothing is
    // skipped or reused stale — every scenario runs to completion on every
    // invocation; a failure is reported after all have run, in declaration
    // order (the first failure wins, as before).
    var errors = new Exception?[ordered.Count];
    System.Threading.Tasks.Parallel.For(0, ordered.Count, i =>
    {
      try
      {
        RunScenario(runSh, image, engine, evidenceRoot / ordered[i], ordered[i], strict);
      }
      catch (Exception ex)
      {
        errors[i] = ex;
      }
    });

    foreach (var error in errors)
    {
      if (error is not null) throw error;
    }
  }

  private AbsolutePath ResolveContainerRepo()
  {
    var configured = Environment.GetEnvironmentVariable("TLALINK_CONTAINER_REPO");
    var repo = !string.IsNullOrWhiteSpace(configured)
        ? AbsolutePath.Create(configured)
        : _root.Parent / "tlalink-container";
    var runSh = repo / "scripts" / "run.sh";
    if (!runSh.FileExists())
    {
      throw new InvalidOperationException(
          $"tlaplus: container runner not found at {runSh} — " +
          "set TLALINK_CONTAINER_REPO to the tlalink-container checkout " +
          "(default: the sibling ../tlalink-container).");
    }

    return repo;
  }

  private AbsolutePath ResolveEvidenceRoot()
  {
    var configured = Environment.GetEnvironmentVariable("TLALINK_EVIDENCE_ROOT");
    return !string.IsNullOrWhiteSpace(configured)
        ? AbsolutePath.Create(configured)
        : _root / "evidence" / "tlaplus-dev";
  }

  private string ResolveImage(AbsolutePath containerRepo)
  {
    var configured = Environment.GetEnvironmentVariable("TLALINK_IMAGE");
    if (!string.IsNullOrWhiteSpace(configured)) return configured;

    // The pins are the single authority for the image reference (pins.env:
    // IMAGE_NAME / IMAGE_TAG). Read the plain KEY=VALUE lines — the same
    // sourcing scripts/build.sh and scripts/run.sh perform.
    var pins = containerRepo / "pins.env";
    if (!pins.FileExists())
    {
      throw new InvalidOperationException($"tlaplus: pins.env not found at {pins}.");
    }

    string? name = null;
    string? tag = null;
    foreach (var line in pins.ReadAllLines())
    {
      var trimmed = line.Trim();
      if (trimmed.StartsWith("IMAGE_NAME=", StringComparison.Ordinal))
        name = trimmed["IMAGE_NAME=".Length..].Trim();
      else if (trimmed.StartsWith("IMAGE_TAG=", StringComparison.Ordinal))
        tag = trimmed["IMAGE_TAG=".Length..].Trim();
    }

    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(tag))
      throw new InvalidOperationException($"tlaplus: {pins} does not declare IMAGE_NAME/IMAGE_TAG.");

    return $"{name}:{tag}";
  }

  // Engine selection: an explicit TLALINK_ENGINE wins; otherwise the first
  // engine on PATH that can see the pinned image (a daemon the caller cannot
  // reach — socket permission, stopped service — is not an engine that has
  // the image; a missing binary fails its probe and moves on). Fail closed
  // when none can: never a silent skip.
  private string ResolveEngine(string image)
  {
    var configured = Environment.GetEnvironmentVariable("TLALINK_ENGINE");
    if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();

    foreach (var engine in _engineCandidates)
    {
      if (EngineSeesImage(engine, image)) return engine;
    }

    throw new InvalidOperationException(
        $"tlaplus: no container engine on PATH ({string.Join(", ", _engineCandidates)}) " +
        $"can see the image '{image}' — build it once with " +
        "<tlalink-container>/scripts/build.sh, or set TLALINK_ENGINE/TLALINK_IMAGE.");
  }

  private static bool EngineSeesImage(string engine, string image)
  {
    // `image exists` is the cheapest probe that proves both binary presence,
    // daemon reachability and image presence.
    try
    {
      var psi = new ProcessStartInfo(engine) { RedirectStandardOutput = true, RedirectStandardError = true };
      psi.ArgumentList.Add("image");
      psi.ArgumentList.Add("exists");
      psi.ArgumentList.Add(image);
      using var process = Process.Start(psi);
      if (process is null) return false;
      process.WaitForExit();
      return process.ExitCode == 0;
    }
    catch (Exception)
    {
      return false;
    }
  }

  // --- The tlalink invocation through the container's own runner ----------

  private void RunScenario(AbsolutePath runSh, string image, string engine,
      AbsolutePath evidence, string scenario, bool strict)
  {
    evidence.CreateOrCleanDirectory();

    // WF001: a run's output directory must be new.
    var previousRun = evidence / "run";
    if (previousRun.DirectoryExists()) previousRun.DeleteDirectory();

    var project = "/workspace/formal/tlalink.project.json";

    Log.Information("tlaplus[{scenario}]: doctor (engine {engine}, image {image})", scenario, engine, image);
    InvokeTlaLink(runSh, engine, image, evidence,
        ["doctor", "--project", project, "--scenario", scenario], $"{scenario}/doctor");

    Log.Information("tlaplus[{scenario}]: verification run", scenario);
    InvokeTlaLink(runSh, engine, image, evidence,
        ["run", "--project", project, "--scenario", scenario, "--output", "/evidence/run"],
        $"{scenario}/run");

    Log.Information("tlaplus[{scenario}]: acceptance", scenario);
    var acceptanceFile = evidence / "acceptance.json";
    if (acceptanceFile.FileExists()) acceptanceFile.DeleteFile();
    var acceptExit = InvokeTlaLink(runSh, engine, image, evidence,
        ["accept", "--project", project, "--run", "/evidence/run",
         "--output", "/evidence/acceptance.json", "--format", "summary"],
        $"{scenario}/accept", expectNonZero: true);

    switch (acceptExit)
    {
      case 0:
        Log.Information("tlaplus[{scenario}]: acceptance: ACCEPTED", scenario);
        break;
      case 1:
        if (strict)
        {
          RequireAccepted(acceptanceFile, scenario);
        }
        else
        {
          // An unsatisfied acceptance is either the EXPECTED pending-review
          // outcome (human review outstanding — WF015, reported separately,
          // not a failure) or an unexpected checker failure. The classifier
          // separates them.
          ClassifyPendingReview(acceptanceFile, scenario);
        }

        break;
      default:
        throw new InvalidOperationException(
            $"tlaplus[{scenario}]: acceptance exited {acceptExit} (stale/incomplete) — " +
            $"see {acceptanceFile}");
    }

    Log.Information("tlaplus[{scenario}]: evidence preserved at {evidence} (run/ + acceptance.json)",
        scenario, evidence);
  }

  private static void RequireAccepted(AbsolutePath acceptanceFile, string scenario)
  {
    var report = ParseReport(acceptanceFile, scenario);
    var status = report["acceptance_status"]?.GetValue<string>();
    if (status != "accepted")
    {
      var causes = (report["diagnostics"] as JsonArray)?
          .Select(d => d?["code"]?.GetValue<string>() + ": " + d?["message"]?.GetValue<string>())
          .Where(s => s is not null)
          .ToList();
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: strict acceptance requires ACCEPTED, got '{status}'" +
          (causes is { Count: > 0 } ? " — " + string.Join("; ", causes) : string.Empty));
    }
  }

  /// <summary>
  /// Port of the reference classifier (classify-pending-review.py): when a
  /// human review is outstanding, acceptance reports WF015 for every
  /// requirement whose review is not accepted, and every review status is
  /// "pending". That is the honest state — mechanical verification completed,
  /// human authority pending — and NOT a checker failure. Any other issue
  /// (a stale input, an incomplete stage, a review that is stale,
  /// origin-mismatched or rejected rather than pending) is unexpected and
  /// fails.
  /// </summary>
  private static void ClassifyPendingReview(AbsolutePath acceptanceFile, string scenario)
  {
    var report = ParseReport(acceptanceFile, scenario);

    var problems = new List<string>();
    var diagnostics = report["diagnostics"] as JsonArray ?? [];
    var reviews = report["reviews"] as JsonArray ?? [];
    var requirements = report["requirements"] as JsonArray ?? [];

    if (diagnostics.Count == 0)
      problems.Add("acceptance not-accepted but no diagnostics recorded");

    foreach (var node in diagnostics)
    {
      var code = node?["code"]?.GetValue<string>();
      if (code != "WF015")
        problems.Add($"unexpected diagnostic {code}: {node?["message"]?.GetValue<string>()}");
    }

    var pendingReviews = reviews
        .Where(r => r?["status"]?.GetValue<string>() == "pending")
        .Select(r => r?["obligation"]?.GetValue<string>())
        .Where(ob => ob is not null)
        .Select(ob => ob!)
        .ToList();
    var hasWf015 = diagnostics.Any(d => d?["code"]?.GetValue<string>() == "WF015");

    if (reviews.Count > 0 && pendingReviews.Count == 0)
      problems.Add("no review is pending — the unsatisfied state has another cause");
    if (hasWf015 && pendingReviews.Count == 0)
      problems.Add("WF015 pending diagnostic but no review is pending — the unsatisfied state has another cause");

    foreach (var node in reviews)
    {
      var status = node?["status"]?.GetValue<string>();
      if (status != "pending")
        problems.Add($"review {node?["obligation"]?.GetValue<string>()} is '{status}', " +
                     "not pending (stale/origin-mismatch/rejected are unexpected)");
    }

    foreach (var node in requirements)
    {
      if (node?["status"]?.GetValue<string>() == "satisfied") continue;
      var missing = node?["missing"] as JsonArray;
      if (missing is null) continue;
      foreach (var item in missing)
      {
        var text = item?.GetValue<string>();
        if (text is not null && !text.StartsWith("current accepted review", StringComparison.Ordinal))
          problems.Add($"requirement {node?["id"]?.GetValue<string>()} missing '{text}' (beyond a pending review)");
      }
    }

    if (problems.Count > 0)
    {
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: UNEXPECTED acceptance failure — " + string.Join("; ", problems));
    }

    Log.Warning("tlaplus[{scenario}]: HUMAN REVIEW PENDING — mechanical verification completed; " +
                "acceptance NOT granted until the operator reviews. Outstanding obligations: {obligations}. " +
                "WF015 is the expected pending-review outcome.",
        scenario, string.Join(", ", pendingReviews.OrderBy(o => o, StringComparer.Ordinal)));
  }

  private static JsonObject ParseReport(AbsolutePath acceptanceFile, string scenario)
  {
    if (!acceptanceFile.FileExists())
      throw new InvalidOperationException($"tlaplus[{scenario}]: acceptance report missing at {acceptanceFile}");

    return JsonNode.Parse(acceptanceFile.ReadAllText())?.AsObject()
        ?? throw new InvalidOperationException($"tlaplus[{scenario}]: acceptance report unreadable");
  }

  /// <summary>
  /// One tlalink command through the container's runner. Returns the process
  /// exit code; the JSON report on stdout is parsed for the phase log (the
  /// entrypoint prints a selfcheck line before the JSON — parse from the
  /// first brace). A non-zero exit throws with the diagnostic codes named,
  /// unless the caller expects a non-zero exit (acceptance classification).
  /// </summary>
  private int InvokeTlaLink(AbsolutePath runSh, string engine, string image, AbsolutePath evidence,
      string[] arguments, string phase, bool expectNonZero = false)
  {
    var psi = new ProcessStartInfo("/bin/bash")
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    psi.WorkingDirectory = _root.ToString();
    psi.ArgumentList.Add(runSh.ToString());
    psi.ArgumentList.Add("--engine");
    psi.ArgumentList.Add(engine);
    psi.ArgumentList.Add("--image");
    psi.ArgumentList.Add(image);
    psi.ArgumentList.Add("--workspace");
    psi.ArgumentList.Add(_root.ToString());
    psi.ArgumentList.Add("--evidence");
    psi.ArgumentList.Add(evidence.ToString());
    psi.ArgumentList.Add("--network");
    psi.ArgumentList.Add("none");
    psi.ArgumentList.Add("--");
    foreach (var argument in arguments) psi.ArgumentList.Add(argument);

    using var process = Process.Start(psi)
        ?? throw new InvalidOperationException($"tlaplus[{phase}]: could not start {runSh}");

    string stdout = process.StandardOutput.ReadToEnd();
    string stderr = process.StandardError.ReadToEnd();
    process.WaitForExit();

    if (process.ExitCode != 0)
    {
      if (!expectNonZero)
      {
        var codes = ExtractDiagnosticCodes(stdout);
        throw new InvalidOperationException(
            $"tlaplus[{phase}]: {runSh} exited {process.ExitCode}" +
            (codes.Count > 0 ? $" — diagnostics: {string.Join(", ", codes)}" : string.Empty) +
            (stderr.Length > 0 ? $" — {Tail(stderr)}" : string.Empty));
      }

      Log.Debug("tlaplus[{phase}]: exit {code} (expected non-zero — classified by the caller)",
          phase, process.ExitCode);
      return process.ExitCode;
    }

    var status = ExtractStatus(stdout);
    Log.Debug("tlaplus[{phase}]: {status}", phase, status ?? "completed");
    return process.ExitCode;
  }

  private static List<string> ExtractDiagnosticCodes(string stdout)
  {
    var codes = new List<string>();
    var json = JsonFrom(stdout);
    if (json is null) return codes;
    if (json["diagnostics"] is JsonArray diagnostics)
    {
      foreach (var diagnostic in diagnostics)
      {
        var code = diagnostic?["code"]?.GetValue<string>();
        var message = diagnostic?["message"]?.GetValue<string>();
        if (code is not null) codes.Add($"{code}{(message is null ? string.Empty : ": " + Truncate(message, 160))}");
      }
    }

    return codes;
  }

  private static string? ExtractStatus(string stdout) => JsonFrom(stdout)?["status"]?.GetValue<string>();

  private static JsonObject? JsonFrom(string stdout)
  {
    var start = stdout.IndexOf('{');
    if (start < 0) return null;
    try
    {
      return JsonNode.Parse(stdout[start..])?.AsObject();
    }
    catch (Exception)
    {
      return null;
    }
  }

  private static string Truncate(string value, int max) =>
      value.Length <= max ? value : value[..max] + "...";

  private static string Tail(string value)
  {
    var parts = value.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    return Truncate(string.Join(" | ", parts.TakeLast(3)), 400);
  }
}

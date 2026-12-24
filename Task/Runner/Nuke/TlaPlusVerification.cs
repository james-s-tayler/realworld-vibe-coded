using System.Diagnostics;
using System.Security.Cryptography;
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
  //   TLALINK_ENGINE          optional explicit engine override; Docker is
  //                           the default and only automatic candidate.
  //   TLALINK_EVIDENCE_ROOT   host evidence root
  //                           (default: <repo>/evidence/tlaplus-dev).
  private static readonly string[] _engineCandidates = ["docker"];

  public TlaPlusVerification(AbsolutePath root) => _root = root;

  /// <summary>
  /// The scenarios the suite verifies, in order. Every scenario the project
  /// declares must run; a failure anywhere is an explicit failure.
  /// </summary>
  public static readonly string[] Scenarios = ["smoke", "transaction", "pipeline", "audit"];

  /// <summary>
  /// Fail closed when the static aggregate inventory and the TlaLink project's
  /// scenario declarations drift apart. A newly declared scenario can no
  /// longer be silently omitted from TestTlaPlus or strict acceptance.
  /// </summary>
  internal void ValidateScenarioInventory()
  {
    var projectFile = _root / "formal" / "tlalink.project.json";
    try
    {
      if (!projectFile.FileExists())
        throw new InvalidOperationException($"scenario inventory missing at {projectFile}");
      var project = JsonNode.Parse(projectFile.ReadAllText())?.AsObject()
          ?? throw new InvalidOperationException("scenario inventory is not a JSON object");
      var declared = (project["scenarios"] as JsonArray)?
          .Select(node => node?["id"]?.GetValue<string>())
          .Where(id => !string.IsNullOrWhiteSpace(id))
          .Select(id => id!)
          .ToArray() ?? [];
      if (declared.Length == 0 || declared.Distinct(StringComparer.Ordinal).Count() != declared.Length)
        throw new InvalidOperationException("scenario declarations are empty or contain duplicates");

      var missing = declared.Except(Scenarios, StringComparer.Ordinal).ToArray();
      var extra = Scenarios.Except(declared, StringComparer.Ordinal).ToArray();
      if (missing.Length > 0 || extra.Length > 0)
        throw new InvalidOperationException(
            $"scenario inventory drift — missing from static inventory: {string.Join(", ", missing)}; " +
            $"unexpected static entries: {string.Join(", ", extra)}");
    }
    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
    {
      throw new InvalidOperationException(
          $"tlaplus: scenario inventory validation failed for {projectFile}: {ex.Message}", ex);
    }
  }

  /// <summary>
  /// Fail closed when a source .tla model exists but is not both model
  /// checked (a tlc stage) and trace-conformance checked (a trace stage)
  /// by the pre-commit aggregate. Generated *_TTrace_* files are evidence
  /// artifacts, not source models.
  /// </summary>
  internal void ValidateModelCoverage()
  {
    var formal = _root / "formal";
    var models = formal.GlobFiles("*.tla")
        .Select(p => p.Name)
        // ResultVocab.tla is shared vocabulary (EXTENDS only), not a
        // standalone model with its own Spec.
        .Where(name => !name.Contains("_TTrace_") && name != "ResultVocab.tla")
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToArray();
    if (models.Length == 0)
      throw new InvalidOperationException("tlaplus: no source .tla models found under formal/");

    var tlcModels = new HashSet<string>(StringComparer.Ordinal);
    var traceModels = new HashSet<string>(StringComparer.Ordinal);
    foreach (var component in formal.GlobFiles("component*.json"))
    {
      var document = JsonNode.Parse(component.ReadAllText())?.AsObject()
          ?? throw new InvalidOperationException($"component inventory is not a JSON object: {component}");
      foreach (var stage in (document["stages"] as JsonArray) ?? [])
      {
        var kind = stage?["kind"]?.GetValue<string>();
        foreach (var model in (stage?["models"] as JsonArray) ?? [])
        {
          var name = model?.GetValue<string>();
          if (name is null) continue;
          if (kind == "tlc") tlcModels.Add(name);
          if (kind == "trace") traceModels.Add(name);
        }
      }
    }

    var uncovered = models
        .Where(model => !tlcModels.Contains(model) || !traceModels.Contains(model))
        .ToArray();
    if (uncovered.Length > 0)
      throw new InvalidOperationException(
          "tlaplus: every .tla model must be both model checked (tlc stage) and " +
          "trace-conformance checked (trace stage); uncovered models: " +
          string.Join(", ", uncovered.Select(model =>
              $"{model} (tlc: {tlcModels.Contains(model)}, trace: {traceModels.Contains(model)})")));
  }

  public void RunScenarios(IEnumerable<string> scenarios, bool strict = false)
  {
    ValidateScenarioInventory();
    ValidateModelCoverage();
    var containerRepo = ResolveContainerRepo();
    var runSh = containerRepo / "scripts" / "run.sh";
    var image = ResolveImage(containerRepo);
    var engine = ResolveEngine(image);
    var evidenceRoot = ResolveEvidenceRoot();
    evidenceRoot.CreateDirectory();
    using var invocationLock = AcquireInvocationLock(evidenceRoot);
    EnsureImageFresh(runSh, engine, image, evidenceRoot);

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

  internal AbsolutePath ResolveEvidenceRoot()
  {
    var configured = Environment.GetEnvironmentVariable("TLALINK_EVIDENCE_ROOT");
    return !string.IsNullOrWhiteSpace(configured)
        ? AbsolutePath.Create(configured)
        : _root / "evidence" / "tlaplus-dev";
  }

  internal static FileStream AcquireInvocationLock(AbsolutePath evidenceRoot)
  {
    var path = evidenceRoot / ".tlaplus-invocation.lock";
    for (var attempt = 0; attempt < 2; attempt++)
    {
      try
      {
        var stream = new FileStream(path.ToString(), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        using (var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, 1024, leaveOpen: true))
        {
          writer.Write(Environment.ProcessId);
          writer.Flush();
        }
        return stream;
      }
      catch (IOException ex)
      {
        if (!TryRemoveOrphanedLock(path))
          throw new InvalidOperationException(
              $"tlaplus: another verification invocation is using evidence root {evidenceRoot}", ex);
      }
    }

    throw new InvalidOperationException(
        $"tlaplus: could not acquire evidence invocation lock at {path}");
  }

  private static bool TryRemoveOrphanedLock(AbsolutePath path)
  {
    if (!path.FileExists()) return false;
    string owner;
    try
    {
      owner = path.ReadAllText().Trim();
    }
    catch (IOException)
    {
      return false;
    }

    if (int.TryParse(owner, out var pid) && IsProcessAlive(pid)) return false;
    try
    {
      path.DeleteFile();
      return true;
    }
    catch (IOException)
    {
      return false;
    }
  }

  private static bool IsProcessAlive(int pid)
  {
    try
    {
      using var process = Process.GetProcessById(pid);
      return true;
    }
    catch (ArgumentException)
    {
      return false;
    }
    catch (InvalidOperationException)
    {
      return false;
    }
    catch (System.ComponentModel.Win32Exception)
    {
      return false;
    }
  }

  private void EnsureImageFresh(AbsolutePath runSh, string engine, string image, AbsolutePath evidenceRoot)
  {
    var containerRepo = runSh.Parent.Parent;
    var dockerfile = containerRepo / "Dockerfile";
    if (!dockerfile.FileExists())
      throw new InvalidOperationException($"tlaplus: container Dockerfile missing at {dockerfile}");

    var expectedSourceHash = ComputeSourceHash(containerRepo, runSh);
    var actualSourceHash = ReadImageSourceHash(engine, image);
    if (actualSourceHash != expectedSourceHash)
      throw new InvalidOperationException(
          $"tlaplus: container image '{image}' is stale; rebuild {containerRepo}/scripts/build.sh before verification");

    Log.Information("tlaplus: image {image} source {sourceHash}; running selfcheck", image, actualSourceHash);
    InvokeTlaLink(runSh, engine, image, evidenceRoot, ["selfcheck"], "selfcheck");
  }

  private static string ComputeSourceHash(AbsolutePath containerRepo, AbsolutePath runSh)
  {
    var files = new[] { containerRepo / "Dockerfile", runSh, containerRepo / "pins.env" };
    var input = string.Join("\n", files.Select(Sha256File)) + "\n";
    return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
  }

  private static string ReadImageSourceHash(string engine, string image)
  {
    var psi = new ProcessStartInfo(engine) { RedirectStandardOutput = true, RedirectStandardError = true };
    psi.ArgumentList.Add("image");
    psi.ArgumentList.Add("inspect");
    psi.ArgumentList.Add("--format");
    psi.ArgumentList.Add("{{index .Config.Labels \"tlalink.source.sha256\"}}");
    psi.ArgumentList.Add(image);
    using var process = Process.Start(psi)
        ?? throw new InvalidOperationException($"tlaplus: could not start {engine} image inspect");
    var (stdout, stderr) = DrainProcess(process);
    if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout.Trim()))
      throw new InvalidOperationException(
          $"tlaplus: could not read source fingerprint for image '{image}': {Tail(stderr)}");
    return stdout.Trim();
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
    // Docker exposes image inspect; Podman-compatible engines expose image
    // exists. Both probes prove binary presence, daemon reachability and image presence.
    try
    {
      var psi = new ProcessStartInfo(engine) { RedirectStandardOutput = true, RedirectStandardError = true };
      psi.ArgumentList.Add("image");
      psi.ArgumentList.Add(engine == "docker" ? "inspect" : "exists");
      psi.ArgumentList.Add(image);
      using var process = Process.Start(psi);
      if (process is null) return false;
      DrainProcess(process);
      return process.ExitCode == 0;
    }
    catch (Exception)
    {
      return false;
    }
  }

  /// <summary>
  /// Drains both redirected streams concurrently. Sequential ReadToEnd calls
  /// can deadlock when a child fills stderr while the parent waits for stdout.
  /// </summary>
  internal static (string Stdout, string Stderr) DrainProcess(Process process)
  {
    var stdoutTask = process.StandardOutput.ReadToEndAsync();
    var stderrTask = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    Task.WaitAll(stdoutTask, stderrTask);
    return (stdoutTask.Result, stderrTask.Result);
  }

  // --- The tlalink invocation through the container's own runner ----------

  // Transaction, pipeline, and audit protocol traces use the Docker SQL Server
  // 2022 container for provider-faithful conformance. Other scenarios remain
  // network-isolated.
  internal static string NetworkForScenario(string scenario) =>
      scenario is "transaction" or "pipeline" or "audit" or "smoke" ? "app-network" : "none";

  private void RunScenario(AbsolutePath runSh, string image, string engine,
      AbsolutePath evidence, string scenario, bool strict)
  {
    evidence.CreateOrCleanDirectory();

    // WF001: a run's output directory must be new.
    var previousRun = evidence / "run";
    if (previousRun.DirectoryExists()) previousRun.DeleteDirectory();

    var project = "/workspace/formal/tlalink.project.json";
    var network = NetworkForScenario(scenario);
    var runnerFile = _root / "Task" / "Runner" / "Nuke" / "TlaPlusVerification.cs";
    var runnerSha256 = Sha256File(runnerFile);
    var imageSourceHash = ReadImageSourceHash(engine, image);

    Log.Information("tlaplus[{scenario}]: doctor (engine {engine}, image {image})", scenario, engine, image);
    InvokeTlaLink(runSh, engine, image, evidence,
        ["doctor", "--project", project, "--scenario", scenario], $"{scenario}/doctor", network: network);

    Log.Information("tlaplus[{scenario}]: verification run", scenario);
    InvokeTlaLink(runSh, engine, image, evidence,
        ["run", "--project", project, "--scenario", scenario, "--output", "/evidence/run"],
        $"{scenario}/run", network: network);

    var runnerContext = new JsonObject
    {
      ["schema_version"] = 4,
      ["kind"] = "verification-runner-context",
      ["scenario"] = scenario,
      ["runner_sha256"] = runnerSha256,
      ["engine"] = engine,
      ["image"] = image,
      ["image_source_sha256"] = imageSourceHash,
      ["network"] = network
    };
    (evidence / "run" / "runner-context.json").WriteAllText(runnerContext.ToJsonString());

    Log.Information("tlaplus[{scenario}]: acceptance", scenario);
    var acceptanceFile = evidence / "acceptance.json";
    if (acceptanceFile.FileExists()) acceptanceFile.DeleteFile();
    var acceptExit = InvokeTlaLink(runSh, engine, image, evidence,
        ["accept", "--project", project, "--run", "/evidence/run",
         "--output", "/evidence/acceptance.json", "--format", "summary"],
        $"{scenario}/accept", expectNonZero: true, network: network);

    if (acceptanceFile.FileExists())
    {
      ValidateAcceptanceEvidence(acceptanceFile, evidence, scenario);
      ValidateRunnerContext(evidence, scenario, engine, image, network, runnerSha256, imageSourceHash);
    }

    switch (acceptExit)
    {
      case 0:
        RequireAccepted(acceptanceFile, scenario);
        Log.Information("tlaplus[{scenario}]: acceptance: ACCEPTED", scenario);
        break;
      case 1:
        RequireNotAccepted(acceptanceFile, scenario);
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
        {
          var reportText = acceptanceFile.FileExists() ? acceptanceFile.ReadAllText() : string.Empty;
          var codes = ExtractDiagnosticCodes(reportText);
          throw new InvalidOperationException(
              $"tlaplus[{scenario}]: acceptance exited {acceptExit} (stale/incomplete)" +
              (codes.Count > 0 ? $" — diagnostics: {string.Join(", ", codes)}" : string.Empty) +
              (reportText.Length > 0 ? $" — {Tail(reportText)}" : $" — report missing at {acceptanceFile}"));
        }
    }

    Log.Information("tlaplus[{scenario}]: evidence preserved at {evidence} (run/ + acceptance.json)",
        scenario, evidence);
  }

  internal void ValidateRunnerContext(AbsolutePath evidence, string scenario, string engine,
      string image, string network, string runnerSha256, string imageSourceHash)
  {
    var contextFile = evidence / "run" / "runner-context.json";
    if (!contextFile.FileExists())
      throw new InvalidOperationException($"tlaplus[{scenario}]: runner context missing at {contextFile}");

    JsonObject context;
    try
    {
      context = JsonNode.Parse(contextFile.ReadAllText())?.AsObject()
          ?? throw new InvalidOperationException("runner context is not a JSON object");
    }
    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
    {
      throw new InvalidOperationException($"tlaplus[{scenario}]: runner context unreadable at {contextFile}: {ex.Message}", ex);
    }

    void Require(string property, string expected)
    {
      if (RequireReportString(context, property, contextFile, scenario) != expected)
        throw new InvalidOperationException($"tlaplus[{scenario}]: runner context {property} is stale");
    }

    Require("kind", "verification-runner-context");
    Require("scenario", scenario);
    Require("runner_sha256", runnerSha256);
    Require("engine", engine);
    Require("image", image);
    Require("image_source_sha256", imageSourceHash);
    Require("network", network);

    var currentRunnerFile = _root / "Task" / "Runner" / "Nuke" / "TlaPlusVerification.cs";
    if (Sha256File(currentRunnerFile) != runnerSha256)
      throw new InvalidOperationException($"tlaplus[{scenario}]: verification runner changed after the run");
    if (ReadImageSourceHash(engine, image) != imageSourceHash)
      throw new InvalidOperationException($"tlaplus[{scenario}]: verification image changed after the run");
    if (NetworkForScenario(scenario) != network)
      throw new InvalidOperationException($"tlaplus[{scenario}]: verification network configuration changed after the run");
  }

  internal void ValidateAcceptanceEvidence(AbsolutePath acceptanceFile, AbsolutePath evidence, string scenario)
  {
    var report = ParseReport(acceptanceFile, scenario);
    var runFile = evidence / "run" / "run.json";
    if (!runFile.FileExists())
      throw new InvalidOperationException($"tlaplus[{scenario}]: run receipt missing at {runFile}");

    JsonObject run;
    try
    {
      run = JsonNode.Parse(runFile.ReadAllText())?.AsObject()
          ?? throw new InvalidOperationException("run receipt is not a JSON object");
    }
    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
    {
      throw new InvalidOperationException($"tlaplus[{scenario}]: run receipt unreadable at {runFile}: {ex.Message}", ex);
    }

    if (RequireReportString(report, "project", acceptanceFile, scenario) !=
        RequireReportString(run, "project", runFile, scenario))
      throw new InvalidOperationException($"tlaplus[{scenario}]: acceptance project does not match the run receipt");
    if (RequireReportString(report, "scenario", acceptanceFile, scenario) != scenario ||
        RequireReportString(run, "scenario", runFile, scenario) != scenario)
      throw new InvalidOperationException($"tlaplus[{scenario}]: acceptance scenario does not match the run receipt");
    if (RequireReportString(report, "run_sha256", acceptanceFile, scenario) != Sha256File(runFile))
      throw new InvalidOperationException($"tlaplus[{scenario}]: acceptance run_sha256 does not match run.json");
    if (RequireReportString(run, "execution_status", runFile, scenario) != "completed")
      throw new InvalidOperationException($"tlaplus[{scenario}]: run receipt is not complete");

    var projectFile = _root / "formal" / "tlalink.project.json";
    var requirementsFile = _root / "formal" / "verification" / "requirements.json";
    if (RequireReportString(run, "project_sha256", runFile, scenario) != Sha256File(projectFile))
      throw new InvalidOperationException($"tlaplus[{scenario}]: run project_sha256 is stale");
    if (RequireReportString(run, "requirements_sha256", runFile, scenario) != Sha256File(requirementsFile))
      throw new InvalidOperationException($"tlaplus[{scenario}]: run requirements_sha256 is stale");
    ValidateRunStages(run, evidence, scenario, runFile);

    var expectedRequirements = ReadRequirementIds(scenario);
    var actualRequirements = ((JsonArray)report["requirements"]!)
        .Select(requirement => requirement!["id"]!.GetValue<string>())
        .ToArray();
    if (actualRequirements.Distinct(StringComparer.Ordinal).Count() != actualRequirements.Length ||
        !actualRequirements.ToHashSet(StringComparer.Ordinal).SetEquals(expectedRequirements))
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: acceptance requirement inventory does not match the declared policy");

    var expectedReviews = ReadReviewObligations(scenario);
    var actualReviews = ((JsonArray)report["reviews"]!)
        .Select(review => review!["obligation"]!.GetValue<string>())
        .ToArray();
    if (actualReviews.Distinct(StringComparer.Ordinal).Count() != actualReviews.Length ||
        !actualReviews.ToHashSet(StringComparer.Ordinal).SetEquals(expectedReviews))
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: acceptance review inventory does not match the declared policy");

    foreach (var review in (JsonArray)report["reviews"]!)
      ValidateReviewDecision(review, acceptanceFile, scenario);
  }

  private void ValidateRunStages(JsonObject run, AbsolutePath evidence, string scenario, AbsolutePath runFile)
  {
    var expected = ReadStageExpectations(scenario);
    var stages = run["stages"] as JsonArray ?? [];
    var actualIds = stages
        .Select(stage => stage?["id"]?.GetValue<string>())
        .Where(id => id is not null)
        .Select(id => id!)
        .ToArray();
    if (actualIds.Distinct(StringComparer.Ordinal).Count() != actualIds.Length ||
        !actualIds.ToHashSet(StringComparer.Ordinal).SetEquals(expected.Keys))
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: run stage inventory does not match the declared policy");

    foreach (var node in stages)
    {
      if (node is not JsonObject stage)
        throw new InvalidOperationException($"tlaplus[{scenario}]: run stage is not an object");
      var id = RequireReportString(stage, "id", runFile, scenario);
      if (RequireReportString(stage, "execution_status", runFile, scenario) != "completed")
        throw new InvalidOperationException($"tlaplus[{scenario}]: stage {id} is incomplete");
      if (RequireReportString(stage, "outcome", runFile, scenario) != expected[id])
        throw new InvalidOperationException($"tlaplus[{scenario}]: stage {id} has an unexpected outcome");
      var evidenceName = RequireReportString(stage, "evidence", runFile, scenario);
      var evidencePath = evidence / "run" / evidenceName;
      if (!evidencePath.FileExists() ||
          Sha256File(evidencePath) != RequireReportString(stage, "sha256", runFile, scenario))
        throw new InvalidOperationException($"tlaplus[{scenario}]: stage {id} evidence hash does not match");
    }
  }

  private Dictionary<string, string> ReadStageExpectations(string scenario)
  {
    var path = _root / "formal" / "verification" / "requirements.json";
    var document = JsonNode.Parse(path.ReadAllText())?.AsObject()
        ?? throw new InvalidOperationException($"requirements manifest is not a JSON object: {path}");
    return document["requirements"]!.AsArray()
        .Where(requirement => requirement?["scenario"]?.GetValue<string>() == scenario)
        .ToDictionary(
            requirement => requirement!["stage"]!.GetValue<string>(),
            requirement => requirement!["expected"]!.GetValue<string>(),
            StringComparer.Ordinal);
  }

  private HashSet<string> ReadRequirementIds(string scenario)
  {
    var path = _root / "formal" / "verification" / "requirements.json";
    var document = JsonNode.Parse(path.ReadAllText())?.AsObject()
        ?? throw new InvalidOperationException($"requirements manifest is not a JSON object: {path}");
    return document["requirements"]!.AsArray()
        .Where(requirement => requirement?["scenario"]?.GetValue<string>() == scenario)
        .Select(requirement => requirement!["id"]!.GetValue<string>())
        .ToHashSet(StringComparer.Ordinal);
  }

  private HashSet<string> ReadReviewObligations(string scenario)
  {
    var path = _root / "formal" / "verification" / "requirements.json";
    var document = JsonNode.Parse(path.ReadAllText())?.AsObject()
        ?? throw new InvalidOperationException($"requirements manifest is not a JSON object: {path}");
    return document["requirements"]!.AsArray()
        .Where(requirement => requirement?["scenario"]?.GetValue<string>() == scenario)
        .SelectMany(requirement => (requirement!["reviews"] as JsonArray ?? [])
            .Select(review => review!.GetValue<string>()))
        .ToHashSet(StringComparer.Ordinal);
  }

  private void ValidateReviewDecision(JsonNode? node, AbsolutePath acceptanceFile, string scenario)
  {
    if (node is not JsonObject review)
      throw new InvalidOperationException($"tlaplus[{scenario}]: review entry is not an object");
    var obligation = RequireReportString(review, "obligation", acceptanceFile, scenario);
    var status = RequireReportString(review, "status", acceptanceFile, scenario);
    if (status is not ("pending" or "accepted" or "rejected")) return;
    if (review["decision"] is not JsonObject decision)
      throw new InvalidOperationException($"tlaplus[{scenario}]: review {obligation} has no decision object");
    if (RequireReportString(decision, "origin", acceptanceFile, scenario) != "human")
      throw new InvalidOperationException($"tlaplus[{scenario}]: review {obligation} is not human-origin");
    if (RequireReportString(decision, "disposition", acceptanceFile, scenario) != status)
      throw new InvalidOperationException($"tlaplus[{scenario}]: review {obligation} disposition does not match its status");
    if (RequireReportString(decision, "obligation", acceptanceFile, scenario) != obligation)
      throw new InvalidOperationException($"tlaplus[{scenario}]: review obligation identity mismatch");
    RequireReportString(decision, "obligation_sha256", acceptanceFile, scenario);
    if (decision["fingerprints"] is not JsonObject fingerprints)
      throw new InvalidOperationException($"tlaplus[{scenario}]: review {obligation} has no fingerprint map");

    foreach (var fingerprint in fingerprints)
    {
      if (fingerprint.Value is not JsonValue value ||
          !value.TryGetValue<string>(out var expected) || string.IsNullOrWhiteSpace(expected))
        throw new InvalidOperationException($"tlaplus[{scenario}]: review {obligation} has an invalid fingerprint");
#pragma warning disable NUKE002
      var path = Path.GetFullPath(Path.Combine((_root / "formal").ToString(), fingerprint.Key));
      var absolutePath = AbsolutePath.Create(path);
#pragma warning restore NUKE002
      if (!absolutePath.FileExists() || Sha256File(absolutePath) != expected)
        throw new InvalidOperationException(
            $"tlaplus[{scenario}]: review {obligation} fingerprint is stale for {fingerprint.Key}");
    }
  }

  private static string Sha256File(AbsolutePath path) =>
      Convert.ToHexString(SHA256.HashData(path.ReadAllBytes())).ToLowerInvariant();

  internal static void RequireAccepted(AbsolutePath acceptanceFile, string scenario)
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

    var requirements = (JsonArray)report["requirements"]!;
    var unsatisfied = requirements
        .Count(requirement => requirement?["status"]?.GetValue<string>() == "unsatisfied");
    if (unsatisfied > 0)
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: accepted report contains {unsatisfied} unsatisfied requirements");

    var missingEntries = requirements
        .Sum(requirement => ((JsonArray)requirement!["missing"]!).Count);
    if (missingEntries > 0)
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: accepted report contains {missingEntries} missing-evidence entries");

    var diagnostics = (JsonArray)report["diagnostics"]!;
    if (diagnostics.Count > 0)
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: accepted report contains {diagnostics.Count} diagnostics");

    var reviews = (JsonArray)report["reviews"]!;
    var unacceptableReviews = reviews.Count(
        review => review?["status"]?.GetValue<string>() != "accepted");
    if (unacceptableReviews > 0)
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: accepted report contains {unacceptableReviews} non-accepted reviews");
  }

  internal static void RequireNotAccepted(AbsolutePath acceptanceFile, string scenario)
  {
    var report = ParseReport(acceptanceFile, scenario);
    var status = report["acceptance_status"]?.GetValue<string>();
    if (status != "not-accepted")
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: acceptance exited 1 but the report status is '{status}'");

    var unsatisfied = ((JsonArray)report["requirements"]!)
        .Count(requirement => requirement?["status"]?.GetValue<string>() == "unsatisfied");
    if (unsatisfied == 0)
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: not-accepted report contains no unsatisfied requirements");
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
      if (missing is null || missing.Count == 0)
      {
        problems.Add($"requirement {node?["id"]?.GetValue<string>()} has no missing evidence");
        continue;
      }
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

    JsonObject report;
    try
    {
      report = JsonNode.Parse(acceptanceFile.ReadAllText())?.AsObject()
          ?? throw new InvalidOperationException("acceptance report is not a JSON object");
    }
    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
    {
      throw new InvalidOperationException(
          $"tlaplus[{scenario}]: acceptance report unreadable at {acceptanceFile}: {ex.Message}", ex);
    }

    ValidateReport(report, acceptanceFile, scenario);
    return report;
  }

  private static void ValidateReport(JsonObject report, AbsolutePath acceptanceFile, string scenario)
  {
    if (report["schema_version"] is not JsonValue version ||
        !version.TryGetValue<int>(out var schemaVersion) || schemaVersion != 4)
      throw ReportError(acceptanceFile, scenario, "schema_version must be 4");

    RequireReportString(report, "kind", acceptanceFile, scenario);
    if (report["kind"]!.GetValue<string>() != "acceptance-result")
      throw ReportError(acceptanceFile, scenario, "kind must be acceptance-result");
    RequireReportString(report, "project", acceptanceFile, scenario);
    if (RequireReportString(report, "scenario", acceptanceFile, scenario) != scenario)
      throw ReportError(acceptanceFile, scenario, "scenario does not match the requested scenario");
    RequireReportString(report, "run_sha256", acceptanceFile, scenario);

    if (RequireReportString(report, "execution_status", acceptanceFile, scenario) != "completed")
      throw ReportError(acceptanceFile, scenario, "execution_status must be completed");
    if (RequireReportString(report, "archive_status", acceptanceFile, scenario) != "consistent")
      throw ReportError(acceptanceFile, scenario, "archive_status must be consistent");
    if (RequireReportString(report, "current_applicability", acceptanceFile, scenario) != "current")
      throw ReportError(acceptanceFile, scenario, "current_applicability must be current");

    var acceptanceStatus = RequireReportString(report, "acceptance_status", acceptanceFile, scenario);
    if (acceptanceStatus is not ("accepted" or "not-accepted"))
      throw ReportError(acceptanceFile, scenario, $"invalid acceptance_status '{acceptanceStatus}'");

    var requirements = RequireReportArray(report, "requirements", acceptanceFile, scenario);
    if (requirements.Count == 0)
      throw ReportError(acceptanceFile, scenario, "requirements must not be empty");
    foreach (var node in requirements)
    {
      if (node is not JsonObject requirement)
        throw ReportError(acceptanceFile, scenario, "each requirement must be an object");
      RequireReportString(requirement, "id", acceptanceFile, scenario);
      var status = RequireReportString(requirement, "status", acceptanceFile, scenario);
      if (status is not ("satisfied" or "unsatisfied"))
        throw ReportError(acceptanceFile, scenario, $"invalid requirement status '{status}'");
      var missing = RequireReportArray(requirement, "missing", acceptanceFile, scenario);
      foreach (var item in missing)
        if (item is not JsonValue value || !value.TryGetValue<string>(out _))
          throw ReportError(acceptanceFile, scenario, "requirement missing entries must be strings");
    }

    var diagnostics = RequireReportArray(report, "diagnostics", acceptanceFile, scenario);
    foreach (var node in diagnostics)
    {
      if (node is not JsonObject diagnostic)
        throw ReportError(acceptanceFile, scenario, "each diagnostic must be an object");
      RequireReportString(diagnostic, "code", acceptanceFile, scenario);
      RequireReportString(diagnostic, "message", acceptanceFile, scenario);
    }

    var reviews = RequireReportArray(report, "reviews", acceptanceFile, scenario);
    foreach (var node in reviews)
    {
      if (node is not JsonObject review)
        throw ReportError(acceptanceFile, scenario, "each review must be an object");
      RequireReportString(review, "obligation", acceptanceFile, scenario);
      RequireReportString(review, "status", acceptanceFile, scenario);
    }
  }

  private static string RequireReportString(
      JsonObject report, string property, AbsolutePath acceptanceFile, string scenario)
  {
    if (report[property] is not JsonValue value ||
        !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
      throw ReportError(acceptanceFile, scenario, $"{property} must be a non-empty string");
    return text;
  }

  private static JsonArray RequireReportArray(
      JsonObject report, string property, AbsolutePath acceptanceFile, string scenario) =>
      report[property] as JsonArray
      ?? throw ReportError(acceptanceFile, scenario, $"{property} must be an array");

  private static InvalidOperationException ReportError(
      AbsolutePath acceptanceFile, string scenario, string message) =>
      new($"tlaplus[{scenario}]: invalid acceptance report at {acceptanceFile}: {message}");

  /// <summary>
  /// One tlalink command through the container's runner. Returns the process
  /// exit code; the JSON report on stdout is parsed for the phase log (the
  /// entrypoint prints a selfcheck line before the JSON — parse from the
  /// first brace). A non-zero exit throws with the diagnostic codes named,
  /// unless the caller expects a non-zero exit (acceptance classification).
  /// </summary>
  private int InvokeTlaLink(AbsolutePath runSh, string engine, string image, AbsolutePath evidence,
      string[] arguments, string phase, bool expectNonZero = false, string network = "none")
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
    psi.ArgumentList.Add(network);
    psi.ArgumentList.Add("--");
    foreach (var argument in arguments) psi.ArgumentList.Add(argument);

    using var process = Process.Start(psi)
        ?? throw new InvalidOperationException($"tlaplus[{phase}]: could not start {runSh}");

    var (stdout, stderr) = DrainProcess(process);

    if (process.ExitCode != 0)
    {
      var codes = ExtractDiagnosticCodes(stdout);
      if (!expectNonZero)
      {
        throw new InvalidOperationException(
            $"tlaplus[{phase}]: {runSh} exited {process.ExitCode}" +
            (codes.Count > 0 ? $" — diagnostics: {string.Join(", ", codes)}" : string.Empty) +
            (stderr.Length > 0 ? $" — {Tail(stderr)}" : string.Empty));
      }

      Log.Debug(
          "tlaplus[{phase}]: exit {code}; diagnostics {diagnostics}; stderr {stderr} (expected non-zero — classified by the caller)",
          phase, process.ExitCode, string.Join(", ", codes), Tail(stderr));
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

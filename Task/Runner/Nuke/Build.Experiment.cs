using System.Text;
using System.Text.Json;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tooling;
using Serilog;

public partial class Build
{
  [Parameter("Agent timeout in seconds (0 = no limit, the operator's standing instruction)")]
  internal readonly int ExperimentTimeout;

  [Parameter("Required dsh profile used for the experiment agent")]
  internal readonly string? ExperimentAgentProfile;

  [Parameter("Base directory for experiment workspaces")]
  internal readonly AbsolutePath? ExperimentWorkspaceBase;

  [Parameter("Commit to export as the frozen starter (default: HEAD)")]
  internal readonly string? ExperimentStarterSha;

  [Parameter("Task prompt file relative to the repo root")]
  internal readonly string? ExperimentPromptFile;

  [Parameter("Baseline results file relative to the repo root (empty = default)")]
  internal readonly string? ExperimentBaselineFile;

  [Parameter("Delete the workspace after the run instead of preserving it")]
  internal readonly bool ExperimentDelete;

  private static readonly (string Suite, string Collection)[] ExperimentPostmanSuites =
  {
    ("TestServerPostmanAuth", "Auth"),
    ("TestServerPostmanProfiles", "Profiles"),
    ("TestServerPostmanArticlesEmpty", "ArticlesEmpty"),
    ("TestServerPostmanArticle", "Article"),
    ("TestServerPostmanFeedAndArticles", "FeedAndArticles"),
  };

  // NOTE: the full E2E suite's namespace list lives in
  // Infra/docker-compose.e2e-full-suite.yml (applied last by TestE2e, because
  // docker compose replaces sequence values across -f files). The tier
  // overlays in Test/e2e/ are used by the per-tier TestE2e* targets only.

  internal Target RunExperiment => _ => _
      .Description("Run one RealWorld benchmark experiment: export the frozen starter, launch the dsh headless agent, run the six evaluation suites, parse and score")
      .DependsOn(BenchmarkPreflightChecks)
      .Executes(() =>
      {
        // Host ports are resolved deterministically by the nuke tooling:
        // GetWorktreeEnvVars -> ResolvePort (operator PORT_* env wins, else
        // bucketed base + occupancy probe) / ResolvePinnedPort (PORT_SQL).
        // The old here-seeded 5100/5101/9190 overrides are gone — the base map
        // now lives in Build.Worktree.cs and probes around whatever the host
        // holds (mlflow :5000, engine-prometheus :9090, leftover stacks), so
        // the starting point is clean before the run kicks off. Operator-set
        // PORT_* still win via ResolvePort's env check.

        var runId = $"run-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}";
        var workspaceBase = ExperimentWorkspaceBase is null
            ? (AbsolutePath)"/tmp/harness-runs"
            : ExperimentWorkspaceBase;
        var runDir = workspaceBase / runId;
        var workspace = runDir / "workspace";
        var resultsFile = (AbsolutePath)(runDir + "-results.json");
        var trajectoryFile = (AbsolutePath)(runDir + "-trajectory.jsonl");
        var agentLog = (AbsolutePath)(runDir + "-agent-output.log");

        var promptFile = RootDirectory / (string.IsNullOrWhiteSpace(ExperimentPromptFile)
            ? "scripts/starter-prompt-local.md"
            : ExperimentPromptFile);
        if (!promptFile.FileExists())
        {
          throw new Exception($"Prompt file not found: {promptFile}");
        }

        var starterSha = string.IsNullOrWhiteSpace(ExperimentStarterSha)
            ? ExperimentRunQuiet(RootDirectory, "git", "rev-parse HEAD")
            : ExperimentStarterSha;

        Log.Information("=== Experiment: {RunId} ===", runId);
        Log.Information("Workspace: {Workspace}", workspace);
        if (ExperimentTimeout > 0)
        {
          Log.Information("Timeout: {Timeout}s", ExperimentTimeout);
        }
        else
        {
          Log.Information("Timeout: none (agent runs until it finishes)");
        }

        // --- Export the starter into a fresh, independent repository ----------
        workspace.CreateDirectory();
        var archivePsi = new System.Diagnostics.ProcessStartInfo
        {
          FileName = "git",
          Arguments = $"archive {starterSha}",
          WorkingDirectory = (string)RootDirectory,
          RedirectStandardOutput = true,
          UseShellExecute = false,
        };
        var tarPsi = new System.Diagnostics.ProcessStartInfo
        {
          FileName = "tar",
          Arguments = $"-x -C {workspace}",
          WorkingDirectory = (string)RootDirectory,
          RedirectStandardInput = true,
          UseShellExecute = false,
        };
        using var archiveProc = System.Diagnostics.Process.Start(archivePsi)!;
        using var tarProc = System.Diagnostics.Process.Start(tarPsi)!;
        archiveProc.StandardOutput.BaseStream.CopyTo(tarProc.StandardInput.BaseStream);
        tarProc.StandardInput.Close();
        archiveProc.WaitForExit();
        tarProc.WaitForExit();
        if (archiveProc.ExitCode != 0 || tarProc.ExitCode != 0)
        {
          throw new Exception($"git archive/tar export failed (archive={archiveProc.ExitCode}, tar={tarProc.ExitCode})");
        }

        // Historical experiment records are controller artifacts, not starter state.
        var iterationsFile = workspace / "iterations.jsonl";
        if (iterationsFile.FileExists())
        {
          iterationsFile.DeleteFile();
        }

        var scoresFile = workspace / "SCORES.csv";
        if (scoresFile.FileExists())
        {
          scoresFile.DeleteFile();
        }

        ExperimentRun(workspace, "git", "init -q -b experiment");
        ExperimentRun(workspace, "git", "config user.name \"Experiment Agent\"");
        ExperimentRun(workspace, "git", "config user.email agent@experiment.local");

        // The fresh repo inherits the host's source-hygiene pre-commit hook
        // (~/.git-template). The starter snapshot legitimately contains these
        // two files; record the exceptions for the snapshot commit.
        (workspace / "source-hygiene.allow").WriteAllText(
            "# Starter-snapshot exceptions for the source-hygiene gate.\n"
            + "App/Server/icon.png\n"
            + "Docs/agentic-engineering-principles/primary-sources/harness-engineering-openai.pdf\n");

        ExperimentRun(workspace, "git", "add -A");
        ExperimentRun(workspace, "git", "commit -q -m \"starter: frozen prepared starter state (" + starterSha + ")\"");
        var baseSha = ExperimentRunQuiet(workspace, "git", "rev-parse HEAD");
        Log.Information("Workspace initialised at {Workspace} (starter {Starter} -> {Base})", workspace, starterSha, baseSha);

        // --- Compose the task prompt -------------------------------------------
        var prompt = new StringBuilder(promptFile.ReadAllText());
        var baselineFile = RootDirectory / (string.IsNullOrWhiteSpace(ExperimentBaselineFile)
            ? "Docs/benchmark-baseline.md"
            : ExperimentBaselineFile);
        if (baselineFile.FileExists())
        {
          prompt.AppendLine();
          prompt.AppendLine("## Baseline test results (starter state)");
          prompt.AppendLine();
          prompt.AppendLine(baselineFile.ReadAllText());
        }

        // --- Launch the agent ---------------------------------------------------
        var agentProfile = ExperimentAgentProfileName(ExperimentAgentProfile);
        var startTime = DateTime.UtcNow;
        Log.Information("Starting local agent (profile: {Profile})...", agentProfile);
        if (ExperimentTimeout > 0)
        {
          Log.Information("Starting local agent (timeout: {Timeout}s)...", ExperimentTimeout);
        }
        else
        {
          Log.Information("Starting local agent (no time limit)...");
        }

        var agentExit = ExperimentRunAgent(workspace, prompt.ToString(), trajectoryFile, agentLog, ExperimentTimeout, agentProfile);
        var agentDuration = (int)(DateTime.UtcNow - startTime).TotalSeconds;
        Log.Information("Agent completed in {Seconds}s (exit code: {ExitCode})", agentDuration, agentExit);

        // --- Collect agent commits ----------------------------------------------
        var commitsOutput = ExperimentRunQuiet(workspace, "git", "log --oneline " + baseSha + "..HEAD");
        var commits = commitsOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // --- Run the six evaluation suites --------------------------------------
        // Each target runs PathsCleanDirectories which wipes Reports; save each
        // newman report before the next suite erases it.
        Log.Information("Running test suites...");
        var suiteExitCodes = new Dictionary<string, int>();
        var savedReports = runDir / "reports";
        foreach (var (suite, collection) in ExperimentPostmanSuites)
        {
          Log.Information("  Running {Suite}...", suite);
          var suiteExit = ExperimentRunSuite(workspace, suite, (AbsolutePath)(runDir + "-suite-" + suite + ".log"));
          suiteExitCodes[suite] = suiteExit;
          Log.Information("  {Suite}: exit {Exit}", suite, suiteExit);

          var report = workspace / "Reports" / "Test" / "Postman" / collection / "Results" / "newman-report.json";
          if (report.FileExists())
          {
            var saved = savedReports / collection / "Results" / "newman-report.json";
            saved.Parent.CreateDirectory();
            saved.WriteAllText(report.ReadAllText());
            Log.Information("  Saved {Collection} report", collection);
          }
        }

        Log.Information("  Running TestE2e...");
        suiteExitCodes["TestE2e"] = ExperimentRunSuite(workspace, "TestE2e", (AbsolutePath)(runDir + "-suite-TestE2e.log"));
        Log.Information("  TestE2e: exit {Exit}", suiteExitCodes["TestE2e"]);

        // TestE2e's PathsCleanDirectories runs at ITS start, but TestServer's
        // runs after and wipes Reports/Test/e2e too — save the E2E TRX now,
        // before TestServer erases it (run-20261214-063806 lost it this way:
        // 53 tests ran, parse saw "missing").
        var e2eTrx = workspace / "Reports" / "Test" / "e2e" / "Results" / "e2e-results.trx";
        var savedE2eTrx = savedReports / "e2e" / "Results" / "e2e-results.trx";
        if (e2eTrx.FileExists())
        {
          savedE2eTrx.Parent.CreateDirectory();
          savedE2eTrx.WriteAllText(e2eTrx.ReadAllText());
          Log.Information("  Saved E2E TRX report");
        }

        // --- Code coverage (TestServer: xUnit + coverlet + ReportGenerator) -----
        // Not one of the six scored suites, but the benchmark's coverage record:
        // run it after the scored suites so its Reports/ output cannot overwrite
        // a saved newman report, and capture the line-rate from the generated
        // coverage summary into results.json.
        Log.Information("  Running TestServer (code coverage)...");
        suiteExitCodes["TestServer"] = ExperimentRunSuite(workspace, "TestServer", (AbsolutePath)(runDir + "-suite-TestServer.log"));
        Log.Information("  TestServer: exit {Exit}", suiteExitCodes["TestServer"]);

        var coveragePercent = ExperimentReadCoveragePercent(workspace);
        if (coveragePercent.HasValue)
        {
          Log.Information("  Code coverage: {Coverage}%", coveragePercent.Value);
        }
        else
        {
          Log.Warning("  Code coverage: no coverage.cobertura.xml found after TestServer");
        }

        // Copy saved reports back so parse-results.sh finds them.
        foreach (var (_, collection) in ExperimentPostmanSuites)
        {
          var saved = savedReports / collection / "Results" / "newman-report.json";
          if (saved.FileExists())
          {
            var target = workspace / "Reports" / "Test" / "Postman" / collection / "Results" / "newman-report.json";
            target.Parent.CreateDirectory();
            target.WriteAllText(saved.ReadAllText());
          }
        }

        if (savedE2eTrx.FileExists())
        {
          var target = workspace / "Reports" / "Test" / "e2e" / "Results" / "e2e-results.trx";
          target.Parent.CreateDirectory();
          target.WriteAllText(savedE2eTrx.ReadAllText());
        }

        var totalDuration = (int)(DateTime.UtcNow - startTime).TotalSeconds;

        // --- Parse, analyse, write results --------------------------------------
        Log.Information("Parsing results...");
        var testResults = ExperimentRunCapture(workspace, "bash", "scripts/parse-results.sh .");
        Log.Information("Analyzing action log...");
        var actionLog = ExperimentRunCapture(workspace, "bash", "scripts/analyze-experiment.sh . " + baseSha);

        WriteExperimentResults(
            resultsFile,
            runId,
            agentDuration,
            totalDuration,
            agentExit,
            agentProfile,
            starterSha,
            baseSha,
            commits,
            suiteExitCodes,
            testResults,
            actionLog,
            workspace,
            trajectoryFile,
            coveragePercent);
        Log.Information("Results written to {Results}", resultsFile);

        // --- Cleanup --------------------------------------------------------------
        if (ExperimentDelete)
        {
          Log.Information("Cleaning up workspace...");
          workspace.DeleteDirectory();
          Log.Information("Workspace cleaned up (trajectory, reports and results kept in {RunDir})", runDir);
        }
        else
        {
          Log.Information("Workspace preserved at {Workspace}", workspace);
        }

        Log.Information("=== Experiment {RunId} complete ===", runId);
        Log.Information("Duration: agent={Agent}s total={Total}s", agentDuration, totalDuration);
        Log.Information("Results: {Results}", resultsFile);
      });

  /// <summary>Validates and normalizes the dsh profile name.</summary>
  internal static string ExperimentAgentProfileName(string? profile)
  {
    if (string.IsNullOrWhiteSpace(profile))
    {
      throw new ArgumentException("Missing required --experiment-agent-profile.", nameof(profile));
    }

    var profileName = profile.Trim();
    if (!System.Text.RegularExpressions.Regex.IsMatch(profileName, "^[A-Za-z0-9_.-]+$"))
    {
      throw new ArgumentException("Invalid dsh profile name.", nameof(profile));
    }

    return profileName;
  }

  /// <summary>Builds the dsh command for the selected profile.</summary>
  internal static string ExperimentAgentCommand(string? profile, int timeout)
  {
    var prefix = timeout > 0 ? $"timeout {timeout} " : string.Empty;
    return prefix + "dsh --profile " + ExperimentAgentProfileName(profile) + " --json";
  }

  /// <summary>Runs the selected dsh agent in the workspace, streaming the prompt
  /// on stdin and preserving the trajectory as NDJSON. Returns the exit code
  /// (124 = timeout).</summary>
  private static int ExperimentRunAgent(AbsolutePath workspace, string prompt, AbsolutePath trajectory, AbsolutePath agentLog, int timeout, string profile)
  {
    trajectory.Parent.CreateDirectory();
    agentLog.Parent.CreateDirectory();

    var command = ExperimentAgentCommand(profile, timeout);

    // The dsh provider routes reference LLAMA_API_KEY (the local servers are
    // keyless; the launcher scripts export the placeholder the same way).
    // Also pass PATH/HOME so dsh and its npx cache are findable, and the
    // permission-mode default so the run is clean regardless of the
    // operator's environment.
    var envLines = new List<string>
    {
        "export LLAMA_API_KEY=\"" + (Environment.GetEnvironmentVariable("LLAMA_API_KEY") ?? "local") + "\"",
        "export DSH_PERMISSION_MODE=\"" + (Environment.GetEnvironmentVariable("DSH_PERMISSION_MODE") ?? "danger-full-access") + "\"",
    };
    var path = Environment.GetEnvironmentVariable("PATH");
    if (!string.IsNullOrEmpty(path))
    {
      envLines.Add("export PATH=\"" + path + "\"");
    }

    var fullCommand = string.Join("; ", envLines) + "; " + command;

    var psi = new System.Diagnostics.ProcessStartInfo
    {
      FileName = "/bin/bash",
      Arguments = "-c " + QuoteForShell(fullCommand),
      WorkingDirectory = (string)workspace,
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };

    using var process = System.Diagnostics.Process.Start(psi)!;
    process.StandardInput.Write(prompt);
    process.StandardInput.Close();
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    trajectory.WriteAllText(stdout.Result);
    agentLog.WriteAllText(stderr.Result);
    return process.ExitCode;
  }

  private static int ExperimentRunSuite(AbsolutePath workspace, string suite, AbsolutePath logFile)
  {
    logFile.Parent.CreateDirectory();

    // Docker socket access: the session's supplementary groups carry the
    // docker group (fixed at the environment level 2026-12-16 — user@1000
    // restarted after the Dec-13 docker install; before that, stale sessions
    // needed a `newgrp docker` re-exec guard here, now removed as dead).
    var command = suite + " --agent";

    var psi = new System.Diagnostics.ProcessStartInfo
    {
      FileName = "/bin/bash",
      Arguments = "-c " + QuoteForShell("cd '" + (string)workspace + "' && ./build.sh " + command),
      WorkingDirectory = (string)workspace,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    using var process = System.Diagnostics.Process.Start(psi)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    logFile.WriteAllText(stdout.Result + stderr.Result);
    return process.ExitCode;
  }

  private static void ExperimentRun(AbsolutePath cwd, string tool, string args)
  {
    var psi = new System.Diagnostics.ProcessStartInfo
    {
      FileName = tool,
      Arguments = args,
      WorkingDirectory = (string)cwd,
      UseShellExecute = false,
    };
    using var process = System.Diagnostics.Process.Start(psi)!;
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
      throw new Exception(tool + " " + args + " failed with exit code " + process.ExitCode + " in " + cwd);
    }
  }

  private static string ExperimentRunQuiet(AbsolutePath cwd, string tool, string args)
  {
    var process = ProcessTasks.StartProcess(tool, args, workingDirectory: cwd, logOutput: false);
    process.WaitForExit();
    return string.Join('\n', process.Output.Where(o => o.Type == OutputType.Std).Select(o => o.Text.Trim()));
  }

  private static string ExperimentRunCapture(AbsolutePath cwd, string tool, string args)
  {
    var process = ProcessTasks.StartProcess(tool, args, workingDirectory: cwd, logOutput: false);
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
      return "{}";
    }

    var text = string.Join('\n', process.Output.Where(o => o.Type == OutputType.Std).Select(o => o.Text));
    return string.IsNullOrWhiteSpace(text) ? "{}" : text;
  }

  private static string QuoteForShell(string value)
  {
    // ProcessStartInfo.Arguments is parsed by the OS, not a shell — wrap in
    // double quotes and escape inner double quotes and backslashes.
    return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
  }

  /// <summary>Reads the overall line-rate (0-100) from the cobertura coverage
  /// reports TestServer generates. The solution has two test projects, so
  /// dotnet test produces one coverage.cobertura.xml per project; merge them
  /// the way ReportGenerator does (sum lines-covered / lines-valid across all
  /// files) instead of reading whichever file happens to come first. Returns
  /// null when no report exists.</summary>
  private static double? ExperimentReadCoveragePercent(AbsolutePath workspace)
  {
    var resultsDir = workspace / "Reports" / "Server" / "Results";
    if (!resultsDir.DirectoryExists())
    {
      return null;
    }

    var coberturaFiles = resultsDir.GlobFiles("**/coverage.cobertura.xml").ToList();
    if (coberturaFiles.Count == 0)
    {
      return null;
    }

    double totalCovered = 0;
    double totalValid = 0;
    foreach (var file in coberturaFiles)
    {
      var doc = System.Xml.Linq.XDocument.Parse(file.ReadAllText());
      var root = doc.Root;
      if (root is null)
      {
        continue;
      }

      // Prefer the explicit counters; fall back to the line-rate attribute.
      var linesCovered = root.Attribute("lines-covered")?.Value;
      var linesValid = root.Attribute("lines-valid")?.Value;
      if (double.TryParse(
              linesCovered,
              System.Globalization.NumberStyles.Float,
              System.Globalization.CultureInfo.InvariantCulture,
              out var covered)
          && double.TryParse(
              linesValid,
              System.Globalization.NumberStyles.Float,
              System.Globalization.CultureInfo.InvariantCulture,
              out var valid))
      {
        totalCovered += covered;
        totalValid += valid;
      }
      else if (double.TryParse(
          root.Attribute("line-rate")?.Value,
          System.Globalization.NumberStyles.Float,
          System.Globalization.CultureInfo.InvariantCulture,
          out var rate)
          && double.TryParse(
              root.Attribute("lines-valid")?.Value,
              System.Globalization.NumberStyles.Float,
              System.Globalization.CultureInfo.InvariantCulture,
              out var validFromRate))
      {
        totalCovered += rate * validFromRate;
        totalValid += validFromRate;
      }
    }

    return totalValid > 0 ? Math.Round(totalCovered / totalValid * 100, 2) : null;
  }

  private static void WriteExperimentResults(
      AbsolutePath resultsFile,
      string runId,
      int agentDuration,
      int totalDuration,
      int agentExit,
      string agentProfile,
      string starterSha,
      string baseSha,
      string[] commits,
      Dictionary<string, int> suiteExitCodes,
      string testResults,
      string actionLog,
      AbsolutePath workspace,
      AbsolutePath trajectory,
      double? coveragePercent)
  {
    resultsFile.Parent.CreateDirectory();
    var commitsJson = commits.Length == 0
        ? "[]"
        : "[" + string.Join(",", commits.Select(c => JsonSerializer.Serialize(c))) + "]";
    var suiteJson = "{" + string.Join(",", suiteExitCodes.Select(kv =>
        JsonSerializer.Serialize(kv.Key) + ":" + kv.Value)) + "}";
    var timedOut = agentExit == 124 ? "true" : "false";

    var json = new StringBuilder();
    json.AppendLine("{");
    json.AppendLine("  \"run_id\": " + JsonSerializer.Serialize(runId) + ",");
    json.AppendLine("  \"timestamp\": \"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",");
    json.AppendLine("  \"agent\": " + JsonSerializer.Serialize("dsh --profile " + agentProfile) + ",");
    json.AppendLine("  \"agent_duration_seconds\": " + agentDuration + ",");
    json.AppendLine("  \"total_duration_seconds\": " + totalDuration + ",");
    json.AppendLine("  \"agent_exit_code\": " + agentExit + ",");
    json.AppendLine("  \"agent_timed_out\": " + timedOut + ",");
    json.AppendLine("  \"starter_sha\": " + JsonSerializer.Serialize(starterSha) + ",");
    json.AppendLine("  \"base_sha\": " + JsonSerializer.Serialize(baseSha) + ",");
    json.AppendLine("  \"agent_commit_count\": " + commits.Length + ",");
    json.AppendLine("  \"agent_commits\": " + commitsJson + ",");
    json.AppendLine("  \"suite_exit_codes\": " + suiteJson + ",");
    json.AppendLine("  \"code_coverage_percent\": " + (coveragePercent.HasValue
        ? coveragePercent.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
        : "null") + ",");
    json.AppendLine("  \"test_results\": " + testResults + ",");
    json.AppendLine("  \"action_log\": " + actionLog + ",");
    json.AppendLine("  \"workspace\": " + JsonSerializer.Serialize((string)workspace) + ",");
    json.AppendLine("  \"trajectory\": " + JsonSerializer.Serialize((string)trajectory));
    json.AppendLine("}");
    resultsFile.WriteAllText(json.ToString());
  }
}

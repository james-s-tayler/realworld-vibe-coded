using System.Text;
using System.Text.Json;
using Nuke;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.DotNet;
using Nuke.Common.Tools.Npm;
using Nuke.Common.Tools.ReportGenerator;
using Serilog;
using static Nuke.Common.Tools.DotNet.DotNetTasks;
using static Nuke.Common.Tools.Npm.NpmTasks;
using static Nuke.Common.Tools.ReportGenerator.ReportGeneratorTasks;

public partial class Build
{
  [Parameter("Toggle special behavior for CI environment")]
  internal readonly bool SkipPublish;

  [Parameter("Stop tests on first test failure")]
  internal readonly bool Bail;

  [Parameter("Suppress verbose output for agent context efficiency")]
  internal readonly bool Agent;

  [Parameter("Optional dotnet-test filter expression, e.g. FullyQualifiedName~Server.FunctionalTests.FeatureFlags")]
  internal readonly string? Filter;

  /// <summary>Maximum number of failed tests the agent-facing failures
  /// overview lists with line anchors; RenderFailuresOverview summarises the
  /// remainder as "…and N more". Package-private for the unit tests.</summary>
  internal const int MaxListedFailures = 20;

  internal Target TestServer => _ => _
      .Description("Run backend tests and generate test and coverage reports")
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .DependsOn(RunLocalDependencies)
      .Executes(() =>
      {
        var testFailed = false;
        try
        {
          var sqlPort = 1433 + Constants.Worktree.GetPortOffset(RootDirectory);
          var connectionString = $"Server=localhost,{sqlPort};Database=Conduit;User Id=sa;Password=YourStrong@Passw0rd;TrustServerCertificate=True;MultipleActiveResultSets=true";
          DotNetTest(s => s
                .SetProjectFile(ServerSolution)
                .SetFilter(string.IsNullOrWhiteSpace(Filter) ? null : Filter)
                .SetLoggers("trx")
                .SetResultsDirectory(ReportsServerResultsDirectory)
                .SetSettingsFile(RootDirectory / "App" / "Server" / "coverlet.runsettings")
                .SetProcessEnvironmentVariable("ConnectionStrings__DefaultConnection", connectionString)
                .AddProcessAdditionalArguments(
                  "--collect:\"XPlat Code Coverage\"",
                  "--",
                  $"xUnit.StopOnFail={(Bail ? "true" : "false")}"
                ));
        }
        catch (ProcessException)
        {
          testFailed = true;
        }

        var reportFile = ReportsServerArtifactsDirectory / "Tests" / "Report.md";

        // Run coverage report generation in parallel with test report generation
        var coverageTask = System.Threading.Tasks.Task.Run(() =>
            ReportGenerator(s => s
                  .SetReports(ReportsServerResultsDirectory / "**" / "coverage.cobertura.xml")
                  .SetTargetDirectory(ReportsServerArtifactsDirectory / "Coverage")
                  .SetReportTypes(ReportTypes.Html, ReportTypes.Cobertura)));

        Liquid($"--inputs \"File=*.trx;Folder={ReportsServerResultsDirectory}\" --output-file {reportFile} --template {SlimTestReportTemplate} --title \"nuke {nameof(TestServer)} Results\"");

        // Extract summary from Report.md (everything before first "---")
        var reportSummaryFile = ReportsServerArtifactsDirectory / "Tests" / "ReportSummary.md";
        ExtractReportSummary(reportFile, reportSummaryFile);

        if (Agent)
        {
          PrintReportSummary(reportSummaryFile);
          PrintFailuresOverview(reportFile);
        }

        coverageTask.Wait();

        if (testFailed)
        {
          var debugInstructions = $"For a details of specific failures, see {reportFile}. Then view logs via `cat {LogsTestServerSerilogDirectory}/*.json | grep 'Test_Name_Goes_Here'`";

          Log.Error("Some test projects failed. {DebugInstructions}", debugInstructions);
          throw new Exception($"Some test projects failed. {debugInstructions}");
        }
      });

  internal Target TestClient => _ => _
      .Description("Run client tests")
      .DependsOn(InstallClient)
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .Executes(() =>
      {
        Log.Information("Running client tests in {ClientDirectory}", ClientDirectory);

        var testsFailed = false;
        try
        {
          NpmRun(s => s
                .SetProcessWorkingDirectory(ClientDirectory)
                .SetCommand("test:run")
                .SetArguments("--coverage"));
        }
        catch (ProcessException)
        {
          testsFailed = true;
        }

        // Generate LiquidTestReport from TRX files
        var reportFile = ReportsClientArtifactsDirectory / "Report.md";

        try
        {
          Liquid($"--inputs \"File=*.trx;Folder={ReportsClientResultsDirectory}\" --output-file {reportFile} --template {SlimTestReportTemplate} --title \"nuke {nameof(TestClient)} Results\"");

          // Extract summary from Report.md (everything before first "---")
          var reportSummaryFile = ReportsClientArtifactsDirectory / "ReportSummary.md";
          ExtractReportSummary(reportFile, reportSummaryFile);

          if (Agent)
          {
            PrintReportSummary(reportSummaryFile);
            PrintFailuresOverview(reportFile);
          }
        }
        catch (Exception ex)
        {
          Log.Warning("Failed to generate LiquidTestReport: {Message}", ex.Message);
        }

        if (testsFailed)
        {
          throw new Exception("Client tests failed");
        }
      });

  internal Target TestServerPostmanArticlesEmpty => _ => _
      .Description("Run postman tests for ArticlesEmpty collection using Docker Compose")
      .DependsOn(BuildServerPublish)
      .DependsOn(DbResetForce)
      .DependsOn(PathsCleanDirectories)
      .Executes(() =>
      {
        RunPostmanCollection("ArticlesEmpty");
      });

  internal Target TestServerPostmanAuth => _ => _
      .Description("Run postman tests for Auth collection using Docker Compose")
      .DependsOn(BuildServerPublish)
      .DependsOn(DbResetForce)
      .DependsOn(PathsCleanDirectories)
      .Executes(() =>
      {
        RunPostmanCollection("Auth");
      });

  internal Target TestServerPostmanProfiles => _ => _
      .Description("Run postman tests for Profiles collection using Docker Compose")
      .DependsOn(BuildServerPublish)
      .DependsOn(DbResetForce)
      .DependsOn(PathsCleanDirectories)
      .Executes(() =>
      {
        RunPostmanCollection("Profiles");
      });

  internal Target TestServerPostmanFeedAndArticles => _ => _
      .Description("Run postman tests for FeedAndArticles collection using Docker Compose")
      .DependsOn(BuildServerPublish)
      .DependsOn(DbResetForce)
      .DependsOn(PathsCleanDirectories)
      .Executes(() =>
      {
        RunPostmanCollection("FeedAndArticles");
      });

  internal Target TestServerPostmanArticle => _ => _
      .Description("Run postman tests for Article collection using Docker Compose")
      .DependsOn(BuildServerPublish)
      .DependsOn(DbResetForce)
      .DependsOn(PathsCleanDirectories)
      .Executes(() =>
      {
        RunPostmanCollection("Article");
      });


  internal Target TestE2e => _ =>
  {
    _.Description("Run E2E Playwright tests using Docker Compose")
    .DependsOn(BuildServerPublish)
    .DependsOn(InstallDotnetToolLiquidReports)
    .DependsOn(PathsCleanDirectories)
    .Executes(() =>
    {
      Log.Information("Running E2E tests with Docker Compose");

      // The benchmark scores against the FULL suite, never a subset. Docker
      // compose REPLACES sequence values across -f files (the last -f file's
      // command wins), so layering the tier overlays would run only the final
      // overlay's namespaces. Infra/docker-compose.e2e-full-suite.yml restates
      // the union of every tier overlay command — all twelve E2eTests.Tests.*
      // namespaces declared in the test project — and is applied last, so the
      // full set wins. (Test/e2e/ is frozen by the benchmark identity gate;
      // the tier overlays remain for the per-tier TestE2e* targets.)
      var composeFiles = SkipPublish
          ? $"-f Test/e2e/docker-compose.yml -f Infra/docker-compose.e2e-full-suite.yml -f Test/e2e/docker-compose.ci.yml"
          : $"-f Test/e2e/docker-compose.yml -f Infra/docker-compose.e2e-full-suite.yml";
      var upArgs = SkipPublish
          ? $"compose {composeFiles} up --no-build --abort-on-container-exit"
          : $"compose {composeFiles} up --build --abort-on-container-exit";
      var downArgs = $"compose {composeFiles} down";
      int exitCode = 0;
      try
      {
        var envVars = new Dictionary<string, string>(GetWorktreeEnvVars()) { ["DOCKER_BUILDKIT"] = "1", };
        var process = ProcessTasks.StartProcess(
          "docker",
          upArgs,
          workingDirectory: RootDirectory,
          environmentVariables: envVars,
          logOutput: !Agent);
        process.WaitForExit();
        exitCode = process.ExitCode;

        var apiExitCode = GetServiceExitCode(composeFiles, "api");
        if (apiExitCode > 0 && exitCode == 0)
        {
          Log.Error("API container crashed with exit code {ApiExitCode} but Docker Compose reported success", apiExitCode);
          exitCode = apiExitCode;
        }
      }
      finally
      {
        // Start docker compose down in background while report generation proceeds
        var downEnvVars = GetWorktreeEnvVars();
        var downProcess = ProcessTasks.StartProcess(
          "docker",
          downArgs,
          workingDirectory: RootDirectory,
          environmentVariables: downEnvVars,
          logOutput: !Agent);

        // Generate LiquidTestReport from TRX files in parallel with compose down
        var reportFile = ReportsTestE2eArtifactsDirectory / "Report.md";

        try
        {
          Liquid(
            $"--inputs \"File=*.trx;Folder={ReportsTestE2eResultsDirectory}\" --output-file {reportFile} --template {SlimTestReportTemplate} --title \"nuke {nameof(TestE2e)} Results\"");

          // Extract summary from Report.md (everything before first "---")
          var reportSummaryFile = ReportsTestE2eArtifactsDirectory / "ReportSummary.md";
          ExtractReportSummary(reportFile, reportSummaryFile);

          if (Agent)
          {
            PrintReportSummary(reportSummaryFile);
            PrintFailuresOverview(reportFile);
          }
        }
        catch (Exception ex)
        {
          Log.Warning("Failed to generate LiquidTestReport: {Message}", ex.Message);
        }

        downProcess.WaitForExit();
      }

      // Explicitly fail the target if Docker Compose failed
      if (exitCode != 0)
      {
        const string debugInstructions = "For a high-level summary of specific failures, see Reports/Test/e2e/Artifacts/ReportSummary.md. Then view logs in Logs/Test/e2e/Server.Web/Serilog to diagnose specific failures.";
        Log.Error("E2E tests failed. {DebugInstructions}", debugInstructions);
        throw new Exception($"E2E tests failed with exit code: {exitCode}. {debugInstructions}");
      }
    });

    return _;
  };

  internal Target TestE2eAuth => _ => _
      .Description("Run E2E Playwright tests for Auth tier (LoginPage, RegisterPage, SwaggerPage, SettingsPage, UsersPage)")
      .DependsOn(BuildServerPublish)
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .Executes(() => RunE2eCollection("Auth"));

  internal Target TestE2eArticles => _ => _
      .Description("Run E2E Playwright tests for Articles tier (EditorPage, ArticlePage, ProfilePage)")
      .DependsOn(BuildServerPublish)
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .Executes(() => RunE2eCollection("Articles"));

  internal Target TestE2eFeed => _ => _
      .Description("Run E2E Playwright tests for Feed tier (HomePage)")
      .DependsOn(BuildServerPublish)
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .Executes(() => RunE2eCollection("Feed"));

  internal Target TestE2eMultitenancy => _ => _
      .Description("Run E2E Playwright tests for Multitenancy tier")
      .DependsOn(BuildServerPublish)
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .Executes(() => RunE2eCollection("Multitenancy"));

  internal Target TestE2eMobile => _ => _
      .Description("Run E2E Playwright tests for Mobile responsive tier (navigation, screenshots at 375x667)")
      .DependsOn(BuildServerPublish)
      .DependsOn(InstallDotnetToolLiquidReports)
      .DependsOn(PathsCleanDirectories)
      .Executes(() => RunE2eCollection("Mobile"));

  // Failures surfacing: the published Report.md already carries failed test
  // name + full message + stack trace, but the default LiquidTestReports
  // shape buried them under ~3000 lines of per-test SUCCESS detail, so
  // agents re-parsed it with throwaway python heredocs. The slim template
  // (SlimTestReportTemplate) inverts that — stats + failures only — and the
  // helpers below turn the result into an agent-facing index: per-failure
  // line anchors the agent can ranged-read
  // (offset=line_i, limit=line_{i+1}-line_i; the last failure ends at
  // totalLines). Pure statics so Nuke.Tests can test them without a build
  // context; thin instance wrappers do the logging.

  /// <summary>Scans a LiquidTestReport Report.md for per-test ❌ failure
  /// blocks and returns one entry per failed test: the 1-based LINE NUMBER of
  /// the ❌ test-name line, the test name, and the FIRST line of its Message
  /// blockquote (multi-line messages truncate to that first line). The
  /// "❌ Failed (N)" group header is a block label, not a test — it carries
  /// the ❌ mid-line, while a per-test name line sits directly under a lone
  /// "&lt;summary&gt;" line. Capped at <see cref="MaxListedFailures"/>;
  /// RenderFailuresOverview summarises the remainder via
  /// <see cref="CountFailureBlocks"/>. Package-private for the unit tests.</summary>
  internal static List<(int Line, string Test, string Message)> ExtractFailures(AbsolutePath reportFile)
  {
    var failures = new List<(int Line, string Test, string Message)>();
    if (!reportFile.FileExists())
    {
      return failures;
    }

    var lines = reportFile.ReadAllLines();
    for (var i = 0; i < lines.Length && failures.Count < MaxListedFailures; i++)
    {
      if (!IsFailureNameLine(lines, i))
      {
        continue;
      }

      var name = lines[i].Trim()["❌ ".Length..].Trim();
      failures.Add((i + 1, name, FirstMessageLine(lines, i)));
    }

    return failures;
  }

  /// <summary>Counts ALL per-test ❌ failure blocks — the uncapped total
  /// ExtractFailures truncates. Same block signature, so the
  /// "❌ Failed (N)" group header never counts. Package-private for the unit
  /// tests.</summary>
  internal static int CountFailureBlocks(AbsolutePath reportFile)
  {
    if (!reportFile.FileExists())
    {
      return 0;
    }

    var lines = reportFile.ReadAllLines();
    var count = 0;
    for (var i = 0; i < lines.Length; i++)
    {
      if (IsFailureNameLine(lines, i))
      {
        count++;
      }
    }

    return count;
  }

  /// <summary>Renders the agent-facing failures overview: the report file
  /// name, its TOTAL line count, and one line per failed test
  /// ("[i] line {N} — {Test}: {firstMessageLine}") so the agent can index
  /// into a specific failure block with a ranged read
  /// (offset=line_i, limit=line_{i+1}-line_i; the last failure ends at
  /// totalLines). Green runs render "Failures: none"; past
  /// <see cref="MaxListedFailures"/> the remainder becomes "…and N more".
  /// Package-private for the unit tests.</summary>
  internal static string RenderFailuresOverview(AbsolutePath reportFile, string fileName)
  {
    var totalLines = reportFile.FileExists() ? reportFile.ReadAllLines().Length : 0;
    var failures = ExtractFailures(reportFile);
    var total = CountFailureBlocks(reportFile);

    var sb = new StringBuilder();
    sb.Append("Test report: ").Append(fileName).Append(" (").Append(totalLines).Append(" lines)");
    sb.Append('\n').Append("Failures: ").Append(total == 0 ? "none" : total.ToString());
    for (var i = 0; i < failures.Count; i++)
    {
      sb.Append('\n')
        .Append('[').Append(i + 1).Append("] line ").Append(failures[i].Line)
        .Append(" — ").Append(failures[i].Test).Append(": ").Append(failures[i].Message);
    }

    if (total > failures.Count)
    {
      sb.Append('\n').Append("…and ").Append(total - failures.Count).Append(" more");
    }

    return sb.ToString();
  }

  /// <summary>
  /// Extracts the summary section from a LiquidTestReport Report.md file.
  /// The summary is everything before the first "---" separator.
  ///
  /// In the CI pipeline we output the full report to the job summary,
  /// and we append the link to the full report to this ReportSummary.md.
  /// That way the PR comment shows the high level pass/fail stats,
  /// and allows developers to click through to the full report if needed.
  ///
  /// This is necessary since having the full report in the comment wont scale
  /// and is likely to hit size limits on comments.
  ///
  /// Behavior-identical under the slim report: the first "---" still closes
  /// the Run Summary block, so the CI ReportSummary.md (counts + link)
  /// artifact is unchanged. Package-private for the unit tests.
  /// </summary>
  internal static void ExtractReportSummary(AbsolutePath reportFile, AbsolutePath summaryFile)
  {
    if (!reportFile.FileExists())
    {
      Log.Warning("Report file not found: {ReportFile}", reportFile);
      return;
    }

    var lines = reportFile.ReadAllLines();
    var summaryLines = new List<string>();

    foreach (var line in lines)
    {
      if (line.Trim() == "---")
      {
        break;
      }

      summaryLines.Add(line);
    }

    summaryFile.WriteAllLines(summaryLines);
    Log.Information("Extracted report summary to: {SummaryFile}", summaryFile);
  }

  /// <summary>A per-test failure name line: the trimmed line starts with the
  /// ❌ marker AND the previous line is a lone "&lt;summary&gt;" tag. The
  /// "❌ Failed (N)" group header fails both conditions (❌ mid-line; previous
  /// line "&lt;details&gt;"), which is the parser's negative control.</summary>
  private static bool IsFailureNameLine(string[] lines, int index)
  {
    return index > 0
        && lines[index].Trim().StartsWith("❌ ", StringComparison.Ordinal)
        && lines[index - 1].Trim() == "<summary>";
  }

  /// <summary>The first line of the Message blockquote following a failed
  /// test's name line: the text after "&lt;blockquote&gt;" on the first
  /// blockquote line (trailing "&lt;/blockquote&gt;" stripped), or the first
  /// non-empty line when the blockquote opens empty. String.Empty when the
  /// block has no Message section.</summary>
  private static string FirstMessageLine(string[] lines, int nameLineIndex)
  {
    const string blockquoteOpen = "<blockquote>";
    const string blockquoteClose = "</blockquote>";

    for (var i = nameLineIndex + 1; i < lines.Length; i++)
    {
      var trimmed = lines[i].Trim();
      if (trimmed == "</details>")
      {
        break; // this failure block ended without a Message section
      }

      if (trimmed != "Message:")
      {
        continue;
      }

      for (var j = i + 1; j < lines.Length; j++)
      {
        var openIndex = lines[j].IndexOf(blockquoteOpen, StringComparison.Ordinal);
        if (openIndex < 0)
        {
          if (!string.IsNullOrWhiteSpace(lines[j]))
          {
            return lines[j].Trim();
          }

          continue;
        }

        var text = lines[j][(openIndex + blockquoteOpen.Length)..];
        var closeIndex = text.IndexOf(blockquoteClose, StringComparison.Ordinal);
        if (closeIndex >= 0)
        {
          text = text[..closeIndex];
        }

        text = text.Trim();
        if (text.Length > 0)
        {
          return text;
        }

        // Blockquote opened empty — the message starts on a later line.
        for (var k = j + 1; k < lines.Length; k++)
        {
          if (!string.IsNullOrWhiteSpace(lines[k]) && lines[k].Trim() != blockquoteClose)
          {
            return lines[k].Trim();
          }
        }

        return string.Empty;
      }
    }

    return string.Empty;
  }

  private void RunE2eCollection(string collectionName)
  {
    Log.Information("Running E2E {CollectionName} tests with Docker Compose", collectionName);

    var composeFiles = SkipPublish
        ? $"-f Test/e2e/docker-compose.yml -f Test/e2e/docker-compose.{collectionName}.yml -f Test/e2e/docker-compose.ci.yml"
        : $"-f Test/e2e/docker-compose.yml -f Test/e2e/docker-compose.{collectionName}.yml";
    var upArgs = SkipPublish
        ? $"compose {composeFiles} up --no-build --abort-on-container-exit"
        : $"compose {composeFiles} up --build --abort-on-container-exit";
    var downArgs = $"compose {composeFiles} down";
    int exitCode = 0;
    try
    {
      var envVars = new Dictionary<string, string>(GetWorktreeEnvVars()) { ["DOCKER_BUILDKIT"] = "1", };
      var process = ProcessTasks.StartProcess(
        "docker",
        upArgs,
        workingDirectory: RootDirectory,
        environmentVariables: envVars,
        logOutput: !Agent);
      process.WaitForExit();
      exitCode = process.ExitCode;

      var apiExitCode = GetServiceExitCode(composeFiles, "api");
      if (apiExitCode > 0 && exitCode == 0)
      {
        Log.Error("API container crashed with exit code {ApiExitCode} but Docker Compose reported success", apiExitCode);
        exitCode = apiExitCode;
      }
    }
    finally
    {
      var downEnvVars = GetWorktreeEnvVars();
      var downProcess = ProcessTasks.StartProcess(
        "docker",
        downArgs,
        workingDirectory: RootDirectory,
        environmentVariables: downEnvVars,
        logOutput: !Agent);

      var reportFile = ReportsTestE2eArtifactsDirectory / "Report.md";

      try
      {
        Liquid(
          $"--inputs \"File=*.trx;Folder={ReportsTestE2eResultsDirectory}\" --output-file {reportFile} --template {SlimTestReportTemplate} --title \"nuke TestE2e{collectionName} Results\"");

        var reportSummaryFile = ReportsTestE2eArtifactsDirectory / "ReportSummary.md";
        ExtractReportSummary(reportFile, reportSummaryFile);

        if (Agent)
        {
          PrintReportSummary(reportSummaryFile);
          PrintFailuresOverview(reportFile);
        }
      }
      catch (Exception ex)
      {
        Log.Warning("Failed to generate LiquidTestReport: {Message}", ex.Message);
      }

      downProcess.WaitForExit();
    }

    if (exitCode != 0)
    {
      const string debugInstructions = "For a high-level summary of specific failures, see Reports/Test/e2e/Artifacts/ReportSummary.md. Then view logs in Logs/Test/e2e/Server.Web/Serilog to diagnose specific failures.";
      Log.Error("E2E {CollectionName} tests failed. {DebugInstructions}", collectionName, debugInstructions);
      throw new Exception($"E2E {collectionName} tests failed with exit code: {exitCode}. {debugInstructions}");
    }
  }

  private int GetServiceExitCode(string composeFiles, string serviceName)
  {
    try
    {
      var psArgs = $"compose {composeFiles} ps -a -q {serviceName}";
      var psProcess = ProcessTasks.StartProcess(
          "docker",
          psArgs,
          workingDirectory: RootDirectory,
          logOutput: !Agent);
      psProcess.WaitForExit();

      var containerId = psProcess.Output
          .Where(o => o.Type == OutputType.Std)
          .Select(o => o.Text.Trim())
          .FirstOrDefault(s => !string.IsNullOrEmpty(s));

      if (string.IsNullOrEmpty(containerId))
      {
        Log.Warning("Could not find container ID for service {ServiceName}", serviceName);
        return -1;
      }

      var inspectArgs = $"inspect --format={{{{.State.ExitCode}}}} {containerId}";
      var inspectProcess = ProcessTasks.StartProcess(
          "docker",
          inspectArgs,
          workingDirectory: RootDirectory,
          logOutput: !Agent);
      inspectProcess.WaitForExit();

      var exitCodeStr = inspectProcess.Output
          .Where(o => o.Type == OutputType.Std)
          .Select(o => o.Text.Trim())
          .FirstOrDefault(s => !string.IsNullOrEmpty(s));

      if (int.TryParse(exitCodeStr, out var exitCode))
      {
        return exitCode;
      }

      Log.Warning("Could not parse exit code for service {ServiceName}: {ExitCodeStr}", serviceName, exitCodeStr);
      return -1;
    }
    catch (Exception ex)
    {
      Log.Warning("Failed to check exit code for service {ServiceName}: {Message}", serviceName, ex.Message);
      return -1;
    }
  }

  // LiquidTestReports.Cli dotnet global tool isn't available as a built-in Nuke tool under Nuke.Common.Tools, so we resolve it manually
  private Tool Liquid => ToolResolver.GetPathTool("liquid");

  private void PrintReportSummary(AbsolutePath summaryFile)
  {
    if (!summaryFile.FileExists())
    {
      return;
    }

    foreach (var line in summaryFile.ReadAllLines())
    {
      Log.Information(line);
    }
  }

  /// <summary>Prints the agent-facing failures overview for a Report.md under
  /// the same Agent gate as PrintReportSummary — stats first, then the
  /// failure index with line anchors, as one consolidated agent-facing block.
  /// The file name is the report path relative to the repo root so the agent
  /// can ranged-read it directly.</summary>
  private void PrintFailuresOverview(AbsolutePath reportFile)
  {
    if (!reportFile.FileExists())
    {
      return;
    }

    var rootPrefix = ((string)RootDirectory).TrimEnd('/') + "/";
    var fullPath = (string)reportFile;
    var fileName = fullPath.StartsWith(rootPrefix, StringComparison.Ordinal)
        ? fullPath[rootPrefix.Length..]
        : fullPath;

    foreach (var line in RenderFailuresOverview(reportFile, fileName).Split('\n'))
    {
      Log.Information(line);
    }
  }

  private void RunPostmanCollection(string collectionName)
  {
    Log.Information("Running Postman {CollectionName} tests with Docker Compose{BailSuffix}", collectionName, Bail ? " (with --bail)" : string.Empty);

    var envVars = new Dictionary<string, string>(GetWorktreeEnvVars())
    {
      ["DOCKER_BUILDKIT"] = "1",
    };

    if (Bail)
    {
      envVars["NEWMAN_BAIL"] = "true";
    }

    var composeFiles = $"-f Test/Postman/docker-compose.yml -f Test/Postman/docker-compose.{collectionName}.yml";
    var upArgs = $"compose {composeFiles} up --build --abort-on-container-exit";
    var downArgs = $"compose {composeFiles} down";
    int exitCode = 0;
    try
    {
      var process = ProcessTasks.StartProcess(
            "docker",
            upArgs,
            workingDirectory: RootDirectory,
            environmentVariables: envVars);
      process.WaitForExit();
      exitCode = process.ExitCode;

      var apiExitCode = GetServiceExitCode(composeFiles, "api");
      if (apiExitCode > 0 && exitCode == 0)
      {
        Log.Error("API container crashed with exit code {ApiExitCode} but Docker Compose reported success", apiExitCode);
        exitCode = apiExitCode;
      }
    }
    finally
    {
      var downEnvVars = new Dictionary<string, string>(GetWorktreeEnvVars())
      {
        ["DOCKER_BUILDKIT"] = "1",
      };
      var downProcess = ProcessTasks.StartProcess(
            "docker",
            downArgs,
            workingDirectory: RootDirectory,
            environmentVariables: downEnvVars);
      downProcess.WaitForExit();
    }

    // Generate markdown report and summary from Newman JSON report
    var newmanReportFile = ReportsTestPostmanDirectory / collectionName / "Results" / "newman-report.json";
    var reportFile = ReportsTestPostmanDirectory / collectionName / "Artifacts" / "Report.md";
    var reportSummaryFile = ReportsTestPostmanDirectory / collectionName / "Artifacts" / "ReportSummary.md";

    if (newmanReportFile.FileExists())
    {
      try
      {
        GenerateNewmanReport(newmanReportFile, reportFile, reportSummaryFile, collectionName, Bail);
      }
      catch (Exception ex)
      {
        Log.Warning("Failed to generate Newman report for {CollectionName}: {Message}", collectionName, ex.Message);
      }
    }

    // Explicitly fail the target if Docker Compose failed
    if (exitCode != 0)
    {
      var debugInstructions = $"For a high-level summary of specific failures, see Reports/Test/Postman/{collectionName}/Artifacts/ReportSummary.md. Then view logs in Logs/Test/Postman/{collectionName}/Server.Web/Serilog to diagnose specific failures.";
      Log.Error("Docker Compose exited with code: {ExitCode}", exitCode);
      Log.Error("Test failed. {DebugInstructions}", debugInstructions);
      throw new Exception($"Postman {collectionName} tests failed with exit code: {exitCode}. {debugInstructions}");
    }
  }

  /// <summary>
  /// Extracts the summary section from a LiquidTestReport Report.md file.
  /// The summary is everything before the first "---" separator.
  ///
  /// In the CI pipeline we output the full report to the job summary,
  /// and we append the link to the full report to this ReportSummary.md.
  /// That way the PR comment shows the high level pass/fail stats,
  /// and allows developers to click through to the full report if needed.
  ///
  /// This is necessary since having the full report in the comment wont scale
  /// and is likely to hit size limits on comments.
  /// </summary>

  private void GenerateNewmanReport(AbsolutePath newmanReportFile, AbsolutePath reportFile, AbsolutePath summaryFile, string collectionName, bool bail)
  {
    if (!newmanReportFile.FileExists())
    {
      Log.Warning("Newman report file not found: {ReportFile}", newmanReportFile);
      return;
    }

    // Ensure the Artifacts directory exists
    reportFile.Parent.CreateDirectory();
    summaryFile.Parent.CreateDirectory();

    var jsonContent = newmanReportFile.ReadAllText();
    using var jsonDoc = JsonDocument.Parse(jsonContent);
    var root = jsonDoc.RootElement;

    if (!root.TryGetProperty("run", out var run))
    {
      Log.Warning("Invalid Newman report format: missing 'run' property");
      return;
    }

    var stats = run.GetProperty("stats");
    var assertions = stats.GetProperty("assertions");
    var requests = stats.GetProperty("requests");

    var totalTests = assertions.GetProperty("total").GetInt32();
    var failedTests = assertions.GetProperty("failed").GetInt32();
    var passedTests = totalTests - failedTests;

    var totalRequests = requests.GetProperty("total").GetInt32();
    var failedRequests = requests.GetProperty("failed").GetInt32();
    var passedRequests = totalRequests - failedRequests;

    var timings = run.GetProperty("timings");
    var started = timings.GetProperty("started").GetInt64();
    var completed = timings.GetProperty("completed").GetInt64();
    var executionTimeMs = completed - started;
    var executionTimeSec = Math.Round(executionTimeMs / 1000.0, 1);

    var testPassPercentage = totalTests > 0 ? Math.Round(passedTests * 100.0 / totalTests) : 0;
    var statusIcon = failedTests == 0 ? "✅" : "❌";
    var statusText = failedTests == 0 ? "PASSED" : "FAILED";
    var bailText = bail ? " --bail" : string.Empty;

    // Generate the summary (header + stats + failures)
    var summaryLines = new List<string>
    {
      $"## {statusIcon} Postman API Tests ({collectionName}{bailText}) {statusText}",
      string.Empty,
      "**📊 Test Summary**",
      $"- **Tests**: {passedTests}/{totalTests} passed ({testPassPercentage}%)",
      $"- **Requests**: {passedRequests}/{totalRequests} passed",
      $"- **Execution Time**: {executionTimeSec}s",
      string.Empty,
    };

    // Add failure details if any
    if (run.TryGetProperty("failures", out var failures) && failures.GetArrayLength() > 0)
    {
      summaryLines.Add("**🔍 All Failures**");
      foreach (var failure in failures.EnumerateArray())
      {
        var source = failure.TryGetProperty("source", out var src) ? src : default;
        var error = failure.TryGetProperty("error", out var err) ? err : default;

        var sourceName = source.ValueKind != JsonValueKind.Undefined && source.TryGetProperty("name", out var name)
          ? name.GetString()
          : "Unknown1";

        var errorMessage = error.ValueKind != JsonValueKind.Undefined && error.TryGetProperty("message", out var msg)
          ? msg.GetString()
          : (error.ValueKind != JsonValueKind.Undefined && error.TryGetProperty("test", out var test)
            ? test.GetString()
            : "Unknown error");

        // Try to extract correlation ID from error.test (which contains the assertion name) or error.message
        var testName = error.ValueKind != JsonValueKind.Undefined && error.TryGetProperty("test", out var errorTest)
          ? errorTest.GetString()
          : string.Empty;

        var correlationId = !string.IsNullOrEmpty(testName)
          ? ExtractCorrelationId(testName)
          : ExtractCorrelationId(errorMessage ?? string.Empty);

        var cleanMessage = RemoveCorrelationId(errorMessage ?? string.Empty);

        if (!string.IsNullOrEmpty(correlationId))
        {
          summaryLines.Add($"• **{sourceName}** `[CorrelationId: {correlationId}]`: {cleanMessage}");
        }
        else
        {
          Log.Error("Error while processing newman-report.json no correlationId found for failure: {sourceName}: {cleanMessage}", sourceName, cleanMessage);

          // throw new Exception($"Error while processing newman-report.json no correlationId found for failure - {sourceName}: {cleanMessage}");

          summaryLines.Add($"• **{sourceName}**: {cleanMessage}");
        }
      }
    }
    else
    {
      summaryLines.Add("**🎉 All tests passed!**");
    }

    // Write summary file
    summaryFile.WriteAllLines(summaryLines);
    Log.Information("Generated Newman report summary to: {SummaryFile}", summaryFile);

    // Generate full report with detailed execution information
    var reportLines = new List<string>(summaryLines);
    reportLines.Add(string.Empty);
    reportLines.Add("---");
    reportLines.Add(string.Empty);

    // Add detailed execution information
    if (run.TryGetProperty("executions", out var executions) && executions.GetArrayLength() > 0)
    {
      reportLines.Add("## 📋 Detailed Test Results");
      reportLines.Add(string.Empty);

      foreach (var execution in executions.EnumerateArray())
      {
        if (execution.TryGetProperty("item", out var item) && item.TryGetProperty("name", out var itemName))
        {
          var name = itemName.GetString() ?? "Unknown2";
          reportLines.Add($"### {name}");
          reportLines.Add(string.Empty);

          // Add request information
          if (execution.TryGetProperty("request", out var request))
          {
            if (request.TryGetProperty("method", out var method) && request.TryGetProperty("url", out var url))
            {
              var methodStr = method.GetString() ?? "?";
              var urlStr = ConstructUrlFromObject(url);
              reportLines.Add($"**Request**: `{methodStr} {urlStr}`");
              reportLines.Add(string.Empty);
            }
          }

          // Add response information
          if (execution.TryGetProperty("response", out var response))
          {
            if (response.TryGetProperty("code", out var code) && response.TryGetProperty("status", out var status))
            {
              var codeInt = code.GetInt32();
              var statusStr = status.GetString() ?? "?";
              reportLines.Add($"**Response**: {codeInt} {statusStr}");
              reportLines.Add(string.Empty);
            }
          }

          // Add assertions
          if (execution.TryGetProperty("assertions", out var executionAssertions) && executionAssertions.GetArrayLength() > 0)
          {
            reportLines.Add("**Assertions**:");
            foreach (var assertion in executionAssertions.EnumerateArray())
            {
              var assertionName = assertion.TryGetProperty("assertion", out var aName) ? aName.GetString() : "Unknown4";
              var skipped = assertion.TryGetProperty("skipped", out var skip) && skip.GetBoolean();

              // Extract correlation ID from assertion name if present
              var correlationId = ExtractCorrelationId(assertionName ?? string.Empty);
              var cleanAssertionName = RemoveCorrelationId(assertionName ?? "Unknown5");

              if (skipped)
              {
                reportLines.Add($"- ⊘ {cleanAssertionName} (skipped)");
              }
              else if (assertion.TryGetProperty("error", out var assertionError) && assertionError.ValueKind != JsonValueKind.Null && assertionError.ValueKind != JsonValueKind.Undefined)
              {
                var errorMsg = assertionError.TryGetProperty("message", out var msg) ? msg.GetString() : "Unknown error";
                if (!string.IsNullOrEmpty(correlationId))
                {
                  reportLines.Add($"- ❌ {cleanAssertionName} `[CorrelationId: {correlationId}]`: {errorMsg}");
                }
                else
                {
                  reportLines.Add($"- ❌ {cleanAssertionName}: {errorMsg}");
                }
              }
              else
              {
                reportLines.Add($"- ✅ {cleanAssertionName}");
              }
            }

            reportLines.Add(string.Empty);
          }

          reportLines.Add("---");
          reportLines.Add(string.Empty);
        }
      }
    }

    // Write full report file
    reportFile.WriteAllLines(reportLines);
    Log.Information("Generated full Newman report to: {ReportFile}", reportFile);
  }

  /// <summary>
  /// Extracts correlation ID from a test name in format: [correlation-id] test name
  /// </summary>
  private string ExtractCorrelationId(string testName)
  {
    if (string.IsNullOrEmpty(testName))
    {
      return string.Empty;
    }

    var match = System.Text.RegularExpressions.Regex.Match(testName, @"^\[([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\]");
    return match.Success ? match.Groups[1].Value : string.Empty;
  }

  /// <summary>
  /// Removes correlation ID prefix from a test name
  /// </summary>
  private string RemoveCorrelationId(string testName)
  {
    if (string.IsNullOrEmpty(testName))
    {
      return testName;
    }

    return System.Text.RegularExpressions.Regex.Replace(testName, @"^\[([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\]\s*", string.Empty);
  }

  /// <summary>
  /// Constructs a URL string from a Newman URL object
  /// </summary>
  private string ConstructUrlFromObject(JsonElement url)
  {
    // If it's already a string, return it
    if (url.ValueKind == JsonValueKind.String)
    {
      return url.GetString() ?? "Unknown";
    }

    // Try to get raw URL first
    if (url.TryGetProperty("raw", out var rawUrl) && rawUrl.ValueKind == JsonValueKind.String)
    {
      return rawUrl.GetString() ?? "Unknown";
    }

    // Construct URL from components
    var protocol = url.TryGetProperty("protocol", out var proto) ? proto.GetString() : "http";
    var host = url.TryGetProperty("host", out var hostArray) && hostArray.ValueKind == JsonValueKind.Array
      ? string.Join(".", hostArray.EnumerateArray().Select(h => h.GetString() ?? string.Empty))
      : "unknown";
    var port = url.TryGetProperty("port", out var portVal) ? portVal.GetString() : string.Empty;
    var path = url.TryGetProperty("path", out var pathArray) && pathArray.ValueKind == JsonValueKind.Array
      ? "/" + string.Join("/", pathArray.EnumerateArray().Select(p => p.GetString() ?? string.Empty))
      : string.Empty;

    var urlStr = $"{protocol}://{host}";
    if (!string.IsNullOrEmpty(port))
    {
      urlStr += $":{port}";
    }

    urlStr += path;

    return urlStr;
  }
}

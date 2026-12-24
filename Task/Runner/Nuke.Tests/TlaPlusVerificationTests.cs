using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nuke;
using Nuke.Common.IO;
using Xunit;

namespace BuildTests;

public class TlaPlusVerificationTests
{
  [Fact]
  public void AggregateScenarioSelectionIgnoresEnvironmentOverrides()
  {
    var previous = Environment.GetEnvironmentVariable("TLALINK_SCENARIO");
    try
    {
      Environment.SetEnvironmentVariable("TLALINK_SCENARIO", "smoke");
      Xunit.Assert.Equal(
          TlaPlusVerification.Scenarios.ToArray(),
          Build.ResolveAggregateTlaScenarios().ToArray());
    }
    finally
    {
      Environment.SetEnvironmentVariable("TLALINK_SCENARIO", previous);
    }
  }

  [Fact]
  public void AggregateScenarioInventoryMatchesProjectDeclarations()
  {
    var root = FindRepoRoot();
    using var document = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(root, "formal", "tlalink.project.json")));
    var declared = document.RootElement.GetProperty("scenarios").EnumerateArray()
        .Select(scenario => scenario.GetProperty("id").GetString()!)
        .OrderBy(id => id, StringComparer.Ordinal)
        .ToArray();
    var aggregate = TlaPlusVerification.Scenarios.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    Xunit.Assert.Equal(declared, aggregate);
  }

  [Fact]
  public void ScenarioInventoryDriftFailsClosed()
  {
    var root = Path.Combine(Path.GetTempPath(), "conduit-inventory-" + Guid.NewGuid().ToString("N"));
    try
    {
      Directory.CreateDirectory(Path.Combine(root, "formal"));
      File.WriteAllText(Path.Combine(root, "formal", "tlalink.project.json"),
          "{\"scenarios\":[{\"id\":\"smoke\"},{\"id\":\"extra\"}]}");
      var verification = new TlaPlusVerification(AbsolutePath.Create(root));
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          verification.ValidateScenarioInventory);
      Xunit.Assert.Contains("scenario inventory", exception.Message);
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }

  [Fact]
  public void ScenarioSelectionSupportsExplicitDevelopmentSelection()
  {
    Xunit.Assert.Equal(new[] { "audit" }, Build.ResolveTlaScenarios("audit").ToArray());
  }

  [Theory]
  [InlineData("transaction", "app-network")]
  [InlineData("pipeline", "app-network")]
  [InlineData("smoke", "app-network")]
  [InlineData("audit", "app-network")]
  public void SqlServerTraceScenariosUseAppNetwork(string scenario, string expected) =>
      Xunit.Assert.Equal(expected, TlaPlusVerification.NetworkForScenario(scenario));

  [Fact]
  public void EverySourceModelIsBothModelCheckedAndTraceChecked()
  {
    var root = FindRepoRoot();
    new TlaPlusVerification(AbsolutePath.Create(root)).ValidateModelCoverage();
  }

  [Fact]
  public void ScenarioSelectionRejectsUnknownNames()
  {
    var exception = Xunit.Assert.Throws<InvalidOperationException>(
        () => Build.ResolveTlaScenarios("unknown").ToArray());
    Xunit.Assert.Contains("unknown TLA+ scenario", exception.Message);
  }

  [Fact]
  public void AcceptanceExitZeroRequiresAnAcceptedReport()
  {
    var report = TempReport(ValidReport("not-accepted"));
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireAccepted(report, "smoke"));
      Xunit.Assert.Contains("strict acceptance", exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Fact]
  public void AcceptanceExitOneRejectsAnAcceptedReport()
  {
    var report = TempReport(ValidReport("accepted"));
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireNotAccepted(report, "smoke"));
      Xunit.Assert.Contains("exited 1", exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Fact]
  public void MalformedAcceptanceReportHasScenarioDiagnostic()
  {
    var report = TempReport("{not-json");
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireAccepted(report, "smoke"));
      Xunit.Assert.Contains("smoke", exception.Message);
      Xunit.Assert.Contains("acceptance report unreadable", exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Theory]
  [InlineData("maybe", "completed", "consistent", "current", true, "acceptance_status")]
  [InlineData("accepted", "incomplete", "consistent", "current", true, "execution_status")]
  [InlineData("accepted", "completed", "stale", "current", true, "archive_status")]
  [InlineData("accepted", "completed", "consistent", "stale", true, "current_applicability")]
  [InlineData("accepted", "completed", "consistent", "current", false, "requirements")]
  public void AcceptanceReportRejectsInvalidMetadata(
      string acceptanceStatus, string executionStatus, string archiveStatus,
      string applicability, bool includeRequirements, string expectedDiagnostic)
  {
    var report = TempReport(ValidReport(
        acceptanceStatus, executionStatus, archiveStatus, applicability, includeRequirements));
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireAccepted(report, "smoke"));
      Xunit.Assert.Contains(expectedDiagnostic, exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Fact]
  public void AcceptedReportRejectsDiagnostics()
  {
    var report = TempReport(ValidReport(
        "accepted", diagnostics: "[{\"code\":\"WF015\",\"message\":\"pending\"}]"));
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireAccepted(report, "smoke"));
      Xunit.Assert.Contains("diagnostics", exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Fact]
  public void AcceptedReportRejectsNonAcceptedReview()
  {
    var report = TempReport(ValidReport(
        "accepted", reviews: "[{\"obligation\":\"smoke-correspondence\",\"status\":\"stale\"}]"));
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireAccepted(report, "smoke"));
      Xunit.Assert.Contains("non-accepted reviews", exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Fact]
  public void AcceptedReportRejectsMissingEvidence()
  {
    var content = ValidReport("accepted").Replace(
        "\"missing\":[]", "\"missing\":[\"current accepted review smoke-correspondence\"]");
    var report = TempReport(content);
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(
          () => TlaPlusVerification.RequireAccepted(report, "smoke"));
      Xunit.Assert.Contains("missing-evidence", exception.Message);
    }
    finally
    {
      report.DeleteFile();
    }
  }

  [Fact]
  public async Task ProcessDrainHandlesVerboseStderrWithoutDeadlock()
  {
    if (!OperatingSystem.IsLinux()) throw Xunit.Sdk.SkipException.ForSkip("requires /bin/sh");

    var startInfo = new ProcessStartInfo("/bin/sh")
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    startInfo.ArgumentList.Add("-c");
    startInfo.ArgumentList.Add(
        "i=0; while [ \"$i\" -lt 3000 ]; do printf 'stderr-%04d-abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz\\n' \"$i\" >&2; i=$((i+1)); done; printf 'stdout-complete\\n'");
    using var process = Process.Start(startInfo)
        ?? throw new InvalidOperationException("could not start the verbose-output fixture");
    var drain = Task.Run(
        () => TlaPlusVerification.DrainProcess(process), TestContext.Current.CancellationToken);
    try
    {
      var output = await drain.WaitAsync(
          TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
      Xunit.Assert.Contains("stdout-complete", output.Stdout);
      Xunit.Assert.True(output.Stderr.Length > 100_000, "the fixture did not produce enough stderr");
    }
    catch (TimeoutException)
    {
      process.Kill();
      throw;
    }
  }

  [Fact]
  public void EvidenceInvocationLockRejectsConcurrentOwners()
  {
    var root = Path.Combine(Path.GetTempPath(), "tlaplus-lock-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
      using (TlaPlusVerification.AcquireInvocationLock(AbsolutePath.Create(root)))
      {
        var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
            TlaPlusVerification.AcquireInvocationLock(AbsolutePath.Create(root)));
        Xunit.Assert.Contains("another verification invocation", exception.Message);
      }
      Xunit.Assert.Empty(Directory.GetFiles(root, ".tlaplus-invocation.lock"));

      var lockPath = Path.Combine(root, ".tlaplus-invocation.lock");
      File.WriteAllText(lockPath, int.MaxValue.ToString());
      using (TlaPlusVerification.AcquireInvocationLock(AbsolutePath.Create(root)))
      {
        Xunit.Assert.Contains(lockPath, Directory.GetFiles(root));
      }
      Xunit.Assert.Empty(Directory.GetFiles(root, ".tlaplus-invocation.lock"));
    }
    finally
    {
      Directory.Delete(root, recursive: true);
    }
  }

  [Fact]
  public void AcceptanceEvidenceRejectsWrongRunIdentity()
  {
    var fixture = CreateEvidenceFixture("smoke-model", "smoke-model", runHashOverride: "wrong");
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
          new TlaPlusVerification(AbsolutePath.Create(fixture.Root))
              .ValidateAcceptanceEvidence(fixture.Acceptance, fixture.Evidence, "smoke"));
      Xunit.Assert.Contains("run_sha256", exception.Message);
    }
    finally
    {
      Directory.Delete(fixture.Root, recursive: true);
    }
  }

  [Fact]
  public void AcceptanceEvidenceRejectsStaleProjectHash()
  {
    var fixture = CreateEvidenceFixture("smoke-model", "smoke-model");
    try
    {
      File.WriteAllText(Path.Combine(fixture.Root, "formal", "tlalink.project.json"), "{\"changed\":true}");
      var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
          new TlaPlusVerification(AbsolutePath.Create(fixture.Root))
              .ValidateAcceptanceEvidence(fixture.Acceptance, fixture.Evidence, "smoke"));
      Xunit.Assert.Contains("project_sha256", exception.Message);
    }
    finally
    {
      Directory.Delete(fixture.Root, recursive: true);
    }
  }

  [Fact]
  public void AcceptanceEvidenceRejectsCompletedButIncompleteRun()
  {
    var fixture = CreateEvidenceFixture("smoke-model", "smoke-model");
    try
    {
      var runPath = Path.Combine(fixture.Root, "evidence", "run", "run.json");
      var run = JsonNode.Parse(File.ReadAllText(runPath))!.AsObject();
      run["stages"] = new JsonArray();
      File.WriteAllText(runPath, run.ToJsonString());
      var acceptancePath = fixture.Acceptance.ToString();
      var report = JsonNode.Parse(File.ReadAllText(acceptancePath))!.AsObject();
      report["run_sha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runPath))).ToLowerInvariant();
      File.WriteAllText(acceptancePath, report.ToJsonString());

      var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
          new TlaPlusVerification(AbsolutePath.Create(fixture.Root))
              .ValidateAcceptanceEvidence(fixture.Acceptance, fixture.Evidence, "smoke"));
      Xunit.Assert.Contains("stage inventory", exception.Message);
    }
    finally
    {
      Directory.Delete(fixture.Root, recursive: true);
    }
  }

  [Fact]
  public void AcceptanceEvidenceRejectsIncompleteRequirementInventory()
  {
    var fixture = CreateEvidenceFixture("smoke-model,smoke-extra", "smoke-model");
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
          new TlaPlusVerification(AbsolutePath.Create(fixture.Root))
              .ValidateAcceptanceEvidence(fixture.Acceptance, fixture.Evidence, "smoke"));
      Xunit.Assert.Contains("requirement inventory", exception.Message);
    }
    finally
    {
      Directory.Delete(fixture.Root, recursive: true);
    }
  }

  [Fact]
  public void AcceptanceEvidenceRejectsNonHumanReviewOrigin()
  {
    var fixture = CreateEvidenceFixture(
        "smoke-model", "smoke-model", reviewObligation: "smoke-correspondence", reviewOrigin: "agent");
    try
    {
      var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
          new TlaPlusVerification(AbsolutePath.Create(fixture.Root))
              .ValidateAcceptanceEvidence(fixture.Acceptance, fixture.Evidence, "smoke"));
      Xunit.Assert.Contains("human-origin", exception.Message);
    }
    finally
    {
      Directory.Delete(fixture.Root, recursive: true);
    }
  }

  [Fact]
  public void RunnerContextRejectsChangedRunner()
  {
    var root = Path.Combine(Path.GetTempPath(), "tlaplus-runner-context-" + Guid.NewGuid().ToString("N"));
    try
    {
      var runnerDirectory = Path.Combine(root, "Task", "Runner", "Nuke");
      var runDirectory = Path.Combine(root, "evidence", "run");
      Directory.CreateDirectory(runnerDirectory);
      Directory.CreateDirectory(runDirectory);
      File.WriteAllText(Path.Combine(runnerDirectory, "TlaPlusVerification.cs"), "current runner");
      File.WriteAllText(Path.Combine(runDirectory, "runner-context.json"), new JsonObject
      {
        ["kind"] = "verification-runner-context",
        ["scenario"] = "smoke",
        ["runner_sha256"] = "old-runner",
        ["engine"] = "docker",
        ["image"] = "tlalink-container:local",
        ["image_source_sha256"] = "old-image",
        ["network"] = "none"
      }.ToJsonString());

      var exception = Xunit.Assert.Throws<InvalidOperationException>(() =>
          new TlaPlusVerification(AbsolutePath.Create(root)).ValidateRunnerContext(
              AbsolutePath.Create(Path.Combine(root, "evidence")), "smoke", "docker",
              "tlalink-container:local", "none", "old-runner", "old-image"));
      Xunit.Assert.Contains("runner", exception.Message);
    }
    finally
    {
      Directory.Delete(root, recursive: true);
    }
  }

  private static EvidenceFixture CreateEvidenceFixture(
      string manifestIds, string reportIds, string? reviewObligation = null,
      string? runHashOverride = null, string reviewOrigin = "human")
  {
    var root = Path.Combine(Path.GetTempPath(), "tlaplus-evidence-" + Guid.NewGuid().ToString("N"));
    var verificationDirectory = Path.Combine(root, "formal", "verification");
    var runDirectory = Path.Combine(root, "evidence", "run");
    Directory.CreateDirectory(verificationDirectory);
    Directory.CreateDirectory(runDirectory);

    var manifestRequirements = new JsonArray();
    foreach (var id in manifestIds.Split(','))
    {
      var requirement = new JsonObject
      {
        ["id"] = id,
        ["scenario"] = "smoke",
        ["stage"] = id,
        ["expected"] = "passed",
        ["config_sha256"] = "abc"
      };
      if (reviewObligation is not null && manifestRequirements.Count == 0)
        requirement["reviews"] = new JsonArray(reviewObligation);
      manifestRequirements.Add(requirement);
    }
    var requirementsPath = Path.Combine(verificationDirectory, "requirements.json");
    File.WriteAllText(requirementsPath, new JsonObject { ["requirements"] = manifestRequirements }.ToJsonString());
    var projectPath = Path.Combine(root, "formal", "tlalink.project.json");
    File.WriteAllText(projectPath, "{}");
    var projectHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(projectPath))).ToLowerInvariant();
    var requirementsHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(requirementsPath))).ToLowerInvariant();

    var stages = new JsonArray();
    foreach (var id in manifestIds.Split(','))
    {
      var stageDirectory = Path.Combine(runDirectory, id);
      Directory.CreateDirectory(stageDirectory);
      var resultPath = Path.Combine(stageDirectory, "result.json");
      File.WriteAllText(resultPath, "{\"status\":\"passed\"}");
      var resultHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(resultPath))).ToLowerInvariant();
      stages.Add(new JsonObject
      {
        ["id"] = id,
        ["execution_status"] = "completed",
        ["outcome"] = "passed",
        ["evidence"] = $"{id}/result.json",
        ["sha256"] = resultHash
      });
    }

    var runPath = Path.Combine(runDirectory, "run.json");
    File.WriteAllText(runPath, new JsonObject
    {
      ["project"] = "conduit-tlaplus",
      ["scenario"] = "smoke",
      ["execution_status"] = "completed",
      ["project_sha256"] = projectHash,
      ["requirements_sha256"] = requirementsHash,
      ["stages"] = stages
    }.ToJsonString());
    var runHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runPath))).ToLowerInvariant();

    var reportRequirements = new JsonArray();
    foreach (var id in reportIds.Split(','))
      reportRequirements.Add(new JsonObject
      {
        ["id"] = id,
        ["status"] = "satisfied",
        ["missing"] = new JsonArray()
      });
    var reviews = new JsonArray();
    if (reviewObligation is not null)
      reviews.Add(new JsonObject
      {
        ["obligation"] = reviewObligation,
        ["status"] = "accepted",
        ["decision"] = new JsonObject
        {
          ["origin"] = reviewOrigin,
          ["disposition"] = "accepted",
          ["obligation"] = reviewObligation,
          ["obligation_sha256"] = "abc",
          ["fingerprints"] = new JsonObject()
        }
      });
    var acceptancePath = Path.Combine(root, "evidence", "acceptance.json");
    File.WriteAllText(acceptancePath, new JsonObject
    {
      ["schema_version"] = 4,
      ["kind"] = "acceptance-result",
      ["project"] = "conduit-tlaplus",
      ["scenario"] = "smoke",
      ["run_sha256"] = runHashOverride ?? runHash,
      ["execution_status"] = "completed",
      ["archive_status"] = "consistent",
      ["current_applicability"] = "current",
      ["acceptance_status"] = "accepted",
      ["requirements"] = reportRequirements,
      ["diagnostics"] = new JsonArray(),
      ["reviews"] = reviews
    }.ToJsonString());
    return new EvidenceFixture(
        root, AbsolutePath.Create(acceptancePath), AbsolutePath.Create(Path.Combine(root, "evidence")));
  }

  private sealed record EvidenceFixture(string Root, AbsolutePath Acceptance, AbsolutePath Evidence);

  private static string ValidReport(
      string acceptanceStatus, string executionStatus = "completed",
      string archiveStatus = "consistent", string applicability = "current",
      bool includeRequirements = true, string? diagnostics = null, string? reviews = null)
  {
    var requirements = includeRequirements
        ? "[{\"id\":\"smoke-model\",\"status\":\"satisfied\",\"missing\":[]}]"
        : "[]";
    var diagnosticJson = diagnostics ?? "[]";
    var reviewJson = reviews ?? "[]";
    return $"{{\"schema_version\":4,\"kind\":\"acceptance-result\",\"project\":\"conduit-tlaplus\",\"scenario\":\"smoke\",\"run_sha256\":\"abc\",\"execution_status\":\"{executionStatus}\",\"archive_status\":\"{archiveStatus}\",\"current_applicability\":\"{applicability}\",\"acceptance_status\":\"{acceptanceStatus}\",\"requirements\":{requirements},\"diagnostics\":{diagnosticJson},\"reviews\":{reviewJson}}}";
  }

  private static AbsolutePath TempReport(string content)
  {
    var path = Path.Combine(Path.GetTempPath(), "conduit-acceptance-" + Guid.NewGuid().ToString("N") + ".json");
    File.WriteAllText(path, content);
    return AbsolutePath.Create(path);
  }

  private static string FindRepoRoot()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      if (File.Exists(Path.Combine(directory.FullName, "formal", "tlalink.project.json")))
        return directory.FullName;
      directory = directory.Parent;
    }
    throw new InvalidOperationException("could not locate the repository root");
  }
}

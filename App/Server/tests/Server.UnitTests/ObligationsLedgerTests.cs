using System.Text.Json;

namespace Server.UnitTests;

/// <summary>
/// The obligations ledger's mechanical closure (round-5 §6): the status
/// taxonomy is enforced, every corrected-and-enforced entry carries its
/// executable evidence + resolution criteria + enforcement (targets that
/// participate in a verification target, artifacts that exist on disk),
/// and the outstanding list is printed so the ledger's open edges are
/// visible without reading the JSON. Not an obligation-management
/// framework — a validator: the ledger is data, this test is its gate.
/// </summary>
public class ObligationsLedgerTests(ITestOutputHelper output)
{
  /// <summary>
  /// The round-5 status taxonomy (obligations.json description): every
  /// entry's status must be one of these — a new status is a deliberate
  /// ledger change, not a drift.
  /// </summary>
  private static readonly string[] KnownTaxonomy =
  [
    "corrected-and-enforced",
    "partially-corrected",
    "confirmed-unresolved",
    "authorized-deferrals",
    "conditional-future-hazards",
    "unenforced-assumptions",
    "outstanding-operator-decisions",
  ];

  /// <summary>
  /// The Nuke target names the enforcement fields may cite — a mirror of
  /// the Task/Runner/Nuke targets; a renamed target fails the validation
  /// until the mirror is updated (mechanical detection, not silent drift).
  /// </summary>
  private static readonly string[] KnownTargets =
  [
    "BuildServer",
    "TestServer",
    "TestTlaPlus",
    "TestTlaPlusAcceptance",
    "TestTlaPlusScenario",
    "GitPreCommitFormal",
    "TestClient",
    "TestE2e",
    "TestE2eArticles",
    "TestE2eAuth",
    "TestE2eFeed",
    "TestE2eMobile",
    "TestE2eMultitenancy",
    "TestServerPostmanArticle",
    "TestServerPostmanArticlesEmpty",
    "TestServerPostmanAuth",
    "TestServerPostmanFeedAndArticles",
    "TestServerPostmanProfiles",
    "LintNukeVerify",
    "LintServerFix",
    "DbMigrationsGenerateIdempotentScript",
    "DbMigrationsVerifyIdempotentScript",
    "DbMigrationsVerifyApply",
  ];

  [Fact]
  public void Ledger_ShouldConformToTheRound5Taxonomy()
  {
    var repoRoot = FindRepoRoot();
    var ledgerPath = Path.Combine(repoRoot, "formal", "verification", "obligations.json");
    File.Exists(ledgerPath).ShouldBeTrue($"the obligations ledger must exist at {ledgerPath}");

    using var document = JsonDocument.Parse(File.ReadAllText(ledgerPath));
    document.RootElement.GetProperty("schema_version").GetInt32().ShouldBe(
        2, "the round-5 taxonomy bumped the ledger schema");

    var obligations = document.RootElement.GetProperty("obligations");
    var seenIds = new HashSet<string>(StringComparer.Ordinal);
    var outstanding = new List<string>();
    var enforcedCount = 0;

    foreach (var obligation in obligations.EnumerateArray())
    {
      var id = obligation.GetProperty("id").GetString()!;
      id.ShouldNotBeNullOrWhiteSpace("every obligation carries a stable id");
      seenIds.Add(id).ShouldBeTrue($"duplicate obligation id '{id}'");

      var status = obligation.GetProperty("status").GetString()!;
      KnownTaxonomy.Contains(status).ShouldBeTrue(
          $"obligation '{id}': status '{status}' is not in the round-5 taxonomy");

      foreach (var field in new[] { "title", "class", "spec_property", "implementation", "resolution_criteria" })
      {
        if (obligation.TryGetProperty(field, out var value))
        {
          value.ValueKind.ShouldNotBe(JsonValueKind.Null, $"obligation '{id}': '{field}' must not be null");
          value.GetString().ShouldNotBeNullOrWhiteSpace($"obligation '{id}': '{field}' must be present");
        }
      }

      if (obligation.TryGetProperty("enforcement", out var enforcement))
      {
        ValidateEnforcement(id, enforcement);
      }

      if (status == "corrected-and-enforced")
      {
        enforcedCount++;
        obligation.GetProperty("executable_evidence").GetString()
            .ShouldNotBeNullOrWhiteSpace($"obligation '{id}': corrected-and-enforced requires executable evidence");
        obligation.TryGetProperty("enforcement", out _).ShouldBeTrue(
            $"obligation '{id}': corrected-and-enforced requires an enforcement field");
      }
      else
      {
        outstanding.Add($"{id} — {status} — {obligation.GetProperty("title").GetString()}");
      }
    }

    enforcedCount.ShouldBeGreaterThan(0, "the ledger must carry at least one corrected-and-enforced obligation");

    output.WriteLine($"Obligations ledger: {seenIds.Count} obligations, {enforcedCount} corrected-and-enforced.");
    output.WriteLine("Outstanding (not corrected-and-enforced):");
    foreach (var line in outstanding)
    {
      output.WriteLine($"  {line}");
    }
  }

  /// <summary>
  /// The enforcement field's mechanical checks: cited targets participate
  /// in a verification target (the KnownTargets mirror), cited artifacts
  /// exist on disk, and an external enforcement (artifacts in another
  /// repository) names its home.
  /// </summary>
  private static void ValidateEnforcement(string obligationId, JsonElement enforcement)
  {
    var repoRoot = FindRepoRoot();

    if (enforcement.TryGetProperty("external", out var external))
    {
      external.GetString().ShouldNotBeNullOrWhiteSpace(
          $"obligation '{obligationId}': external enforcement names its home");
      return;
    }

    var targets = enforcement.GetProperty("targets");
    foreach (var target in targets.EnumerateArray())
    {
      var name = target.GetString()!;
      KnownTargets.Contains(name).ShouldBeTrue(
          $"obligation '{obligationId}': enforcement target '{name}' is not a known Nuke target");
    }

    var artifacts = enforcement.GetProperty("artifacts");
    foreach (var artifact in artifacts.EnumerateArray())
    {
      var relativePath = artifact.GetString()!;
      File.Exists(Path.Combine(repoRoot, relativePath)).ShouldBeTrue(
          $"obligation '{obligationId}': enforcement artifact '{relativePath}' does not exist");
    }
  }

  /// <summary>
  /// Walks up from the test's base directory to the repository root (the
  /// directory carrying formal/verification/obligations.json) — the same
  /// resolution the functional tests use for the audit directory.
  /// </summary>
  private static string FindRepoRoot()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      if (File.Exists(Path.Combine(directory.FullName, "formal", "verification", "obligations.json")))
      {
        return directory.FullName;
      }

      directory = directory.Parent;
    }

    throw new InvalidOperationException(
        $"Could not locate formal/verification/obligations.json from {AppContext.BaseDirectory}.");
  }
}

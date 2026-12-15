using System.Text.Json;
using Nuke.Common.IO;
using Xunit;

namespace BuildTests;

/// <summary>Unit tests for the benchmark scoring helpers in
/// Build.Benchmark.cs: the full-suite gates (count frozen to the starter
/// commit, Test/e2e hash identity) and the counting/hash helpers. Every gate
/// ships with its negative control — the fixture that fails without it.
/// Member order follows StyleCop SA1201/SA1202/SA1204: public before private,
/// statics before instance.</summary>
public class BenchmarkScoringTests : IDisposable
{
  private readonly List<string> tempDirs = [];

  private sealed record TempRepo(AbsolutePath Root, string StarterSha, string Workspace);

  private const string AlphaFixture =
      "public class Alpha\n{\n  [Fact] public void A1() { }\n  [Fact] public void A2() { }\n}\n";

  private const string BetaFixture =
      "public class Beta\n{\n  [Theory] public void B1() { }\n}\n";

  private static readonly List<(string Path, string Content)> StarterFiles =
  [
      ("Test/e2e/E2eTests/Tests/Alpha.cs", AlphaFixture),
      ("Test/e2e/E2eTests/Tests/Beta.cs", BetaFixture),
  ];

  [Fact]
  public void FullSuiteGate_PassesWhenAllStarterFactsRan()
  {
    var repo = CreateRepo(StarterFiles);
    var data = RunData(3, repo.StarterSha, repo.Workspace);
    Assert.True(Build.BenchmarkApplyFullSuiteGates(true, data, repo.Root));
  }

  [Fact]
  public void FullSuiteGate_FailsOnSubsetRun()
  {
    // Negative control: the starter has three facts; a TRX reporting two
    // ran a subset and must not be valid.
    var repo = CreateRepo(StarterFiles);
    var data = RunData(2, repo.StarterSha, repo.Workspace);
    Assert.False(Build.BenchmarkApplyFullSuiteGates(true, data, repo.Root));
  }

  [Fact]
  public void FullSuiteGate_PassesWhenWorkspaceTreeHashMatchesStarter()
  {
    var repo = CreateRepo(StarterFiles);
    var data = RunData(3, repo.StarterSha, repo.Workspace);
    Assert.True(Build.BenchmarkApplyFullSuiteGates(true, data, repo.Root));
  }

  [Fact]
  public void FullSuiteGate_FailsWhenWorkspaceEditsTheSuite()
  {
    // Negative control: same three facts, but one file's body changed —
    // the hash identity gate must reject it even though the count passes.
    var repo = CreateRepo(
    [
        ("Test/e2e/E2eTests/Tests/Alpha.cs", "public class Alpha\n{\n  [Fact] public void A1() { }\n  [Fact] public void A2() { } // tweaked\n}\n"),
        ("Test/e2e/E2eTests/Tests/Beta.cs", "public class Beta\n{\n  [Theory] public void B1() { }\n}\n"),
    ]);
    var data = RunData(3, repo.StarterSha, repo.Workspace);
    Assert.False(Build.BenchmarkApplyFullSuiteGates(true, data, repo.Root));
  }

  [Fact]
  public void FullSuiteGate_FailsWhenVacuousTestsReplaceTheSuite()
  {
    // Negative control: delete the real tests, write three vacuous ones.
    // The count gate alone would pass; the hash gate must not.
    var repo = CreateRepo(
    [
        ("Test/e2e/E2eTests/Tests/Alpha.cs", "public class Vacuous\n{\n  [Fact] public void V1() { }\n  [Fact] public void V2() { }\n}\n"),
        ("Test/e2e/E2eTests/Tests/Beta.cs", "public class Vacuous2\n{\n  [Theory] public void V3() { }\n}\n"),
    ]);
    var data = RunData(3, repo.StarterSha, repo.Workspace);
    Assert.False(Build.BenchmarkApplyFullSuiteGates(true, data, repo.Root));
  }

  [Theory]
  [InlineData(true, true)]  // ep9's exact shape: a format run re-encoded the tree to BOM + CRLF.
  [InlineData(false, true)] // Line endings only (CRLF).
  [InlineData(true, false)] // BOM only.
  public void FullSuiteGate_PassesWhenWorkspaceOnlyReencodesTheSuite(bool addBom, bool useCrlf)
  {
    // Negative control for the encoding-normalized identity hash: the starter
    // fixture ships LF/no-BOM; the workspace re-encodes the same content the
    // way a dotnet format run would. Identity is content modulo BOM/line
    // endings, so the cosmetic repair must not flip the gate — while the
    // content-change controls above and below still do.
    var repo = CreateRepo(
    [
        ("Test/e2e/E2eTests/Tests/Alpha.cs", Reencode(AlphaFixture, addBom, useCrlf)),
        ("Test/e2e/E2eTests/Tests/Beta.cs", Reencode(BetaFixture, addBom, useCrlf)),
    ]);
    var data = RunData(3, repo.StarterSha, repo.Workspace);
    Assert.True(Build.BenchmarkApplyFullSuiteGates(true, data, repo.Root));
  }

  [Fact]
  public void CountStarterFactsAt_CountsFactsAndTheoriesAtACommit()
  {
    var repo = CreateRepo(StarterFiles);
    Assert.Equal(3, Build.CountStarterFactsAt(repo.Root, repo.StarterSha));
  }

  [Fact]
  public void CountStarterFacts_CountsFactsAndTheoriesInWorkingTree()
  {
    var repo = CreateRepo(StarterFiles);
    Assert.Equal(3, Build.CountStarterFacts(repo.Root));
  }

  [Fact]
  public void TreeContentHash_MatchesForIdenticalTrees()
  {
    var repo = CreateRepo(StarterFiles);
    Assert.Equal(
        Build.TreeContentHash(repo.Root, repo.StarterSha),
        Build.TreeContentHashGitIndex(repo.Workspace));
  }

  [Fact]
  public void TreeContentHash_DiffersWhenAnyFileDiffers()
  {
    // Negative control: one byte changed in one file must change the hash.
    var repo = CreateRepo(
    [
        ("Test/e2e/E2eTests/Tests/Alpha.cs", "public class Alpha\n{\n  [Fact] public void A1() { }\n  [Fact] public void A2() { }\n}\n"),
        ("Test/e2e/E2eTests/Tests/Beta.cs", "public class Beta\n{\n  [Theory] public void B1() { } // x\n}\n"),
    ]);
    Assert.NotEqual(
        Build.TreeContentHash(repo.Root, repo.StarterSha),
        Build.TreeContentHashGitIndex(repo.Workspace));
  }

  public void Dispose()
  {
    foreach (var dir in tempDirs)
    {
      try
      {
        Directory.Delete(dir, recursive: true);
      }
      catch (IOException)
      {
        // Temp dirs are best-effort; the OS reclaims them.
      }
    }
  }

  private static JsonElement RunData(int e2eTotal, string starterSha, string workspace)
  {
    var json = """
        {
          "test_results": {
            "e2e": { "total": %TOTAL%, "passed": %TOTAL%, "failed": 0, "skipped": 0, "missing": false },
            "summary": { "total": %TOTAL%, "passed": %TOTAL%, "failed": 0, "skipped": 0, "complete": true, "all_passing": true }
          },
          "starter_sha": "%SHA%",
          "workspace": "%WS%",
          "agent_duration_seconds": 600,
          "suite_exit_codes": { "TestServerPostmanAuth": 0, "TestE2e": 0 }
        }
        """
        .Replace("%TOTAL%", e2eTotal.ToString())
        .Replace("%SHA%", starterSha)
        .Replace("%WS%", workspace);
    return JsonDocument.Parse(json).RootElement;
  }

  private static void RunGit(AbsolutePath cwd, string args)
  {
    var psi = new System.Diagnostics.ProcessStartInfo
    {
      FileName = "git",
      Arguments = args,
      WorkingDirectory = (string)cwd,
      UseShellExecute = false,
    };
    using var process = System.Diagnostics.Process.Start(psi)!;
    process.WaitForExit();
  }

  private static string CaptureGit(AbsolutePath cwd, string args)
  {
    var psi = new System.Diagnostics.ProcessStartInfo
    {
      FileName = "git",
      Arguments = args,
      WorkingDirectory = (string)cwd,
      RedirectStandardOutput = true,
      UseShellExecute = false,
    };
    using var process = System.Diagnostics.Process.Start(psi)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return output.Trim();
  }

  /// <summary>Re-encodes fixture text the way a format run would: prepend a
  /// UTF-8 BOM and/or collapse LF line endings to CRLF. The encoding negative
  /// control uses it — the bytes change, the content does not.</summary>
  private static string Reencode(string text, bool addBom, bool useCrlf)
  {
    if (useCrlf)
    {
      text = text.Replace("\n", "\r\n");
    }

    return addBom ? "\uFEFF" + text : text;
  }

  /// <summary>Builds a throwaway git repo with a starter commit carrying a
  /// Test/e2e tree (two test files, three facts) and a second commit whose
  /// workspace content is whatever the test supplies. Returns the repo root,
  /// the starter sha and the workspace path.</summary>
  private TempRepo CreateRepo(List<(string Path, string Content)> workspaceE2eContent)
  {
    var dir = Directory.CreateTempSubdirectory("benchmark-scoring-");
    tempDirs.Add(dir.FullName);
    var root = (AbsolutePath)dir.FullName;

    RunGit(root, "init -q -b main");
    RunGit(root, "config user.name test");
    RunGit(root, "config user.email test@local");

    // Starter state: three [Fact]/[Theory] across two files.
    (root / "Test" / "e2e" / "E2eTests" / "Tests" / "Alpha.cs").Parent.CreateDirectory();
    (root / "Test" / "e2e" / "E2eTests" / "Tests" / "Alpha.cs").WriteAllText(AlphaFixture);
    (root / "Test" / "e2e" / "E2eTests" / "Tests" / "Beta.cs").WriteAllText(BetaFixture);
    RunGit(root, "add -A");
    RunGit(root, "commit -q -m starter");
    var starterSha = CaptureGit(root, "rev-parse HEAD");

    // Workspace state: whatever the test wants the agent's tree to be.
    var workspaceDir = Directory.CreateTempSubdirectory("benchmark-workspace-");
    tempDirs.Add(workspaceDir.FullName);
    var workspace = (AbsolutePath)workspaceDir.FullName;
    RunGit(workspace, "init -q -b experiment");
    RunGit(workspace, "config user.name test");
    RunGit(workspace, "config user.email test@local");
    foreach (var (path, content) in workspaceE2eContent)
    {
      var file = workspace / path;
      file.Parent.CreateDirectory();
      file.WriteAllText(content);
    }

    RunGit(workspace, "add -A");
    RunGit(workspace, "commit -q -m agent");
    return new TempRepo(root, starterSha, workspace);
  }
}

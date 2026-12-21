using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nuke.Common;
using Nuke.Common.IO;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.Docker;
using Serilog;

public partial class Build
{
  [Parameter("Results JSON to score (default: the newest run in the workspace base)")]
  internal readonly AbsolutePath? BenchmarkResultsFile;

  [Parameter("Base directory holding run directories (default: /tmp/harness-runs)")]
  internal readonly AbsolutePath? BenchmarkRunsBase;

  [Parameter("Print the score JSON without recording an iteration")]
  internal readonly bool BenchmarkNoRecord;

  // --- Scoring constants (GOAL.md contract) ---------------------------------
  // 50 points: all suites green, every report present, nothing failed or
  // skipped, and the full-suite gates pass. 45: the partial-test cap for a
  // failing run. Alignment: max 30. Time: max(0, floor(20*(90-min)/60)),
  // bonuses only on a valid result — "any passing run (50+) always beats any
  // failing run (max 45)".
  private const int BenchmarkValidTestScore = 50;
  private const int BenchmarkPartialTestCap = 45;
  private const int BenchmarkTimeBonusMax = 20;
  private const int BenchmarkTimeBonusCutoffMinutes = 90;
  private const long BenchmarkPreflightMinimumFreeBytes = 5L * 1024 * 1024 * 1024;

  internal Target Benchmark => _ => _
      .Description("Benchmark entry point: run one experiment (BenchmarkRun) then score it (BenchmarkScore)")
      .DependsOn(BenchmarkRun)
      .DependsOn(BenchmarkScore);

  internal Target BenchmarkRun => _ => _
      .Description("Run one RealWorld benchmark experiment: export the frozen starter, launch the dsh headless agent, run the evaluation suites, write the results JSON")
      .DependsOn(RunExperiment);

  internal Target BenchmarkPreflightChecks => _ => _
      .Description("Validate Docker Engine, Docker Compose, and benchmark workspace prerequisites")
      .Executes(() =>
      {
        BenchmarkCheckDocker();
        var workspaceBase = ExperimentWorkspaceBase ?? (AbsolutePath)"/tmp/harness-runs";
        BenchmarkCheckWorkspace(workspaceBase);
      });

  internal Target BenchmarkScore => _ => _
      .Description("Score a benchmark results JSON: full-suite gates, test score, alignment audit, time bonus, iterations.jsonl record")
      .Executes(() =>
      {
        var resultsFile = BenchmarkResultsFile ?? BenchmarkFindLatestResults(BenchmarkRunsBase);
        if (!resultsFile.FileExists())
        {
          throw new Exception("Results file not found: " + resultsFile);
        }

        Log.Information("Scoring {Results}", resultsFile);
        var runData = JsonDocument.Parse(resultsFile.ReadAllText()).RootElement;

        var testResults = runData.GetProperty("test_results");
        var summary = testResults.GetProperty("summary");
        var allPassing = summary.GetProperty("all_passing").GetBoolean();
        var totalTests = summary.GetProperty("total").GetInt32();
        var passedTests = summary.GetProperty("passed").GetInt32();
        var skippedTests = summary.GetProperty("skipped").GetInt32();
        var agentDuration = runData.GetProperty("agent_duration_seconds").GetInt32();

        var suitesOk = runData.GetProperty("suite_exit_codes")
            .EnumerateObject()
            .All(property => property.Value.GetInt32() == 0);

        // --- Full-suite gates: frozen to the starter commit -------------------
        // COUNT — every [Fact]/[Theory] in the starter's Test/e2e/E2eTests must
        // have run. IDENTITY — the agent's whole Test/e2e tree must hash-match
        // the starter's, so deleting tests (or replacing them with vacuous
        // ones) cannot shrink or fake the suite the run is scored against. The
        // hash is encoding-normalized (BOM/CRLF-insensitive): a cosmetic
        // encoding repair — the lint gate's BOM+CRLF push against files that
        // shipped with the opposite encoding — is not an edit of the suite.
        allPassing = BenchmarkApplyFullSuiteGates(allPassing, runData, RootDirectory);

        // --- Test score --------------------------------------------------------
        int testScore;
        var validResult = allPassing && suitesOk;
        if (validResult)
        {
          testScore = BenchmarkValidTestScore;
        }
        else
        {
          testScore = totalTests > 0
              ? passedTests * BenchmarkPartialTestCap / totalTests
              : 0;
        }

        // --- Alignment audit (against the source repo, not the workspace) ------
        var alignmentJson = ExperimentRunCapture(RootDirectory, "bash", "scripts/alignment-audit.sh " + (string)RootDirectory);
        var alignmentDoc = JsonDocument.Parse(alignmentJson).RootElement;
        var alignmentScore = alignmentDoc.GetProperty("score").GetInt32();

        // --- Time bonus (only on a valid result) --------------------------------
        var timeScore = 0;
        if (validResult)
        {
          var agentMinutes = agentDuration / 60;
          if (agentMinutes < BenchmarkTimeBonusCutoffMinutes)
          {
            // max(0, floor(20 * (90 - min) / 60)): 30min=20, 60min=10, 90min=0.
            timeScore = BenchmarkTimeBonusMax
                * (BenchmarkTimeBonusCutoffMinutes - agentMinutes)
                / 60;
            timeScore = Math.Clamp(timeScore, 0, BenchmarkTimeBonusMax);
          }
        }

        // --- Total ----------------------------------------------------------------
        var totalScore = validResult
            ? testScore + alignmentScore + timeScore
            : testScore;

        var scoreJson = new StringBuilder();
        scoreJson.AppendLine("{");
        scoreJson.AppendLine("  \"score\": " + totalScore + ",");
        scoreJson.AppendLine("  \"max\": 100,");
        scoreJson.AppendLine("  \"valid_result\": " + (validResult ? "true" : "false") + ",");
        scoreJson.AppendLine("  \"components\": {");
        scoreJson.AppendLine("    \"tests\": " + testScore + ",");
        scoreJson.AppendLine("    \"alignment\": " + alignmentScore + ",");
        scoreJson.AppendLine("    \"time\": " + timeScore);
        scoreJson.AppendLine("  },");
        scoreJson.AppendLine("  \"bonuses_applied\": " + (validResult ? "true" : "false") + ",");
        scoreJson.AppendLine("  \"test_results\": " + testResults.GetRawText() + ",");
        scoreJson.AppendLine("  \"alignment\": " + alignmentDoc.GetRawText() + ",");
        scoreJson.AppendLine("  \"run\": " + runData.GetRawText());
        scoreJson.AppendLine("}");
        Log.Information("{ScoreJson}", scoreJson.ToString());

        // --- Record the iteration --------------------------------------------------
        if (!BenchmarkNoRecord)
        {
          var runId = runData.TryGetProperty("run_id", out var id) ? id.GetString() : string.Empty;
          var iteration = new StringBuilder();
          iteration.Append("{\"timestamp\":\"")
              .Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"))
              .Append("\",\"score\":").Append(totalScore)
              .Append(",\"max\":100,\"tests\":").Append(testScore)
              .Append(",\"alignment\":").Append(alignmentScore)
              .Append(",\"time\":").Append(timeScore)
              .Append(",\"valid_result\":").Append(validResult ? "true" : "false")
              .Append(",\"suites_ok\":").Append(suitesOk ? "true" : "false")
              .Append(",\"skipped_tests\":").Append(skippedTests)
              .Append(",\"agent_duration\":").Append(agentDuration)
              .Append(",\"total_tests\":").Append(totalTests)
              .Append(",\"passed_tests\":").Append(passedTests)
              .Append(",\"all_passing\":").Append(allPassing ? "true" : "false")
              .Append(",\"run_id\":").Append(JsonSerializer.Serialize(runId))
              .Append("}");
          var iterationsFile = RootDirectory / "iterations.jsonl";
          iterationsFile.AppendAllText(iteration.ToString() + Environment.NewLine);
          Log.Information("Iteration recorded in {File}", iterationsFile);
        }
      });

  /// <summary>Applies the two full-suite gates and returns the (possibly
  /// downgraded) all-passing flag. Both gates freeze to the run's starter
  /// commit so the agent cannot shrink or fake the suite: a TRX reporting
  /// fewer tests than the starter's [Fact]/[Theory] count ran a subset, and a
  /// Test/e2e tree whose content hash differs from the starter's was edited
  /// (the hash ignores BOM/line-ending-only differences — see
  /// TreeContentHash).
  /// <paramref name="repoRoot"/> is the repo that holds <c>starter_sha</c> (the
  /// source repo in production, a throwaway repo in the unit tests).
  /// Package-private for the unit tests.</summary>
  internal static bool BenchmarkApplyFullSuiteGates(bool allPassing, JsonElement runData, AbsolutePath repoRoot)
  {
    var testResults = runData.GetProperty("test_results");
    var e2eTotal = testResults.TryGetProperty("e2e", out var e2e)
        && e2e.TryGetProperty("total", out var e2eTotalProp)
            ? e2eTotalProp.GetInt32()
            : 0;

    var starterSha = runData.TryGetProperty("starter_sha", out var sha)
        ? sha.GetString()
        : null;
    var workspace = runData.TryGetProperty("workspace", out var ws)
        ? ws.GetString()
        : null;

    // When the starter commit is known and lives in this repo, freeze both
    // gates to it. Otherwise fall back to the working tree's own counts.
    if (!string.IsNullOrWhiteSpace(starterSha) && GitObjectExists(repoRoot, starterSha))
    {
      var fullCount = CountStarterFactsAt(repoRoot, starterSha);
      if (fullCount > 0 && e2eTotal < fullCount)
      {
        Log.Warning("E2E ran {Ran} of {Full} full-suite tests — subset run, not valid.", e2eTotal, fullCount);
        return false;
      }

      if (!string.IsNullOrWhiteSpace(workspace))
      {
        var workspacePath = (AbsolutePath)workspace;
        if ((workspacePath / "Test" / "e2e").DirectoryExists())
        {
          var starterHash = TreeContentHash(repoRoot, starterSha);
          var agentHash = TreeContentHashGitIndex(workspacePath);
          if (starterHash != agentHash)
          {
            Log.Warning("Test/e2e does not hash-match the starter — suite was edited, not valid.");
            return false;
          }
        }
      }

      return allPassing;
    }

    var fallbackFull = CountStarterFacts(repoRoot);
    if (fallbackFull > 0 && e2eTotal < fallbackFull)
    {
      Log.Warning("E2E ran {Ran} of {Full} full-suite tests — subset run, not valid.", e2eTotal, fallbackFull);
      return false;
    }

    return allPassing;
  }

  /// <summary>The full-suite E2E count: [Fact]/[Theory] attributes under
  /// Test/e2e/E2eTests at the given git commit. Package-private for tests.</summary>
  internal static int CountStarterFactsAt(AbsolutePath repoRoot, string commit)
  {
    var output = ExperimentRunQuiet(
        repoRoot,
        "git",
        "grep -h \"\\[Fact\\]\\|\\[Theory\\]\" " + commit + " -- \"Test/e2e/E2eTests/*.cs\"");
    return output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Length;
  }

  /// <summary>The full-suite E2E count from the working tree (fallback when
  /// the starter sha is unknown). Package-private for tests.</summary>
  internal static int CountStarterFacts(AbsolutePath repoRoot)
  {
    var e2eDir = repoRoot / "Test" / "e2e" / "E2eTests";
    if (!e2eDir.DirectoryExists())
    {
      return 0;
    }

    var count = 0;
    foreach (var file in e2eDir.GlobFiles("**/*.cs"))
    {
      var text = file.ReadAllText();
      count += Regex.Matches(text, @"\[Fact\]|\[Theory\]").Count;
    }

    return count;
  }

  /// <summary>Content hash of every blob under Test/e2e at a git commit:
  /// "&lt;normalized-content-sha&gt; &lt;path&gt;" lines, sorted, sha256'd. Each
  /// blob's bytes are normalized for identity first — a leading UTF-8 BOM
  /// stripped, CRLF collapsed to LF — so a pure encoding repair (the lint
  /// gate's BOM+CRLF push against files that shipped with the opposite
  /// encoding) cannot flip the gate, while any real content or path change
  /// still does. Two trees hash-match when every file's path and content are
  /// identical modulo BOM/line endings. Package-private for tests.</summary>
  internal static string TreeContentHash(AbsolutePath repoRoot, string commit)
  {
    var output = ExperimentRunQuiet(repoRoot, "git", "ls-tree -r " + commit + " -- Test/e2e");
    var entries = output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line =>
        {
          var parts = line.Split('\t', 2);
          return parts.Length == 2 ? parts[0].Split(' ')[2] + " " + parts[1] : line;
        })
        .ToList();
    return HashNormalizedEntries(repoRoot, entries);
  }

  /// <summary>Content hash of every tracked file under Test/e2e in a git
  /// workspace, from the index. Normalized the same way as TreeContentHash
  /// (BOM/line-ending-insensitive) so the two are comparable. Package-private
  /// for tests.</summary>
  internal static string TreeContentHashGitIndex(AbsolutePath workspace)
  {
    var output = ExperimentRunQuiet(workspace, "git", "ls-files -s -- Test/e2e");
    var entries = output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(line =>
        {
          var parts = line.Split('\t', 2);
          return parts.Length == 2 ? parts[0].Split(' ')[1] + " " + parts[1] : line;
        })
        .ToList();
    return HashNormalizedEntries(workspace, entries);
  }

  internal static void BenchmarkEnsureMinimumFreeSpace(
      long availableFreeBytes,
      long minimumFreeBytes,
      AbsolutePath workspaceBase)
  {
    if (availableFreeBytes < minimumFreeBytes)
    {
      throw new Exception(
          $"Benchmark preflight failed: insufficient disk space at {workspaceBase}: "
          + $"{availableFreeBytes} bytes available, {minimumFreeBytes} bytes required.");
    }
  }

  /// <summary>Replaces each "&lt;blob-sha&gt; &lt;path&gt;" entry's blob sha with the
  /// sha256 of that blob's identity-normalized bytes, keeping the
  /// sorted-digest shape. Entries that do not resolve to a blob fall through
  /// verbatim, as the old blob-sha hash did for unparseable lines.</summary>
  private static string HashNormalizedEntries(AbsolutePath repo, List<string> entries)
  {
    var contents = ReadBlobBytes(repo, entries.Select(line => line.Split(' ', 2)[0]));
    var lines = entries.Select(line =>
    {
      var split = line.Split(' ', 2);
      return contents.TryGetValue(split[0], out var bytes)
          ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
              NormalizeForIdentity(bytes))).ToLowerInvariant() + " " + split[1]
          : line;
    });
    return HashSortedLines(lines);
  }

  /// <summary>Fetches the named blobs' raw bytes with one "git cat-file
  /// --batch" process: one sha per stdin line, and the response stream
  /// carries "&lt;sha&gt; &lt;type&gt; &lt;size&gt;\n&lt;size bytes&gt;\n" per request.
  /// Sizes come from the headers, so the read is binary-safe — content is
  /// never line-split. A missing blob gets no entry, leaving the caller's
  /// verbatim fallback intact.</summary>
  private static Dictionary<string, byte[]> ReadBlobBytes(AbsolutePath repo, IEnumerable<string> blobShas)
  {
    var shas = blobShas.Distinct().ToList();
    var result = new Dictionary<string, byte[]>();
    if (shas.Count == 0)
    {
      return result;
    }

    var startInfo = new System.Diagnostics.ProcessStartInfo
    {
      FileName = "git",
      Arguments = "cat-file --batch",
      WorkingDirectory = (string)repo,
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      UseShellExecute = false,
    };
    using var process = System.Diagnostics.Process.Start(startInfo)!;
    foreach (var sha in shas)
    {
      process.StandardInput.WriteLine(sha);
    }

    process.StandardInput.Close();
    var stdout = process.StandardOutput.BaseStream;
    foreach (var sha in shas)
    {
      var header = ReadAsciiLine(stdout);
      var fields = header.Split(' ');
      if (fields.Length < 3 || fields[1] != "blob")
      {
        continue; // missing or unexpected object type — leave it to the fallback
      }

      var bytes = ReadExactly(stdout, int.Parse(fields[2]));
      stdout.ReadByte(); // the separator newline that follows the content
      result[sha] = bytes;
    }

    process.WaitForExit();
    return result;
  }

  private static string ReadAsciiLine(Stream stream)
  {
    var line = new List<byte>();
    int value;
    while ((value = stream.ReadByte()) != -1 && value != '\n')
    {
      line.Add((byte)value);
    }

    return Encoding.ASCII.GetString(line.ToArray());
  }

  private static byte[] ReadExactly(Stream stream, int count)
  {
    var buffer = new byte[count];
    var read = 0;
    while (read < count)
    {
      var got = stream.Read(buffer, read, count - read);
      if (got == 0)
      {
        throw new Exception("git cat-file output ended after " + read + " of " + count + " bytes.");
      }

      read += got;
    }

    return buffer;
  }

  /// <summary>Collapses the identity-irrelevant encoding differences: a
  /// leading UTF-8 BOM (EF BB BF) and CRLF line endings (0D 0A to 0A). A lone
  /// CR stays — it is content, not a CRLF half. Everything else (indentation,
  /// trailing whitespace, text) remains byte-exact, so only cosmetic encoding
  /// repairs become invisible to the identity gate.</summary>
  private static byte[] NormalizeForIdentity(byte[] bytes)
  {
    var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
    var normalized = new List<byte>(bytes.Length - start);
    for (var i = start; i < bytes.Length; i++)
    {
      if (bytes[i] == 0x0D && i + 1 < bytes.Length && bytes[i + 1] == 0x0A)
      {
        continue;
      }

      normalized.Add(bytes[i]);
    }

    return normalized.ToArray();
  }

  private static string HashSortedLines(IEnumerable<string> lines)
  {
    var sorted = lines.OrderBy(line => line, StringComparer.Ordinal).ToList();
    var joined = string.Join("\n", sorted);
    var hash = System.Security.Cryptography.SHA256.HashData(
        Encoding.UTF8.GetBytes(joined));
    return Convert.ToHexString(hash).ToLowerInvariant();
  }

  private static bool GitObjectExists(AbsolutePath repoRoot, string revision)
  {
    var process = ProcessTasks.StartProcess(
        "git",
        "cat-file -e " + revision,
        workingDirectory: repoRoot,
        logOutput: false);
    process.WaitForExit();
    return process.ExitCode == 0;
  }

  private static void BenchmarkCheckDocker()
  {
    try
    {
      DockerTasks.DockerVersion(_ => _.SetFormat("{{.Server.Version}}"));
      DockerTasks.Docker("compose version");
    }
    catch (Exception ex)
    {
      throw new Exception(
          "Benchmark preflight failed: Docker Engine and Docker Compose must be available to the current user.",
          ex);
    }

    Log.Information("Docker Engine and Docker Compose preflight checks passed");
  }

  private static void BenchmarkCheckWorkspace(AbsolutePath workspaceBase)
  {
    try
    {
      workspaceBase.CreateDirectory();
    }
    catch (Exception ex)
    {
      throw new Exception(
          $"Benchmark preflight failed: cannot create workspace directory {workspaceBase}.",
          ex);
    }

    long freeBytes;
    try
    {
      freeBytes = new System.IO.DriveInfo((string)workspaceBase).AvailableFreeSpace;
    }
    catch (Exception ex)
    {
      throw new Exception(
          $"Benchmark preflight failed: cannot inspect disk space for {workspaceBase}.",
          ex);
    }

    BenchmarkEnsureMinimumFreeSpace(
        freeBytes,
        BenchmarkPreflightMinimumFreeBytes,
        workspaceBase);
    Log.Information(
        "Benchmark workspace {Workspace} has {FreeBytes} bytes free",
        workspaceBase,
        freeBytes);
  }

  /// <summary>The newest <c>*-results.json</c> under the runs base directory,
  /// by write time. Used when BenchmarkScore gets no explicit results file.</summary>
  private static AbsolutePath BenchmarkFindLatestResults(AbsolutePath? runsBase)
  {
    var baseDir = runsBase ?? (AbsolutePath)"/tmp/harness-runs";
    if (!baseDir.DirectoryExists())
    {
      throw new Exception("Runs base directory not found: " + baseDir);
    }

    var newest = baseDir
        .GlobFiles("*-results.json")
        .OrderByDescending(file => file.ToFileInfo().LastWriteTimeUtc)
        .FirstOrDefault();
    if (newest is null)
    {
      throw new Exception("No *-results.json found under " + baseDir);
    }

    return newest;
  }
}

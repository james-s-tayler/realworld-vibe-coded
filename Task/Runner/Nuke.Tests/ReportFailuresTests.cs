using System.Diagnostics;
using System.Text;
using Nuke.Common.IO;
using Xunit;

namespace BuildTests;

/// <summary>Unit tests for the failures-surfacing helpers in Build.Test.cs:
/// ExtractFailures / CountFailureBlocks / RenderFailuresOverview (the
/// agent-facing failures overview with line anchors), the slim-report
/// elision contract (rendered through the repo-local Liquid template), and
/// the CI ExtractReportSummary regression guard. Every gate ships with its
/// negative control — the fixture that fails without it. Fixtures are
/// embedded const strings mirroring the real LiquidTestReport block shape
/// (verified against the archived campaign reports). Member order follows
/// StyleCop SA1201/SA1202/SA1204: public before private, statics before
/// instance.</summary>
public class ReportFailuresTests : IDisposable
{
  private readonly List<string> tempDirs = [];

  /// <summary>A failing report in the real LiquidTestReport shape: stats +
  /// one "---" + the ❌ Failed group header + two per-test ❌ blocks (one
  /// with a multi-line Message and a two-line stack trace, for the range
  /// math). The group header "❌ Failed (2)" is the parser's negative
  /// control — a label, not a test.</summary>
  private const string FailingReportFixture =
      """
      # nuke TestServer Results
      ### Run Summary

      <p>
      <strong>Overall Result:</strong> ❌ Fail <br />
      <strong>Pass Rate:</strong> 50.00% <br />
      <strong>Total Tests:</strong> 2 <br />
      </p>

      <table>
      <thead>
      <tr>
      <th>✔️ Passed</th>
      <th>❌ Failed</th>
      </tr>
      </thead>
      <tbody>
      <tr>
      <td>0</td>
      <td>2</td>
      </tr>
      </tbody>
      </table>

      ---

      #### Server.Sample.dll
      <strong>Group Result:</strong> ❌ Fail <br />
      <details open>
      <summary><strong>Results:</strong></summary>
      <details>
      <summary>❌ Failed (2)</summary>
      <table>
      <thead>
      <tr>
      <th>Test</th>
      <th>Duration</th>
      </tr>
      </thead>
      <tbody>
      <tr>
      <td>
      <details>
      <summary>
      ❌ Alpha.One
      </summary>
      Source:
      <blockquote>Server.Sample.Alpha.One</blockquote>
      Message:
      <blockquote>First line of the alpha message
          should be
          False but was True</blockquote>
      Stack Trace:
      <blockquote>   at Alpha.One() in /src/Alpha.cs:line 10
         at Alpha.Helper() in /src/Alpha.cs:line 99</blockquote>
      </details>
      </td>
      <td>1s 200ms</td>
      </tr>
      <tr>
      <td>
      <details>
      <summary>
      ❌ Beta.Two
      </summary>
      Source:
      <blockquote>Server.Sample.Beta.Two</blockquote>
      Message:
      <blockquote>beta failed badly</blockquote>
      Stack Trace:
      <blockquote>   at Beta.Two() in /src/Beta.cs:line 20</blockquote>
      </details>
      </td>
      <td>3s 400ms</td>
      </tr>
      </tbody>
      </table>
      </details>
      </details>

      ---

      [Created using Liquid Test Reports](https://example.com)
      """;

  /// <summary>A green report: stats + ✔️ per-test detail + further "---"
  /// lines. Negative control for the failure parser (❌ appears mid-line in
  /// the stats table header) and for the summary extraction (multiple
  /// "---" separators — only the first one closes the summary).</summary>
  private const string GreenReportFixture =
      """
      # nuke TestServer Results
      ### Run Summary

      <p>
      <strong>Overall Result:</strong> ✔️ Pass <br />
      <strong>Pass Rate:</strong> 100.00% <br />
      <strong>Total Tests:</strong> 1 <br />
      </p>

      <table>
      <thead>
      <tr>
      <th>✔️ Passed</th>
      <th>❌ Failed</th>
      </tr>
      </thead>
      <tbody>
      <tr>
      <td>1</td>
      <td>0</td>
      </tr>
      </tbody>
      </table>

      ---

      #### Server.Sample.dll
      <strong>Group Result:</strong> ✔️ Pass <br />
      <details open>
      <summary><strong>Results:</strong></summary>
      <details>
      <summary>✔️ Passed (1)</summary>
      <table>
      <thead>
      <tr>
      <th>Test</th>
      <th>Duration</th>
      </tr>
      </thead>
      <tbody>
      <tr>
      <td>
      <details>
      <summary>
      ✔️ Gamma.Three
      </summary>
      Source:
      <blockquote>Server.Sample.Gamma.Three</blockquote>
      </details>
      </td>
      <td>1s</td>
      </tr>
      </tbody>
      </table>
      </details>
      </details>

      ---

      [Created using Liquid Test Reports](https://example.com)
      """;

  /// <summary>Synthetic JUnit input (the liquid tool's compact input format)
  /// for the template-render test: three tests, one passing, two failing —
  /// the passing one is the elision negative control (the default template
  /// would list it per-test; the slim template must not).</summary>
  private const string FailingJUnitFixture =
      """
      <?xml version="1.0" encoding="utf-8"?>
      <testsuites>
        <testsuite name="Server.Sample" tests="3" failures="2" time="1.5" timestamp="2026-12-16T01:00:00" package="Server.Sample.dll" hostname="fixture">
          <testcase name="PassingTest" classname="Server.Sample.PassingTests" time="0.5" />
          <testcase name="FailingOne" classname="Server.Sample.FailingTests" time="0.5">
            <failure message="alpha failed">
         at Alpha.One() in /src/Alpha.cs:line 10</failure>
          </testcase>
          <testcase name="FailingTwo" classname="Server.Sample.FailingTests" time="0.5">
            <failure message="beta failed">
         at Beta.Two() in /src/Beta.cs:line 20</failure>
          </testcase>
        </testsuite>
      </testsuites>
      """;

  private const string GreenJUnitFixture =
      """
      <?xml version="1.0" encoding="utf-8"?>
      <testsuites>
        <testsuite name="Server.Sample" tests="2" failures="0" time="1.0" timestamp="2026-12-16T01:00:00" package="Server.Sample.dll" hostname="fixture">
          <testcase name="PassingTest" classname="Server.Sample.PassingTests" time="0.5" />
          <testcase name="PassingTest2" classname="Server.Sample.PassingTests" time="0.5" />
        </testsuite>
      </testsuites>
      """;

  [Fact]
  public void Failures_ExtractedWithLineAnchors()
  {
    var reportFile = WriteTempReport(FailingReportFixture);
    var fixtureLines = FixtureLines(FailingReportFixture);
    var failures = Build.ExtractFailures(reportFile);

    Assert.Equal(2, failures.Count);
    Assert.Equal(Array.FindIndex(fixtureLines, l => l == "❌ Alpha.One") + 1, failures[0].Line);
    Assert.Equal("Alpha.One", failures[0].Test);
    Assert.Equal("First line of the alpha message", failures[0].Message); // multi-line truncated to the first line
    Assert.Equal(Array.FindIndex(fixtureLines, l => l == "❌ Beta.Two") + 1, failures[1].Line);
    Assert.Equal("Beta.Two", failures[1].Test);
    Assert.Equal("beta failed badly", failures[1].Message);

    // Negative control: the "❌ Failed (2)" group header is a block label,
    // not a test — counting it would make three, and naming it would leak
    // "Failed" into the index.
    Assert.DoesNotContain(failures, f => f.Test.StartsWith("Failed"));

    // Cap control: 21 failures count as 21, but only the first
    // MaxListedFailures are listed (the render adds "…and N more").
    var manyFile = WriteTempReport(ManyFailuresReport(21));
    Assert.Equal(21, Build.CountFailureBlocks(manyFile));
    Assert.Equal(Build.MaxListedFailures, Build.ExtractFailures(manyFile).Count);
  }

  [Fact]
  public void Failures_EmptyOnGreenReport()
  {
    // Negative control: the green fixture still carries ❌ mid-line (the
    // stats table header "❌ Failed") and ✔️ per-test blocks — neither may
    // surface as a failure.
    var reportFile = WriteTempReport(GreenReportFixture);
    Assert.Empty(Build.ExtractFailures(reportFile));
    Assert.Equal(0, Build.CountFailureBlocks(reportFile));
  }

  [Fact]
  public void Overview_CarryFileLineCountAndPerFailureAnchors()
  {
    var reportFile = WriteTempReport(FailingReportFixture);
    var totalLines = reportFile.ReadAllLines().Length;
    var fixtureLines = FixtureLines(FailingReportFixture);

    var overview = Build.RenderFailuresOverview(reportFile, "Reports/Server/Artifacts/Tests/Report.md");
    var alphaLine = Array.FindIndex(fixtureLines, l => l == "❌ Alpha.One") + 1;
    var betaLine = Array.FindIndex(fixtureLines, l => l == "❌ Beta.Two") + 1;

    Assert.Contains("Reports/Server/Artifacts/Tests/Report.md", overview);
    Assert.Contains($"({totalLines} lines)", overview);
    Assert.Contains($"[1] line {alphaLine} — Alpha.One: First line of the alpha message", overview);
    Assert.Contains($"[2] line {betaLine} — Beta.Two: beta failed badly", overview);
  }

  [Fact]
  public void Overview_RangeMath_YieldsFullBlock()
  {
    // The operator's contract as arithmetic: for consecutive failures, the
    // block of failure i spans [line_i, line_{i+1}-1] — the agent reads it
    // with offset=line_i, limit=line_{i+1}-line_i. The last failure ends at
    // totalLines. Asserted against the fixture's own lines: each failure's
    // name line AND stack-trace line must fall inside its computed range.
    var reportFile = WriteTempReport(FailingReportFixture);
    var fixtureLines = FixtureLines(FailingReportFixture);
    var totalLines = reportFile.ReadAllLines().Length;
    var failures = Build.ExtractFailures(reportFile);

    Assert.Equal(2, failures.Count);
    var (first, second) = (failures[0], failures[1]);
    var firstBlockEnd = second.Line - 1;
    var alphaStackTraceLine = Array.FindIndex(fixtureLines, l => l.Contains("at Alpha.One()")) + 1;
    var betaStackTraceLine = Array.FindIndex(fixtureLines, l => l.Contains("at Beta.Two()")) + 1;

    // First failure: name line starts the block, stack trace inside it.
    Assert.InRange(first.Line, first.Line, firstBlockEnd);
    Assert.InRange(alphaStackTraceLine, first.Line, firstBlockEnd);

    // Last failure: its block runs to end of file.
    Assert.InRange(second.Line, second.Line, totalLines);
    Assert.InRange(betaStackTraceLine, second.Line, totalLines);
  }

  [Fact]
  public void Summary_ExtractionUnchanged()
  {
    // Regression guard (decision b): the CI ReportSummary.md artifact —
    // everything before the first "---" — extracts byte-identically under
    // the slim report. Negative control: the fixture carries further "---"
    // lines and a "#### " group section after the first separator; none may
    // leak into the summary.
    var reportFile = WriteTempReport(FailingReportFixture);
    var summaryFile = reportFile.Parent / "ReportSummary.md";
    Build.ExtractReportSummary(reportFile, summaryFile);

    var expected = FixtureLines(FailingReportFixture).TakeWhile(l => l.Trim() != "---").ToList();

    // The reference carries the same pre-"---" lines through the same Nuke
    // writer (WriteAllLines drops a trailing empty line — pre-existing
    // behavior the slim report does not change), so this pins the EXTRACTION,
    // not the writer.
    var referenceFile = reportFile.Parent / "Reference.md";
    referenceFile.WriteAllLines(expected);
    Assert.Equal(referenceFile.ReadAllLines(), summaryFile.ReadAllLines());
    Assert.DoesNotContain("---", summaryFile.ReadAllLines());
    Assert.DoesNotContain("#### Server.Sample.dll", summaryFile.ReadAllLines());
  }

  [Fact]
  public void SlimReport_ElidesSuccessDetails()
  {
    // Route 1: the repo-local Liquid template renders stats + failures
    // only. Negative control: the FAILING fixture has a passing test the
    // default template would list per-test — the slim render must not, on
    // either outcome. Green renders the same elision with no failure blocks.
    var template = FindRepoTemplate();
    var dir = Directory.CreateTempSubdirectory("slim-report-render-");
    tempDirs.Add(dir.FullName);

    var failingInputs = (AbsolutePath)dir.FullName / "failing.xml";
    failingInputs.WriteAllText(FailingJUnitFixture);
    var failingOutput = (AbsolutePath)dir.FullName / "failing-report.md";
    RunLiquidTemplate(template, failingInputs, failingOutput);

    var failing = failingOutput.ReadAllLines();
    Assert.Contains(failing, l => l.Contains("### Run Summary"));
    Assert.Contains(failing, l => l == "❌ FailingOne");
    Assert.Contains(failing, l => l == "❌ FailingTwo");
    Assert.Contains(failing, l => l.Trim() == "Message:");
    Assert.Contains(failing, l => l.Trim() == "Stack Trace:");
    Assert.DoesNotContain(failing, l => l.StartsWith("✔️ ")); // no per-test success detail
    Assert.DoesNotContain(failing, l => l.Contains("PassingTest")); // the passing test is elided too

    var greenInputs = (AbsolutePath)dir.FullName / "green.xml";
    greenInputs.WriteAllText(GreenJUnitFixture);
    var greenOutput = (AbsolutePath)dir.FullName / "green-report.md";
    RunLiquidTemplate(template, greenInputs, greenOutput);

    var green = greenOutput.ReadAllLines();
    Assert.Contains(green, l => l.Contains("### Run Summary"));
    Assert.DoesNotContain(green, l => l.StartsWith("✔️ "));
    Assert.DoesNotContain(green, l => l.StartsWith("❌ "));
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

  /// <summary>Fixture text split into lines. Raw string literals inherit
  /// the source file's CRLF endings, so normalize before splitting — the
  /// parser reads the written file (ReadAllLines strips both).
  /// </summary>
  private static string[] FixtureLines(string fixture) => fixture.Replace("\r\n", "\n").Split('\n');

  /// <summary>Builds a synthetic report with <paramref name="count"/>
  /// failure blocks (plus the ❌ Failed group header, so the cap control
  /// also exercises the header exclusion: 21 blocks count as 21, not 22).
  /// </summary>
  private static string ManyFailuresReport(int count)
  {
    var sb = new StringBuilder();
    sb.Append("# nuke fixture Results\n---\n");
    sb.Append($"<summary>❌ Failed ({count})</summary>\n");
    for (var i = 1; i <= count; i++)
    {
      sb.Append("<details>\n<summary>\n❌ Gen.Test").Append(i).Append("\n</summary>\nMessage:\n<blockquote>msg ").Append(i).Append("</blockquote>\n</details>\n");
    }

    return sb.ToString();
  }


  /// <summary>Locates the repo-root Liquid template by walking up from the
  /// test output directory to the directory carrying build.sh.</summary>
  private static AbsolutePath FindRepoTemplate()
  {
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "build.sh")))
    {
      dir = dir.Parent;
    }

    Assert.NotNull(dir);
    var template = (AbsolutePath)dir.FullName / "Task" / "Runner" / "Nuke" / "templates" / "slim-test-report.liquid";
    Assert.True(template.FileExists(), $"slim report template missing at {template}");
    return template;
  }

  /// <summary>Renders one JUnit fixture through the repo template with the
  /// liquid tool, resolving it the way build.sh does (global tools dir on PATH
  /// + roll-forward, since the tool targets net9 while the host may run
  /// net10).</summary>
  private static void RunLiquidTemplate(AbsolutePath template, AbsolutePath inputs, AbsolutePath output)
  {
    var home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var toolsDir = Path.Combine(home, ".dotnet", "tools");
    var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

    var psi = new ProcessStartInfo(Path.Combine(toolsDir, "liquid"))
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    psi.ArgumentList.Add("--inputs");
    psi.ArgumentList.Add($"File={inputs.Name};Folder={inputs.Parent};Format=JUnit");
    psi.ArgumentList.Add("--output-file");
    psi.ArgumentList.Add((string)output);
    psi.ArgumentList.Add("--title");
    psi.ArgumentList.Add("nuke fixture Results");
    psi.ArgumentList.Add("--template");
    psi.ArgumentList.Add((string)template);
    psi.EnvironmentVariables["PATH"] = toolsDir + Path.PathSeparator + path;
    psi.EnvironmentVariables["DOTNET_ROLL_FORWARD"] = "LatestMajor";

    using var process = Process.Start(psi)!;
    var stdout = process.StandardOutput.ReadToEnd();
    var stderr = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.True(process.ExitCode == 0, $"liquid failed (exit {process.ExitCode}): {stderr}{stdout}");
  }

  private AbsolutePath WriteTempReport(string content)
  {
    var dir = Directory.CreateTempSubdirectory("report-failures-");
    tempDirs.Add(dir.FullName);
    var file = (AbsolutePath)dir.FullName / "Report.md";
    file.WriteAllText(content);
    return file;
  }
}

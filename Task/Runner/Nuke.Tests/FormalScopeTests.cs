using System.Text.Json;
using Xunit;

namespace BuildTests;

public class FormalScopeTests
{
  [Fact]
  public void DurableObservationIsRequiredByScopeAndWorkload()
  {
    var root = FindRepoRoot();
    using var scope = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(root, "formal", "scope.json")));
    var required = new List<string>();
    foreach (var target in scope.RootElement.GetProperty("targets").EnumerateArray())
    {
      if (target.GetProperty("id").GetString() != "ConduitTransaction") continue;
      foreach (var binding in target.GetProperty("required_bindings").EnumerateArray())
        required.Add(binding.GetString()!);
    }

    Xunit.Assert.Contains("ConduitTransaction::DurableCommitObserved", required);

    var protocol = File.ReadAllText(Path.Combine(root, "formal", "TransactionProtocol.tla"));
    var trace = File.ReadAllText(Path.Combine(root, "formal", "TransactionTrace.cs"));
    Xunit.Assert.Contains("ConduitTransaction::DurableCommitObserved", protocol);
    var observation = trace.LastIndexOf("ConduitTransaction::DurableCommitObserved", StringComparison.Ordinal);
    var settlement = trace.LastIndexOf("ConduitTransaction::CommandSettled", StringComparison.Ordinal);
    Xunit.Assert.True(observation >= 0);
    Xunit.Assert.True(settlement > observation);
  }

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

    throw new InvalidOperationException("could not locate the repository root");
  }
}

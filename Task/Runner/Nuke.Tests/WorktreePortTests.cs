using Xunit;

namespace BuildTests;

public class WorktreePortTests
{
  [Fact]
  public void DevelopmentDependenciesUseAlternateHostPorts()
  {
    var root = FindRepoRoot();
    var compose = File.ReadAllText(Path.Combine(root, "Task", "LocalDev", "docker-compose.dev-deps.yml"));
    Xunit.Assert.Contains("${PORT_SEQ:-15341}:80", compose);
    Xunit.Assert.Contains("${PORT_PROMETHEUS:-19090}:9090", compose);

    var worktree = File.ReadAllText(Path.Combine(root, "Task", "Runner", "Nuke", "Build.Worktree.cs"));
    Xunit.Assert.Contains("(15341 + offset)", worktree);
    Xunit.Assert.Contains("(19090 + offset)", worktree);
  }

  private static string FindRepoRoot()
  {
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
      if (File.Exists(Path.Combine(directory.FullName, "Task", "Runner", "Nuke.sln")))
        return directory.FullName;
      directory = directory.Parent;
    }
    throw new InvalidOperationException("could not locate the repository root");
  }
}

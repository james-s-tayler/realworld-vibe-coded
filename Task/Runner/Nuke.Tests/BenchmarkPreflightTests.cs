using Nuke.Common.IO;
using Xunit;

namespace BuildTests;

/// <summary>Negative and boundary controls for benchmark preflight checks.</summary>
public class BenchmarkPreflightTests
{
  [Fact]
  public void DiskSpaceCheck_RejectsInsufficientSpace()
  {
    var error = Assert.Throws<Exception>(() =>
        Build.BenchmarkEnsureMinimumFreeSpace(1024, 2048, (AbsolutePath)"/tmp/harness-runs"));

    Assert.Contains("insufficient disk space", error.Message);
    Assert.Contains("/tmp/harness-runs", error.Message);
  }

  [Fact]
  public void DiskSpaceCheck_AcceptsExactMinimum()
  {
    Build.BenchmarkEnsureMinimumFreeSpace(2048, 2048, (AbsolutePath)"/tmp/harness-runs");
  }
}

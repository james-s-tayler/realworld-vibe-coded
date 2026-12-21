using Xunit;

namespace BuildTests;

/// <summary>Tests for runner-level dsh profile selection.</summary>
public class ExperimentAgentProfileTests
{
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void AgentCommand_RequiresProfile(string? profile)
  {
    var error = Assert.Throws<ArgumentException>(() => Build.ExperimentAgentCommand(profile, 0));
    Assert.Contains("--experiment-agent-profile", error.Message);
  }

  [Fact]
  public void AgentCommand_UsesSelectedProfile()
  {
    Assert.Equal(
        "dsh --profile headless-radiance-qwen4-35b-a3b-triple-stream-300k --json",
        Build.ExperimentAgentCommand("headless-radiance-qwen4-35b-a3b-triple-stream-300k", 0));
  }

  [Fact]
  public void AgentCommand_PreservesTimeout()
  {
    Assert.Equal(
        "timeout 90 dsh --profile headless-radiance-qwen4-35b-a3b-triple-stream-300k --json",
        Build.ExperimentAgentCommand("headless-radiance-qwen4-35b-a3b-triple-stream-300k", 90));
  }

  [Fact]
  public void AgentCommand_RejectsShellMetacharacters()
  {
    Assert.Throws<ArgumentException>(() => Build.ExperimentAgentCommand("headless; echo bad", 0));
  }
}

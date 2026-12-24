using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Server.Infrastructure.Data;

/// <summary>Creates a zero-retry strategy for journaled command attempts.</summary>
public sealed class CommandExecutionStrategyFactory(
    ExecutionStrategyDependencies dependencies,
    IDbContextOptions options) : IExecutionStrategyFactory
{
  public IExecutionStrategy Create() =>
      new NonRetryingExecutionStrategy(dependencies with { Options = options });
}

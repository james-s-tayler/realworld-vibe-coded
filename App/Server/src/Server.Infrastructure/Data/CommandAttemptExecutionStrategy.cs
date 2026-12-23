using Microsoft.EntityFrameworkCore.Storage;

namespace Server.Infrastructure.Data;

/// <summary>
/// Establishes EF's outer execution-strategy scope without permitting a provider
/// retry inside a journaled logical-command attempt. The outer coordinator owns
/// the bounded retry budget and creates a fresh scope for every attempt.
/// </summary>
public sealed class CommandAttemptExecutionStrategy(DbContext context)
    : ExecutionStrategy(context, maxRetryCount: 0, maxRetryDelay: TimeSpan.Zero)
{
  protected override bool ShouldRetryOn(Exception exception) => false;
}

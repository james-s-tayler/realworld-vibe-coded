using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;
using Server.SharedKernel.MediatR;

namespace Server.Web.DevOnly.UseCases.Framework;

/// <summary>
/// DevOnly retry scenarios. Every attempt flushes a mutation before a
/// controlled failure, so tests can observe retry count, rollback, fresh
/// change-tracker state, and the final committed state through the real pipeline.
/// Fault state is keyed by the logical command marker: concurrent requests do
/// not consume one another's first-attempt fault.
/// </summary>
#pragma warning disable SRV015 // DevOnly test endpoint
#pragma warning disable PV051 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV002 // DevOnly — framework verification needs the raw DbContext
#pragma warning disable PV014 // DevOnly — framework verification observes the raw lifecycle, not the repository
public class FrameworkRetryHandler(AppDbContext dbContext) : Server.SharedKernel.MediatR.ICommandHandler<FrameworkRetryCommand, string>
{
  private static readonly ConcurrentDictionary<string, RetryState> States = new();

  private sealed class RetryState
  {
    public int Attempts;

    public TaskCompletionSource<bool> FirstAttempt { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
  }

  public static int AttemptsFor(string marker) =>
      States.TryGetValue(marker, out var state) ? Volatile.Read(ref state.Attempts) : 0;

  public static void Reset(string? marker = null)
  {
    if (marker is null)
    {
      States.Clear();
      return;
    }

    States.TryRemove(marker, out _);
  }

  public static Task FirstAttemptObserved(string marker) =>
      States.GetOrAdd(marker, _ => new RetryState()).FirstAttempt.Task;

  public async Task<Result<string>> Handle(FrameworkRetryCommand request, CancellationToken cancellationToken)
  {
    var state = States.GetOrAdd(request.Marker, _ => new RetryState());
    var attempt = Interlocked.Increment(ref state.Attempts);
    if (attempt == 1)
    {
      state.FirstAttempt.TrySetResult(true);
    }

    var username = $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework retry verification author", image: null);

    dbContext.Authors.Add(author);
    await dbContext.SaveChangesAsync(cancellationToken);

    switch (request.Scenario)
    {
      case "transient-once":
      case "cancel-after-transient":
        if (attempt == 1)
        {
          throw new TransientRetryException("DevOnly transient retry scenario");
        }

        break;
      case "transient-always":
        throw new TransientRetryException("DevOnly persistent transient retry scenario");
      case "deterministic-once":
        if (attempt == 1)
        {
          throw new InvalidOperationException("DevOnly deterministic failure");
        }

        break;
      case "sql-deadlock-once":
        if (attempt == 1)
        {
          throw DevOnlySqlExceptionFactory.Create(1205, "DevOnly deadlock victim");
        }

        break;
      case "sql-unrelated-once":
        if (attempt == 1)
        {
          throw DevOnlySqlExceptionFactory.Create(50000, "DevOnly unrelated provider failure");
        }

        break;
      case "wrapped-transient-once":
        if (attempt == 1)
        {
          throw new DbUpdateException(
            "DevOnly wrapped transient failure",
              DevOnlySqlExceptionFactory.Create(1205, "DevOnly wrapped deadlock victim"));
        }

        break;
      case "wrapped-deterministic-once":
        if (attempt == 1)
        {
          throw new DbUpdateException(
            "DevOnly wrapped deterministic failure",
              DevOnlySqlExceptionFactory.Create(50000, "DevOnly wrapped deterministic provider failure"));
        }

        break;
      default:
        throw new ArgumentOutOfRangeException(nameof(request.Scenario), request.Scenario, "Unknown DevOnly retry scenario");
    }

    return Result<string>.Success(username);
  }
}

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;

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

    public TaskCompletionSource<bool> FirstAttemptFlushed { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<bool> ReleaseFirstAttempt { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
  }

  public static int AttemptsFor(string marker) =>
      States.TryGetValue(marker, out var state) ? Volatile.Read(ref state.Attempts) : 0;

  public static void Reset(string? marker = null)
  {
    if (marker is null)
    {
      States.Clear();
      UnitOfWork.CommitFaultInjection = null;
      return;
    }

    States.TryRemove(marker, out _);
    UnitOfWork.CommitFaultInjection = null;
  }

  public static Task FirstAttemptObserved(string marker) =>
      States.GetOrAdd(marker, _ => new RetryState()).FirstAttempt.Task;

  public static Task FirstAttemptFlushedObserved(string marker) =>
      States.GetOrAdd(marker, _ => new RetryState()).FirstAttemptFlushed.Task;

  public static void ReleaseFirstAttempt(string marker) =>
      States.GetOrAdd(marker, _ => new RetryState()).ReleaseFirstAttempt.TrySetResult(true);

  public static void ArmCommitAcknowledgementLoss(string marker, string scenario, string? lookupKey = null)
  {
    States.GetOrAdd(marker, _ => new RetryState());
    UnitOfWork.CommitFaultInjection = (command, _, _) =>
      command is not null &&
      command.CommandType == typeof(FrameworkRetryCommand).AssemblyQualifiedName &&
      command.PayloadFingerprint == CommandRequestSnapshotFingerprint(marker, scenario, lookupKey)
        ? throw CommitAcknowledgementLossException(scenario)
        : Task.CompletedTask;
  }

  public async Task<Result<string>> Handle(FrameworkRetryCommand request, CancellationToken cancellationToken)
  {
    var scenarioMarker = request.LookupKey ?? $"framework-{request.Marker}";
    var state = States.GetOrAdd(request.Marker, _ => new RetryState());
    var attempt = Interlocked.Increment(ref state.Attempts);
    if (attempt == 1)
    {
      state.FirstAttempt.TrySetResult(true);
    }

    var username = request.Scenario == "non-idempotent-ack-lost-once"
        ? scenarioMarker
        : $"framework-{request.Marker}";
    var author = new Author(Guid.NewGuid(), username, "framework retry verification author", image: null);

    if (request.Scenario == "non-idempotent-ack-lost-once")
    {
      // Use an existing durable value: a blind replay must be visible as a
      // second increment, not merely as a second row hidden by a unique key.
      var counterAuthor = await dbContext.Authors.SingleAsync(
          author => author.Username == scenarioMarker,
          cancellationToken);
      counterAuthor.Update(
          counterAuthor.Username,
          new string('x', counterAuthor.Bio.Length + 1),
          counterAuthor.Image);
      await dbContext.SaveChangesAsync(cancellationToken);
    }
    else
    {
      dbContext.Authors.Add(author);
      await dbContext.SaveChangesAsync(cancellationToken);
    }

    if (request.Scenario == "concurrent-duplicate" && attempt == 1)
    {
      state.FirstAttemptFlushed.TrySetResult(true);
      await state.ReleaseFirstAttempt.Task.WaitAsync(cancellationToken);
    }

    switch (request.Scenario)
    {
      case "concurrent-duplicate":
        break;
      case "commit-ack-lost-once":
        if (attempt == 1)
        {
          ArmCommitAcknowledgementLoss(request.Marker, request.Scenario);
        }

        break;
      case "non-idempotent-ack-lost-once":
        if (attempt == 1)
        {
          ArmCommitAcknowledgementLoss(request.Marker, request.Scenario, request.LookupKey);
        }

        break;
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

  private static string CommandRequestSnapshotFingerprint(string marker, string scenario, string? lookupKey = null) =>
      Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
          CommandRequestSnapshot.Serialize(new FrameworkRetryCommand(marker, scenario, lookupKey))))
        .ToLowerInvariant();

  private static Exception CommitAcknowledgementLossException(string scenario) =>
      scenario == "non-idempotent-ack-lost-once"
          ? new TransientRetryException("DevOnly lost retryable commit acknowledgement")
          : new IOException("DevOnly lost commit acknowledgement");
}

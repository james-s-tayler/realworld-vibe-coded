using Microsoft.Data.SqlClient;
using Server.Core.CommandExecutionAggregate;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.Infrastructure.Data;

/// <summary>Executes one logical command with bounded attempts and durable reconciliation.</summary>
public sealed class CommandRetryCoordinator
{
  private const int MaxAttempts = 2;
  private static readonly TimeSpan DefaultReconciliationTimeout = TimeSpan.FromSeconds(30);
  private static readonly TimeSpan ReservationPollInterval = TimeSpan.FromMilliseconds(50);
  private readonly IServiceScopeFactory _scopeFactory;
  private readonly ILogger<CommandRetryCoordinator> _logger;

  // Internal so verification can shrink the bound and exercise cancellation
  // without waiting for the production thirty-second deadline.
  internal TimeSpan ReconciliationTimeout { get; set; } = DefaultReconciliationTimeout;

  public CommandRetryCoordinator(IServiceScopeFactory scopeFactory, ILogger<CommandRetryCoordinator> logger)
  {
    _scopeFactory = scopeFactory;
    _logger = logger;
  }

  public async Task<Result<T>> ExecuteAsync<T>(
      CommandExecutionContext command,
      Func<IServiceProvider, CancellationToken, Task<Result<T>>> operationFactory,
      CancellationToken cancellationToken)
  {
    for (var attempt = 1; attempt <= MaxAttempts; attempt++)
    {
      cancellationToken.ThrowIfCancellationRequested();
      Exception? failure = null;
      try
      {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var journal = new CommandExecutionJournal(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        var existing = await journal.FindAsync(command, cancellationToken);
        if (existing is not null)
        {
          var identityResult = ValidateIdentity<T>(existing, command);
          if (identityResult is not null)
          {
            return identityResult;
          }

          if (existing.State == CommandExecutionState.Committed)
          {
            return Recover<T>(existing, command);
          }

          if (existing.State == CommandExecutionState.Uncertain)
          {
            return Uncertain<T>("the command commit outcome could not be established");
          }

          var reservationRecovered = await ReconcileReservationAsync<T>(command, cancellationToken);
          return reservationRecovered ?? Result<T>.Unavailable(new ErrorDetail(
              "commandOutcomeUncertain",
              "the command reservation did not settle within the reconciliation budget"));
        }

        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var attemptId = Guid.NewGuid();
        unitOfWork.ReserveCommand(command, attemptId);
        scope.ServiceProvider.GetRequiredService<CommandExecutionAttemptContext>().AttemptId = attemptId;
        _logger.LogDebug("Logical command transaction started for {CommandId} on attempt {Attempt}", command.CommandId, attempt);
        var result = await unitOfWork.ExecuteInTransactionAsync<T>(
            ct => operationFactory(scope.ServiceProvider, ct),
            cancellationToken);
        var coordinatorCompleted = result.Status.ToString();
        _logger.LogDebug("Logical command handler completed for {CommandId} on attempt {Attempt} with status {Status}", command.CommandId, attempt, result.Status);
        return result;
      }
      catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
      {
        failure = exception;
        _logger.LogError(
            exception,
            "Logical command attempt failed for {CommandId} on attempt {Attempt}; retryability={Retryable}",
            command.CommandId,
            attempt,
            IsRetryable(exception));
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
      {
        // A cancelled request may still have an ambiguous commit. Reconcile it
        // before returning the cancellation instead of starting another attempt.
      }

      var reservationConflict = failure is not null && IsCommandReservationConflict(failure);

      // A commit acknowledgement can be lost after the durable journal and
      // business effects have committed. Reconcile every exception before
      // applying the retry classification; otherwise that durable outcome is
      // incorrectly rethrown as a deterministic failure.
      var recovered = reservationConflict
          ? await ReconcileReservationAsync<T>(command, cancellationToken)
          : await ReconcileAsync<T>(command);
      if (recovered is not null)
      {
        return recovered;
      }

      if (failure is not null && !IsRetryable(failure) && !reservationConflict)
      {
        // Deterministic failures retain their established pipeline/global
        // classification. Only exhausted retryable failures become Unavailable.
        throw failure;
      }

      if (failure is not null && attempt == MaxAttempts)
      {
        return Result<T>.Unavailable(new ErrorDetail(
            "commandOutcomeUncertain",
            "the command outcome could not be established within the retry budget"));
      }

      if (failure is null && attempt == MaxAttempts)
      {
        cancellationToken.ThrowIfCancellationRequested();
      }
    }

    throw new InvalidOperationException("the logical command retry budget was exhausted without an outcome");
  }

  private static Result<T>? ValidateIdentity<T>(CommandExecutionRecord record, CommandExecutionContext command)
  {
    if (!string.Equals(record.PrincipalId, command.PrincipalId, StringComparison.Ordinal))
    {
      return Result<T>.Forbidden(new ErrorDetail("commandPrincipal", "the command was originally admitted by another principal"));
    }

    if (record.CommandType != command.CommandType ||
        record.PayloadFingerprint != command.PayloadFingerprint)
    {
      return Result<T>.Conflict(new ErrorDetail("commandIdentity", "the command identity is bound to a different payload"));
    }

    return null;
  }

  private static Result<T> Uncertain<T>(string message) =>
      Result<T>.Unavailable(new ErrorDetail("commandOutcomeUncertain", message));

  private static Result<T> Recover<T>(CommandExecutionRecord record, CommandExecutionContext command)
  {
    return CommandExecutionJournal.RecoverResult<T>(record);
  }

  private static bool IsRetryable(Exception exception)
  {
    for (Exception? current = exception; current is not null; current = current.InnerException)
    {
      if (current is TimeoutException or TransientRetryException)
      {
        return true;
      }

      if (current is SqlException sqlException && IsTransient(sqlException.Number))
      {
        return true;
      }
    }

    return false;
  }

  private static bool IsTransient(int errorNumber) =>
      errorNumber is -2 or 20 or 64 or 1205 or 40197 or 40501 or 40613 or 49920 or 49921 or 49922;

  private static bool IsCommandReservationConflict(Exception exception)
  {
    for (Exception? current = exception; current is not null; current = current.InnerException)
    {
      if (current is DbUpdateException dbUpdateException &&
          dbUpdateException.Entries.Any(entry => entry.Entity is CommandExecutionRecord) &&
          HasDuplicateKey(dbUpdateException))
      {
        return true;
      }
    }

    return false;
  }

  private static bool HasDuplicateKey(Exception exception)
  {
    for (Exception? current = exception; current is not null; current = current.InnerException)
    {
      if (current is SqlException { Number: 2627 or 2601 })
      {
        return true;
      }
    }

    return false;
  }

  private async Task<Result<T>?> ReconcileReservationAsync<T>(
      CommandExecutionContext command,
      CancellationToken cancellationToken)
  {
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(ReconciliationTimeout);

    while (!timeout.IsCancellationRequested)
    {
      try
      {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var journal = new CommandExecutionJournal(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        var record = await journal.FindAsync(command, timeout.Token);
        if (record is not null)
        {
          var identityResult = ValidateIdentity<T>(record, command);
          if (identityResult is not null)
          {
            return identityResult;
          }
        }

        if (record?.State == CommandExecutionState.Committed)
        {
          return Recover<T>(record, command);
        }

        if (record?.State == CommandExecutionState.Uncertain)
        {
          return Uncertain<T>("the command commit outcome could not be established");
        }
      }
      catch (OperationCanceledException) when (timeout.IsCancellationRequested)
      {
        if (cancellationToken.IsCancellationRequested)
        {
          throw;
        }

        break;
      }
      catch (Exception exception)
      {
        _logger.LogWarning(exception, "Command reservation reconciliation failed for {CommandId}", command.CommandId);
        return null;
      }

      try
      {
        await Task.Delay(ReservationPollInterval, timeout.Token);
      }
      catch (OperationCanceledException) when (timeout.IsCancellationRequested)
      {
        if (cancellationToken.IsCancellationRequested)
        {
          throw;
        }

        break;
      }
    }

    return null;
  }

  private async Task<Result<T>?> ReconcileAsync<T>(CommandExecutionContext command)
  {
    using var timeout = new CancellationTokenSource(ReconciliationTimeout);
    try
    {
      await using var scope = await CreateScopeAsync(timeout.Token);
      var journal = new CommandExecutionJournal(scope.ServiceProvider.GetRequiredService<AppDbContext>());
      var record = await journal.FindAsync(command, timeout.Token);
      if (record is not null)
      {
        var identityResult = ValidateIdentity<T>(record, command);
        if (identityResult is not null)
        {
          return identityResult;
        }
      }

      if (record?.State == CommandExecutionState.Committed)
      {
        return Recover<T>(record, command);
      }

      if (record?.State == CommandExecutionState.Uncertain)
      {
        return Uncertain<T>("the command commit outcome could not be established");
      }
    }
    catch (Exception exception)
    {
      _logger.LogWarning(exception, "Command outcome reconciliation failed for {CommandId}", command.CommandId);
      return null;
    }

    return null;
  }

  private async ValueTask<AsyncServiceScope> CreateScopeAsync(CancellationToken cancellationToken)
  {
    var scopeTask = Task.Run(() => _scopeFactory.CreateAsyncScope(), CancellationToken.None);
    try
    {
      return await scopeTask.WaitAsync(cancellationToken);
    }
    catch
    {
      _ = scopeTask.ContinueWith(
          task =>
          {
            if (task.Status == TaskStatus.RanToCompletion)
            {
              task.Result.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
          },
          CancellationToken.None,
          TaskContinuationOptions.ExecuteSynchronously,
          TaskScheduler.Default);
      throw;
    }
  }
}

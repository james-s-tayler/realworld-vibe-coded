using Audit.Core;
using Microsoft.EntityFrameworkCore.Storage;
using Server.Core.CommandExecutionAggregate;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.Infrastructure.Data;

/// <summary>
/// Unit of Work implementation using EF Core DbContext.
/// Leverages the EF Core execution strategy (CreateExecutionStrategy). The
/// provider is configured with UseResilientSqlServer and EnableRetryOnFailure.
/// The execution strategy retries the complete attempt on transient provider
/// failures; each retry begins with a fresh transaction and audit scope, so
/// per-attempt identity and duplicate-effect accounting remain explicit.
/// Integrates AuditScope for transaction auditing.
///
/// Transaction cleanup (rollback) runs on an independent, bounded
/// cancellation token — the request's token may already be cancelled, and
/// cleanup that must settle the attempt is not cancelled by the operation
/// it follows (D-X). The exception path records a truthful outcome —
/// RolledBack when the cleanup confirms, an unclassified record plus the
/// exception when the cleanup itself fails — instead of discarding the
/// audit record (D-E).
///
/// Disposal containment (round-5 §3): the audit scope's disposal (the
/// InsertOnEnd persistence write) and the transaction's disposal run in a
/// finally whose secondary failures are logged, never propagated over the
/// attempt's outcome — a committed attempt answers with its Result, and an
/// original failure is never masked by a disposal failure.
/// </summary>
public class UnitOfWork : IUnitOfWork
{
  private CommandExecutionContext? _command;
  private Guid _attemptId;
  private readonly CommandExecutionAttemptContext? _attemptContext;

  public void ReserveCommand(CommandExecutionContext command, Guid attemptId)
  {
    _command = command;
    _attemptId = attemptId;
    if (_attemptContext is not null)
    {
      _attemptContext.AttemptId = attemptId;
    }
  }

  public void CompleteCommand<T>(CommandExecutionContext command, Guid attemptId, Result<T> result)
  {
    if (_command != command || _attemptId != attemptId)
    {
      throw new InvalidOperationException("the command outcome belongs to a different attempt");
    }

    new CommandExecutionJournal(_dbContext).Complete(command, attemptId, result);
  }

  public void ReserveCommandInJournal()
  {
    if (_command is not null)
    {
      new CommandExecutionJournal(_dbContext).Reserve(_command, _attemptId);
    }
  }

  /// <summary>
  /// The bounded cancellation policy for transaction CLEANUP (D-X):
  /// rollback — which must run to settle the attempt — uses an independent
  /// token with this bound, not the request's token. The request token may
  /// already be cancelled (a cancelled request must still have its owned
  /// state settled, and a cleanup failure must not mask the original
  /// failure); the bound ensures a stuck cleanup cannot hang the request
  /// indefinitely. The model carries the hazard as
  /// CancelDuringCleanupAction + CancelAbandonsCleanup.
  ///
  /// The bound measures the CLEANUP's own duration: the token source is
  /// created when cleanup begins (<see cref="NewCleanupCts"/>), not when
  /// the attempt begins — a legitimately slow handler must not burn the
  /// cleanup budget. The setter is internal so a test can shrink the bound
  /// and pin this semantics (Server.UnitTests drives the expired-bound
  /// path); production keeps <see cref="DefaultCleanupTimeout"/>.
  /// </summary>
  private static readonly TimeSpan DefaultCleanupTimeout = TimeSpan.FromSeconds(30);

  /// <summary>DevOnly commit fault injection, keyed by logical command id.</summary>
  internal static Func<CommandExecutionContext?, IDbContextTransaction, CancellationToken, Task>? CommitFaultInjection { get; set; }

  internal TimeSpan CleanupTimeout { get; set; } = DefaultCleanupTimeout;

  /// <summary>
  /// A fresh bounded token source for a cleanup operation: the bound
  /// measures the cleanup's own duration from this point (D-X). Tests shrink
  /// <see cref="CleanupTimeout"/> to drive the expired-bound path.
  ///
  /// Round-6 §4 — what the bound actually guarantees (the guarantee
  /// narrowed): the token is COOPERATIVE. The bound requests cancellation
  /// after the elapsed time; whether the cleanup's provider operation
  /// terminates depends on the operation's own cancellation-observation
  /// points — a provider that never observes the bound runs past it. The
  /// residual availability risk is recorded, not manufactured away (no
  /// abandoned tasks, no fire-and-forget waits): the attempt's outcome
  /// settles regardless — the cleanup's own failure is contained and leaves
  /// the record unclassified (the uncertain outcome) — while the request
  /// lifecycle terminates at the provider's observation points, not at the
  /// token's deadline. Provider observation points (SA1 Q4): the SQL command
  /// path observes cancellation at command granularity (the provider's own
  /// command timeout — the provider-level policy for commands); Audit.NET's
  /// disposal-time persistence is token-unbounded (DisposeAsync -> EndAsync
  /// -> SaveEventAsync(CancellationToken.None), verified against 31.3.1) and
  /// its FileLog save path has no timeout/policy knob — the record write's
  /// bound is the storage's own.
  /// </summary>
  // EF's optional strategy token would also cancel the first attempt. Keep
  // that established direct-caller behavior and apply the request token only
  // when admitting a subsequent attempt.
  internal static void ThrowIfRetryCancelled(CancellationToken cancellationToken, int attempt)
  {
    if (attempt > 0)
    {
      cancellationToken.ThrowIfCancellationRequested();
    }
  }

  private CancellationTokenSource NewCleanupCts() => new(CleanupTimeout);

  private readonly AppDbContext _dbContext;
  private readonly ILogger<UnitOfWork> _logger;

  public UnitOfWork(
      AppDbContext dbContext,
      ILogger<UnitOfWork> logger,
      CommandExecutionAttemptContext? attemptContext = null)
  {
    _dbContext = dbContext;
    _logger = logger;
    _attemptContext = attemptContext;
  }

  public async Task<Result<T>> ExecuteInTransactionAsync<T>(
    Func<CancellationToken, Task<Result<T>>> operation,
    CancellationToken cancellationToken = default)
  {
    // Use EF Core execution strategy for retry logic. Its optional token is
    // deliberately not used for the initial attempt: UnitOfWork's public
    // contract admits an already-cancelled direct caller. The explicit guard
    // below is the retry-admission boundary and keeps cleanup tokens independent.
    // Logical command retry is coordinated outside the handler scope. A
    // provider retry here would replay the same scoped handler and multiply
    // the two-attempt budget, so production uses EF's non-retrying strategy.
    IExecutionStrategy strategy = _command is null
        ? _dbContext.Database.CreateExecutionStrategy()
        : new CommandAttemptExecutionStrategy(_dbContext);
    var attempt = 0;

    return await strategy.ExecuteAsync(async () =>
    {
      ThrowIfRetryCancelled(cancellationToken, attempt);
      attempt++;
      Console.Error.WriteLine($"TRACE-UOW-ENTRY command={_command is not null} attempt={attempt}");

      // A provider retry is a new attempt, not a continuation of the failed
      // attempt's tracked state. The initial direct-caller attempt must retain
      // the caller's pending entities; only an actual retry clears stale state.
      if (attempt > 1)
      {
        _dbContext.ChangeTracker.Clear();
      }

      // The execution strategy owns the transaction boundary. A manually
      // begun transaction is rejected by SQL Server's retrying strategy.
      var transaction = await _dbContext.Database.BeginTransactionAsync(CancellationToken.None);

      // Round-6 §2 — the commit-phase flag. The commit is the attempt's
      // outcome-bearing operation: once it has been ISSUED and did not
      // confirm, the cleanup's outcome does not establish the commit's
      // outcome (the provider's rollback-after-commit can silently no-op on
      // an already-completed transaction — SA1 Q1's three provider outcomes,
      // and SqlClient's own internal TransactionState.Unknown), so the
      // catch branch keeps the classification ABSENT instead of fabricating
      // a definitive RolledBack. Per-attempt declaration: a retry starts
      // from clean state (the model's RetryIsolation).
      bool commitIssued = false;

      /*
       * NOTE: The following AuditScope logic is designed to mitigate the following problem.
       *       Essentially, when a rollback happens in EF Core, Audit.NET doesn't know about that and will write the audit trail anyway.
       *       This leads to a situation where your audit trail says something happened when it didn't.
       *
       *       So, how do we solve it? Well, there are a few potential ways. The TL;DR is it boils down to:
       *       - Find some way to buffer writes in memory until the transaction is committed or rolled back
       *       - Find some way to wire the EF Core and Audit.NET lifecycle together nicely
       *
       *       Both of these are technically doable with enough effort, but neither is super easy.
       *       Nor are they easy to reason about. So, why isn't this just simple?
       *
       *       AuditScope's in Audit.NET are independent by design with each scope managing its own lifecycle independently.
       *       AuditScopes do not nest. Audit.EntityFramework.Core produces audit logs of EventType "EntityFrameworkEvent".
       *       That library is in control of that AuditScope, not us.
       *       Therefore we can't simply call scope.Discard() here to not write the EntityFrameworkEvent.
       *       Believe me, I tried.
       *
       *       Hence the simple solution is:
       *       Rather than trying to get Audit.NET to NOT write a log, make it write an additional correlated log.
       *       By using a custom IAuditScopeFactory and IUserContext we can inject a stable correlation id into all logs and audit events.
       *       This can be used to correlate the state of the entity to what happened in the database transaction.
       *
       *       Assuming no logs got dropped of course... muahahaha!
       *       Ahhhh distributed systems!
       */

      // Outcome RECORDING is cleanup territory (D-E: a cancelled request
      // must still settle its record), so scope creation must not be
      // cancelled by the request token. The creation token governs only the
      // scope's creation (the OnScopeCreated stamping actions — correlation
      // id, user); under the configured InsertOnEnd policy the record's
      // write happens at disposal, and Audit.NET writes it token-unbounded
      // (DisposeAsync -> EndAsync -> SaveEventAsync, CancellationToken.None
      // — verified against the Audit.NET 31.3.1 source), so a cancelled
      // request's record settles regardless. The bounded token governs the
      // cleanup operations (rollback) below, not the record write.
      AuditScope scope;
      try
      {
        scope = await AuditScope.CreateAsync(new AuditScopeOptions { EventType = "DatabaseTransactionEvent" }, CancellationToken.None);
        if (_attemptId != Guid.Empty)
        {
          scope.SetCustomField("AttemptId", _attemptId);
        }
      }
      catch
      {
        // Creation failure: no record, no operation — but the begun
        // transaction still settles (round-5 §3: every resource path
        // disposes; a disposal failure never overrides the creation failure).
        await DisposeSecondaryAsync(transaction, "transaction-creation-failure");
        throw;
      }

      try
      {
        _logger.LogDebug("Transaction started");
        ReserveCommandInJournal();
        if (_command is not null)
        {
          // The journal reservation and the business outcome must be flushed
          // before the transaction can commit atomically. In particular, a
          // handler may throw after its own SaveChanges; the reservation still
          // has to reach the same transaction rather than remain tracked-only.
          await _dbContext.SaveChangesAsync(CancellationToken.None);
        }

        // Execute the operation
        var result = await operation(cancellationToken);

        // The actual returned result status, recorded at the completion
        // boundary BEFORE the commit/rollback decision so the handler outcome
        // is observed independently of the transaction decision (formal
        // correspondence: ConduitTransaction::HandlerOutcomeObserved).
        string observedStatus = result.Status.ToString();

        // Check if the result is successful
        if (result.IsSuccess)
        {
          if (_command is not null)
          {
            CompleteCommand(_command, _attemptId, result);

            // EF's CommitAsync does not flush tracked changes. Persist the
            // journal outcome and any remaining business changes in the same
            // transaction before issuing the commit.
            await _dbContext.SaveChangesAsync(CancellationToken.None);
          }

          // Commit transaction on success. Round-6 §2: from this point the
          // attempt's outcome is only CONFIRMED if the commit returns — an
          // issued-but-unconfirmed commit leaves the classification absent
          // (the catch branch below), never a fabricated definitive one.
          commitIssued = true;
          await CommitOwnedTransactionAsync(transaction, cancellationToken);
          scope.SetCustomField("TransactionStatus", "Committed");
          scope.SetCustomField("ResultStatus", result.Status.ToString());
          _logger.LogInformation("Transaction committed successfully with status: {Status}", result.Status);
        }
        else
        {
          // Rollback transaction on failure — cleanup on the bounded token
          // (D-X): the failure decision was made, so the rollback must run
          // even if the request token is cancelled. The bound starts at the
          // cleanup's own start (NewCleanupCts) — a slow handler must not
          // burn the cleanup budget.
          //
          // Round-5 §3 symmetry: the failure path's rollback is cleanup too
          // — a bounded-token expiry or a dead connection must not replace
          // the handler's failure Result with an escaped cancellation (the
          // exception path contains its cleanup failure the same way). The
          // outcome is uncertain when the cleanup fails: the record persists
          // WITHOUT a TransactionStatus (the classification honestly absent
          // — the model's RollbackFails semantics, which is branch-agnostic)
          // and the handler's failure Result propagates unchanged.
          using var cleanupCts = NewCleanupCts();
          scope.SetCustomField("ResultStatus", result.Status.ToString());
          try
          {
            await transaction.RollbackAsync(cleanupCts.Token);
            scope.SetCustomField("TransactionStatus", "RolledBack");
            _logger.LogWarning("Transaction rolled back due to operation failure. Result: {@Result}", result);
          }
          catch (Exception cleanupEx)
          {
            _logger.LogWarning(
                cleanupEx,
                "Failure-path cleanup rollback failed — the outcome is uncertain: the record persists without a classification and the handler's failure Result propagates. Result: {@Result}",
                result);
          }
        }

        return result;
      }
      catch (Exception ex)
      {
        // Rollback transaction on exception — cleanup on the INDEPENDENT,
        // BOUNDED token (D-X): a cancelled request token must not abandon
        // the cleanup, and a cleanup failure must not mask the original
        // failure (finding 5). The bound starts at the cleanup's own start
        // (NewCleanupCts). When the rollback itself throws, the outcome
        // is uncertain: the record persists WITHOUT a classification
        // (explicitly distinguishable from Committed and RolledBack) and
        // with the exception (D-E — the honest record instead of the
        // previous Discard).
        //
        // Round-6 §2 — the uncertain-commit rule: when the COMMIT was
        // issued but did not confirm, the cleanup's outcome does not
        // establish the commit's outcome. The provider's rollback after a
        // failed commit has three outcomes (SA1 Q1): a real wire rollback
        // (the transaction was still active — the commit did not land), a
        // silent no-op on a completed transaction (the commit LANDED, the
        // acknowledgement was lost), or a throw (zombie probe on a dead
        // connection). The caller cannot tell the first two apart, so a
        // confirmed cleanup must NOT be read as "definitely rolled back":
        // the classification stays ABSENT and the record carries the
        // commit-issuance fact. Only a pre-commit failure (the handler's
        // exception, no commit issued) lets a confirmed cleanup establish
        // RolledBack — the transaction was open and the rollback settled
        // it.
        using var cleanupCts = NewCleanupCts();
        bool cleanupConfirmed;
        try
        {
          await transaction.RollbackAsync(cleanupCts.Token);
          cleanupConfirmed = true;
        }
        catch (Exception cleanupEx)
        {
          cleanupConfirmed = false;
          _logger.LogWarning(
              cleanupEx,
              "Transaction cleanup rollback failed — the outcome is uncertain and is recorded without a classification");
        }

        if (commitIssued)
        {
          // The commit was issued and did not confirm: the outcome is not
          // established. Mark the reservation uncertain when the original
          // transaction can still be flushed; a failed transaction keeps its
          // prior committed reservation, which reconciliation can inspect.
          if (_command is not null && _dbContext.Database.CurrentTransaction is not null)
          {
            var journal = new CommandExecutionJournal(_dbContext);
            var record = _dbContext.CommandExecutionRecords.Local.SingleOrDefault(
                x => x.TenantId == _command.TenantId && x.CommandId == _command.CommandId);
            if (record is not null && record.State == CommandExecutionState.Committed)
            {
              record.State = CommandExecutionState.Uncertain;
              record.ResultJson = string.Empty;
              record.CommittedAtUtc = null;
              await _dbContext.SaveChangesAsync(CancellationToken.None);
            }
          }

          scope.SetCustomField("CommitIssued", "true");
        }
        else if (cleanupConfirmed)
        {
          // No commit was issued and the cleanup settled the open
          // transaction: RolledBack is established, not inferred.
          scope.SetCustomField("TransactionStatus", "RolledBack");
        }

        scope.SetCustomField("Exception", ex.Message);
        _logger.LogError(ex, "Transaction failed with exception, rolling back");
        throw;
      }
      finally
      {
        // Round-5 §3 — lifecycle completeness: the audit scope's disposal
        // (the InsertOnEnd persistence write) and the transaction's disposal
        // previously ran at the lambda's end via await-using — OUTSIDE the
        // try/catch's protection, where a disposal throw REPLACES the
        // in-flight outcome: a committed attempt answered with the audit
        // failure (the misleading-outcome defect), and an original failure
        // was masked by it (the masking defect). Secondary failures are
        // logged, never propagated over the primary outcome: the database
        // outcome and the application Result stand; the audit record's
        // absence is the honest forensic fact (verifiably missing on
        // read-back). Order: scope first, then transaction — the
        // reverse-declaration order the model's disposal sequence assumes.
        await DisposeSecondaryAsync(scope, "audit scope");
        await DisposeOwnedTransactionAsync(transaction);
      }
    });
  }

  /// <summary>
  /// The commit phase (round-6 §2) — the single statement that issues the
  /// commit. The correspondence captures (CommitIssued / CommitConfirmed /
  /// CommitFaultObserved) bind to THIS statement. The method is a seam,
  /// not a policy: the default is the bare commit. Fault-injection tests and
  /// workloads override it to make the commit statement itself fault after
  /// the server applied it (the lost-acknowledgement world) — the capture
  /// points must stay on the committing statement, which is why the seam
  /// lives here rather than around the call site.
  /// </summary>
  /// <param name="transaction">The attempt's owned transaction.</param>
  /// <param name="cancellationToken">The request's token — the commit's
  /// cancellation surface (the provider observes it pre-send; a mid-commit
  /// firing is invisible to the provider, SA1 Q2).</param>
  protected virtual async Task CommitOwnedTransactionAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
  {
    await transaction.CommitAsync(cancellationToken);
    if (CommitFaultInjection is not null)
    {
      await CommitFaultInjection(_command, transaction, cancellationToken);
    }
  }

  /// <summary>
  /// Disposes the attempt-owned transaction through a dedicated seam. The
  /// correspondence captures bind to the actual DisposeAsync statement, so
  /// normal completion and a contained disposal fault are distinct observations.
  /// </summary>
  /// <param name="transaction">The attempt's owned transaction.</param>
  protected virtual async Task DisposeOwnedTransactionAsync(IDbContextTransaction transaction)
  {
    try
    {
      await transaction.DisposeAsync();
    }
    catch (Exception ex)
    {
      _logger.LogWarning(
          ex,
          "Transaction disposal failed — the secondary failure does not override the attempt's outcome");
    }
  }

  /// <summary>
  /// Disposes a secondary resource (the audit scope) whose failure
  /// must not override the attempt's outcome (round-5 §3): the disposal's
  /// exception is logged — the database outcome, the application Result and
  /// the original failure provenance stand. The record's absence stays the
  /// honest forensic fact: an un-written audit record is observed, not
  /// papered over. Round-6 §4: containment of a persistence failure is NOT
  /// proof of audit completeness — a missing record is the architecture's
  /// legitimate outcome under storage failure (the known limitation), and
  /// the containment says only that the failure did not travel further.
  /// </summary>
  private async Task DisposeSecondaryAsync(IAsyncDisposable disposable, string what)
  {
    try
    {
      await disposable.DisposeAsync();
    }
    catch (Exception ex)
    {
      _logger.LogWarning(
          ex,
          "{What} disposal failed — the secondary failure does not override the attempt's outcome; the audit record's absence is the honest forensic fact",
          what);
    }
  }
}

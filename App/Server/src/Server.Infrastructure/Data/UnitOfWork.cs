using Audit.Core;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.Infrastructure.Data;

/// <summary>
/// Unit of Work implementation using EF Core DbContext.
/// Leverages the EF Core execution strategy (CreateExecutionStrategy). The
/// provider is configured with plain UseSqlServer — no EnableRetryOnFailure —
/// so the strategy is single-attempt today; automatic retries on transient
/// failures are the documented intent, not the current configuration.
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

  internal TimeSpan CleanupTimeout { get; set; } = DefaultCleanupTimeout;

  /// <summary>
  /// A fresh bounded token source for a cleanup operation: the bound
  /// measures the cleanup's own duration from this point (D-X). Tests shrink
  /// <see cref="CleanupTimeout"/> to drive the expired-bound path.
  /// </summary>
  private CancellationTokenSource NewCleanupCts() => new(CleanupTimeout);

  private readonly AppDbContext _dbContext;
  private readonly ILogger<UnitOfWork> _logger;

  public UnitOfWork(AppDbContext dbContext, ILogger<UnitOfWork> logger)
  {
    _dbContext = dbContext;
    _logger = logger;
  }

  public async Task<Result<T>> ExecuteInTransactionAsync<T>(
    Func<CancellationToken, Task<Result<T>>> operation,
    CancellationToken cancellationToken = default)
  {
    // Use EF Core execution strategy for retry logic
    var strategy = _dbContext.Database.CreateExecutionStrategy();

    return await strategy.ExecuteAsync(async () =>
    {
      // Begin transaction — resource allocation is NOT governed by the
      // request's cancellation (D-X): an already-cancelled request still
      // opens the transaction so the attempt enters the protocol, the
      // handler observes the request token, and cleanup settles the owned
      // state (the model's attempt lifecycle has no "cancelled before
      // begin" state — TransactionCreated is the entry). The commit — the
      // operation's outcome — keeps the request token below.
      //
      // Round-5 §2's admission boundary lives one layer out: the pipeline's
      // transaction behavior guards an already-cancelled request BEFORE
      // entering this unit of work (no attempt, no record). A direct caller
      // with a cancelled token still enters the protocol — the attempt's
      // owned state must settle — and the handler observes the token.
      var transaction = await _dbContext.Database.BeginTransactionAsync(CancellationToken.None);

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
      }
      catch
      {
        // Creation failure: no record, no operation — but the begun
        // transaction still settles (round-5 §3: every resource path
        // disposes; a disposal failure never overrides the creation failure).
        await DisposeSecondaryAsync(transaction, "transaction");
        throw;
      }

      try
      {
        _logger.LogDebug("Transaction started");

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
          // Commit transaction on success
          await transaction.CommitAsync(cancellationToken);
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
        using var cleanupCts = NewCleanupCts();
        try
        {
          await transaction.RollbackAsync(cleanupCts.Token);
          scope.SetCustomField("TransactionStatus", "RolledBack");
        }
        catch (Exception cleanupEx)
        {
          _logger.LogWarning(
              cleanupEx,
              "Transaction cleanup rollback failed — the outcome is uncertain and is recorded without a classification");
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
        await DisposeSecondaryAsync(transaction, "transaction");
      }
    });
  }

  /// <summary>
  /// Disposes a secondary resource (audit scope, transaction) whose failure
  /// must not override the attempt's outcome (round-5 §3): the disposal's
  /// exception is logged — the database outcome, the application Result and
  /// the original failure provenance stand. The record's absence stays the
  /// honest forensic fact: an un-written audit record is observed, not
  /// papered over.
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

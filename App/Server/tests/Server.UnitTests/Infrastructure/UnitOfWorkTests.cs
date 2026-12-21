using Audit.Core;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Core.AuthorAggregate;
using Server.Infrastructure.Data;
using Server.SharedKernel.Result;

namespace Server.UnitTests.Infrastructure;

/// <summary>
/// Unit tests for UnitOfWork to verify transaction handling, AuditScope integration,
/// and logging behavior for success, failure, and exception scenarios.
/// These tests use a test double approach to verify behavior without complex mocking.
/// </summary>
public class UnitOfWorkTests
{
  [Fact]
  public async Task ExecuteInTransactionAsync_WithSuccessResult_ShouldReturnSuccessfulResult()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var expectedValue = "test-success";
    var successResult = Result<string>.Success(expectedValue);

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(successResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    result.Value.ShouldBe(expectedValue);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithErrorResult_ShouldReturnErrorResult()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var errorMessage = "Operation failed";
    var errorResult = Result<string>.Error(new ErrorDetail("Error", errorMessage));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(errorResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Error);
    result.ErrorDetails.ShouldContain(e => e.ErrorMessage == errorMessage);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithInvalidResult_ShouldReturnInvalidResult()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var invalidResult = Result<string>.Invalid(new ErrorDetail("Field", "is required"));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(invalidResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Invalid);
    result.ErrorDetails.Count().ShouldBe(1);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithNotFoundResult_ShouldReturnNotFoundResult()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var notFoundResult = Result<string>.NotFound();

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(notFoundResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.NotFound);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithCreatedResult_ShouldReturnCreatedResult()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var createdValue = "new-resource";
    var createdResult = Result<string>.Created(createdValue);

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(createdResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    result.Status.ShouldBe(ResultStatus.Created);
    result.Value.ShouldBe(createdValue);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithException_ShouldRollbackAndRethrow()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var expectedException = new InvalidOperationException("Database error");

    // Act & Assert
    await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        ct => throw expectedException,
        CancellationToken.None);
    });
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithCancellation_ShouldPassCancellationToken()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var cts = new CancellationTokenSource();
    var cancellationTokenReceived = false;

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct =>
      {
        cancellationTokenReceived = ct == cts.Token;
        return await Task.FromResult(Result<string>.Success("test"));
      },
      cts.Token);

    // Assert
    cancellationTokenReceived.ShouldBeTrue();
  }

  [Fact]
  public void RetryAdmission_WithCancelledRequestToken_RejectsOnlySubsequentAttempts()
  {
    using var cts = new CancellationTokenSource();
    cts.Cancel();

    // The established direct-caller contract still admits the first attempt.
    UnitOfWork.ThrowIfRetryCancelled(cts.Token, attempt: 0);

    // Once a retry is being admitted, the cancelled request stops it before
    // another transaction or handler mutation can begin. Independent cleanup
    // remains represented by a non-cancelled token.
    Should.Throw<OperationCanceledException>(() =>
        UnitOfWork.ThrowIfRetryCancelled(cts.Token, attempt: 1));
    UnitOfWork.ThrowIfRetryCancelled(CancellationToken.None, attempt: 1);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_ShouldCreateAuditScope()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var successResult = Result<string>.Success("test");

    // Configure audit to track events
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(successResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    auditEvents.ShouldNotBeEmpty();
    auditEvents.Any(e => e.EventType == "DatabaseTransactionEvent").ShouldBeTrue();
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithSuccessResult_ShouldSetAuditFieldsCorrectly()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var successResult = Result<string>.Success("test");

    // Configure audit to track events
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(successResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    var transactionEvent = auditEvents.FirstOrDefault(e => e.EventType == "DatabaseTransactionEvent");
    transactionEvent.ShouldNotBeNull();
    transactionEvent.CustomFields.ShouldContainKey("TransactionStatus");
    transactionEvent.CustomFields["TransactionStatus"].ToString().ShouldBe("Committed");
    transactionEvent.CustomFields.ShouldContainKey("ResultStatus");
    transactionEvent.CustomFields["ResultStatus"].ToString().ShouldBe("Ok");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithErrorResult_ShouldRecordRolledBackAuditEvent()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    var errorResult = Result<string>.Error(new ErrorDetail("Error", "Operation failed"));

    // Configure audit to track events
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      async ct => await Task.FromResult(errorResult),
      CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();

    // The correlated transaction record exists on the failure-Result path
    // too — the scope is NOT discarded there (only the exception path
    // discards). The record's purpose (UnitOfWork's NOTE comment) is
    // reconstruction of what actually happened: a rolled-back attempt
    // records RolledBack with the result status. (The previous version of
    // this test filtered EventType == "Transaction" — a type that never
    // occurs — so its empty-list assertion was vacuous.)
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields.ShouldContainKey("TransactionStatus");
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("RolledBack");
    transactionEvents[0].CustomFields.ShouldContainKey("ResultStatus");
    transactionEvents[0].CustomFields["ResultStatus"].ToString().ShouldBe("Error");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithException_ShouldRecordHonestAuditEvent()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();

    // Configure audit to track events
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    // Act — the operation throws; the catch branch rolls back with the
    // bounded cleanup token. The rollback confirms, so the record persists
    // with the honest classification (RolledBack) and the exception —
    // D-E: the exception path records a truthful row instead of discarding
    // (the previous behaviour: the record was discarded, leaving the
    // entity-level events without outcome context).
    await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        ct => throw new InvalidOperationException("boom"),
        CancellationToken.None);
    });

    // Assert — exactly one DatabaseTransactionEvent, classified RolledBack,
    // carrying the exception. The model guards the inverse via
    // NoFalseRollback / AuditSoundness (the discard world is pinned by
    // audit-control-soundness).
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields.ShouldContainKey("TransactionStatus");
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("RolledBack");
    transactionEvents[0].CustomFields.ShouldContainKey("Exception");
    transactionEvents[0].CustomFields["Exception"].ToString().ShouldBe("boom");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithPreCancelledTokenAndException_ShouldPreserveOriginalException()
  {
    // Arrange — the request token is ALREADY cancelled when the handler
    // fails (D-X: cleanup must not be cancelled by the operation it cleans
    // up after; the model carries this as CancelDuringCleanupAction with
    // CancelAbandonsCleanup).
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();
    var original = new InvalidOperationException("original handler failure");

    // Act — the pre-fix behaviour: the catch branch rolls back with the
    // SUPPLIED (cancelled) token, the rollback throws OperationCanceled-
    // Exception, and the original failure is masked. The corrected
    // behaviour: cleanup uses an independent bounded token; the ORIGINAL
    // exception is rethrown.
    var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        ct => throw original,
        cts.Token);
    });

    // Assert — the original failure survives the cancelled-token cleanup.
    thrown.ShouldBe(original);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithPreCancelledTokenAndException_ShouldRecordOutcome()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    // Act — cancelled request token; the handler fails; cleanup runs with
    // the bounded token and confirms.
    await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        ct => throw new InvalidOperationException("cancelled-handler-failure"),
        cts.Token);
    });

    // Assert — the outcome is recorded (D-E): the record persists with the
    // honest classification and the exception, even though the request
    // token was cancelled.
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("RolledBack");
    transactionEvents[0].CustomFields["Exception"].ToString().ShouldBe("cancelled-handler-failure");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WhenCleanupRollbackFails_ShouldPreserveOriginalAndRecordUncertainOutcome()
  {
    // Arrange — the handler closes the physical connection the transaction
    // holds, then fails: the catch branch's rollback THROWS on the closed
    // connection (the commit-failure trace workload's adjacent fact). The
    // cleanup failure must not mask the original failure, and the outcome
    // must be recorded as uncertain (record present, no classification —
    // explicitly distinguishable from Committed and RolledBack).
    var created = await CreateTestUnitOfWorkWithContextAsync();
    using var unitOfWork = created.UnitOfWork;
    var context = created.Context;

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var original = new InvalidOperationException("original before failed cleanup");

    // Act
    var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        async ct =>
        {
          await context.Database.GetDbConnection().CloseAsync();
          throw original;
        },
        CancellationToken.None);
    });

    // Assert — the original exception is preserved despite the failed
    // cleanup (finding 5: cleanup exceptions must not mask the original).
    thrown.ShouldBe(original);

    // The record persisted WITHOUT a TransactionStatus (cleanup unconfirmed
    // — the classification is honestly absent) and WITH the exception.
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields.ShouldNotContainKey("TransactionStatus");
    transactionEvents[0].CustomFields["Exception"].ToString().ShouldBe("original before failed cleanup");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithPreCancelledTokenAndFailureResult_ShouldPropagateResultAndRecordRollback()
  {
    // Arrange — the failure-Result branch's rollback is cleanup too: a
    // cancelled request token must not prevent it (D-X: resource ownership
    // and cleanup obligations remain sound across success, failure,
    // cancellation and exception paths).
    using var unitOfWork = await CreateTestUnitOfWorkAsync();

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();
    var errorResult = Result<string>.Error(new ErrorDetail("Error", "Operation failed"));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync(
      ct => Task.FromResult(errorResult),
      cts.Token);

    // Assert — the unsuccessful Result propagates unchanged; the rollback
    // ran (bounded cleanup) and the outcome is recorded.
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Error);
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("RolledBack");
    transactionEvents[0].CustomFields["ResultStatus"].ToString().ShouldBe("Error");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithSlowHandlerAndFailureResult_ShouldGiveCleanupItsFullBudget()
  {
    // Arrange — semantics pin for the bounded cleanup token (D-X, round-4
    // review finding): the bound measures the CLEANUP's own duration — the
    // token source is created when cleanup begins, not when the attempt
    // begins. A handler that legitimately outlasts the bound must not burn
    // the cleanup budget: the rollback gets a fresh token, confirms, and
    // the failure Result propagates with a RolledBack record. Under an
    // attempt-start bound the expired token would escape as an
    // OperationCanceledException and swallow the failure Result.
    using var unitOfWork = await CreateTestUnitOfWorkAsync();
    unitOfWork.CleanupTimeout = TimeSpan.FromMilliseconds(50);

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var errorResult = Result<string>.Error(new ErrorDetail("SlowHandler", "handler outlasted the bound"));

    // Act — the handler outlasts the (shrunk) bound, then fails.
    var result = await unitOfWork.ExecuteInTransactionAsync<string>(
      async ct =>
      {
        await Task.Delay(150, ct);
        return errorResult;
      },
      CancellationToken.None);

    // Assert — the failure Result propagates (not swallowed by an escaped
    // cancellation), and the cleanup ran with its own budget: classified
    // RolledBack. This test fails against an attempt-start bound (the
    // expired token escapes as OperationCanceledException) — it pins the
    // chosen semantics in both directions.
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Error);
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("RolledBack");
    transactionEvents[0].CustomFields["ResultStatus"].ToString().ShouldBe("Error");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithAuditPersistenceFailure_ShouldNotMaskTheOriginalFailure()
  {
    // Arrange — round-5 §3's masking defect: the audit scope's disposal (the
    // InsertOnEnd persistence write) ran at the lambda's end via await-using,
    // OUTSIDE the try/catch's protection — a persistence throw there
    // REPLACED the in-flight outcome: the handler's original failure would
    // surface as the persistence failure. The throwing OnInsert hook is the
    // actual fault (the trace workload's audit-failure mode injects the same
    // fault through the same Audit.NET mechanism).
    using var unitOfWork = await CreateTestUnitOfWorkAsync();

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev =>
        {
          auditEvents.Add(AuditEvent.FromJson(ev.ToJson()));
          throw new IOException("audit persistence failed (injected)");
        }))
      .WithCreationPolicy(EventCreationPolicy.InsertOnEnd);

    var original = new InvalidOperationException("original handler failure");

    // Act
    var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        ct => throw original,
        CancellationToken.None);
    });

    // Assert — the ORIGINAL failure survives the disposal failure: the
    // secondary failure is logged, never propagated over the primary
    // outcome. Regression: against the await-using disposal the IOException
    // replaced the original (the test fails with IOException).
    thrown.ShouldBe(original);
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithAuditPersistenceFailureAfterCommit_ShouldReturnTheCommittedResult()
  {
    // Arrange — round-5 §3's misleading-outcome defect: commit confirmed,
    // then the audit persistence failed at disposal — await-using disposal
    // REPLACED the outcome: a committed attempt answered with the audit
    // failure (a 500 over a committed mutation). The database outcome and
    // the application Result stand; the record's absence is the honest
    // forensic fact (verifiably missing on read-back).
    using var unitOfWork = await CreateTestUnitOfWorkAsync();

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev =>
        {
          auditEvents.Add(AuditEvent.FromJson(ev.ToJson()));
          throw new IOException("audit persistence failed (injected)");
        }))
      .WithCreationPolicy(EventCreationPolicy.InsertOnEnd);

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync<string>(
      ct => Task.FromResult(Result<string>.Success("committed-effect")),
      CancellationToken.None);

    // Assert — the committed Result stands. Regression: against the
    // await-using disposal the IOException escaped (the test fails).
    result.IsSuccess.ShouldBeTrue();
    result.Value.ShouldBe("committed-effect");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WithFailureResultAndFailedCleanup_ShouldPropagateResultAndRecordUncertainOutcome()
  {
    // Arrange — round-5 §3 symmetry: the failure path's rollback is cleanup
    // too. The handler closes the physical connection (so the rollback
    // throws on it) and returns a failure Result: the cleanup failure must
    // not replace the handler's failure Result with an escaped cancellation,
    // and the outcome is recorded as uncertain (record present, no
    // TransactionStatus — the model's branch-agnostic RollbackFails
    // semantics).
    var created = await CreateTestUnitOfWorkWithContextAsync();
    using var unitOfWork = created.UnitOfWork;
    var context = created.Context;

    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var errorResult = Result<string>.Error(new ErrorDetail("FailurePath", "handler failed"));

    // Act
    var result = await unitOfWork.ExecuteInTransactionAsync<string>(
      async ct =>
      {
        await context.Database.GetDbConnection().CloseAsync();
        return errorResult;
      },
      CancellationToken.None);

    // Assert — the handler's failure Result propagates (not swallowed by an
    // escaped cleanup cancellation); the record persists WITHOUT a
    // TransactionStatus (cleanup unconfirmed) and WITH the ResultStatus.
    // Regression: without containment the escaped cleanup failure replaced
    // the Result (EHB classification) — the test fails on the escape or the
    // wrong status.
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Error);
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields.ShouldNotContainKey("TransactionStatus");
    transactionEvents[0].CustomFields["ResultStatus"].ToString().ShouldBe("Error");
  }

  // ---------------------------------------------------------------------
  // Round-6 §2 — the uncertain commit: fault injection at the commit seam
  // ---------------------------------------------------------------------

  [Fact]
  public async Task ExecuteInTransactionAsync_WhenCommitAcknowledgementIsLost_ShouldKeepTheOutcomeUnclassifiedAndTheEffectAlive()
  {
    // Arrange — round-6 §2's controlled fault injection: the commit statement
    // applies (the effects land) and THEN faults — the lost-acknowledgement
    // world. The injection rides the seam the correspondence captures bind
    // to (CommitOwnedTransactionAsync); it stands in for SQL Server's
    // timing-dependent real ack-loss (SA1 Q1/Q2: the provider's own commit
    // ack-loss needs a connection break mid-commit — the narrow abstraction
    // makes the world deterministic and independently observable).
    using var auditIsolation = new AuditConfigurationScope();
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config.OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var (unitOfWork, context) = await CreateTestUnitOfWorkWithContextAsync();
    unitOfWork.CommitMode = TestUnitOfWork.CommitInjection.ApplyThenFault;
    var username = $"ack-lost-{Guid.NewGuid()}";

    // Act — the injected fault escapes the unit of work: the ORIGINAL
    // failure (the cleanup's own outcome never replaces it, D-X).
    var thrown = await Should.ThrowAsync<IOException>(async () =>
      await unitOfWork.ExecuteInTransactionAsync<string>(
        async ct =>
        {
          context.Authors.Add(new Author(Guid.NewGuid(), username, "ack-lost probe", image: null));
          await context.SaveChangesAsync(ct); // flush inside the open transaction
          return Result<string>.Success(username);
        },
        CancellationToken.None));
    thrown.Message.ShouldBe("injected commit failure");

    // Assert — the independent database-state observation: the committed
    // effect SURVIVED. The server applied the commit; only the
    // acknowledgement was lost — the misclassification hazard: the cleanup's
    // outcome must not fabricate "rolled back" over it.
    (await context.Authors.AnyAsync(a => a.Username == username, TestContext.Current.CancellationToken)).ShouldBeTrue(
        "the lost-acknowledgement commit's effect must survive");

    // The record: no definitive classification (the cleanup's outcome does
    // not establish the commit's outcome — SA1 Q1's three provider outcomes
    // are indistinguishable from the caller's side), the commit-issuance
    // fact, and the original exception.
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields.ShouldNotContainKey("TransactionStatus");
    transactionEvents[0].CustomFields["CommitIssued"].ToString().ShouldBe("true");
    transactionEvents[0].CustomFields["Exception"].ToString().ShouldBe("injected commit failure");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WhenCommitFailsBeforeApplyingAndCleanupConfirms_ShouldNotFabricateARolledBackClassification()
  {
    // Arrange — round-6 §2's anti-fabrication pin: the commit faults BEFORE
    // applying (a pre-commit failure; the transaction stays open) and the
    // cleanup rollback CONFIRMS (SQLite rolls the open transaction back).
    // The pre-round-6 implementation read the confirmed cleanup as
    // "definitely rolled back" and stamped TransactionStatus=RolledBack —
    // but a confirmed cleanup cannot establish that claim: the caller cannot
    // distinguish "the commit definitely did not land" from the silent-no-op
    // world (SA1 Q1: the rollback-after-commit's three provider outcomes are
    // indistinguishable from the caller's side). Regression: the old code
    // stamped RolledBack here.
    using var auditIsolation = new AuditConfigurationScope();
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config.OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var (unitOfWork, _) = await CreateTestUnitOfWorkWithContextAsync();
    unitOfWork.CommitMode = TestUnitOfWork.CommitInjection.FaultBeforeApply;

    // Act — the handler SUCCEEDS (the commit phase is reached); the injected
    // pre-apply fault escapes.
    await Should.ThrowAsync<IOException>(async () =>
      await unitOfWork.ExecuteInTransactionAsync<string>(
        async ct => await Task.FromResult(Result<string>.Success("pre-commit-failure")),
        CancellationToken.None));

    // Assert — the classification stays ABSENT: the confirmed cleanup
    // establishes only the cleanup's own fact, not the commit's outcome.
    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields.ShouldNotContainKey("TransactionStatus");
    transactionEvents[0].CustomFields["CommitIssued"].ToString().ShouldBe("true");
    transactionEvents[0].CustomFields["Exception"].ToString().ShouldBe("injected commit failure");
  }

  // ---------------------------------------------------------------------
  // Round-6 §4 — the cleanup lifecycle: creation failure, secondary
  // containment, and the narrowed bound guarantee
  // ---------------------------------------------------------------------

  [Fact]
  public async Task ExecuteInTransactionAsync_WhenAuditScopeCreationFails_ShouldSettleTheTransactionAndPropagateTheCreationFailure()
  {
    // Arrange — round-6 §4: the AuditScope.CreateAsync failure path —
    // previously untested. The creation fault is injected through the global
    // Configuration's OnScopeCreated action: Audit.NET surfaces action
    // throws from CreateAsync (SA1 Q4a — InvokeCustomActionsAsync has no
    // try/catch; the action bodies are the documented throw surface).
    using var auditIsolation = new AuditConfigurationScope();
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config.OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var failCreation = true;
    Audit.Core.Configuration.AddCustomAction(ActionType.OnScopeCreated, scope =>
    {
      if (failCreation)
      {
        throw new InvalidOperationException("injected scope-creation failure");
      }

      return true;
    });

    var (unitOfWork, _) = await CreateTestUnitOfWorkWithContextAsync();
    var handlerRan = false;

    // Act — the creation failure escapes; the operation never runs.
    var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
      await unitOfWork.ExecuteInTransactionAsync<string>(
        async ct =>
        {
          handlerRan = true;
          return Result<string>.Success("creation-failure");
        },
        CancellationToken.None));
    thrown.Message.ShouldBe("injected scope-creation failure");
    handlerRan.ShouldBeFalse("the operation must not run when the audit scope cannot be created");

    // The begun transaction still settles (round-5 §3: every resource path
    // disposes; a disposal failure never overrides the creation failure):
    // the fault phase leaves NO record, and a subsequent attempt proves the
    // first transaction settled — a leaked transaction would fail the next
    // BeginTransaction ("a transaction within a transaction").
    failCreation = false;
    var result = await unitOfWork.ExecuteInTransactionAsync<string>(
      async ct => await Task.FromResult(Result<string>.Success("second-attempt")),
      CancellationToken.None);
    result.IsSuccess.ShouldBeTrue();

    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1, "the failed scope wrote no record; only the settled second attempt records");
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("Committed");
  }

  [Fact]
  public async Task ExecuteInTransactionAsync_WhenCleanupAndAuditSaveBothFail_ShouldPreserveTheOriginalException()
  {
    // Arrange — round-6 §4: a secondary failure — INCLUDING a failure while
    // recording another failure — must not replace the original. The
    // handler's exception is the original; the cleanup rollback fails (the
    // connection is closed — the uncertain-cleanup world); the audit save
    // path fails (the record write throws — the record goes missing). The
    // original exception propagates; containment of the persistence failure
    // is NOT proof of audit completeness (the record's absence is the
    // honest forensic fact).
    using var auditIsolation = new AuditConfigurationScope();
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config.OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    // A typed local pins the overload: a throw-only lambda is ambiguous
    // between the bool- and Task<bool>-returning action overloads.
    Func<AuditScope, bool> injectedSaveFailure = scope => throw new InvalidOperationException("injected save failure");
    Audit.Core.Configuration.AddCustomAction(ActionType.OnEventSaving, injectedSaveFailure);

    var (unitOfWork, context) = await CreateTestUnitOfWorkWithContextAsync();

    // Act — handler fails; cleanup fails; save fails.
    var thrown = await Should.ThrowAsync<InvalidOperationException>(async () =>
      await unitOfWork.ExecuteInTransactionAsync<string>(
        async ct =>
        {
          await context.Database.GetDbConnection().CloseAsync();
          throw new InvalidOperationException("original failure");
        },
        CancellationToken.None));

    // Assert — the ORIGINAL failure survives both secondary failures.
    thrown.Message.ShouldBe("original failure");

    // The record is missing: the save failed (the containment is not
    // completeness — the absence is observed on read-back).
    auditEvents.ShouldNotContain(e => e.EventType == "DatabaseTransactionEvent");
  }

  // ---------------------------------------------------------------------
  // Round-6 §6 — the global-configuration isolation regression check
  // ---------------------------------------------------------------------

  [Fact]
  public async Task InjectedAuditFailure_ShouldNotPersistIntoSubsequentIndependentScenarios()
  {
    // Round-6 §6's focused regression check: a fault-injection configuration
    // must not contaminate an independent later scenario. Phase 1 injects a
    // throwing OnScopeCreated action — every scope creation faults. The
    // isolation fixture's disposal restores the configuration between the
    // phases. Phase 2 runs a plain success scenario: it must succeed and
    // record — had the injected failure persisted, phase 2 would fault too.
    using var auditIsolation = new AuditConfigurationScope();
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config.OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var (unitOfWork, _) = await CreateTestUnitOfWorkWithContextAsync();

    // Phase 1 — the fault phase: every scope creation faults.
    using (var faultPhase = new AuditConfigurationScope())
    {
      Func<AuditScope, bool> injectedCreationFailure = scope => throw new InvalidOperationException("injected creation failure");
      Audit.Core.Configuration.AddCustomAction(ActionType.OnScopeCreated, injectedCreationFailure);

      await Should.ThrowAsync<InvalidOperationException>(async () =>
        await unitOfWork.ExecuteInTransactionAsync<string>(
          async ct => await Task.FromResult(Result<string>.Success("phase-1")),
          CancellationToken.None));
    }

    // Phase 2 — the independent scenario after the restore. The restore
    // also reset the data provider, so the capture is re-established for
    // phase 2 (the fixture's reset is total: providers AND custom actions).
    Audit.Core.Configuration.Setup()
      .Use(config => config.OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    var result = await unitOfWork.ExecuteInTransactionAsync<string>(
      async ct => await Task.FromResult(Result<string>.Success("phase-2")),
      CancellationToken.None);
    result.IsSuccess.ShouldBeTrue("the injected failure must not persist into the independent scenario");

    var transactionEvents = auditEvents.Where(e => e.EventType == "DatabaseTransactionEvent").ToList();
    transactionEvents.Count.ShouldBe(1);
    transactionEvents[0].CustomFields["TransactionStatus"].ToString().ShouldBe("Committed");
  }

  /// <summary>
  /// Creates a test UnitOfWork with an in-memory SQLite database.
  /// </summary>
  private static async Task<TestUnitOfWork> CreateTestUnitOfWorkAsync()
  {
    var (unitOfWork, _) = await CreateTestUnitOfWorkWithContextAsync();
    return unitOfWork;
  }

  /// <summary>
  /// Creates a test UnitOfWork AND exposes its database context, for tests
  /// that inject faults through the context itself (e.g. closing the
  /// connection the transaction holds).
  /// </summary>
  private static async Task<(TestUnitOfWork UnitOfWork, AppDbContext Context)> CreateTestUnitOfWorkWithContextAsync()
  {
    var options = new DbContextOptionsBuilder<AppDbContext>()
      .UseSqlite("DataSource=:memory:")
      .Options;

    // Round-6 §2: a tenant context for the entity-writing scenarios — the
    // Finbuckle tenant resolver needs a tenant for entity persistence (the
    // ack-lost probe writes an author). The concrete async-local accessor's
    // MultiTenantContext is read-only, so the accessor is substituted with
    // a fixed tenant context (the pattern TenantTargetingContextAccessorTests
    // uses). Read-only scenarios are unaffected by the tenant's presence.
    var multiTenantContextAccessor = Substitute.For<IMultiTenantContextAccessor<TenantInfo>>();
    var tenantContext = new MultiTenantContext<TenantInfo>(new TenantInfo("unittest", "unittest", "Unit Test"));
    multiTenantContextAccessor.MultiTenantContext.Returns(tenantContext);

    // MultiTenantIdentityDbContext reads the NON-generic accessor during
    // SaveChanges (the tenant interceptor) — stub both surfaces, or the
    // non-generic read returns null and Finbuckle throws MultiTenantException.
    ((IMultiTenantContextAccessor)multiTenantContextAccessor).MultiTenantContext.Returns(tenantContext);

    var context = new AppDbContext(multiTenantContextAccessor, options, dispatcher: null);
    await context.Database.OpenConnectionAsync();
    await context.Database.EnsureCreatedAsync();

    var logger = NullLogger<UnitOfWork>.Instance;
    return (new TestUnitOfWork(context, logger), context);
  }

  /// <summary>
  /// Test wrapper for UnitOfWork that implements IDisposable for cleanup.
  /// Round-6 §2's fault-injection host: the commit seam
  /// (CommitOwnedTransactionAsync — the statement the correspondence
  /// captures bind to) is the injection point for the commit-phase worlds.
  /// </summary>
  private class TestUnitOfWork : UnitOfWork, IDisposable
  {
    private readonly AppDbContext _context;

    public TestUnitOfWork(AppDbContext context, ILogger<UnitOfWork> logger)
      : base(context, logger)
    {
      _context = context;
    }

    /// <summary>
    /// Round-6 §2's commit-phase fault-injection modes.
    /// </summary>
    internal enum CommitInjection
    {
      /// <summary>No injection — the bare commit.</summary>
      None,

      /// <summary>The commit applies, then faults — the lost-acknowledgement
      /// world (the server committed; the acknowledgement was lost).</summary>
      ApplyThenFault,

      /// <summary>The commit faults before applying — the pre-commit failure
      /// (the transaction stays open for the cleanup).</summary>
      FaultBeforeApply,
    }

    /// <summary>The active injection mode (tests set it before the act).</summary>
    internal CommitInjection CommitMode { get; set; } = CommitInjection.None;

    /// <summary>The injected fault's message (the original-failure pin).</summary>
    internal string CommitFaultMessage { get; set; } = "injected commit failure";

    public void Dispose()
    {
      _context.Database.CloseConnection();
      _context.Dispose();
    }

    protected override async Task CommitOwnedTransactionAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
      if (CommitMode == CommitInjection.FaultBeforeApply)
      {
        throw new IOException(CommitFaultMessage);
      }

      await base.CommitOwnedTransactionAsync(transaction, cancellationToken);

      if (CommitMode == CommitInjection.ApplyThenFault)
      {
        throw new IOException(CommitFaultMessage);
      }
    }
  }
}

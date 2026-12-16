using Audit.Core;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
  public async Task ExecuteInTransactionAsync_WithException_ShouldDiscardAuditEvent()
  {
    // Arrange
    using var unitOfWork = await CreateTestUnitOfWorkAsync();

    // Configure audit to track events
    var auditEvents = new List<AuditEvent>();
    Audit.Core.Configuration.Setup()
      .Use(config => config
        .OnInsert(ev => auditEvents.Add(AuditEvent.FromJson(ev.ToJson()))));

    // Act — the operation throws; the catch branch rolls back and DISCARDS
    // the scope (the outcome is unknown, not rolled-back), then rethrows.
    await Should.ThrowAsync<InvalidOperationException>(async () =>
    {
      await unitOfWork.ExecuteInTransactionAsync<string>(
        ct => throw new InvalidOperationException("boom"),
        CancellationToken.None);
    });

    // Assert — the discarded record is never inserted: the exception path
    // leaves entity-level events (when any) without outcome context. That
    // gap is the modelled audit defect (TransactionAudit's
    // ExceptionPathRecordsOutcome knob + the audit controls); this test
    // pins the CURRENT behaviour so the fix stays visible when it lands.
    auditEvents.Any(e => e.EventType == "DatabaseTransactionEvent").ShouldBeFalse();
  }

  /// <summary>
  /// Creates a test UnitOfWork with an in-memory SQLite database.
  /// </summary>
  private static async Task<TestUnitOfWork> CreateTestUnitOfWorkAsync()
  {
    var options = new DbContextOptionsBuilder<AppDbContext>()
      .UseSqlite("DataSource=:memory:")
      .Options;

    var multiTenantContextAccessor = new AsyncLocalMultiTenantContextAccessor<TenantInfo>();
    var context = new AppDbContext(multiTenantContextAccessor, options, dispatcher: null);
    await context.Database.OpenConnectionAsync();
    await context.Database.EnsureCreatedAsync();

    var logger = NullLogger<UnitOfWork>.Instance;
    return new TestUnitOfWork(context, logger);
  }

  /// <summary> -
  /// Test wrapper for UnitOfWork that implements IDisposable for cleanup.
  /// </summary>
  private class TestUnitOfWork : UnitOfWork, IDisposable
  {
    private readonly AppDbContext _context;

    public TestUnitOfWork(AppDbContext context, ILogger<UnitOfWork> logger)
      : base(context, logger)
    {
      _context = context;
    }

    public void Dispose()
    {
      _context.Database.CloseConnection();
      _context.Dispose();
    }
  }
}

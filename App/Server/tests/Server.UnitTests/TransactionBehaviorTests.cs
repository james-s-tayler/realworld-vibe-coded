using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Persistence;
using Server.SharedKernel.Result;

namespace Server.UnitTests;

/// <summary>
/// Unit tests for TransactionBehavior to ensure it correctly wraps Commands in transactions
/// and only commits when Result.IsSuccess is true.
/// </summary>
public class TransactionBehaviorTests
{
  private readonly IUnitOfWork _unitOfWork;
  private readonly ILogger<TransactionBehavior<TestCommand, string>> _logger;
  private readonly TransactionBehavior<TestCommand, string> _behavior;

  public TransactionBehaviorTests()
  {
    _unitOfWork = Substitute.For<IUnitOfWork>();
    _logger = NullLogger<TransactionBehavior<TestCommand, string>>.Instance;
    _behavior = new TransactionBehavior<TestCommand, string>(_unitOfWork, _logger);
  }

  [Fact]
  public async Task Handle_WithCommand_ShouldExecuteInTransaction()
  {
    // Arrange
    var command = new TestCommand();
    var expectedResult = Result<string>.Success("test");

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(expectedResult), CancellationToken.None);

    // Assert
    result.ShouldBe(expectedResult);
    await _unitOfWork.Received(1).ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>());
  }

  [Fact]
  public async Task Handle_WithQuery_ShouldNotExecuteInTransaction()
  {
    // Arrange
    var query = new TestQuery();
    var expectedResult = Result<string>.Success("test");
    var queryBehavior = new TransactionBehavior<TestQuery, string>(
      _unitOfWork,
      NullLogger<TransactionBehavior<TestQuery, string>>.Instance);

    // Act
    var result = await queryBehavior.Handle(query, (ct) => Task.FromResult(expectedResult), CancellationToken.None);

    // Assert
    result.ShouldBe(expectedResult);
    await _unitOfWork.DidNotReceive().ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>());
  }

  [Fact]
  public async Task Handle_WithSuccessResult_ShouldCommitTransaction()
  {
    // Arrange
    var command = new TestCommand();
    var successResult = Result<string>.Success("test");
    var executedInTransaction = false;

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        executedInTransaction = true;
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(successResult), CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    executedInTransaction.ShouldBeTrue();
  }

  [Fact]
  public async Task Handle_WithErrorResult_ShouldRollbackTransaction()
  {
    // Arrange
    var command = new TestCommand();
    var errorResult = Result<string>.Error(new ErrorDetail("Error", "Something went wrong"));
    var executedInTransaction = false;

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        executedInTransaction = true;
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(errorResult), CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    executedInTransaction.ShouldBeTrue();
  }

  [Fact]
  public async Task Handle_WithCriticalErrorResult_ShouldRollbackTransaction()
  {
    // Arrange
    var command = new TestCommand();
    var criticalErrorResult = Result<string>.CriticalError(
      new InvalidOperationException("Critical error occurred"));
    var executedInTransaction = false;

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        executedInTransaction = true;
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(criticalErrorResult), CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.CriticalError);
    executedInTransaction.ShouldBeTrue();
  }

  [Fact]
  public async Task Handle_WithInvalidResult_ShouldRollbackTransaction()
  {
    // Arrange
    var command = new TestCommand();
    var invalidResult = Result<string>.Invalid(new ErrorDetail("Field", "is invalid"));
    var executedInTransaction = false;

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        executedInTransaction = true;
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(invalidResult), CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Invalid);
    executedInTransaction.ShouldBeTrue();
  }

  [Fact]
  public async Task Handle_WithCreatedResult_ShouldCommitTransaction()
  {
    // Arrange
    var command = new TestCommand();
    var createdResult = Result<string>.Created("new-resource");
    var executedInTransaction = false;

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        executedInTransaction = true;
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(createdResult), CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    result.Status.ShouldBe(ResultStatus.Created);
    executedInTransaction.ShouldBeTrue();
  }

  [Fact]
  public async Task Handle_WithPreCancelledToken_ShouldReturnCanceledWithoutUnitOfWork()
  {
    // Arrange — round-5 §2's admission boundary: the request token is ALREADY
    // cancelled at entry. The guard must settle the request as cancellation
    // before the attempt begins — no transaction acquired, no handler
    // executed. Regression: against the guard-less behaviour (round 4) the
    // unit of work is entered and the handler runs.
    var command = new TestCommand();
    var handlerInvoked = false;
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        handlerInvoked = true;
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(CancellationToken.None);
      });

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(Result<string>.Success("should-not-run")), cts.Token);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Canceled);
    result.ErrorDetails.ShouldContain(e => e.Identifier == "cancellationProvenance");
    await _unitOfWork.DidNotReceive().ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>());
    handlerInvoked.ShouldBeFalse("an already-cancelled request must not execute the handler");
  }

  [Fact]
  public async Task Handle_WithPreCancelledTokenAndQuery_ShouldStillPassThrough()
  {
    // Arrange — the admission guard belongs to the COMMAND path: a query with
    // an already-cancelled token still passes through (the query path has no
    // transaction to acquire; the handler observes the token itself).
    var query = new TestQuery();
    var queryBehavior = new TransactionBehavior<TestQuery, string>(
      _unitOfWork,
      NullLogger<TransactionBehavior<TestQuery, string>>.Instance);
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    // Act
    var result = await queryBehavior.Handle(query, (ct) => Task.FromResult(Result<string>.Success("query-ok")), cts.Token);

    // Assert
    result.IsSuccess.ShouldBeTrue();
    await _unitOfWork.DidNotReceive().ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>());
  }

  [Fact]
  public async Task Handle_ShouldPassTheRequestTokenToTheHandler()
  {
    // Arrange — round-5 §1: the request token reaches the handler — client
    // cancellation becomes observable MID-handler (EF operations observe the
    // token; their OCE is attributed to the request token and classifies as
    // client cancellation). Regression: the token-less delegate invocation
    // (next() without the token) left the handler on the default token, so
    // cancellation surfaced only at the commit phase.
    CancellationToken observed = default;
    using var cts = new CancellationTokenSource();

    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(callInfo =>
      {
        var operation = callInfo.Arg<Func<CancellationToken, Task<Result<string>>>>();
        return operation(cts.Token);
      });

    // Act
    await _behavior.Handle(
        new TestCommand(),
        ct =>
        {
          observed = ct;
          return Task.FromResult(Result<string>.Success("ok"));
        },
        cts.Token);

    // Assert — the handler observed the REQUEST token.
    observed.ShouldBe(cts.Token);
  }

  [Fact]
  public async Task Handle_WhenRollbackIsUnconfirmed_LogsApplicationResultInsteadOfDatabaseOutcome()
  {
    // The unit of work can preserve an unsuccessful handler Result when its
    // rollback fails. The outer behavior must not turn that Result into a
    // claim that the database rollback succeeded.
    var logger = new ListLogger<TransactionBehavior<TestCommand, string>>();
    var behavior = new TransactionBehavior<TestCommand, string>(_unitOfWork, logger);
    var error = Result<string>.Error(new ErrorDetail("Error", "rollback failed"));
    _unitOfWork.ExecuteInTransactionAsync(
      Arg.Any<Func<CancellationToken, Task<Result<string>>>>(),
      Arg.Any<CancellationToken>())
      .Returns(_ => Task.FromResult(error));

    await behavior.Handle(new TestCommand(), _ => Task.FromResult(error), CancellationToken.None);

    logger.Messages.Any(message =>
      message.Contains("Transaction rolled back", StringComparison.Ordinal)).ShouldBeFalse();
    logger.Messages.Any(message =>
      message.Contains("Transaction application result", StringComparison.Ordinal) &&
      message.Contains(error.Status.ToString(), StringComparison.Ordinal)).ShouldBeTrue();
  }

  private sealed class ListLogger<T> : ILogger<T>
  {
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter) =>
      Messages.Add(formatter(state, exception));
  }

  // Test command and query classes
  private record TestCommand : ICommand<string>;

  private record TestQuery : IQuery<string>;
}

using System.Reflection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Server.SharedKernel.MediatR;
using Server.SharedKernel.Result;

namespace Server.UnitTests;

/// <summary>
/// Unit tests for ExceptionHandlingBehavior to ensure it correctly handles exceptions
/// including DbUpdateConcurrencyException which should be converted to Result.Conflict.
/// </summary>
public class ExceptionHandlingBehaviorTests
{
  private readonly ILogger<ExceptionHandlingBehavior<TestCommand, string>> _logger;
  private readonly ExceptionHandlingBehavior<TestCommand, string> _behavior;

  public ExceptionHandlingBehaviorTests()
  {
    _logger = NullLogger<ExceptionHandlingBehavior<TestCommand, string>>.Instance;
    _behavior = new ExceptionHandlingBehavior<TestCommand, string>(_logger);
  }

  [Fact]
  public async Task Handle_WithSuccess_ShouldReturnSuccessResult()
  {
    // Arrange
    var command = new TestCommand();
    var expectedResult = Result<string>.Success("test");

    // Act
    var result = await _behavior.Handle(command, (ct) => Task.FromResult(expectedResult), CancellationToken.None);

    // Assert
    result.ShouldBe(expectedResult);
    result.IsSuccess.ShouldBeTrue();
  }

  [Fact]
  public async Task Handle_WithDbUpdateConcurrencyException_ShouldReturnConflictResult()
  {
    // Arrange
    var command = new TestCommand();
    var concurrencyException = new DbUpdateConcurrencyException("Concurrency conflict");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw concurrencyException, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Conflict);
    result.ErrorDetails.ShouldContain(e => e.ErrorMessage.Contains("Concurrency conflict"));
  }

  [Fact]
  public async Task Handle_WithGenericException_ShouldReturnCriticalErrorResult()
  {
    // Arrange
    var command = new TestCommand();
    var exception = new InvalidOperationException("Something went wrong");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw exception, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.CriticalError);
    result.ErrorDetails.ShouldContain(e => e.ErrorMessage.Contains("Something went wrong"));
  }

  [Fact]
  public async Task Handle_WithTokenlessOceAndLiveRequest_ShouldReturnUnavailableResult()
  {
    // Arrange — round-6 §3: a TOKENLESS OCE with a live, non-cancelled
    // request token is handler-originated cancellation signalling — there
    // is no evidence of client cancellation, so the client-closed status
    // (499) must not be used. The unattributed end joins the non-client
    // family (503) and the uncertainty is preserved in the provenance
    // detail. Round-5 mapped this world to Canceled (499) via the
    // dominance rule.
    var command = new TestCommand();
    var cancellation = new OperationCanceledException("The request was cancelled");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Unavailable);
    result.ErrorDetails.ShouldContain(e => e.Identifier == "cancellationProvenance"
        && e.ErrorMessage.Contains("unattributed"));
  }

  [Fact]
  public async Task Handle_WithTaskCanceledExceptionUnattributed_ShouldReturnUnavailableResult()
  {
    // Arrange — TaskCanceledException derives from OperationCanceledException
    // (the token-cancellation carrier from awaited tasks). A TOKENLESS one
    // carries no attribution: round-6 §3 classifies it as unattributed
    // (non-client family) — the awaited-task carriers that surface through
    // the request token's firing are attributed and covered by the
    // request-token test below.
    var command = new TestCommand();
    var cancellation = new TaskCanceledException("The task was cancelled");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Unavailable);
    result.ErrorDetails.ShouldContain(e => e.Identifier == "cancellationProvenance");
  }

  [Fact]
  public async Task Handle_WithLiveTokenOce_ShouldReturnUnavailableResult()
  {
    // Arrange — round-6 §3: the exception carries a token that has NOT fired
    // (and the request token is alive): no cancelled token is attributed —
    // handler signalling, provenance unestablished.
    var command = new TestCommand();
    using var liveTokenCts = new CancellationTokenSource();
    using var requestCts = new CancellationTokenSource();
    var cancellation = new OperationCanceledException("raised with a live token", liveTokenCts.Token);

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, requestCts.Token);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Unavailable);
    result.ErrorDetails.ShouldContain(e => e.Identifier == "cancellationProvenance");
  }

  [Fact]
  public async Task Handle_WithRequestTokenCancelledOce_ShouldReturnCanceledResult()
  {
    // Arrange — the confirmed client cancellation: the OCE is attributed to
    // the REQUEST token and the request token has fired. 499's
    // client-disconnection assertion carries its evidence here.
    var command = new TestCommand();
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();
    var cancellation = new OperationCanceledException("client disconnected", cts.Token);

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, cts.Token);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Canceled);
  }

  [Fact]
  public async Task Handle_WithInternalTokenCancelledOce_ShouldReturnUnavailableResult()
  {
    // Arrange — the OCE is attributed to a NON-request token (an internal
    // deadline or bound) while the request token is still alive — the
    // client-closed status (499) would mislabel the provenance.
    var command = new TestCommand();
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await deadlineCts.CancelAsync();
    var cancellation = new OperationCanceledException("deadline fired", deadlineCts.Token);

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, requestCts.Token);

    // Assert — the timeout family (503), not 499.
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Unavailable);
    result.ErrorDetails.ShouldContain(e => e.Identifier == "cancellationProvenance");
  }

  [Fact]
  public async Task Handle_WithRequestCancelledAndInternalTokenOce_ShouldKeepInternalProvenance()
  {
    // Arrange — round-6 §3 (the round-5 dominance rule is gone): both tokens
    // fired, the exception attributed to the internal one. The client
    // disconnected during error propagation — a delivery fact — but the
    // internal deadline CAUSED the failure: the provenance stays internal.
    var command = new TestCommand();
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var cancellation = new OperationCanceledException("deadline fired", deadlineCts.Token);

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, requestCts.Token);

    // Assert — the timeout family (503): disconnection never reattributes.
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Unavailable);
    result.ErrorDetails.ShouldContain(e => e.Identifier == "cancellationProvenance");
  }

  [Fact]
  public async Task Handle_WithBothTokensFiredRequestAttributedOce_ShouldReturnCanceledResult()
  {
    // Arrange — both tokens fired, but the exception is attributed to the
    // request token: the client's cancellation produced it — confirmed
    // client cancellation, 499 with evidence.
    var command = new TestCommand();
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var cancellation = new OperationCanceledException("client disconnected", requestCts.Token);

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, requestCts.Token);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Canceled);
  }

  [Fact]
  public async Task Handle_WithSqlCommandTimeout_ShouldReturnUnavailableResult()
  {
    // Arrange — round-6 §3: SQL Server's command timeout surfaces as
    // SqlException Number -2 (NOT TimeoutException). It is the same timeout
    // contract TimeoutException carries, so it joins the timeout family
    // (Unavailable / 503) instead of the generic critical-error mapping.
    var command = new TestCommand();
    var timeout = CreateSqlException(number: -2, message: "Execution Timeout Expired");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw timeout, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Unavailable);
    result.ErrorDetails.ShouldContain(e => e.ErrorMessage.Contains("Execution Timeout Expired"));
  }

  [Fact]
  public async Task Handle_WithUnrelatedSqlException_ShouldStillReturnCriticalErrorResult()
  {
    // Negative control: transient classification must not broaden into truly
    // unrelated database exceptions — a SqlException that is neither a
    // duplicate key nor a transient/timeout failure keeps the generic mapping.
    var command = new TestCommand();
    var unrelated = CreateSqlException(number: 50000, message: "Unrelated provider failure");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw unrelated, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.CriticalError);
  }

  [Theory]
  [InlineData(1205)]
  [InlineData(4060)]
  [InlineData(10054)]
  public async Task Handle_WithTransientSqlException_ShouldPropagateForExecutionStrategy(int errorNumber)
  {
    var command = new TestCommand();
    var transient = CreateSqlException(number: errorNumber, message: "Transient provider failure");

    var exception = await Should.ThrowAsync<SqlException>(async () =>
        await _behavior.Handle(command, (ct) => throw transient, CancellationToken.None));

    exception.ShouldBeSameAs(transient);
  }

  [Fact]
  public async Task Handle_WithWrappedTransientSqlException_ShouldPropagateForExecutionStrategy()
  {
    var command = new TestCommand();
    var wrapped = new DbUpdateException(
      "wrapped provider failure",
        CreateSqlException(number: 1205, message: "Deadlock victim"));

    var exception = await Should.ThrowAsync<DbUpdateException>(async () =>
        await _behavior.Handle(command, (ct) => throw wrapped, CancellationToken.None));

    exception.ShouldBeSameAs(wrapped);
  }

  [Fact]
  public async Task Handle_WithWrappedDeterministicSqlException_ShouldRemainCriticalError()
  {
    var command = new TestCommand();
    var wrapped = new DbUpdateException(
      "wrapped deterministic failure",
        CreateSqlException(number: 50000, message: "Deterministic provider failure"));

    var result = await _behavior.Handle(command, (ct) => throw wrapped, CancellationToken.None);

    result.Status.ShouldBe(ResultStatus.CriticalError);
  }

  /// <summary>
  /// SqlException's constructors are private and its Number (like Class and
  /// State) reads from the error collection it takes (Errors[0] — the
  /// classification under test reads only Number), so the exception is built
  /// reflectively: one SqlError carrying the number under test, in the
  /// collection the constructor consumes. (The previous helper searched for
  /// a constructor with an int parameter — none exists on this SqlClient
  /// version, so the sequence was empty and every caller failed.)
  /// </summary>
  private static SqlException CreateSqlException(int number, string message)
  {
    var exceptionConstructor = typeof(SqlException)
      .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
      .Single(c =>
      {
        var ps = c.GetParameters();
        return ps.Length == 4
          && ps[0].ParameterType == typeof(string)
          && ps[1].ParameterType.Name == "SqlErrorCollection"
          && ps[2].ParameterType == typeof(Exception)
          && ps[3].ParameterType == typeof(Guid);
      });

    var errorConstructor = typeof(SqlError)
      .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
      .Single(c =>
      {
        var ps = c.GetParameters();
        return ps.Length == 9
          && ps[0].ParameterType == typeof(int)
          && ps[7].ParameterType == typeof(int)
          && ps[8].ParameterType == typeof(Exception);
      });

    var error = errorConstructor.Invoke(new object?[]
    {
      number,        // infoNumber — the number under test
      (byte)0,       // errorState
      (byte)0,       // errorClass
      "test-server", // server
      message,       // errorMessage
      "test-procedure",
      1,             // lineNumber
      0,             // win32ErrorCode
      null,          // exception
    });

    var collectionParameter = exceptionConstructor.GetParameters()[1];

    // SqlErrorCollection's parameterless ctor is internal and it implements
    // ICollection (not IList) — construction and Add go through reflection.
    var collection = Activator.CreateInstance(collectionParameter.ParameterType, nonPublic: true)!;
    var add = collectionParameter.ParameterType
      .GetMethod("Add", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
    add.Invoke(collection, new object?[] { error });

    return (SqlException)exceptionConstructor.Invoke(new object?[] { message, collection, null, Guid.Empty });
  }

  // Test command class
  private record TestCommand : ICommand<string>;
}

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
  public async Task Handle_WithOperationCanceledException_ShouldReturnCanceledResult()
  {
    // Arrange — D-H: cancellation is an environmental, expected end, not an
    // internal application failure. The pre-fix behaviour classified
    // OperationCanceledException identically to CriticalError (500),
    // mislabelling the provenance in the Result, the HTTP response and the
    // audit classification.
    var command = new TestCommand();
    var cancellation = new OperationCanceledException("The request was cancelled");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Canceled);
    result.ErrorDetails.ShouldContain(e => e.ErrorMessage.Contains("The request was cancelled"));
  }

  [Fact]
  public async Task Handle_WithTaskCanceledException_ShouldReturnCanceledResult()
  {
    // Arrange — TaskCanceledException derives from OperationCanceledException
    // (the token-cancellation carrier from awaited tasks); it classifies as
    // cancellation too.
    var command = new TestCommand();
    var cancellation = new TaskCanceledException("The task was cancelled");

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, CancellationToken.None);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Canceled);
  }

  [Fact]
  public async Task Handle_WithRequestTokenCancelledOce_ShouldReturnCanceledResult()
  {
    // Arrange — round-5 §1 provenance: the OCE is attributed to the REQUEST
    // token and the request token has fired — the client cancelled. The
    // type alone never decided; the attribution does.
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
    // Arrange — round-5 §1 provenance: the OCE is attributed to a NON-request
    // token (an internal deadline or bound) while the request token is still
    // alive — the client is connected; the client-closed status (499) would
    // mislabel the provenance.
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
  public async Task Handle_WithRequestCancelledAndInternalTokenOce_ShouldPreferClientProvenance()
  {
    // Arrange — both tokens fired, the exception attributed to the internal
    // one: the request token's firing dominates — the response goes to a
    // disconnected client regardless of which token fired last.
    var command = new TestCommand();
    using var requestCts = new CancellationTokenSource();
    using var deadlineCts = new CancellationTokenSource();
    await requestCts.CancelAsync();
    await deadlineCts.CancelAsync();
    var cancellation = new OperationCanceledException("deadline fired", deadlineCts.Token);

    // Act
    var result = await _behavior.Handle(command, (ct) => throw cancellation, requestCts.Token);

    // Assert
    result.IsSuccess.ShouldBeFalse();
    result.Status.ShouldBe(ResultStatus.Canceled);
  }

  // Test command class
  private record TestCommand : ICommand<string>;
}

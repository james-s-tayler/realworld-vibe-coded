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

  // Test command class
  private record TestCommand : ICommand<string>;
}

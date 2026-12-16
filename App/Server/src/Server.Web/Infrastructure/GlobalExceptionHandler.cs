using FluentValidation.Results;
using Server.SharedKernel.MediatR;

namespace Server.Web.Infrastructure;

/// <summary>
/// Global post processor that catches all unhandled exceptions from endpoints
/// and returns them in the same problem details format as Result.CriticalError
/// </summary>
public class GlobalExceptionHandler : IGlobalPostProcessor
{
  /// <summary>
  /// HTTP 499 — client closed request (not an ASP.NET constant). Cancellation
  /// is environmental wherever it surfaces (D-H): handler-phase cancellations
  /// are classified inside the pipeline (ExceptionHandling behavior); a
  /// cancellation that escapes the unit of work — e.g. the request's token
  /// fires during the commit phase — still classifies as cancellation here,
  /// not as a server error, so the response's provenance stays truthful.
  /// </summary>
  private const int StatusClientClosedRequest = 499;

  public async Task PostProcessAsync(IPostProcessorContext ctx, CancellationToken ct)
  {
    if (!ctx.HasExceptionOccurred)
    {
      return;
    }

    var exception = ctx.ExceptionDispatchInfo.SourceException;

    var logger = ctx.HttpContext.Resolve<ILogger<GlobalExceptionHandler>>();
    logger.LogError(
      exception,
      "An unhandled exception occurred: {ExceptionType} - {Message}",
      exception.GetType().Name,
      exception.Message);

    // Mark the exception as handled to prevent automatic re-throwing
    ctx.MarkExceptionAsHandled();

    // D-H: cancellation classifies as 499 (client closed request) even when
    // it surfaces here — the unit of work rethrows, and the exception
    // handler is the last classification point. TaskCanceledException is an
    // OperationCanceledException and shares the classification. Round-5 §1:
    // the classification is by PROVENANCE, not type alone — a cancellation
    // attributed to a non-request token (an internal deadline or bound; the
    // client is still connected) joins the timeout family (503) instead of
    // the client-closed status. The same classifier serves the pipeline's
    // exception handling, so both classification points agree.
    var statusCode = exception is OperationCanceledException cancellation
      ? CancellationProvenanceClassifier.Of(cancellation, ctx.HttpContext.RequestAborted)
            == CancellationProvenance.InternalCancellation
        ? StatusCodes.Status503ServiceUnavailable
        : StatusClientClosedRequest
      : StatusCodes.Status500InternalServerError;

    // Return error in same format as Result.CriticalError
    // This uses FastEndpoints' SendErrorsAsync which formats as problem details
    // Unwrap all inner exceptions to provide full error chain
    var validationFailures = UnwrapExceptions(exception);

    await ctx.HttpContext.Response.SendErrorsAsync(
      validationFailures,
      statusCode: statusCode,
      cancellation: ct);
  }

  /// <summary>
  /// Recursively unwraps exceptions and inner exceptions to create a list of validation failures
  /// containing the full exception chain.
  /// </summary>
  /// <param name="exception">The root exception to unwrap.</param>
  /// <returns>A list of validation failures representing the entire exception chain.</returns>
  private static List<ValidationFailure> UnwrapExceptions(Exception exception)
  {
    var failures = new List<ValidationFailure>();
    var currentException = exception;

    while (currentException != null)
    {
      failures.Add(new ValidationFailure(currentException.GetType().Name, currentException.Message));
      currentException = currentException.InnerException;
    }

    return failures;
  }
}

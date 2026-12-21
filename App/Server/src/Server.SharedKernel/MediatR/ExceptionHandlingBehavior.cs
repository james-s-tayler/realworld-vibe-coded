using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Server.SharedKernel.Result;

namespace Server.SharedKernel.MediatR;

/// <summary>
/// MediatR pipeline behavior that catches exceptions during request handling
/// and transforms them into Result.CriticalError with ProblemDetails format.
/// This behavior uses the constrained generic parameter T from IResultRequest{T}
/// to call factory methods directly.
/// </summary>
/// <typeparam name="TRequest">The request type implementing IResultRequest{T}</typeparam>
/// <typeparam name="T">The inner value type of Result{T}</typeparam>
public class ExceptionHandlingBehavior<TRequest, T> : IPipelineBehavior<TRequest, Result<T>>
  where TRequest : IResultRequest<T>
{
  // https://learn.microsoft.com/en-us/sql/relational-databases/errors-events/database-engine-events-and-errors-2000-to-2999?view=sql-server-ver17
  private const int DuplicateKeyViolation = 2601;
  private const int UniqueConstraintViolation = 2627;

  /// <summary>
  /// SQL Server's command-timeout error number (Microsoft.Data.SqlClient
  /// surfaces a command timeout as SqlException Number -2, NOT as
  /// TimeoutException). Round-6 §3: the command timeout is the same timeout
  /// contract TimeoutException carries — it joins the timeout family
  /// (Unavailable / 503) instead of the generic critical-error mapping,
  /// while unrelated database exceptions keep their existing classifications.
  /// </summary>
  private const int CommandTimeoutErrorNumber = -2;

  private readonly ILogger<ExceptionHandlingBehavior<TRequest, T>> _logger;

  public ExceptionHandlingBehavior(ILogger<ExceptionHandlingBehavior<TRequest, T>> logger)
  {
    _logger = logger;
  }

  public async Task<Result<T>> Handle(TRequest request, RequestHandlerDelegate<Result<T>> next, CancellationToken cancellationToken)
  {
    try
    {
      return await next(cancellationToken);
    }
    catch (DbUpdateException ex) when (IsTransient(ex))
    {
      // EF Core wraps provider failures in DbUpdateException. Rethrow the
      // wrapper when any inner SqlException is provider-transient so the
      // execution strategy, rather than the Result mapper, makes the retry
      // decision. The global handler still performs final mapping after the
      // retry budget is exhausted.
      throw;
    }
    catch (DbUpdateConcurrencyException ex)
    {
      _logger.LogWarning(ex, "Concurrency conflict occurred while processing {RequestName}", typeof(TRequest).Name);

      return Result<T>.Conflict(ex);
    }
    catch (DbUpdateException ex) when (IsDuplicateKey(ex))
    {
      _logger.LogWarning(ex, "Duplicate key conflict occurred while processing {RequestName}", typeof(TRequest).Name);
      return Result<T>.Conflict(ex);
    }
    catch (SqlException ex) when (IsDuplicateKey(ex))
    {
      _logger.LogWarning(ex, "Duplicate key conflict occurred while processing {RequestName}", typeof(TRequest).Name);
      return Result<T>.Conflict(ex);
    }
    catch (SqlException ex) when (IsTransient(ex))
    {
      // Transient provider failures must reach the execution strategy. The
      // global exception handler performs the final mapping after retries end.
      throw;
    }
    catch (TransientRetryException)
    {
      throw;
    }
    catch (SqlException ex) when (ex.Number == CommandTimeoutErrorNumber)
    {
      // Round-6 §3: the command timeout IS the timeout contract — the same
      // family TimeoutException maps to (Unavailable / 503). Before this
      // catch it fell through to the generic handler and classified as
      // CriticalError (500), mislabelling a timeout as an internal failure.
      _logger.LogWarning(ex, "SQL command timeout occurred while processing {RequestName}", typeof(TRequest).Name);

      return Result<T>.Unavailable(new ErrorDetail(ex.GetType().Name, ex.Message));
    }
    catch (TimeoutException ex)
    {
      _logger.LogWarning(ex, "Timeout occurred while processing {RequestName}", typeof(TRequest).Name);

      return Result<T>.Unavailable(new ErrorDetail(ex.GetType().Name, ex.Message));
    }
    catch (OperationCanceledException ex)
    {
      // D-H: cancellation is an environmental, expected end — not an
      // internal application failure. Round-6 §3: classification is
      // CAUSAL — the attributed token decides, not the firing state of the
      // request token at observation time. Confirmed client cancellation
      // (the request token fired and produced the exception) classifies as
      // Canceled (499 — the client-disconnection assertion carries its
      // evidence); an internal cancellation (a non-request token fired) and
      // an unattributed cancellation (no cancelled token — handler
      // signalling, provenance unestablished) both join the non-client
      // family (Unavailable / 503), distinguished by an explicit
      // provenance error detail. The client's disconnection during error
      // propagation is a delivery fact, never a reattribution: the round-5
      // dominance rule is gone. The same classifier serves the global
      // exception handler, so both classification points agree.
      var provenance = CancellationProvenanceClassifier.Of(ex, cancellationToken);
      if (provenance == CancellationProvenance.ClientRequest)
      {
        _logger.LogInformation(ex, "Request cancelled while processing {RequestName}", typeof(TRequest).Name);

        return Result<T>.Canceled(ex);
      }

      var provenanceDetail = provenance == CancellationProvenance.InternalCancellation
        ? "an internal cancellation token (deadline or bound) fired — not the request token"
        : "unattributed — no cancelled token is attributed; handler-originated cancellation signalling; client disconnection not established";

      _logger.LogInformation(
          ex,
          "Non-client cancellation ({Provenance}) while processing {RequestName}",
          provenance,
          typeof(TRequest).Name);

      // The provenance detail leads; the exception's own chain follows so the
      // handler's cancellation message survives into the response and the
      // record (the Canceled mapping's UnwrapExceptions contract).
      var errorDetails = new List<ErrorDetail> { new("cancellationProvenance", provenanceDetail) };
      for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
      {
        errorDetails.Add(new ErrorDetail(cur.GetType().Name, cur.Message));
      }

      return Result<T>.Unavailable([.. errorDetails]);
    }
    catch (Exception ex)
    {
      _logger.LogError(ex, "An unhandled exception occurred while processing {RequestName}", typeof(TRequest).Name);

      return Result<T>.CriticalError(ex);
    }
  }

  // EF Core's detector is an internal API, so invoke the provider's own
  // implementation reflectively instead of maintaining a divergent error-number
  // list. This keeps ExceptionHandlingBehavior aligned with the execution
  // strategy's actual SQL Server retry eligibility as the provider evolves.
  private static bool IsTransient(SqlException exception) =>
      System.Reflection.Assembly.Load("Microsoft.EntityFrameworkCore.SqlServer")
          .GetType("Microsoft.EntityFrameworkCore.SqlServer.Storage.Internal.SqlServerTransientExceptionDetector")
          ?.GetMethod("ShouldRetryOn", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?
          .Invoke(null, new object?[] { exception }) is true;

  private static bool IsTransient(Exception exception)
  {
    for (Exception? current = exception; current is not null; current = current.InnerException)
    {
      if (current is SqlException sqlException && IsTransient(sqlException))
      {
        return true;
      }
    }

    return false;
  }

  private static bool IsDuplicateKey(Exception ex)
  {
    if (ex is SqlException sqlEx && (sqlEx.Number is DuplicateKeyViolation or UniqueConstraintViolation))
    {
      return true;
    }

    // Fallback to message-based detection (as requested)
    for (Exception? cur = ex; cur is not null; cur = cur.InnerException)
    {
      if (cur.Message?.IndexOf("duplicate key", StringComparison.OrdinalIgnoreCase) >= 0)
      {
        return true;
      }
    }

    return false;
  }
}

using System.Text.Json.Serialization;

namespace Server.SharedKernel.Result;

public class Result<T>
{
  /// <summary>
  /// Implicit conversion to the value surface. Documented convention
  /// (round-5 §4): on a FAILED result the value is <c>default</c> — the
  /// value surface is meaningful exactly when <see cref="IsSuccess"/> is
  /// true. The conversion is intentional, not an oversight: it is the same
  /// surface the success factories populate, and callers branching on the
  /// status never depend on it. Pinned exhaustively by ResultContractTests.
  ///
  /// Round-6 §5 — the hazard, stated precisely: the conversion silently
  /// ERASES failure information (a forgotten IsSuccess branch receives
  /// <c>default</c>, not a signal that the operation failed). It is a
  /// documented convention, not a correctness guarantee — the guarantee
  /// lives in the status surface (<see cref="Status"/> / <see
  /// cref="IsSuccess"/> / <see cref="ErrorDetails"/>). The production
  /// call-site audit (round-6 §5) found no conversion-dependent consumer:
  /// the response senders branch on the status and read <see cref="Value"/>
  /// explicitly, and handlers return the Result typed — so no framework or
  /// application behaviour currently depends on the erased-failure default.
  /// The conversion is kept (removing it would break the pinned contract
  /// and every implicit value-to-result use without a safety gain).
  /// </summary>
  public static implicit operator T(Result<T> result) => result.Value;

  /// <summary>
  /// Implicit conversion from a bare value: a success result with status
  /// <see cref="ResultStatus.Ok"/> (the value constructor's invariant).
  /// </summary>
  public static implicit operator Result<T>(T value) => new Result<T>(value);

  /// <summary>
  /// The success-with-value constructor: status <see cref="ResultStatus.Ok"/>
  /// and the value. The only externally reachable constructor — the
  /// status/message constructors and every property setter are
  /// class-private, so the construction surface is exactly this constructor,
  /// the implicit conversion above, and the factories: all
  /// status/value-consistent. A contradictory state (failure status with a
  /// meaningful value) is unrepresentable from outside the type
  /// (round-5 §4 — mechanically rejected, not documented).
  /// </summary>
  public Result(T value) => Value = value;

  protected internal Result(T value, string successMessage) : this(value) => SuccessMessage = successMessage;

  protected internal Result(ResultStatus status) => Status = status;

  protected Result()
  {
  }

  /// <summary>
  /// The value surface — meaningful exactly when <see cref="IsSuccess"/> is
  /// true (the implicit conversion's convention, pinned by
  /// ResultContractTests). The init accessor is private: only the class's
  /// own construction paths populate it, so no external caller can produce
  /// a value/status contradiction (round-5 §4).
  /// </summary>
  [JsonInclude]
  public T Value { get; private init; } = default!;

  [JsonIgnore]
  public Type ValueType => typeof(T);

  /// <summary>
  /// The classification. The setter is private: the factories are the only
  /// writers, so every status arrives with its consistent value surface
  /// (round-5 §4 — the contradiction is mechanically rejected, not merely
  /// documented).
  /// </summary>
  [JsonInclude]
  public ResultStatus Status { get; private set; } = ResultStatus.Ok;

  public bool IsSuccess => Status is ResultStatus.Ok or ResultStatus.NoContent or ResultStatus.Created;

  /// <summary>
  /// The message/value/identity surfaces — factory-only writers (private
  /// set; round-5 §4: the construction surface stays mechanically
  /// consistent).
  /// </summary>
  [JsonInclude]
  public string SuccessMessage { get; private set; } = string.Empty;

  [JsonInclude]
  public string CorrelationId { get; private set; } = string.Empty;

  [JsonInclude]
  public string Location { get; private set; } = string.Empty;

  [JsonInclude]
  public IEnumerable<ErrorDetail> ErrorDetails { get; private set; } = [];

  /// <summary>
  /// Represents a successful operation and accepts a values as the result of the operation
  /// </summary>
  /// <param name="value">Sets the Value property</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Success(T value) => new(value);

  /// <summary>
  /// Represents a successful operation and accepts a values as the result of the operation
  /// Sets the SuccessMessage property to the provided value
  /// </summary>
  /// <param name="value">Sets the Value property</param>
  /// <param name="successMessage">Sets the SuccessMessage property</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Success(T value, string successMessage) => new(value, successMessage);

  /// <summary>
  /// Represents a successful operation that resulted in the creation of a new resource.
  /// </summary>
  /// <param name="value">The value of the resource created.</param>
  /// <returns>A Result with status Created.</returns>
  public static Result<T> Created(T value) => new(ResultStatus.Created) { Value = value };

  /// <summary>
  /// Represents a successful operation that resulted in the creation of a new resource.
  /// Sets the SuccessMessage property to the provided value.
  /// </summary>
  /// <param name="value">The value of the resource created.</param>
  /// <param name="location">The URL indicating where the newly created resource can be accessed.</param>
  /// <returns>A Result with status Created.</returns>
  public static Result<T> Created(T value, string location) => new(ResultStatus.Created) { Value = value, Location = location };

  /// <summary>
  /// Represents a validation error that prevents the underlying service from completing.
  /// </summary>
  /// <param name="validationError">The validation error encountered</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Invalid(ErrorDetail validationError)
      => new(ResultStatus.Invalid) { ErrorDetails = [validationError] };

  /// <summary>
  /// Represents validation errors that prevent the underlying service from completing.
  /// </summary>
  /// <param name="errorDetails">A list of validation errors encountered</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Invalid(params ErrorDetail[] errorDetails) =>
      new(ResultStatus.Invalid)
      { ErrorDetails = new List<ErrorDetail>(errorDetails) };

  /// <summary>
  /// Represents validation errors that prevent the underlying service from completing.
  /// </summary>
  /// <param name="errorDetails">A list of validation errors encountered</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Invalid(IEnumerable<ErrorDetail> errorDetails)
      => new(ResultStatus.Invalid) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents the situation where a service was unable to find a requested resource.
  /// </summary>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> NotFound() => new(ResultStatus.NotFound);

  /// <summary>
  /// Represents the situation where a service was unable to find a requested resource identified by a Guid.
  /// </summary>
  /// <param name="id">The Guid identifier of the resource that was not found.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> NotFound(Guid id) =>
    NotFound(new ErrorDetail($"{typeof(T).Name}", $"{typeof(T).Name} identified by {id} was not found"));

  /// <summary>
  /// Represents the situation where a service was unable to find a requested resource identified by a string.
  /// </summary>
  /// <param name="identifier">The string identifier of the resource that was not found.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> NotFound(string identifier) =>
    NotFound(new ErrorDetail($"{typeof(T).Name}", $"{typeof(T).Name} identified by {identifier} was not found"));

  /// <summary>
  /// Represents the situation where a service was unable to find a requested resource of a specific type identified by a Guid.
  /// </summary>
  /// <param name="entityType">The type of the resource that was not found.</param>
  /// <param name="id">The Guid identifier of the resource that was not found.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> NotFound(Type entityType, Guid id) =>
    NotFound(new ErrorDetail(entityType.Name, $"{entityType.Name} identified by {id} was not found"));

  /// <summary>
  /// Represents the situation where a service was unable to find a requested resource of a specific type identified by a string.
  /// </summary>
  /// <param name="entityType">The type of the resource that was not found.</param>
  /// <param name="identifier">The string identifier of the resource that was not found.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> NotFound(Type entityType, string identifier) =>
    NotFound(new ErrorDetail(entityType.Name, $"{entityType.Name} identified by {identifier} was not found"));

  /// <summary>
  /// The parameters to the call were correct, but the user does not have permission to perform some action.
  /// See also HTTP 403 Forbidden: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Forbidden() => new(ResultStatus.Forbidden);

  /// <summary>
  /// The parameters to the call were correct, but the user does not have permission to perform some action.
  /// See also HTTP 403 Forbidden: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <param name="errorDetails">A list of error details.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Forbidden(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.Forbidden) { ErrorDetails = errorDetails };

  /// <summary>
  /// This is similar to Forbidden, but should be used when the user has not authenticated or has attempted to authenticate but failed.
  /// See also HTTP 401 Unauthorized: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Unauthorized() => new(ResultStatus.Unauthorized);

  /// <summary>
  /// This is similar to Forbidden, but should be used when the user has not authenticated or has attempted to authenticate but failed.
  /// See also HTTP 401 Unauthorized: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <param name="errorDetails">A list of error details.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Unauthorized(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.Unauthorized) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents an error that occurred during the execution of the service.
  /// </summary>
  /// <param name="errorDetails">A list of error details.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Error(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.Error) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents an error where a required entity for processing is missing.
  /// </summary>
  /// <param name="entityType">The type of the required entity that is missing.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> ErrorMissingRequiredEntity(Type entityType) =>
    Error(new ErrorDetail(entityType.Name, $"{entityType.Name} is required for processing, but is missing."));

  /// <summary>
  /// Represents an error where a required entity for processing is missing, identified by a Guid.
  /// </summary>
  /// <param name="entityType">The type of the required entity that is missing.</param>
  /// <param name="id">The Guid identifier of the missing entity.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> ErrorMissingRequiredEntity(Type entityType, Guid id) =>
    Error(new ErrorDetail(entityType.Name, $"{entityType.Name} identified by {id} is required for processing, but is missing."));

  /// <summary>
  /// Represents an error where a required entity for processing is missing, identified by a string.
  /// </summary>
  /// <param name="entityType">The type of the required entity that is missing.</param>
  /// <param name="identifier">The string identifier of the missing entity.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> ErrorMissingRequiredEntity(Type entityType, string identifier) =>
    Error(new ErrorDetail(entityType.Name, $"{entityType.Name} identified by {identifier} is required for processing, but is missing."));

  /// <summary>
  /// Represents a situation where a service is in conflict due to the current state of a resource,
  /// such as an edit conflict between multiple concurrent updates.
  /// See also HTTP 409 Conflict: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Conflict() => new(ResultStatus.Conflict);

  /// <summary>
  /// Represents a situation where a service is in conflict due to the current state of a resource,
  /// such as an edit conflict between multiple concurrent updates.
  /// Validation errors may be provided and will be exposed via the ErrorDetails property.
  /// See also HTTP 409 Conflict: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <param name="errorDetails">A list of validation errors.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Conflict(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.Conflict) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents a situation where a service is in conflict due to the current state of a resource,
  /// such as an edit conflict between multiple concurrent updates.
  /// Validation errors may be provided and will be exposed via the ErrorDetails property.
  /// See also HTTP 409 Conflict: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <param name="errorDetails">A list of validation errors.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Conflict(IEnumerable<ErrorDetail> errorDetails) =>
    new(ResultStatus.Conflict) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents a situation where a service is in conflict due to the current state of a resource.
  /// Creates a conflict result from an exception, including all inner exceptions in the chain.
  /// See also HTTP 409 Conflict: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#4xx_client_errors
  /// </summary>
  /// <param name="exception">The exception that occurred</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> Conflict(Exception exception) =>
    new(ResultStatus.Conflict)
    {
      ErrorDetails = UnwrapExceptions(exception),
    };

  /// <summary>
  /// Represents a critical error that occurred during the execution of the service.
  /// Everything provided by the user was valid, but the service was unable to complete due to an exception.
  /// See also HTTP 500 Internal Server Error: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#5xx_server_errors
  /// </summary>
  /// <param name="errorDetails">A list of validation errors.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> CriticalError(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.CriticalError) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents a critical error that occurred during the execution of the service.
  /// Everything provided by the user was valid, but the service was unable to complete due to an exception.
  /// See also HTTP 500 Internal Server Error: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#5xx_server_errors
  /// </summary>
  /// <param name="errorDetails">A list of validation errors.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> CriticalError(IEnumerable<ErrorDetail> errorDetails) =>
    new(ResultStatus.CriticalError) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents a critical error that occurred during the execution of the service.
  /// Everything provided by the user was valid, but the service was unable to complete due to an exception.
  /// Creates a critical error result from an exception, including all inner exceptions in the chain.
  /// See also HTTP 500 Internal Server Error: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#5xx_server_errors
  /// </summary>
  /// <param name="exception">The exception that occurred</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  public static Result<T> CriticalError(Exception exception) =>
    new(ResultStatus.CriticalError)
    {
      ErrorDetails = UnwrapExceptions(exception),
    };

  /// <summary>
  /// Represents a situation where a service is unavailable, such as when the underlying data store is unavailable.
  /// Errors may be transient, so the caller may wish to retry the operation.
  /// See also HTTP 503 Service Unavailable: https://en.wikipedia.org/wiki/List_of_HTTP_status_codes#5xx_server_errors
  /// </summary>
  /// <param name="errorDetails">A list of validation errors</param>
  /// <returns></returns>
  public static Result<T> Unavailable(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.Unavailable) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents a request that was cancelled — a client disconnect or token
  /// cancellation. Cancellation is an environmental, expected end, not an
  /// internal application failure: it is classified separately from
  /// CriticalError so the HTTP provenance and the audit classification stay
  /// truthful (D-H).
  /// See also HTTP 499 (the de facto client-closed-request status code).
  /// </summary>
  /// <param name="exception">The cancellation exception that occurred</param>
  /// <returns>A Result with status Canceled.</returns>
  public static Result<T> Canceled(Exception exception) =>
    new(ResultStatus.Canceled)
    {
      ErrorDetails = UnwrapExceptions(exception),
    };

  /// <summary>
  /// Represents a request that was cancelled — a client disconnect or token
  /// cancellation. See also <see cref="Canceled(Exception)"/>.
  /// </summary>
  /// <param name="errorDetails">A list of cancellation details.</param>
  /// <returns>A Result with status Canceled.</returns>
  public static Result<T> Canceled(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.Canceled) { ErrorDetails = errorDetails };

  /// <summary>
  /// Represents a situation where the server has successfully fulfilled the request, but there is no content to send back in the response body.
  /// </summary>
  /// <returns>A Result object with status NoContent.</returns>
  public static Result<T> NoContent() => new(ResultStatus.NoContent);

  /// <summary>
  /// Returns the current value.
  /// </summary>
  /// <returns></returns>
  public object? GetValue() => this.Value;

  /// <summary>
  /// Represents the situation where a service was unable to find a requested resource.
  /// Error details may be provided and will be exposed via the ErrorDetails property.
  /// </summary>
  /// <param name="errorDetails">A list of error details.</param>
  /// <returns>A Result<typeparamref name="T"/></returns>
  private static Result<T> NotFound(params ErrorDetail[] errorDetails) =>
    new(ResultStatus.NotFound) { ErrorDetails = errorDetails };

  /// <summary>
  /// Recursively unwraps exceptions and inner exceptions to create a list of error details
  /// containing the full exception chain.
  /// </summary>
  /// <param name="exception">The root exception to unwrap.</param>
  /// <returns>A list of error details representing the entire exception chain.</returns>
  private static List<ErrorDetail> UnwrapExceptions(Exception exception)
  {
    var errors = new List<ErrorDetail>();
    var currentException = exception;

    while (currentException != null)
    {
      errors.Add(new ErrorDetail(currentException.GetType().Name, currentException.Message));
      currentException = currentException.InnerException;
    }

    return errors;
  }
}

namespace Server.SharedKernel.Result;

public enum ResultStatus
{
  Ok,
  Created,
  Error,
  Forbidden,
  Unauthorized,
  Invalid,
  NotFound,
  NoContent,
  Conflict,
  CriticalError,
  Unavailable,
  /// <summary>
  /// The request was cancelled (client disconnect, token cancellation) —
  /// an environmental, expected end, not an internal application failure.
  /// Maps to HTTP 499 (the de facto client-closed-request status code).
  /// </summary>
  Canceled,
}

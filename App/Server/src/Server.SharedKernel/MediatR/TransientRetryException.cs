namespace Server.SharedKernel.MediatR;

/// <summary>
/// A transient failure that must reach the EF Core execution strategy instead
/// of being converted to an application Result by ExceptionHandlingBehavior.
/// The global exception handler remains responsible for the final HTTP mapping
/// if every retry is exhausted.
/// </summary>
public sealed class TransientRetryException : TimeoutException
{
  public TransientRetryException(string message) : base(message)
  {
  }
}

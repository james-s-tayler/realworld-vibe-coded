namespace Server.SharedKernel.Persistence;

/// <summary>
/// Scoped marker that lets a nested MediatR send complete the current attempt's
/// inner pipeline without starting a second logical-command coordinator.
/// The request reference prevents a nested, different command from being
/// accidentally treated as the same attempt.
/// </summary>
public sealed class CommandExecutionAttemptContext
{
  /// <summary>The independent identity of the current execution attempt.</summary>
  public Guid AttemptId { get; set; }

  public object? Request { get; set; }

  public bool IsAttemptFor(object request) => ReferenceEquals(Request, request);
}
